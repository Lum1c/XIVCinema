using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;

namespace XIVCinema.Player;

internal sealed record PlaybackPlan(Video Video, long Token, int Revision, Timeline Target,
    bool Authority, bool Play, float Gain, int Fps, int Reload, bool UseSite=false, DisplayFormat Format=default,
    StereoMix Stereo=default,bool Fast=true,bool Danmaku=true);

internal sealed record PlayerReport(PlaybackSample Sample, string Message, double Audio, double Rate, int Fps, long FrameAt,
    int SourceWidth=0,int SourceHeight=0,bool Spatial=false,bool Interactive=false,int Generation=-1,
    string Engine="—",bool Danmaku=false,int FilmFps=-1,int DroppedFps=-1,bool OfficialDmOff=false,bool Fitted=false)
{
    public static readonly PlayerReport Idle = new(default, "待机", 0, 1, 0, 0);
    public string FilmRate => FilmFps<0?"—":FilmFps.ToString();
    public string LostRate => DroppedFps<0?"—":DroppedFps.ToString();
    public string PathLabel => Fitted && Engine=="D3D11"?"D3D11 · 尺寸校正":Engine;
    public string CommentState(bool local) => !local?"本机弹幕关":OfficialDmOff?"B 站弹幕关":Danmaku?"弹幕层开":"等待弹幕层";
}

