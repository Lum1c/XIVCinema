using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static void ProjectionTest()
    {
        var root=AppContext.BaseDirectory;
        var page=MotionPage();
        using var game=Device();
        using var web=new BrowserController(Path.Combine(Output,"projection-profile"),root,Log){SilentTest=true};
        int navigations=0;
        web.InstallFixture=w=>{
            InstallPage(w,page);
            w.NavigationCompleted+=(_,e)=>{ if(e.IsSuccess)Interlocked.Increment(ref navigations); };
        };
        var plan=new PlaybackPlan(movie,11,1,new(0,Now,false),true,true,.63f,60,0,true,DisplayFormat.Fhd,
            Pan(chair,System.Numerics.Vector3.UnitX));
        web.Submit(plan);
        void Until(string label,Func<bool> done,int ms=6000)
        {
            var stop=Now+ms;
            while(Now<stop && !done())Thread.Sleep(20);
            if(!done())throw new Exception(label+" "+web.Info);
            Check(true,label);
        }
        int Pink(VideoFrame frame)
        {
            int n=0;
            var bytes=frame.Pixels;
            for(int i=0;i<bytes.Length;i+=320)
                if(bytes[i+2]>242 && bytes[i+1] is >174 and <200 && bytes[i] is >190 and <215)n++;
            return n;
        }
        void ExpectFrame(string label,bool dm)
        {
            int last=-1;
            var end=Now+4000;
            while(Now<end)
            {
                using var frame=web.Take();
                if(frame==null){Thread.Sleep(10);continue;}
                if(frame.Format!=plan.Format || frame.Token!=plan.Token)throw new Exception("stale media");
                last=Green(frame.Pixels,frame.Format.Width);
                if(dm!=web.Info.Danmaku || (dm?last<12000:last>500))continue;
                Check(Pink(frame)<250,"no chrome in frame "+label);
                if(frame.Format.FullHD)game.Verify1080(frame.Pixels);
                else {game.Upload(frame.Pixels);game.VerifyUpload(frame.Pixels);}
                SaveImage(frame.Pixels,label,frame.Format.Width,frame.Format.Height);
                Log($"Projection {label}: actual D3D11 BGRA readback, comment pixels={last}, engine={web.Info.Engine}.");
                Check(true,label);return;
            }
            throw new Exception($"No matching frame {label} pixels {last} {web.Info}");
        }
        Until("projection ready",()=>web.Info.Sample.Advancing && web.Info.Fps>0 && web.Info.Sample.Seconds>1.25,30000);
        string engine=web.Info.Engine;
        ExpectFrame("dm-playing",true);
        using var timer=new FrameProbeTimer();
        var elapsed=Stopwatch.StartNew();
        int uploads=0,lightFrames=0,bad=0;
        int minX=int.MaxValue,maxX=0,withBullet=0;
        var unique=new HashSet<ulong>();
        var measures=new List<double>();
        while(elapsed.ElapsedMilliseconds<3000)
        {
            using var frame=web.Take();
            if(frame==null){ timer.Next();continue; }
            double t=elapsed.Elapsed.TotalMilliseconds;
            game.Upload1080(frame.Pixels);
            var colors=Emission.Sample(frame.Pixels);
            measures.Add(elapsed.Elapsed.TotalMilliseconds-t);
            if(colors.Left.LengthSquared()>0 || colors.Right.LengthSquared()>0) lightFrames++;
            if(Pink(frame)>1500)bad++;
            ulong sample=0;
            var rgb=frame.Pixels;
            for(int x=0;x<1920;x+=2)
            {
                int offset=4*(178*1920+x);
                if(Math.Abs(rgb[offset]-249)<13 && Math.Abs(rgb[offset+1]-224)<13 && Math.Abs(rgb[offset+2]-179)<13)
                { minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);withBullet++;break; }
            }
            for(int i=1920*4*200;i<rgb.Length-4;i+=3108)
                sample=unchecked(sample*16777619ul+BitConverter.ToUInt32(rgb.Slice(i,4)));
            unique.Add(sample);
            uploads++;
        }
        var seconds=elapsed.Elapsed.TotalSeconds;
        Check(web.Info.SourceWidth==1920 && web.Info.SourceHeight==1080,"1080p source");
        Check(web.Info.FilmFps>0 && web.Info.DroppedFps>=0,"browser source FPS available");
        Log($"Browser: source {web.Info.FilmFps} fps, dropped {web.Info.DroppedFps}/s, transfer {web.Info.Fps} fps.");
        Check(uploads>12 && lightFrames==uploads && bad==0,"three seconds no blank or page UI, live light colors");
        Log($"Moving DM observed in {withBullet}/{uploads} frames, left edge x={minX}..{maxX} (excluded from distinct video count).");
        Check(withBullet>.8*uploads&&maxX-minX>500,"animated DM actually moves independently of video");
        measures.Sort();
        Log(FormattableString.Invariant($"Projection real texture writes + light sampling ({engine}): {uploads} writes / {unique.Count} distinct, {unique.Count/seconds:F2} distinct FPS over {seconds:F3}s; CPU upload+sample ms p50={measures[measures.Count/2]:F3}, p95={measures[(int)(measures.Count*.95)]:F3}; protected UI frames={bad}."));
        double time=web.Info.Sample.Seconds;
        web.Submit(plan=plan with{Danmaku=false});
        ExpectFrame("dm-off",false);
        web.Submit(plan=plan with{Danmaku=true});
        ExpectFrame("dm-on",true);
        string Switch(string value)=>web.InspectForTest("document.querySelector('.bui-danmaku-switch-input').checked"+value).GetAwaiter().GetResult();
        Check(Switch("=false")=="false","simulated account preference turned off");
        Until("distinguish player switch off from locally hidden",()=>web.Info.OfficialDmOff && !web.Info.Danmaku);
        ExpectFrame("official-off",false);
        Check(Switch("")=="false","local projection does not change official preference");
        Check(Switch("=true")=="true","simulated account preference turned on");
        Until("official switch on",()=>!web.Info.OfficialDmOff && web.Info.Danmaku);
        ExpectFrame("official-on",true);
        Until("clock advances across DM toggles",()=>web.Info.Sample.Seconds>time+.15);
        Check(navigations==1,"no refresh on comment toggle");
        web.Submit(plan=plan with{Play=false,Target=new(6.15,Now,false),Revision=2});
        Until("pause for path changes",()=>Math.Abs(web.Info.Sample.Seconds-6.15)<.09 && !web.Info.Sample.Advancing);
        Check(web.Info.FilmFps==0,"source rate stops with paused movie");
        web.Submit(plan=plan with{Fast=false});
        Until("manual fallback",()=>web.Info.Engine=="兼容 JPEG");
        ExpectFrame("compatible",true);
        web.NoCaptureForTest=true;
        web.Submit(plan=plan with{Fast=true});
        Thread.Sleep(530);
        Until("automatic fallback",()=>web.Info.Engine=="兼容 JPEG");
        ExpectFrame("auto-compatible",true);
        web.NoCaptureForTest=false;
        web.Submit(plan=plan with{Fast=false});
        Thread.Sleep(330);
        web.Submit(plan=plan with{Fast=true});
        Until("fast path restored",()=>web.Info.Engine==engine);
        ExpectFrame("returned-fast",true);
        Check(navigations==1 && Math.Abs(web.Info.Sample.Seconds-6.15)<.09,"time preserved while switching capture backends");
        web.Submit(plan=plan with{Format=DisplayFormat.Hd,Reload=1});
        Check(web.Take()==null,"no stale 1080p frame as 720p is requested");
        Until("downshift and restart",()=>web.Info.Generation==1 && web.Info.Sample.Ready);
        ExpectFrame("dm-720",true);
        web.Submit(plan=plan with{Format=DisplayFormat.Fhd,Reload=2});
        Until("upshift and restart",()=>web.Info.Generation==2 && web.Info.Sample.Ready);
        ExpectFrame("dm-1080",true);
        web.Submit(null);
        Check(web.Take()==null,"stop immediately discards render access");
        Until("stopped",()=>web.Info==PlayerReport.Idle);
        web.Dispose();Check(!web.Alive,"player stopped");
        Log("PASS projection lifecycle / isolated local page. No browser account content or external video used.");
    }
}
