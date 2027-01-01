using System;
using System.Threading;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    // Real WebView2 on a generated silent file. Only the transport and
    // reference clock are simulated. No second network message is delivered.
    static void DriftPlayback()
    {
        using var fixture=new PrivateFixture("watch-running");
        var b=fixture.Browser;
        var h=new CinemaRoom(PartyOf(1,2));var v=new CinemaRoom(PartyOf(2,2));
        long start=Now;
        h.Join(pose,start);v.Join(null,start);h.Request(movie,start);
        h.Observe(new(h.Token,h.Revision,start,1.7,12,true,true,false));
        var wire=Send(h,start);
        Check(Deliver(wire,v,1,Now),"initial clock arrived");
        var watch=new ViewerAlignment();
        int gen=0;
        void Tick()
        {
            if (watch.Check(v,Now,b.Info,gen,b.WindowBusy))gen++;
            b.Submit(new(movie,v.Token,v.Revision,v.Clock,false,true,0,30,gen));
        }
        double Gap()=>b.Info.Sample.Seconds-v.Clock.Position(b.Info.Sample.At);
        void Wait(Func<bool> until,string label)
        {
            long deadline=Now+7800;
            do { Tick();Thread.Sleep(15); } while (!until() && b.Alive && Now<deadline);
            Check(until(),label+" "+b.Info.Message+" "+watch.LastAction+" "+watch.LastDelta);
        }
        Wait(()=>b.Info.Sample.Advancing && watch.LocalProbes>=1 && Math.Abs(Gap())<.3,"viewer settled");
        int previous=b.SeekCount;
        long since=Now;
        var jump=b.InspectForTest("(()=>{let v=document.querySelector('video');v.currentTime+=1.65;return v.currentTime;})()").GetAwaiter().GetResult();
        Check(double.IsFinite(double.Parse(jump,System.Globalization.CultureInfo.InvariantCulture)),"test-only advance on fixture");
        Wait(()=>gen==1 && b.Info.Generation==1&&b.Info.Sample.Advancing&&Math.Abs(Gap())<.35,
            "correct real sustained drift before heartbeat");
        var took=Now-since;
        Check(watch.Refreshes==1 && watch.LastDelta>1 && b.NavigationCount==2 && b.SeekCount==previous+1 &&
            watch.Checks==0 && h.LastSubmitted==start && v.SyncSerial==1 && v.Pending==0,"single local action from one snapshot");
        Log(FormattableString.Invariant($"Running WebView2: one host snapshot, introduced +1.650s ahead, measured {watch.LastDelta:F3}s; rejoined in {took}ms, sample delta={Gap():F3}s. Extra viewer chat=0, refreshes={gen}."));
        since=Now;
        b.InspectForTest("(()=>{let v=document.querySelector('video');v.currentTime-=1.55;return v.currentTime;})()").GetAwaiter().GetResult();
        Wait(()=>watch.Reacquired==1 && b.Info.Sample.Revision==v.Revision && b.Info.Sample.Advancing&&Math.Abs(Gap())<.35,
            "recover an extra stall in the current document");
        Check(watch.Refreshes==1 && watch.LastDelta< -1 && b.NavigationCount==2 && b.SeekCount==previous+2 &&
            h.LastSubmitted==start && v.SyncSerial==1 && v.Pending==0,"no second page load or network query");
        Log(FormattableString.Invariant($"Running WebView2: introduced -1.550s behind, measured {watch.LastDelta:F3}s; in-page restored in {Now-since}ms, sample delta={Gap():F3}s. Extra page loads=0."));
        Check(Now-start<CinemaRoom.SyncPeriod,"both corrections before next heartbeat");
    }
}