/// <summary>Off-screen, dedicated STA. All WebView2 calls stay here. No player window is drawn via Dalamud.</summary>
internal sealed partial class BrowserController(string profileRoot, string loaderRoot, Action<string> reportError) : IDisposable
{
    private sealed class Facts
    {
        public bool ready { get; set; }
        public bool advancing { get; set; }
        public bool ended { get; set; }
        public bool blocked { get; set; }
        public double seconds { get; set; }
        public double duration { get; set; }
        public double audio { get; set; }
        public double rate { get; set; }
        public int error { get; set; }
        public bool spatial { get; set; }
        public bool dm { get; set; }
        public bool dmOff { get; set; }
        public int filmFps { get; set; } = -1;
        public int droppedFps { get; set; } = -1;
        public bool safe { get; set; }
        public bool account { get; set; }
        public int width {get;set;}
        public int height {get;set;}
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private static readonly string Script = ReadScript();
    private static readonly object LoaderLock = new();
    private static bool loaderConfigured;
    private readonly Mailbox frames = new();
    private volatile WindowFrames? acceleration;
    private bool fallback;
    private bool retried;
    private long retryAt;
    private long starvedSince;
    private long settleUntil;
    private bool lastFast;
    private volatile PlaybackPlan? plan;
    private volatile PlayerReport info = PlayerReport.Idle;
    private volatile SynchronizationContext? dispatcher;
    private volatile bool stopping;
    private volatile PrivateBrowser? lifetime;
    private Task accountOpen=Task.CompletedTask;
    public bool ExitGuard => lifetime!=null;
    private Thread? thread;
    private CoreWebView2Controller? controller;
    private CoreWebView2Environment? environment;
    private Portal? popup;
    private int pendingWindow, refreshRequest;
    private volatile LocalWindow showing;
    private volatile string? windowMessage;
    private bool site,mayCapture;
    private long realignUntil, lastSafe;
    private int windowEpoch;
    private DisplayFormat format;
    public bool WindowBusy => showing!=LocalWindow.None || Volatile.Read(ref pendingWindow)!=0;
    public bool Selecting => showing==LocalWindow.Quality || Volatile.Read(ref pendingWindow)==(int)LocalWindow.Quality;
    public LocalWindow Showing => showing;
    public string? WindowMessage => windowMessage;
    public bool TakeRefresh() => Interlocked.Exchange(ref refreshRequest,0)!=0;
    private CoreWebView2? web;
    private nint handle;
    private Video? navigation;
    private ulong navId;
    private bool loaded, failed;
    private int failures;
    private long token = -1, nextControl, nextFrame, frameAt, lastRate, start;
    private int reload = -1, appliedRevision, rateCount, captureRate;
    private bool applied, lastControlPlay;
    private PlaybackSample previous;
    private long cooldown;
#if CINEMA_OFFLINE_TEST
    internal bool StallForTest()
    {
        using var entered=new ManualResetEventSlim();
        Dispatch(()=>{entered.Set();Thread.Sleep(3900);});
        return entered.Wait(3000);
    }
    internal int NavigationCount, SeekCount;
    internal Action<CoreWebView2>? InstallFixture;
    internal Action<CoreWebView2>? InstallAccountFixture;
    internal void CloseTestPopup(bool apply) => Dispatch(()=>{ if(apply)popup?.TestApply();else popup?.Close();});
    internal bool HasLivePopup => showing!=LocalWindow.None;
    internal bool SilentTest;
    internal volatile bool NoCaptureForTest;
    internal volatile bool SmallHostForTest;
    internal volatile int TransientForTest;
    internal Task<string> InspectForTest(string script)
    {
        var promise = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatch(async () =>
        {
            try { promise.TrySetResult(await web!.ExecuteScriptAsync(script)); }
            catch(Exception ex){promise.TrySetException(ex);}
        });
        return promise.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }
#endif
    public PlayerReport Info => info;
    public bool Alive => thread?.IsAlive == true;
    internal static bool QuarterBorder(VideoFrame frame)
    {
        var pixels=MemoryMarshal.Cast<byte,uint>(frame.Pixels);
        int w=frame.Format.Width,h=frame.Format.Height,x=w*3/4,y=h*3/4;
        int right=0,bottom=0;
        // Require hard boundaries on BOTH axes at exactly .75. Normal letterboxing,
        // a silent black frame or dark gradients won't trigger this check.
        for(int k=1;k<19;k++)
        {
            int r=(y*k/19)*w+x,b=y*w+x*k/19;
            if(((pixels[r]|pixels[b]|pixels[r+w/8]|pixels[b+h/8*w])&0x00FFFFFF)!=0)return false;
            if((pixels[r-1]&0x00F0F0F0)!=0)right++;
            if((pixels[b-w]&0x00F0F0F0)!=0)bottom++;
        }
        if(right<4 || bottom<4)return false;
        // Confirm black padding on a second, denser grid; do not zoom a normal
        // dark shot, a letterboxed film, or a visible comment beyond the seam.
        for(int j=0;j<h;j+=13)
        for(int i=j<y?x:0;i<w;i+=11)
            if((pixels[j*w+i]&0x00FFFFFF)!=0)return false;
        return true;
    }
    public VideoFrame? Take()
    {
        var active=plan;
        if(stopping || active==null || showing==LocalWindow.Quality)return null;
        var frame=acceleration is {} fast?fast.Take():frames.Take();
        if(frame==null || (frame.Token==active.Token && frame.Format==active.Format && Current(active) &&
            info.Generation==active.Reload && !Selecting))return frame;
        frame.Dispose();return null;
    }

    private void EndStream()
    {
        var old=acceleration;
        acceleration=null;
        starvedSince=0;
        old?.Dispose();
    }

