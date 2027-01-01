using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static void FitPixels()
    {
        foreach(var fmt in new[]{DisplayFormat.Hd,DisplayFormat.Fhd})
        {
            int w=fmt.Width,h=fmt.Height,sw=w*3/4,sh=h*3/4;
            using var frame=new VideoFrame(42,fmt);
            var bytes=frame.Pixels;
            bytes.Clear();
            Check(!BrowserController.QuarterBorder(frame),"empty frame not scaled");
            var random=new Random(117);
            for(int y=0;y<sh;y++)random.NextBytes(bytes.Slice(y*fmt.RowBytes,sw*4));
            Check(BrowserController.QuarterBorder(frame),"exact 3/4 edge");
            using var u=SurfaceFit.Expand(frame);
            Check(u.Token==42 && u.Format==fmt && !BrowserController.QuarterBorder(u),"full frame after correction");
            using var scalar=new VideoFrame(42,fmt);
            SurfaceFit.Expand(bytes,fmt.RowBytes,fmt,scalar.Pixels,true);
            Check(u.Pixels.SequenceEqual(scalar.Pixels),"AVX and scalar all bytes equal");
            Check(u.Pixels[..4].SequenceEqual(bytes[..4]) && u.Pixels[^4..].SequenceEqual(
                bytes.Slice(((sh-1)*w+sw-1)*4,4)),"all four channels at both ends");
            for(int k=0;k<500;k++)
            {
                int x=random.Next(w),y=random.Next(h),c=random.Next(4);
                double fx=Math.Clamp(.75*(x+.5)-.5,0,sw-1),fy=Math.Clamp(.75*(y+.5)-.5,0,sh-1);
                int x0=(int)fx,x1=Math.Min(sw-1,x0+1),y0=(int)fy,y1=Math.Min(sh-1,y0+1);
                double dx=fx-x0,dy=fy-y0;
                double a=(1-dx)*bytes[(y0*w+x0)*4+c]+dx*bytes[(y0*w+x1)*4+c];
                double b=(1-dx)*bytes[(y1*w+x0)*4+c]+dx*bytes[(y1*w+x1)*4+c];
                Check(u.Pixels[(y*w+x)*4+c]==(byte)Math.Floor(.5+a*(1-dy)+b*dy),"bilinear reference");
            }
            var test=new Stopwatch();
            for(int i=0;i<30;i++)
            {
                test.Start();
                SurfaceFit.Expand(bytes,fmt.RowBytes,fmt,scalar.Pixels);
                test.Stop();
            }
            Log(FormattableString.Invariant($"Surface {sw}x{sh} -> {fmt}: complete comparison PASS, mean={test.Elapsed.TotalMilliseconds/30:F3} ms on worker, AVX2={System.Runtime.Intrinsics.X86.Avx2.IsSupported}"));
            bytes.Slice(0,w*4*16).Fill(200);
            Check(!BrowserController.QuarterBorder(frame),"content past edge never zoomed");
            bytes.Clear();
            for(int y=h/4;y<h*3/4;y++)bytes.Slice(y*w*4,w*4).Fill(81);
            Check(!BrowserController.QuarterBorder(frame),"letterbox preserved");
            bytes.Clear();
            for(int y=0;y<h;y++)bytes.Slice(y*w*4+w/4*4,w*2).Fill(81);
            Check(!BrowserController.QuarterBorder(frame),"pillarbox preserved");
            bool rejected=false;
            try{SurfaceFit.Expand(bytes[..100],fmt.RowBytes,fmt,scalar.Pixels);}
            catch(ArgumentException){rejected=true;}
            Check(rejected,"reject truncated buffer");
        }
    }
    static void FitPlayback()
    {
        var html=MotionPage();
        var plan=new PlaybackPlan(movie,41,1,new(0,Now,false),true,true,.47f,60,0,true,DisplayFormat.Fhd,
            Pan(chair,System.Numerics.Vector3.UnitX));
        var nav=0;
        var retries=0;
        using var web=new BrowserController(Path.Combine(Output,"scale-profile"),AppContext.BaseDirectory,s=>{
            if(s.Contains("重试一次"))Interlocked.Increment(ref retries);
            Log(s);
        }){SilentTest=true,SmallHostForTest=true};
        web.InstallFixture=w=>{ InstallPage(w,html);w.NavigationCompleted+=(_,e)=>{if(e.IsSuccess)Interlocked.Increment(ref nav);}; };
        void Until(Func<bool> ok,string name,int timeout=7000)
        {
            long end=Now+timeout;
            while(Now<end && !ok())Thread.Sleep(24);
            if(!ok())throw new Exception("Timeout "+name+" "+web.Info);
            Check(true,name);
        }
        web.Submit(plan);
        Until(()=>web.Info is {Engine:"D3D11",Fitted:true,Fps:>0} && web.Info.Sample.Advancing,"forced small HWND",24000);
        using var timer=new FrameProbeTimer();
        using var gpu=Device();
        int count=0,bad=0;
        var stamps=new HashSet<ulong>();
        var t=Stopwatch.StartNew();
        while(t.ElapsedMilliseconds<3100)
        {
            using var f=web.Take();
            if(f==null){timer.Next();continue;}
            var pixels=f.Pixels;
            if(f.Format!=plan.Format || f.Token!=plan.Token || BrowserController.QuarterBorder(f) ||
                Green(pixels,f.Format.Width)<12500)bad++;
            if(count==0)
            {
                gpu.Verify1080(pixels);
                SaveImage(pixels,"fit-1080",1920,1080);
            }else gpu.Upload1080(pixels);
            ulong value=0;
            for(int k=1920*4*310;k<pixels.Length-4;k+=2484)
                value=unchecked(value*16777619ul+BitConverter.ToUInt32(pixels.Slice(k,4)));
            stamps.Add(value);count++;
        }
        Log(FormattableString.Invariant($"Forced small host, real D3D11, 1080p: {count} writes, {stamps.Count} distinct over {t.Elapsed.TotalSeconds:F3}s, bad frames {bad}, source {web.Info.FilmRate}."));
        Check(bad==0 && stamps.Count>25 && web.Info.Engine=="D3D11","small host full image and moving film");
        web.SmallHostForTest=false;
        web.TransientForTest=1;
        web.Submit(plan=plan with{Reload=1,Target=new(1,Now,true)});
        Until(()=>web.Info.Engine=="兼容 JPEG"&&web.Info.Generation==1 && retries==1,"transient wrong HWND size, temporary preview");
        double started=web.Info.Sample.Seconds;
        Until(()=>web.Info is {Engine:"D3D11",Generation:1,Fps:>0} && web.Info.Sample.Seconds>started+1.2,"automatic WGC return");
        Check(nav==2 && retries==1 && web.Info.Danmaku && web.Info.Sample.Advancing,"no new navigation, no loss of play or DM");
        Log($"Transient recovery PASS: {web.Info.PathLabel}, {web.Info.Fps} fps; navigation count {nav} including forced test change; {retries} retry.");
        web.Submit(null);
        Until(()=>web.Info==PlayerReport.Idle,"stopped");
    }
}