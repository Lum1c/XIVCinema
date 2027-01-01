using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static int assertions;
    static string Output = "";
    static void Check(bool pass, string name)
    {
        if (!pass) throw new Exception("FAIL: " + name);
        assertions++;
    }
    static void Log(string message) => Console.WriteLine(message);
    static readonly Video movie = new("BV1XyZ0scA23", 1);
    static long Now => Environment.TickCount64;

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var suite = args.FirstOrDefault() ?? "all";
        Output = Path.GetFullPath(args.Length > 1 ? args[1] : "probe");
        Directory.CreateDirectory(Output);
        try
        {
            if (suite == "shell") ShellTest();
            if (suite == "site") SiteShell();
            if (suite is "all" or "fit") FitPixels();
            if (suite == "fit") FitPlayback();
            if (suite == "bench") Benchmark(true, args.Length>2 ? int.Parse(args[2]):60);
            if (suite == "bench720") Benchmark(false, args.Length>2 ? int.Parse(args[2]):60);
            if (suite == "metadata") CheckPublicListing();
            if (suite is "core" or "all") { CoreTests(); CatalogTest(); StereoGeometry(); AlignmentTest(); SharingTests(); }
            if (suite is "gpu" or "all") GpuTests();
            if (suite is "web" or "all") WebTest();
            if (suite is "duet" or "all") DuetTest();
            if (suite is "boundary" or "all") BoundaryPlayback();
            if (suite is "watch" or "all") DriftPlayback();
            if (suite == "exit-child") ExitChild();
            if (suite is "exit" or "all") ExitTests();
            if (suite is "sound" or "all") SoundTest();
            if (suite is "stereo" or "all") StereoTest();
            if (suite is "portal" or "all") PortalTest();
            if (suite is "projection" or "all") ProjectionTest();
            Check(assertions != 0, "empty suite");
            Log($"PASS {suite}: {assertions} checks");
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    static partial void CoreTests();
    static partial void GpuTests();

    static unsafe void SaveImage(ReadOnlySpan<byte> pixels, string name, int w = ScreenMesh.Width, int h = ScreenMesh.Height)
    {
        fixed (byte* ptr = pixels)
        {
            using var bitmap = new Bitmap(w,h,w*4,PixelFormat.Format32bppArgb,(nint)ptr);
            bitmap.Save(Path.Combine(Output,name+".png"), ImageFormat.Png);
        }
    }

    static void WebTest()
    {
        var baseDir = AppContext.BaseDirectory;
        using var gpu = Device();
        byte[] playing;
        var data = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(baseDir, "fixture.mp4")));
        var page = Encoding.UTF8.GetBytes("<!doctype html><html><head><title>Offline test</title></head><body>" +
            "<div id='shinonome'><video controls muted preload='auto' src='data:video/mp4;base64," + data + "'></video></div></body></html>");
        using var browser = new BrowserController(Path.Combine(Output, "isolated-profile"), baseDir, Log);
        var requests = 0;
        browser.InstallFixture = web =>
        {
            Log("WebView2 "+web.Environment.BrowserVersionString+"; offline intercept, generated silent H.264/AAC test chart");
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_, e) =>
            {
                var ok = e.Request.Uri == movie.PlayerUri;
                if (ok) Interlocked.Increment(ref requests);
                e.Response = web.Environment.CreateWebResourceResponse(new MemoryStream(ok ? page : Array.Empty<byte>()),
                    ok ? 200 : 404, ok ? "OK" : "Missing", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
        };
        PlayerReport Wait(string what, Func<PlayerReport, bool> predicate, int timeout = 6500)
        {
            var until = Now + timeout;
            var r = browser.Info;
            do
            {
                Thread.Sleep(35);
                r = browser.Info;
                if (predicate(r))
                {
                    Log(FormattableString.Invariant($"{what}: {r.Message}, t={r.Sample.Seconds:F3}/{r.Sample.Duration:F2}s gain={r.Audio:F3} rate={r.Rate:F3} fps={r.Fps}"));
                    Check(true,what);
                    return r;
                }
            } while (Now < until && browser.Alive);
            throw new Exception($"Timeout {what}: {r.Message}, {r.Sample}, Gain={r.Audio} FPS={r.Fps} requests={requests}");
        }
        var plan = new PlaybackPlan(movie, 1, 1, new(0, Now, false), true, true, .63f, 24, 0);
        browser.Submit(plan);
        var live = Wait("play + full frame", r => r.Sample.Advancing && r.Sample.Seconds > 1.4 && Math.Abs(r.Audio - .63)<.01 && r.Fps>0, 35000);
        Check(live.Sample.Duration is >11.9 and <12.2, "duration");
        using (var frame = browser.Take())
        {
            Check(frame != null && frame.Token == 1,"got pixels");
            var px = frame!.Pixels;
            int colourful = 0;
            for(int i=0; i<px.Length; i+=4) if (Math.Max(Math.Max(px[i], px[i+1]), px[i+2]) - Math.Min(Math.Min(px[i],px[i+1]),px[i+2]) > 56) colourful++;
            SaveImage(px,"webview-frame");
            playing=ProjectCapture(gpu,frame,"video-1");
            Log($"Full texture chromatic pixels: {colourful}/{px.Length/4}");
            Check(colourful > px.Length/4*.65,"video fills viewport");
        }
        browser.Submit(plan=plan with { Revision=2, Target=new(4.25,Now,false), Play=false, Gain=0 });
        var paused = Wait("pause + seek + mute",r=>r.Sample.Revision==2 && Math.Abs(r.Sample.Seconds-4.25)<.1 && !r.Sample.Advancing && r.Audio==0);
        Thread.Sleep(520);
        Check(Math.Abs(browser.Info.Sample.Seconds-paused.Sample.Seconds)<.055,"frozen time");
        using (var frame=browser.Take())
        {
            Check(frame!=null&&frame.Token==1,"paused frame is available");
            var rendered=ProjectCapture(gpu,frame!,"video-2");
            int changed=0;
            for(int j=0;j<rendered.Length;j+=4)
            {
                if(Math.Abs(playing[j]-rendered[j])+Math.Abs(playing[j+1]-rendered[j+1])+Math.Abs(playing[j+2]-rendered[j+2])>65)changed++;
            }
            Log($"WebView2 video -> frame mailbox -> dynamic BGRA upload -> decoded AVFX mesh projection, {changed} pixels changed after seek.");
            Check(changed>5000,"projected moving frames change with source timeline");
        }
        browser.Submit(plan=plan with { Authority=false, Revision=3, Target=new(6,Now,true), Play=true, Gain=.28f });
        var resumed = Wait("viewer resume",r=>r.Sample.Advancing && r.Sample.Seconds>6.15 && Math.Abs(r.Audio-.28)<.01);
        int seeks=browser.SeekCount;
        browser.Submit(plan=plan with { Target=new(resumed.Sample.Seconds+.89,Now,true) });
        Wait("small drift untouched",r=> r.Sample.At>resumed.Sample.At+510 && r.Sample.Advancing &&
            r.Rate==1 && r.Sample.Seconds<resumed.Sample.Seconds+1.45 && browser.SeekCount==seeks);
        browser.Submit(plan=plan with { Target=new(10.2,Now,true), Gain=0,Reload=1 });
        Wait("local refresh + far mute",r=> r.Generation==1 && r.Sample.Seconds>10 && r.Audio==0);
        browser.Submit(plan=plan with { Gain=.45f });
        Wait("distance unmute",r=>r.Audio>.44 && r.Sample.Advancing);
        Wait("ended event",r=>r.Sample.Ended);
        browser.Submit(plan=plan with { Token=2, Target=new(1,Now,false), Authority=true, Revision=4 });
        Wait("same BV new generation",r=>r.Sample.Token==2 && r.Sample.Advancing && r.Sample.Seconds<2.8);
        Check(requests == 3, "only 3 allowlisted top-level navigations (including 1 local refresh)");
        browser.Submit(null);
        Wait("stop",r=>r==PlayerReport.Idle);
        browser.Dispose();
        Check(!browser.Alive,"STA disposed");
    }
}