    // Player STA only. The capture worker can only see the dedicated parent window created
    // in Init and is closed before the player is reparented to an interactive local window.
    private bool FastFrames(PlaybackPlan p,long now)
    {
        if(lastFast!=p.Fast)
        {
            fallback=false;retried=false;retryAt=0;lastFast=p.Fast;
            rateCount=captureRate=0;lastRate=now;
        }
        if(now<settleUntil)return true;
        if (p.Fast && fallback && retryAt!=0 && now>=retryAt && mayCapture && showing==LocalWindow.None)
        {
            retryAt=0;fallback=false;frameAt=0;
            ResizePlayer();
            controller!.NotifyParentWindowPositionChanged();
            mayCapture=false;nextControl=now+50;settleUntil=now+160;
            return true;
        }
        if(!p.Fast || fallback || showing==LocalWindow.Quality)
        {
            if(acceleration!=null)EndStream();
            return false;
        }
        if (!mayCapture)
        {
            // Invalidate the pool, not just its last output: never re-use frames from
            // an unsafe page transition, account prompt or player being reparented.
            if(acceleration!=null) EndStream();
            return true;
        }
        int target=p.Play ? Math.Clamp(p.Fps,10,60) : 3;
        try
        {
            if(acceleration==null)
            {
                frames.Dispose();
#if CINEMA_OFFLINE_TEST
                if(NoCaptureForTest)throw new NotSupportedException("Offline unavailable-capture scenario");
#endif
                acceleration=new WindowFrames(this,target);
            }
            var pump=acceleration;
            pump.SetRate(target);
            frameAt=pump.FrameAt;
            captureRate=pump.Rate;
            // WGC may stop delivering without returning an HRESULT. Paused movies and
            // buffering must not trigger a needless fallback just for being static.
            bool stale=frameAt>0 && previous.Advancing && info.FilmFps>0 && now-frameAt>1200;
            if(!stale) starvedSince=0;
            else if(starvedSince==0) starvedSince=now;
            if(pump.Error==null && !(frameAt==0 && now-pump.Began>2600) &&
                !(starvedSince!=0 && now-starvedSince>2200))return true;
            if (!retried && (pump.Retryable || pump.Error==null))
            {retried=true;retryAt=now+1450;}
            reportError((retryAt==0?"高速取帧不可用，自动改为兼容模式：":"取帧尺寸或就绪异常，短暂兼容并重试一次：")+(pump.Error??"未取得画面"));
        }
        catch(Exception ex){reportError("高速取帧不可用，自动改为兼容模式："+ex.GetType().Name);}
        fallback=true;EndStream();
        lastRate=now;captureRate=rateCount=0;
        return false;
    }

    private static string ReadScript()
    {
        using var resource = typeof(BrowserController).Assembly.GetManifestResourceStream("XIVCinema.Player.js")
            ?? throw new InvalidOperationException("缺少播放器控制脚本");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd().Trim();
    }

    public void Submit(PlaybackPlan? value)
    {
        if (stopping) return;
        var old = plan;
        plan = value;
        if (value != null) EnsureStarted();
        if (old != null && (value == null || old.Token != value.Token || old.Play && !value.Play ||
            old.Reload != value.Reload || old.Format!=value.Format || old.UseSite!=value.UseSite ||
            old.Gain > 0 && value.Gain <= 0))
            Dispatch(() => { if (web != null) web.IsMuted = true; });
        if (value == null) { acceleration?.SetRate(0);frames.Dispose(); }
    }

