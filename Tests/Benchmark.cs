using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static byte[] MotionPage()
    {
        var data=Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"motion60.mp4")));
        return Encoding.UTF8.GetBytes("""
        <!doctype html><html><head><style>
        body{padding:0;margin:0}
        #playerWrap{width:960px; height:580px;transform:translate(42px,23px)}
        #bilibili-player{width:700px;height:400px}
        .bpx-player-video-wrap{width:100%;height:calc(100% - 46px)}
        .bpx-player-control-wrap{height:46px;background:#ec43cf;position:absolute;bottom:0;width:100%;z-index:8}
        .bpx-player-video-area {position:relative}
        .bpx-player-render-dm-wrap {display:flex;position:static;z-index:11}
        .bpx-player-dm-mask-wrap,.bpx-player-row-dm-wrap{position:absolute;inset:0;pointer-events:none;z-index:2}
        .bpx-player-cmd-dm-wrap{background:#febacc;position:fixed;inset:0;z-index:9999}
        .bili-danmaku-x-dm{font: bold 26px sans-serif;color:white;background:#06e29e;line-height:1;position:absolute;top:28px;width:450px;height:60px;left:12px}
        @keyframes crawl{from{transform:translateX(calc(100vw - 330px))}to{transform:translateX(15px)}}
        .bili-danmaku-x-dm.fly{top:139px;left:0;width:306px;height:47px;background:#b3e0f9;color:#133044;font: bold 25px 'Microsoft YaHei';animation:crawl 4s linear infinite}
        .privateChrome{position:fixed;inset:0;background:#febacc;z-index:2147483647}
        </style></head><body>
        <div id="playerWrap"><div id="bilibili-player"><div class="bpx-player-container">
        <div class="bpx-player-primary-area"><div class="bpx-player-video-area">
        <div class="bpx-player-video-perch"><div class="bpx-player-video-wrap">
        <video muted preload="auto" playsinline src="data:video/mp4;base64,
        """.TrimEnd()+data+"""
        "></video></div></div>
        <div class="bpx-player-render-dm-wrap"><div class="bpx-player-dm-mask-wrap">
        <div class="bpx-player-row-dm-wrap"><span class="bili-danmaku-x-dm">LOCAL · BULLET COMMENTS</span>
        <div class="bili-danmaku-x-dm fly">本地测试 · 滚动弹幕</div></div></div>
        <div class="bpx-player-cmd-dm-wrap"></div></div>
        <div class="bpx-player-control-wrap"></div></div><div class="bpx-player-sending-area"><div class="bpx-player-dm-switch">
        <input type="checkbox" checked class="bui-danmaku-switch-input"></div></div></div>
        </div></div></div><div class="privateChrome"></div></body></html>
        """);
    }
    static void InstallPage(CoreWebView2 w, byte[] html)
    {
        w.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        w.WebResourceRequested+=(_,e)=>{
            bool ok=e.ResourceContext==CoreWebView2WebResourceContext.Document && (e.Request.Uri==movie.SiteUri || e.Request.Uri==movie.PlayerUri);
            e.Response=w.Environment.CreateWebResourceResponse(new MemoryStream(ok?html:[]),ok?200:404,ok?"OK":"No","Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
        };
    }
    static int Green(ReadOnlySpan<byte> rgb,int w)
    {
        int green=0;
        for(int y=35;y<84;y++)
        for(int x=18;x<456;x++){
            int k=(y*w+x)*4;
            if(rgb[k+2]<30&&rgb[k+1] is >204 and <245 && rgb[k] is >134 and <186) green++;
        }
        return green;
    }
    // Sample-level throughput of the actual mailbox, independent of the UI's counter.
    static void Benchmark(bool full,int fps)
    {
        var fmt=new DisplayFormat(full);
        var page=MotionPage();
        var root=AppContext.BaseDirectory;
        using var web=new BrowserController(Path.Combine(Output,"bench-profile"),root,Log){SilentTest=true};
        web.InstallFixture=w=>InstallPage(w,page);
        var plan=new PlaybackPlan(movie,11,1,new(0,Now,false),true,true,.63f,fps,0,true,fmt,
            Pan(chair,System.Numerics.Vector3.UnitX));
        Log($"OFFLINE BENCH / 1920x1080 60 FPS generated H.264 -> www layout -> {fmt} / requested {fps}, stereo on, silent sink.");
        web.Submit(plan);
        var until=Now+26500;
        while(Now<until && (web.Info.Sample.Seconds<1.25||web.Info.Fps==0))Thread.Sleep(25);
        Log("Warm: "+web.Info);
        Check(web.Info.Fps>0 && web.Info.Sample.Seconds<7.5,"live capture");
        Check(web.Info.SourceWidth==1920 && web.Info.SourceHeight==1080,"real 1080p decode");
        using(var clear=web.Take()){}
        using var timer=new FrameProbeTimer();
        var clock=Stopwatch.StartNew();
        var seen=new HashSet<ulong>();
        List<double> times=new();
        var startMedia=web.Info.Sample.Seconds;
        double previousMs=0;
        int green=0;
        byte[]? saved=null;
        var process=Process.GetCurrentProcess();
        double cpu=process.TotalProcessorTime.TotalMilliseconds;
        while(clock.ElapsedMilliseconds<5400)
        {
            using var frame=web.Take();
            if(frame==null) {timer.Next();continue;}
            double ms=clock.Elapsed.TotalMilliseconds;
            times.Add(ms-previousMs); previousMs=ms;
            var rgb=frame.Pixels;
            // About 4k samples all around the frame, excluding the top comment band.
            ulong stamp=0;
            for(int i=fmt.RowBytes*200;i<rgb.Length-4;i+=1484)
                stamp=unchecked(stamp*16777619ul+BitConverter.ToUInt32(rgb.Slice(i,4)));
            seen.Add(stamp);
            if(saved==null) { saved=rgb.ToArray();green=Green(rgb,fmt.Width); }
        }
        var secs=clock.Elapsed.TotalSeconds;
        double threads=(process.TotalProcessorTime.TotalMilliseconds-cpu)/secs*.001;
        Log("End: "+web.Info);
        Check(times.Count>0,"received frames");
        times.Sort();
        double At(double frac)=>times[Math.Clamp((int)(times.Count*frac),0,times.Count-1)];
        Log(FormattableString.Invariant($"MEASURED: {times.Count} delivered / {seen.Count} distinct in {secs:F3}s, delivered={times.Count/secs:F2} fps, distinct={seen.Count/secs:F2} fps, interval ms p50={At(.5):F2} p95={At(.95):F2} max={times[^1]:F2}, host CPU equivalents={threads:F2}, green DM pixels={green}, video advanced={web.Info.Sample.Seconds-startMedia:F3}s"));
        Log("Video counters: "+web.InspectForTest("(()=>{let v=document.querySelector('video'),q=v.getVideoPlaybackQuality();return [q.totalVideoFrames,q.droppedVideoFrames,v.currentTime,document.visibilityState]})()").GetAwaiter().GetResult());
        Check(web.Info.Sample.Advancing&&seen.Count>10,"distinct frames while playing");
        Check(web.Info.FilmFps>0 && web.Info.DroppedFps>=0,"browser video counters");
        Check(green>12000 && web.Info.Danmaku,"known marker in official row DM layer");
        if(web.Info.Engine=="D3D11" && fps==60)Check(seen.Count/secs>30,"D3D11 faster than legacy ceiling");
        SaveImage(saved!,"bench"+fmt.Height,fmt.Width,fmt.Height);
        web.Submit(null);
    }
}
