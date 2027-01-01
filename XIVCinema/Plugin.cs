using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using XIVCinema.Core;
using XIVCinema.Game;
using XIVCinema.Native;
using XIVCinema.Player;

namespace XIVCinema;

public sealed class XIVCinemaPlugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static ICondition Conditions { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IGameLifecycle Lifecycle { get; private set; } = null!;
    [PluginService] internal static IPartyList PartyList { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInterop { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;

    internal readonly object Gate = new();
    internal bool Disposed { get; private set; }
    internal readonly Configuration Config;
    internal CinemaRoom? Room { get; private set; }
    internal WorldState World { get; private set; }
    internal readonly WorldScreen Screen = new();
    internal readonly PartyChat Transport;
    internal PlayerReport Report => browser?.Info ?? PlayerReport.Idle;
    internal bool PartyReady { get; private set; }
    internal bool TestingLights { get; private set; }
    internal float Distance { get; private set; } = float.PositiveInfinity;
    internal float Level { get; private set; }
    internal StereoMix Speakers { get; private set; } = StereoMix.Dry;
    internal string? AccountMessage => browser?.WindowMessage;
    internal bool LocalWindowOpen => browser?.WindowBusy == true;
    private readonly LocalAlignment alignment = new();
    internal readonly ViewerAlignment Viewer = new();
    internal string ExitStatus => browser is { } live ? live.ExitGuard ? "专属退出保护已启用" : "正常关闭模式" :
        retiring is not null ? "正在关闭专属浏览器" : "未运行";
    private Task saving=Task.CompletedTask;
    internal string? LocalMessage { get; private set; }

    private readonly WindowSystem windows = new("XIVCinema");
    private readonly MainWindow panel;
    private readonly ServerClock clock = new();
    private readonly string dataRoot, loaderRoot;
    private volatile BrowserController? browser;
    private volatile BrowserController? retiring;
    private volatile bool shuttingDown, logoutPending;
    private CancellationTokenRegistration shutdownRegistration, unloadRegistration;
    private Action? pendingPlacement;
    private VideoCatalog? catalog;
    internal Listing Details(Video video) => Config.ShowTitles && catalog != null ? catalog.Find(video) : default;
    private long idleAt;
    private long nextParty, nextSave, nextPlan, stampAt, lastError, localUntil;
    private uint serverStamp;
    private int reload;
    private bool rebuild, restart;
    private bool streaming;
    private long lastPlannedToken = -1;
    private long lastPlannedSnapshot = -1;
    private int lastRevision;
    private bool? lastAuthority;
    private bool registered;
    private long measuredFrom;
    private string? measuredEngine;
    private string? measuringEngine;
    private int measurements;

    public XIVCinemaPlugin()
    {
        if (typeof(FFXIVClientStructs.FFXIV.Client.Graphics.Scene.VfxObject).Assembly.GetName().Version is not { Major:7, Minor:58 })
            throw new NotSupportedException("XIVCinema 0.6.0 仅适配 7.58 客户端结构；已停止加载，请核对卫月版本。");
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.Sanitize();
        loaderRoot = PluginInterface.AssemblyLocation.DirectoryName ?? throw new InvalidOperationException("无插件目录。");
        dataRoot = Path.Combine(PluginInterface.GetPluginConfigDirectory(), "player-v2");
        Transport = new(this);
        panel = new(this);
        windows.AddWindow(panel);
        // The texture pump stays active when Scroll Lock hides the game's HUD. The panel still respects this flag.
        PluginInterface.UiBuilder.DisableUserUiHide = true;
        PluginInterface.UiBuilder.DisableGposeUiHide = true;
        try
        {
            registered = CommandManager.AddHandler("/cinema", new CommandInfo(Command)
            {
                HelpMessage = "打开影院。bv BV号 [P2] 点播；login 登录；quality 画质；dm 弹幕；fps 60 帧率；place 放置；host 队长开房并放置、party 加入（会发 /p）；debug 查看报文；sync 同步；vote 投票；stereo 声场；mute 静音；off 收起；check 诊断。",
                ShowInHelp = true,
            });
            if (!registered) throw new InvalidOperationException("/cinema 命令已被其他插件占用，请停用旧版。");
            PluginInterface.UiBuilder.Draw += OnDraw;
            PluginInterface.UiBuilder.OpenConfigUi += Open;
            PluginInterface.UiBuilder.OpenMainUi += Open;
            Framework.Update += Update;
            ClientState.Logout += OnLogout;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            shutdownRegistration=Lifecycle.GameShuttingDownToken.Register(ShutDown);
            unloadRegistration=Lifecycle.DalamudUnloadingToken.Register(ShutDown);
            Transport.Start();
            Log.Information("XIVCinema 0.6.0 已就绪。未开房不发送小队消息，未放置不加载原生银幕。");
        }
        catch { Dispose(); throw; }
    }

    internal uint StampNow(long now) => unchecked(serverStamp + (uint)(now - stampAt));

    // These notifications can precede the last framework tick or run off-thread.
    // No game or COM access, waiting, or locking the draw gate on a cancellation.
    private void StopPlayers()
    {
        browser?.RequestStop();
        retiring?.RequestStop();
    }
    private void ShutDown() { shuttingDown=true; StopPlayers(); }
    private void OnProcessExit(object? sender, EventArgs e) => ShutDown();
    private void OnLogout(int type, int code) { logoutPending=true; StopPlayers(); }
    private void RetireBrowser()
    {
        if (browser is not { } live) return;
        retiring=live;
        browser=null;
        live.RequestStop();
    }

    private void Update(IFramework _)
    {
        lock (Gate)
        {
            if (Disposed) return;
            var now = Environment.TickCount64;
            try
            {
                if (retiring is { Alive:false }) { retiring.Dispose(); retiring = null; }
                if (nextSave != 0 && now >= nextSave) Save();
                if (now >= localUntil) LocalMessage = null;
                if (shuttingDown || logoutPending || !ClientState.IsLoggedIn || Framework.IsFrameworkUnloading)
                {
                    if (Room != null || streaming || Screen.Active || browser!=null || logoutPending) EndSession();
                    logoutPending=false;
                    return;
                }
                if (rebuild) { rebuild = false; Screen.Retry(); }
                if (browser?.TakeRefresh()==true)
                {
                    restart=true;
                    Notice("账号操作已结束，仅刷新本机，按当前进度接回。");
                }
                if (restart)
                {
                    if (Room is {} current) alignment.Protect(current,now,Report);
                    restart = false; reload++; nextPlan = 0;
                    if (browser != null && !browser.Alive) { browser.Dispose(); browser = null; }
                }
                if (now >= nextParty || GameState.Transit)
                {
                    nextParty = now + 600;
                    var party = GameState.ReadParty();
                    PartyReady = party != null;
                    if (party != null)
                    {
                        if (Room == null || Room.Party.Self != party.Self)
                        {
                            if (Room != null) EndSession();
                            Room = new(party);
                            PartyReady = true;
                        }
                        else Room.Reconcile(party, now);
                    }
                }
                if (Room is not { } room) return;
                serverStamp = clock.Sample(now,GameState.ServerSeconds(),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                stampAt = now;
                World = GameState.ReadWorld();
                var deferred=pendingPlacement;
                pendingPlacement=null;
                deferred?.Invoke();
                room.Tick(now);
                if (room.HasVideo || room.Shared || !room.Screen.HasValue) TestingLights = false;
                var previousFault = Screen.Fault;
                Screen.Update(World, room.Screen, room.HasVideo ? room.Token : TestingLights ? -1 : 0, Config, now);
                if (previousFault == null && Screen.Fault != null) Open();
                ApplyPlayback(room,now);
                if (!shuttingDown && !logoutPending && PartyReady && World.Ready) Transport.Submit(room,now,serverStamp);
                if (Config.ShowTitles && Screen.Active && streaming && room.HasVideo)
                    (catalog ??= new VideoCatalog()).Pump(room.Playlist,now);
                else if (catalog != null && (!Config.ShowTitles || !room.HasVideo))
                {
                    catalog.Dispose(); catalog=null;
                }
            }
            catch (Exception ex)
            {
                PartyReady = false;
                nextParty = now + 1000;
                browser?.Submit(null);
                streaming = false;
                Level = 0;
                if (now - lastError >= 10000)
                {
                    lastError = now;
                    Notice("场景或小队信息暂不可用，已停止输出。");
                    Log.Warning(ex,"XIVCinema：更新异常。");
                }
            }
        }
    }

    private void ApplyPlayback(CinemaRoom room, long now)
    {
        if (shuttingDown || logoutPending) { StopPlayers(); return; }
        if (!room.Shared || room.Authority || !room.HasVideo) Viewer.Clear();
        Distance = Screen.Active && room.Screen is { } pose ? pose.DistanceTo(World.Listener) : float.PositiveInfinity;
        if (!Screen.Active || room.Current == null || !World.Ready || room.Shared && !PartyReady)
        {
            // A texture format/mirroring change may take a few frames. It is a local
            // change, not a reason to clear or pause the party timeline.
            bool preparing=Screen.Preparing && room.HasVideo && World.Ready && (!room.Shared || PartyReady);
            if (preparing && streaming) alignment.Protect(room,now,Report);
            if (streaming) { browser?.Submit(null); streaming = false; }
            // Keep short pauses and map transitions cheap, but don't retain an idle browser
            // process for the rest of the play session after the user packs up the screen.
            if (browser?.WindowBusy==true) idleAt=now;
            if (browser != null && retiring == null && now - idleAt >= 12000 && !browser.WindowBusy)
            {
                RetireBrowser();
            }
            Level = 0;
            Speakers=StereoMix.Dry;
            if (!preparing) {alignment.Clear(); room.Hold(now);}
            nextPlan = 0;
            return;
        }
        if (retiring != null) { Level = 0; room.Hold(now); return; }
        idleAt = now;
        var oldLevel = Level;
        Level = AudioFalloff.Level(Distance,Config.Near,Config.Far,Config.Volume,Config.Muted);
        browser ??= CreateBrowser();
        if (shuttingDown || logoutPending) { StopPlayers(); return; }
        if (streaming)
        {
            if (Viewer.Check(room,now,browser.Info,reload,browser.WindowBusy))
            {
                reload++; nextPlan=0;
                Notice($"与房主偏差 {Viewer.LastDelta:+0.000;-0.000;0.000} 秒，正在刷新本机并接回进度。");
            }
            alignment.Apply(room,now,browser.Info,reload,browser.Selecting);
            // Local aggregate only. Allow up to two follow-ups if the actual backend
            // changes (e.g. automatic recovery). No account data or media identifier.
            if (measurements<3)
            {
                var r=browser.Info;
                if (!r.Sample.Advancing || r.Interactive || r.FrameAt==0 || now-r.FrameAt>1600 ||
                    r.Engine==measuredEngine || (r.Engine!="D3D11" && r.Engine!="兼容 JPEG")) measuredFrom=0;
                else if(measuredFrom==0 || measuringEngine!=r.Engine) {measuredFrom=now;measuringEngine=r.Engine;}
                else if(now-measuredFrom>=4000)
                {
                    measuredEngine=r.Engine;measurements++;measuredFrom=0;
                    Log.Information($"XIVCinema 取帧：{r.PathLabel} · {new DisplayFormat(Config.FullHD)} · 片源 {r.SourceWidth}×{r.SourceHeight} · 目标 {Config.TargetFps} / 片源 {r.FilmRate} / 取帧 {r.Fps} / 上传 {Screen.UploadFps} FPS · 浏览器丢帧 {r.LostRate}/秒 · {r.CommentState(Config.Danmaku)} · 场景灯 {Screen.LightCount}/3");
                }
            }
        }
        if (room.Current is not { } current)
        {
            browser.Submit(null); streaming = false; Level = 0; return;
        }
        if (now < nextPlan && lastPlannedToken == room.Token && lastRevision == room.Revision && lastPlannedSnapshot==room.SyncSerial &&
            lastAuthority == room.Authority && !(Level == 0 && oldLevel > 0)) return;
        nextPlan = now + 66;
        lastPlannedToken = room.Token;
        lastPlannedSnapshot = room.SyncSerial;
        lastRevision = room.Revision;
        lastAuthority = room.Authority;
        Speakers = Config.RoomStereo && room.Screen is {} panelPose
            ? StereoMix.Place(panelPose,World.Listener,GameState.ListenRight(World.Heading),Config.Mirror,Config.SpeakerWidth)
            : StereoMix.Dry;
        var play = room.Authority ? room.Status != RunState.Paused : room.Status == RunState.Playing;
        browser.Submit(new(current.Video,room.Token,room.Revision,room.Clock,room.Authority,play,Level,
            Config.TargetFps,reload,Config.UseWebPlayer,new DisplayFormat(Config.FullHD),Speakers,Config.FastFrames,Config.Danmaku));
        streaming = true;
    }

    private BrowserController CreateBrowser() =>
        new(dataRoot, loaderRoot, message => Log.Warning("XIVCinema: " + message));

    internal void Personal(LocalWindow kind)
    {
        if (shuttingDown || logoutPending || Room==null || !ClientState.IsLoggedIn || retiring!=null)
        { Notice("请等待角色和播放器就绪。"); Open(); return; }
        if (kind==LocalWindow.Quality && !streaming)
        { Notice("请先播放视频，再打开本机画质选择。"); Open(); return; }
        if(browser is {Alive:false}) {browser.Dispose();browser=null;}
        browser ??= CreateBrowser();
        if (shuttingDown || logoutPending) { StopPlayers(); return; }
        idleAt=Environment.TickCount64;
        browser.OpenWindow(kind);
        Notice(kind==LocalWindow.Quality?"正在打开当前播放器底栏，本机银幕暂时定格。":"仅在本机打开 B 站官方账号窗口，请自行操作。");
    }
    internal void ClosePersonal()=>browser?.CloseWindow();
    internal void PackUp()
    {
        pendingPlacement=null;
        RetireBrowser();
        streaming=restart=false; nextPlan=0;
        alignment.Clear(); Viewer.Clear();
        Room?.Leave(true);
    }

    private void OnDraw()
    {
        lock (Gate)
        {
            if (Disposed || shuttingDown || logoutPending) return;
            var wasFaulted = Screen.Fault != null;
            Screen.Upload(browser);
            if (!wasFaulted && Screen.Fault != null) Open();
            if (!GameGui.GameUiHidden) windows.Draw();
        }
    }

    internal void Notice(string message)
    {
        LocalMessage = message;
        localUntil = Environment.TickCount64 + 5500;
    }

    // UI callbacks may run on a draw thread. Read the live actor on the current
    // or next framework tick, not on the future /p submission or receive tick.
    private bool DeferPlacement(Action operation)
    {
        if (Framework.IsInFrameworkUpdateThread) return false;
        var expected=Room;
        var stamp=expected?.Party.Stamp;
        pendingPlacement=() =>
        {
            if (Room!=expected || Room?.Party.Stamp!=stamp) { Notice("队伍已变化，请重新放置。"); return; }
            operation();
        };
        return true;
    }

    private bool LiveParty(CinemaRoom room)
    {
        var current=GameState.ReadParty();
        if (PartyReady && current!=null && current.Id==room.Party.Id && current.Stamp==room.Party.Stamp &&
            current.Self==room.Party.Self && current.CanShare) return true;
        Notice("请等待有效的 2–8 人小队信息就绪。");
        return false;
    }

    internal bool Place()
    {
        if (DeferPlacement(()=>Place())) return true;
        if (Room is not { Authority:true } room) { Notice("只有队长可以调整联映银幕。"); return false; }
        if (room.Shared && !LiveParty(room)) return false;
        World=GameState.ReadWorld();
        if (!World.Ready) { Notice("请等待角色和地图就绪。"); return false; }
        if (Screen.Fault != null) rebuild = true;
        return room.Place(World.Placement(Config));
    }

    internal bool Play(string input)
    {
        if (!Video.TryParse(input,out var v)) { Notice("只接受 BV 号或 B 站视频链接，可用 BV号 P2 指定分 P。"); return false; }
        if (Room is not { } room) { Notice("等待角色和小队信息。"); return false; }
        if (room.Authority && (room.Screen == null || room.Screen.Value.Scene != World.Scene))
        {
            if (DeferPlacement(()=>Play(input))) return true;
            if (!Place()) return false;
        }
        return room.Request(v,Environment.TickCount64);
    }

    internal void Join(bool host=false)
    {
        if (DeferPlacement(()=>Join(host))) return;
        if (Room is not { } room || !(World=GameState.ReadWorld()).Ready) { Notice("请进游戏并等待地图和小队信息就绪。"); return; }
        if (!LiveParty(room)) return;
        if (host && !room.Party.IsLeader) { Notice("只有小队队长可以开房。队员请用 /cinema party。"); return; }
        if (host && room.Shared) { Place(); return; }
        if (Screen.Fault!=null) rebuild=true;
        room.Join(room.Party.IsLeader ? World.Placement(Config) : null, Environment.TickCount64,Config.TwoThirds);
    }
    internal void ToggleLightCard()
    {
        if (Room is not { Shared:false, HasVideo:false } room || !World.Ready)
        {
            Notice("请先退出联映、结束本机播放，再进入光照测试。");
            return;
        }
        if ((room.Screen == null || room.Screen.Value.Scene != World.Scene) && !Place()) return;
        TestingLights = !TestingLights;
        Notice(TestingLights ? "本机测试图：正面左青右橙，观察地面和墙面。再次点按返回待机。" : "已返回待机画面。");
    }
    internal void Reload() { restart = true; Notice("正在从当前进度重载本机播放器。"); }
    internal void Rebuild() { rebuild = true; Notice("已请求重建原生网格与材质。"); }
    internal void SaveLater()
    {
        Config.Sanitize();
        nextSave = Environment.TickCount64 + 550;
        nextPlan = 0;
    }
    private void Save()
    {
        nextSave = 0;
        // SavePluginConfig waits for reliable storage. Serialize immutable snapshots on
        // one worker chain; never stall a render/update tick waiting for disk or a lock.
        var data=Config.Snapshot();
        var api=PluginInterface;
        saving=saving.ContinueWith(_ =>
        {
            try { api.SavePluginConfig(data); }
            catch (Exception e) { Log.Warning(e, "XIVCinema：保存本机设置失败。"); }
        },TaskScheduler.Default);
    }

    private void Open() => panel.IsOpen = true;
    private void PrintDiagnostics()
    {
        var info = Report;
        var t = Transport;
        var delta = info.Sample.Ready && Room is { } r && info.Sample.Token == r.Token
            ? $"{info.Sample.Seconds-r.Clock.Position(info.Sample.At):+0.00;-0.00;0.00}s" : "—";
        var status = $"影院 0.6.0  /  {Screen.Status}  ·  上传 {Screen.UploadedFrames} 帧  ·  场景灯 {Screen.LightCount}/3  强度 {Screen.LightStrength:F2}";
        var player = $"{info.Message}  ·  {info.SourceWidth}×{info.SourceHeight}  ·  {info.PathLabel}  ·  目标/片源/取帧/上传 {Config.TargetFps}/{info.FilmRate}/{info.Fps}/{Screen.UploadFps} FPS  ·  浏览器丢帧 {info.LostRate}/秒  ·  {info.CommentState(Config.Danmaku)}  ·  偏差 {delta}  ·  音量 {info.Audio:P0}  ·  {(info.Spatial?"双扬声器":"原声")}";
        var sync = $"联映 {(Room?.Shared == true ? "开" : "关")}  ·  DEBUG {(t.Debug?"开":"关")}  ·  提交 {t.Submitted}  回显 {t.Echoed}  收到 {t.Accepted}  隐藏 {t.Hidden}  未识别 {t.Unresolved}  ·  容差 ±{ViewerAlignment.Tolerance:0.000}s  快照核对 {Viewer.Checks}  本机检查 {Viewer.LocalProbes}  刷新 {Viewer.Refreshes}  重新定位 {Viewer.Reacquired}  ·  {ExitStatus}";
        ChatGui.Print(status); ChatGui.Print(player); ChatGui.Print(sync);
        if (Screen.LightWarning != null) ChatGui.Print(Screen.LightWarning);
        Log.Information("XIVCinema 本机诊断：" + status + " / " + player + " / " + sync);
    }
    private void Command(string command, string arguments)
    {
        lock (Gate)
        {
            if (Disposed || shuttingDown || logoutPending) return;
            var arg = arguments.Trim();
            var parts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var op = parts.Length == 0 ? "" : parts[0].ToLowerInvariant();
            var now = Environment.TickCount64;
            switch (op)
            {
                case "": panel.IsOpen = !panel.IsOpen; return;
                case "bv": case "play": if (parts.Length < 2 || !Play(parts[1])) Open(); return;
                case "place": if (!Place()) Open(); return;
                case "test": ToggleLightCard(); return;
                case "check": PrintDiagnostics(); return;
                case "host": Join(true); Open(); return;
                case "party": Join(); Open(); return;
                case "debug":
                    bool debug=parts.Length==2 ? parts[1].Trim().ToLowerInvariant() switch
                    { "on" or "1" or "开"=>true, "off" or "0" or "关"=>false, _=>Transport.Debug } : !Transport.Debug;
                    Transport.SetDebug(debug);
                    ChatGui.Print(debug ? "影院 DEBUG 已开：本机小队聊天显示 [XC2] 原文，解码见 /cinema → 诊断。"
                        : "影院 DEBUG 已关：已清空本机调试记录，恢复原隐藏设置。");
                    return;
                case "off": case "leave": case "stop": PackUp(); return;
                case "login": Personal(LocalWindow.SignIn); return;
                case "account": Personal(LocalWindow.Manage); return;
                case "quality": Personal(LocalWindow.Quality); return;
                case "dm":case "danmaku":
                    Config.Danmaku=parts.Length==2?parts[1].Trim().ToLowerInvariant() switch
                    { "on" or "1" or "开"=>true, "off" or "0" or "关"=>false, _=>Config.Danmaku }:!Config.Danmaku;
                    SaveLater();
                    ChatGui.Print(!Config.Danmaku?"影院 · 仅本机银幕隐藏弹幕":Report.OfficialDmOff?
                        "影院 · 本机已开启，但 B 站弹幕已关。请在 /cinema quality 底栏打开弹幕。":
                        "影院 · 显示官方弹幕；若未显示，请在 /cinema quality 中确认官方弹幕开关。");return;
                case "fps":
                    if (parts.Length==2 && int.TryParse(parts[1],out int fps) && fps is >=10 and <=60)
                    {Config.TargetFps=fps;SaveLater();}
                    ChatGui.Print($"影院 · 目标 {Config.TargetFps}，片源 {Report.FilmRate}，取帧 {Report.Fps}，上传 {Screen.UploadFps} FPS  ·  浏览器丢帧 {Report.LostRate}/秒  ·  {Report.PathLabel}。用 /cinema fps 60 设置（10–60）。");return;
                case "fast":
                    Config.FastFrames=parts.Length==2?parts[1].Trim().ToLowerInvariant() switch
                    { "on" or "1" or "开"=>true, "off" or "0" or "关"=>false, _=>Config.FastFrames }:!Config.FastFrames;
                    SaveLater();
                    ChatGui.Print(Config.FastFrames?"影院 · 启用 D3D11 高速取帧":"影院 · 切换至兼容取帧");return;
                case "stereo": Config.RoomStereo=!Config.RoomStereo; SaveLater();
                    ChatGui.Print(Config.RoomStereo?"影院 · 开启银幕双扬声器":"影院 · 播放原声，保留距离衰减");return;
                case "vote": Room?.Vote(now); return;
                case "sync": Room?.RequestSync(now); return;
                case "next": Room?.Advance(); return;
                case "pause": Room?.TogglePause(now); return;
                case "mute": Config.Muted = !Config.Muted; SaveLater(); ChatGui.Print(Config.Muted ? "影院 · 本机已静音" : "影院 · 已恢复距离音量"); return;
                case "reload": Reload(); return;
                case "rebuild": Rebuild(); return;
                default: if (Video.TryParse(arg,out _)) Play(arg); else Open(); break;
            }
        }
    }

    private void EndSession()
    {
        RetireBrowser();
        Transport.ResetSession();
        pendingPlacement=null;
        restart=rebuild=false; nextPlan=0;
        Viewer.Clear();
        PartyReady = false; TestingLights = false; World = default; Level = 0; Distance = float.PositiveInfinity; nextParty = 0;
        Room?.Leave(false); Room = null;
        alignment.Clear();
        measuredFrom=0;measuredEngine=measuringEngine=null;measurements=0;
        Speakers=StereoMix.Dry;
        streaming = false;
        Screen.Update(default, null, 0, Config, Environment.TickCount64);
        catalog?.Dispose(); catalog = null;
    }

    public void Dispose()
    {
        ShutDown();
        lock (Gate)
        {
            if (Disposed) return;
            Disposed = true;
            void Clean(Action action)
            {
                try { action(); }
                catch (Exception e) { Log.Warning(e, "XIVCinema：清理步骤失败。"); }
            }
            Clean(() => Framework.Update -= Update);
            Clean(() => ClientState.Logout -= OnLogout);
            Clean(() => AppDomain.CurrentDomain.ProcessExit -= OnProcessExit);
            Clean(shutdownRegistration.Dispose);
            Clean(unloadRegistration.Dispose);
            Clean(Transport.Dispose);
            Clean(() => PluginInterface.UiBuilder.Draw -= OnDraw);
            Clean(() => PluginInterface.UiBuilder.OpenConfigUi -= Open);
            Clean(() => PluginInterface.UiBuilder.OpenMainUi -= Open);
            if (registered) Clean(() => CommandManager.RemoveHandler("/cinema"));
            Clean(windows.RemoveAllWindows);
            Clean(() => browser?.Dispose());
            Clean(() => retiring?.Dispose());
            Clean(() => catalog?.Dispose());
            Clean(Screen.Dispose);
            if (nextSave != 0) Save();
            Clean(()=>saving.GetAwaiter().GetResult());
        }
    }
}