    private void EnsureStarted()
    {
        if (thread != null || stopping) return;
        thread = new Thread(Run) { Name = "XIVCinema • Player", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    // No chat packet can open a local window. Only the local command/UI calls this.
    public void OpenWindow(LocalWindow kind)
    {
        if(stopping || kind==LocalWindow.None)return;
        Interlocked.Exchange(ref pendingWindow,(int)kind);
        EnsureStarted();
    }

    public void CloseWindow()
    {
        Interlocked.Exchange(ref pendingWindow,0);
        Dispatch(()=>popup?.Close());
    }

    private void BeginWindow(LocalWindow kind)
    {
        if(popup!=null)
        {
            if(popup.WindowState==FormWindowState.Minimized)popup.WindowState=FormWindowState.Normal;
#if !CINEMA_OFFLINE_TEST
            popup.Activate();
#endif
            if(popup.Kind!=kind)windowMessage="请先关闭已经打开的本机窗口。";
            return;
        }
        if(kind==LocalWindow.Quality && (navigation==null || !loaded || controller==null))
        {
            windowMessage="请等官方播放器载入完再选择清晰度。";
            return;
        }
        try
        {
            ++windowEpoch;
            showing=kind;
            var dialog=popup=new Portal(kind);
            dialog.FormClosed+=(_,_)=>{
                if (popup!=dialog)return;
                ++windowEpoch;
                popup=null;
                showing=LocalWindow.None;
                if (kind!=LocalWindow.Quality && dialog.ApplyRequested && !stopping)
                {
                    windowMessage="已请求按当前时间刷新；登录状态以官方页面为准。";
                    Interlocked.Exchange(ref refreshRequest,1);
                }
                else windowMessage=kind==LocalWindow.Quality ? "已返回银幕，将自动对齐时间。" : "账号窗口已关闭，未刷新放映。";
            };
            dialog.Show();
            if(kind==LocalWindow.Quality)
            {
                mayCapture=false;
                EndStream();
                nextControl=0;
                frames.Dispose();
                dialog.AttachPlayer(controller!,ReturnPlayer,site);
                windowMessage="请在本机官方播放器中选择清晰度。";
            }
            else
            {
                windowMessage="请在本机 B 站窗口完成操作。不会把账号画面投上银幕。";
                accountOpen=OpenAccountAsync(dialog);
            }
        }
        catch(Exception ex)
        {
            popup?.Close();popup=null;showing=LocalWindow.None;
            windowMessage="本机窗口未能打开："+ex.GetType().Name;
        }
    }

    private async Task OpenAccountAsync(Portal dialog)
    {
        try
        {
            await dialog.StartAccount(environment!
#if CINEMA_OFFLINE_TEST
                ,InstallAccountFixture
#endif
            );
        }
        catch(Exception e)
        {
            if(stopping||dialog.ClosedOrClosing)return;
            dialog.Close();
            windowMessage="请重试打开账号窗口："+e.GetType().Name;
        }
    }

    private void ReturnPlayer()
    {
        ++windowEpoch;
        mayCapture=false;
        if(controller==null||handle==0||stopping)return;
        try
        {
            controller.ParentWindow=handle;
            ResizePlayer();
            controller.IsVisible=true;
            controller.NotifyParentWindowPositionChanged();
            nextControl=0;
            settleUntil=nextFrame=Environment.TickCount64+180;
            realignUntil=Environment.TickCount64+2200;
            applied=false;
        }
        catch(Exception ex)
        {
            failed=true;
            if(web!=null)web.IsMuted=true;
            Fail("本机画质窗口关闭异常，请重载",ex);
        }
    }

    private void ResizePlayer()
    {
        // The windowed WebView clips to its parent. Resize *both* to avoid 720p clipping
        // when switching to Full HD, but never move into the user's desktop or take focus.
        int width=format.Width,height=format.Height;
#if CINEMA_OFFLINE_TEST
        if(SmallHostForTest){width=width*3/4;height=height*3/4;}
        if(TransientForTest>0){Interlocked.Decrement(ref TransientForTest);width-=6;}
#endif
        if(!SetWindowPos(handle,0,-30000,-30000,width,height,0x0014))
            throw new System.ComponentModel.Win32Exception();
        controller!.Bounds=new Rectangle(0,0,width,height);
    }

    private void Dispatch(Action action)
    {
        try
        {
            dispatcher?.Post(_ =>
            {
                try { action(); }
                catch (Exception ex) { if (!stopping) reportError("播放器调度：" + ex.GetType().Name); }
            }, null);
        }
        catch (System.ComponentModel.InvalidAsynchronousStateException) { }
        catch (InvalidOperationException) { }
    }

    private static void Attempt(Action action)
    {
        try { action(); } catch (Exception) { }
    }

    private void CloseViews()
    {
        // STA only, including when a script/capture await is pending. A failing
        // mute, popup, or frame-pump close must never skip controller.Close().
        mayCapture=false;
        ++windowEpoch;
        Interlocked.Exchange(ref pendingWindow,0);
        Interlocked.Exchange(ref refreshRequest,0);
        Attempt(()=>{if (web!=null) web.IsMuted=true;});
        Attempt(()=>web?.Stop());
        var dialog=popup;
        Attempt(()=>dialog?.Close());
        Attempt(()=>dialog?.Dispose());
        popup=null; showing=LocalWindow.None;
        Attempt(()=>controller?.Close());
        controller=null; web=null;
        Attempt(EndStream);
        frames.Dispose();
    }

    private void Run()
    {
        // Scope pixel coordinates to this dedicated thread. Never change FF14's
        // process DPI or the game's own render/UI threads.
        nint oldDpi=OperatingSystem.IsWindowsVersionAtLeast(10,0,15063)?SetThreadDpiAwarenessContext(-4):0;
        try
        {
            using var context = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(context);
            dispatcher = context;
            context.Post(async _ =>
            {
                try
                {
                    if (stopping) return;
                    await Init();
                    if (!stopping) await Pump();
                }
                catch (Exception ex) { if (!stopping) Fail("浏览器异常", ex); }
                finally
                {
                    stopping=true;
                    _ = lifetime?.StopSoon();
                    CloseViews();
                    // Keep the synchronization context alive for an account
                    // controller that was being created just as logout started.
                    try { await accountOpen.WaitAsync(TimeSpan.FromSeconds(3)); }
                    catch (Exception) { }
                    Application.ExitThread();
                }
            }, null);
            Application.Run();
        }
        catch (Exception ex) { if (!stopping) Fail("播放器线程异常", ex); }
        finally
        {
            dispatcher = null;
            stopping=true;
            var exit=lifetime?.StopSoon();
            CloseViews();
            environment=null;
            if (handle != 0) { DestroyWindow(handle); handle = 0; }
            if(oldDpi!=0) SetThreadDpiAwarenessContext(oldDpi);
            // Keep retirement visible to the owner until the private profile
            // is released; never attach the next player to the old browser.
            if (exit!=null) Attempt(()=>exit.Wait(3000));
            lifetime=null;
        }
    }

    private void Fail(string reason, Exception ex)
    {
#if CINEMA_OFFLINE_TEST
        reportError(ex.ToString());
#endif
        var text = $"{reason}：{ex.GetType().Name} (0x{ex.HResult:X8})";
        info = PlayerReport.Idle with { Message = text };
        reportError(text);
    }

    private async Task Init()
    {
        info = PlayerReport.Idle with { Message = "启动独立 WebView2…" };
        Directory.CreateDirectory(profileRoot);
        // This WebView2 API may be called only once per SDK assembly, not once per
        // login, retry or viewer. Do not change an already active SDK's loader path.
        lock (LoaderLock)
        {
            if (!loaderConfigured)
            {
                try { CoreWebView2Environment.SetLoaderDllFolderPath(loaderRoot); }
                catch (InvalidOperationException)
                {
                    // Confirm that an already initialized SDK can actually find its runtime.
                    if (string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString())) throw;
                }
                loaderConfigured = true;
            }
        }
        var options = new CoreWebView2EnvironmentOptions
        {
            ExclusiveUserDataFolderAccess=true,
            AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows"
        };
#if CINEMA_OFFLINE_TEST
        if(SilentTest)options.AdditionalBrowserArguments+=" --mute-audio";
#endif
        long startMark=PrivateBrowser.StartMark();
        var env = environment=await CoreWebView2Environment.CreateAsync(null, profileRoot, options).WaitAsync(TimeSpan.FromSeconds(25));
        if (stopping) return;
        if (!PrivateBrowser.SameFolder(env.UserDataFolder,profileRoot))
            throw new InvalidOperationException("WebView2 未使用影院的独立资料目录。");
        // Built-in STATIC avoids a registered WndProc referencing unloaded plugin code.
        handle = CreateWindowEx(0x08000080, "STATIC", "XIVCinema", 0x80000000,
            -30000, -30000, ScreenMesh.Width, ScreenMesh.Height, 0, 0, 0, 0);
        if (handle == 0) throw new System.ComponentModel.Win32Exception();
        ShowWindow(handle, 4);
        controller = await env.CreateCoreWebView2ControllerAsync(handle).WaitAsync(TimeSpan.FromSeconds(20));
        web = controller.CoreWebView2;
        lifetime=PrivateBrowser.TryAttach(env,web,profileRoot,startMark,options.ExclusiveUserDataFolderAccess);
        if (lifetime==null && !stopping) reportError("专属 WebView2 退出保险未启用，将使用正常关闭。");
        if (stopping) return;
        controller.ShouldDetectMonitorScaleChanges = false;
        controller.RasterizationScale = 1;
        controller.BoundsMode = CoreWebView2BoundsMode.UseRawPixels;
        controller.Bounds = new Rectangle(0, 0, ScreenMesh.Width, ScreenMesh.Height);
        controller.DefaultBackgroundColor = Color.Black;
        controller.IsVisible = true;
        LocalWindows.Restrict(web);
        web.NavigationStarting += (_, e) =>
        {
            if (e.Uri == "about:blank" && navigation == null) return;
            if (navigation is not { } v || !v.AllowsPlayer(e.Uri,site)) { e.Cancel = true; return; }
#if CINEMA_OFFLINE_TEST
            Interlocked.Increment(ref NavigationCount);
#endif
            navId = e.NavigationId;
            loaded = mayCapture = false;
            EndStream();
            frames.Dispose();
            settleUntil=long.MaxValue;
            applied = false;
            if (web != null) web.IsMuted = true;
        };
        web.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId != navId || navigation == null) return;
            loaded = e.IsSuccess;
            settleUntil=Environment.TickCount64+110;
            failed = !loaded;
            if (failed) info = PlayerReport.Idle with { Message = "官方播放器载入失败：" + e.WebErrorStatus };
        };
        web.ProcessFailed += (_, e) =>
        {
            if (stopping) return;
            failed = true;
            info = PlayerReport.Idle with { Message = "播放器进程异常，请重载：" + e.ProcessFailedKind };
            // Let Pump unwind on its STA. Tearing down the WinForms synchronization
            // context while a timed await is outstanding can post to a dead handle.
            RequestStop();
        };
#if CINEMA_OFFLINE_TEST
        InstallFixture?.Invoke(web);
#endif
    }

    private void Switch(PlaybackPlan? p)
    {
        EndStream();
        fallback=false;retried=false;retryAt=0;
        if (showing==LocalWindow.Quality) popup?.Close();
        web!.IsMuted = true;
        navigation = p?.Video;
        site=p?.UseSite??false;
        format=p?.Format??default;
        ResizePlayer();
        token = p?.Token ?? -1;
        reload = p?.Reload ?? -1;
        loaded = failed = applied = mayCapture = false;
        previous = default;
        frames.Dispose();
        start = lastRate = Environment.TickCount64;
        settleUntil=start+120;
        frameAt = nextControl = nextFrame = cooldown = lastSafe = 0;
        realignUntil = p is {Authority:true, Target.Running:true} ? start + 12000 : 0;
        rateCount = captureRate = failures = 0;
        info = p == null ? PlayerReport.Idle : PlayerReport.Idle with { Message = "载入 B 站播放器…" };
        web.Navigate(navigation?.Address(site) ?? "about:blank");
    }

    private bool Current(PlaybackPlan p) => !stopping && plan is { } active && p.Token == active.Token &&
        p.Reload == active.Reload && active.Video == p.Video && active.Format==p.Format && active.UseSite==p.UseSite;

    private async Task Pump()
    {
        using var image = new MemoryStream(512 * 1024);
        while (!stopping)
        {
            var p = plan;
            if (navigation != p?.Video || p != null && (p.Token != token || p.Reload != reload || p.UseSite!=site || p.Format!=format)) Switch(p);
            var request=(LocalWindow)Interlocked.Exchange(ref pendingWindow,0);
            if (request!=LocalWindow.None) BeginWindow(request);
            if (p == null || !loaded || failed)
            {
                if (p == null) info = PlayerReport.Idle;
                if (p != null && !loaded && !failed && Environment.TickCount64 - start > 18000)
                    info = PlayerReport.Idle with { Message = "官方播放页长时间未就绪，请检查网络后重载。" };
                await Task.Delay(p == null ? 75 : 35);
                continue;
            }
            long now = Environment.TickCount64;
            try
            {
                if (!p.Video.AllowsPlayer(web!.Source,site))
                {
                    web.IsMuted=true;
                    mayCapture=false;
                    EndStream();frames.Dispose();
                    failed=true;
                    info=PlayerReport.Idle with {Message="官方页已离开选定的分 P。请重载或换用外链模式。"};
                    continue;
                }
                // A received pause/resume or a local re-lock must not sit behind
                // the periodic audio-control timer (up to 130 ms).
                if (now >= nextControl || applied && (lastControlPlay!=p.Play || appliedRevision!=p.Revision))
                {
                    lastControlPlay=p.Play;
                    nextControl = now + (p.Stereo.Enabled && p.Play && p.Gain>0 ? 72 : 130);
                    await Control(p, now);
                    if (!Current(p)) continue;
                }
                if(FastFrames(p,now)) nextFrame=now+55;
                if (now>=nextFrame && (showing==LocalWindow.Quality||!mayCapture)) nextFrame=now+85;
                if (now >= nextFrame)
                {
                    int fps = p.Play || !previous.Ready ? Math.Clamp(p.Fps, 10, 30) : 3;
                    nextFrame = now + 1000 / fps;
                    image.Position = 0;
                    image.SetLength(0);
                    await web!.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, image).WaitAsync(Timeout);
                    if (!Current(p) || !mayCapture || showing==LocalWindow.Quality || !p.Video.AllowsPlayer(web.Source,site)) continue;
                    image.Position = 0;
                    var frame = VideoFrame.Decode(image, token,format);
                    if (Current(p)) frames.Publish(frame); else frame.Dispose();
                    frameAt = Environment.TickCount64;
                    rateCount++;
                    if (frameAt - lastRate >= 1000)
                    {
                        captureRate = (int)Math.Round(1000.0 * rateCount / (frameAt - lastRate));
                        rateCount = 0; lastRate = frameAt;
                    }
                }
                failures = 0;
            }
            catch (TimeoutException) { throw; } // do not reuse a stream with capture still in flight
            catch (Exception ex)
            {
                if (stopping) return;
                mayCapture=false;EndStream();frames.Dispose();
                if (++failures >= 5) throw;
                if (web != null) web.IsMuted = true;
                Fail("播放器取帧异常", ex);
                await Task.Delay(400);
            }
            var delay = (int)Math.Clamp(Math.Min(nextControl, nextFrame) - Environment.TickCount64, 1L, 55L);
            await Task.Delay(delay);
        }
    }

    private async Task Control(PlaybackPlan p, long now)
    {
        var seekNeeded = !applied || appliedRevision != p.Revision;
        var desired = p.Target.Position(now);
        var actual = previous.Seconds + (previous.Advancing ? (now - previous.At) * .001 : 0);
        var interactive=showing==LocalWindow.Quality;
        var epoch=windowEpoch;
        // Same-track followers play at normal speed. Only a local action (new
        // navigation, changed generation or returning the quality window) seeks.
        var fix = seekNeeded ? new Adjustment(desired, 1) :
            p.Authority && (interactive || now<realignUntil && p.Target.Running)
            ? Adjustment.For(actual, desired, p.Play) : new Adjustment(null, 1);
        if (p.Authority && !interactive && !seekNeeded && previous.Advancing && Math.Abs(actual-desired)<.26)
            realignUntil=0;
        if (fix.Seek.HasValue && !seekNeeded && now < cooldown) fix = new(null, 1);
        var gain = float.IsFinite(p.Gain) ? Math.Clamp(p.Gain, 0, 1) : 0;
        if (!p.Play || gain == 0) web!.IsMuted = true;
        var m=p.Stereo;
        var mix=m.Enabled?new {g=new[]{m.LL,m.LR,m.RL,m.RR},hz=m.HighHz}:null;
        var command = JsonSerializer.Serialize(new { seek = fix.Seek, rate = fix.Rate, play = p.Play, gain, interactive, site, mix, dm=p.Danmaku });
        long dispatchAt=Environment.TickCount64;
        var json = await web!.ExecuteScriptAsync(Script + "(" + command + ")").WaitAsync(Timeout);
        long returnedAt=Environment.TickCount64;
        if (!Current(p) || plan?.Revision != p.Revision || plan?.Play!=p.Play || epoch!=windowEpoch || !loaded)
        {mayCapture=false; nextControl=0; return;}
        var facts = string.IsNullOrEmpty(json) || json == "null" ? null : JsonSerializer.Deserialize<Facts>(json);
        var wasSafe=mayCapture;
        mayCapture= !interactive && showing!=LocalWindow.Quality && facts is {ready:true,safe:true,account:false} && p.Video.AllowsPlayer(web.Source,site);
        var at = Environment.TickCount64;
        if (!wasSafe && mayCapture && acceleration==null && frameAt==0)
            settleUntil=Math.Max(settleUntil,at+75);
        if(mayCapture) lastSafe=at;
        if (facts is not { ready: true } f || !double.IsFinite(f.seconds) || !double.IsFinite(f.duration) ||
            f.seconds is < 0 or > Timeline.MaxSeconds || f.duration is <= 0 or > Timeline.MaxSeconds)
        {
            web.IsMuted = true;
            var status = facts?.account==true ? "请在「账号与画质」里打开官方登录窗口" : facts?.error is not (null or 0) ? $"播放器错误 {facts.error}" :
                at - start > 18000 ? "检查分 P、登录和播放权限，或切换播放器。" : "等待视频元数据…";
            if (facts?.account==true) {applied=false;EndStream();frames.Dispose();frameAt=0;captureRate=0;}
            previous = default;
            info = new(default, status, 0, 1, captureRate, frameAt);
            return;
        }
        if (fix.Seek != null) cooldown = at + 1200;
#if CINEMA_OFFLINE_TEST
        if (fix.Seek != null) Interlocked.Increment(ref SeekCount);
#endif
        applied = true;
        appliedRevision = p.Revision;
        // currentTime is read in the renderer, before its reply arrives.
        // Timestamp the observation at the midpoint of the measured round trip,
        // so a late return isn't counted as extra playback lag. A very old
        // result is ignored by both alignment consumers.
        long observedAt=dispatchAt+(returnedAt-dispatchAt)/2;
        previous = new(p.Token, p.Revision, observedAt, f.seconds, f.duration, true, f.advancing, f.ended);
        var latest = plan;
        web.IsMuted = latest is not { Play: true, Gain: > 0 } || latest.Token != token || latest.Revision != p.Revision ||
            latest.Reload != reload || f.ended || f.blocked || gain == 0;
        var msg = f.ended ? "已播完" : f.blocked ? "浏览器阻止自动播放，请点重载" :
            !p.Play ? "已暂停" : f.advancing ? "播放中" : "缓冲中";
        if (!mayCapture && !interactive && !f.ended && at-Math.Max(start,lastSafe)>5000)
            msg="画面未能铺满，已暂停取帧。可切换播放器。";
        info = new(previous, interactive?"本机选择画质中":msg, web.IsMuted ? 0 : f.audio, f.rate,
            interactive||at-frameAt>1800?0:captureRate,frameAt,
            Math.Clamp(f.width,0,16384),Math.Clamp(f.height,0,16384),f.spatial,interactive,p.Reload,
            interactive?"调节中":acceleration!=null?"D3D11":!p.Fast||fallback?"兼容 JPEG":"准备中",f.dm,
            Math.Clamp(f.filmFps,-1,480),Math.Clamp(f.droppedFps,-1,480),f.dmOff,acceleration?.Fitted==true);
    }

    public void RequestStop()
    {
        if (stopping) return;
        stopping = true;
        plan = null;
        _=lifetime?.StopSoon();
        Interlocked.Exchange(ref pendingWindow,0);
        Dispatch(CloseViews);
        frames.Dispose();
    }

    public void Dispose()
    {
        RequestStop();
        if (thread != null && thread != Thread.CurrentThread && !thread.Join(1500))
            reportError("播放器 STA 仍在异步退出。");
        frames.Dispose();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int show);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool SetWindowPos(nint hwnd,nint insertAfter,int x,int y,int width,int height,uint flags);
}
