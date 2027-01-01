using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static void SharingTests()
    {
        // Non-grid positions; the leader can move before the pending chat is sent.
        long t=14000;
        var host=new CinemaRoom(PartyOf(1,8));
        var viewers=Enumerable.Range(2,7).Select(i=>new CinemaRoom(PartyOf((ulong)i,8,reverse:true))).ToArray();
        var origin=new Vector3(-102.439f,2.333f,140.299f);
        var inFront=ScreenPose.Place(zone,origin,1.2842f,6.345f,4.329f,.579f,-11.5f);
        Check(host.Join(inFront,t)&&host.Screen==inFront.SharedAnchor(),"shared leader anchor");
        Check(host.Screen!=inFront && Vector3.Distance(host.Screen!.Value.Center,inFront.Center)<.009,
            "host uses wire precision itself");
        var initial=Send(host,t);
        foreach (var v in viewers)
        {
            Check(v.Join(null,t)&&Deliver(initial,v,1,t+165)&&v.Screen==host.Screen,"initial shared empty anchor");
            Check(!v.Place(pose)&&v.Screen==host.Screen,"no placement from viewer");
        }
        Check(!host.Due(t+29999)&&host.Due(t+30000),"empty room 30s");
        var before=host.Screen;
        var replacement=ScreenPose.Place(zone,origin+new Vector3(4,0,-8),-2.157f,12.978f,7,.39f,20);
        Check(host.Place(replacement)&&host.Screen!=before,"reposition");
        var moved=Send(host,t+7600);
        foreach (var v in viewers)
            Check(Deliver(moved,v,1,t+8100)&&v.Screen==host.Screen&&v.Screen==replacement.SharedAnchor(),"7 peers exact second pose");
        Check(!host.Due(t+29999)&&host.Due(t+30000),"placing didn't postpone pulse");
        host.Request(probe,t+12000);
        host.Observe(new(host.Token,host.Revision,t+13000,12,200,true,true,false));
        Send(host,t+13000);
        Check(host.NextPulse==t+30000,"play operation preserves cadence");
        Send(host,t+30000);
        Check(!host.Due(t+59999)&&host.Due(t+60000),"playing pulse");
        host.TogglePause(t+40500);Send(host,t+40500);
        Check(!host.Due(t+59999)&&host.Due(t+60000),"paused pulse unchanged");
        Send(host,t+60000);
        Check(!host.Due(t+89999)&&host.Due(t+90000),"paused period");
        Send(host,t+153000);
        Check(host.NextPulse==t+180000 && !host.Due(t+158000),"no catchup flood");
        host.RequestSync(t+179800);Send(host,t+179800);
        Check(!host.Due(t+180000)&&host.Due(t+183300),"3.5s throttle still applies");
        Send(host,t+183300);
        Check(host.NextPulse==t+210000,"resume normal phase");
        Log("Host placement: 8 clients, non-grid pose, delayed move, exact same absolute anchor, no viewer placement; 30s heartbeat idle/playing/paused, no shift on actions, recovery after throttling.");

        var leader=new CinemaRoom(PartyOf(1,8));
        var observer=new CinemaRoom(PartyOf(2,8));
        leader.Join(pose,t); observer.Join(null,t); leader.Request(probe,t);
        Transfer(leader,observer,t);
        var party=leader.Party;
        bool Message(Op op,int clip,ulong who,int seq,long sent,long delivered)
        {
            var p=new Packet(op,party.Stamp,leader.Session,(ushort)seq,Stamp(sent),Request:clip>0?Clip(clip):null,VoteTrack:leader.Track);
            return Deliver(Wire.Encode(p,party),leader,who,delivered);
        }
        // Stamp() wraps between 16,383 and 16,384. Reverse delivery on both
        // sides of the wrap; two separate adds from the same client are valid.
        Check(Message(Op.Add,4,2,2,20400,20700),"later first");
        Check(Message(Op.Add,3,3,1,16700,20701),"earlier later");
        Check(Message(Op.Add,2,2,1,16300,20702),"same sender reverse order");
        Check(Message(Op.Add,1,4,1,15900,20703),"pre-wrap later");
        Check(!Message(Op.Add,1,4,1,15900,20704),"no replay");
        Check(Message(Op.Add,5,6,1,21300,21400)&&Message(Op.Add,6,5,1,21300,21400),"same stamp, leader order");
        Check(leader.Playlist.Skip(1).Select(x=>x.Video).SequenceEqual(Enumerable.Range(1,6).Select(Clip)),"chronological despite wrap");
        Check(Message(Op.Add,4,7,1,16500,21700)&&leader.Playlist[3].Requester==7&&leader.Playlist.Count==7,"earlier duplicate owner and rank");
        Check(leader.Current?.Video==probe,"no interruption of current");
        Check(!Message(Op.Add,7,6,2,22001,22100),"same sender add cooldown");
        Check(leader.Request(Clip(7),22200),"host add");
        Check(Message(Op.Pick,1,4,2,24300,24900)&&Message(Op.Pick,3,3,2,24100,24910),"two priority requests reversed");
        Check(leader.Playlist[leader.Order()[0]].Video==Clip(3),"earlier priority wins tie despite network");
        Check(Message(Op.Pick,1,5,2,24600,25200)&&leader.Playlist[leader.Order()[0]].Video==Clip(1),"votes first");
        Check(Message(Op.Unpick,0,5,3,28600,29200),"withdrawal");
        Check(!Message(Op.Pick,1,5,2,24600,29400)&&leader.Playlist[leader.Order()[0]].Video==Clip(3),"stale pick won't undo withdrawal");
        Check(!Message(Op.Unpick,0,8,2,29500,29600)&&!Message(Op.Pick,2,8,1,25000,29700),"withdrawal overtaking pick");
        Check(Message(Op.Pick,2,7,65535,30900,31400)&&Message(Op.Pick,4,7,1,30900,31500),"same-ms sender sequence wraps");
        var packet=Send(leader,32000);
        Check(packet.Length==177&&Deliver(packet,observer,1,32400),"full ranked packet");
        Check(leader.Order().Select(i=>leader.Playlist[i]).SequenceEqual(observer.Order().Select(i=>observer.Playlist[i])),"same ordered videos and owners");
        var winner=leader.Playlist[leader.Order()[0]];
        leader.Advance();
        Check(leader.Current==winner&&leader.Playlist[1].Video==Clip(1)&&leader.Playlist[2].Video==Clip(2),"reset vote, restore timestamp FIFO");
        Log("Ordering: reversed delivery from different and same sender, server-ms rollover, equal timestamps, duplicate ownership, veto stale withdrawal, transferable preference, full ranked 180-byte state.");

        foreach (bool paused in new[]{false,true})
        {
            var h=new CinemaRoom(PartyOf(1,2));
            var v=new CinemaRoom(PartyOf(2,2));
            var governor=new ViewerAlignment();
            int generation=0;
            t=10000;
            h.Join(pose,t); v.Join(null,t);h.Request(probe,t);
            h.Observe(new(h.Token,h.Revision,t,30,2000,true,true,false));
            if(paused)h.TogglePause(t);
            Transfer(h,v,t);
            Check(!governor.Check(v,t+230,PlayerReport.Idle,0,false),"first navigation not checked twice");
            var rev=v.Revision;
            var media=v.Token;
            Check(v.RequestSync(t+15000)&&v.Revision==rev,"manual query does not seek");
            int expected=0;
            foreach(double d in new[]{-3.001,-3,-2.999,-1.25,-1.001,-1,-.999,-.225,0,.225,.999,1,1.001,1.25,2.999,3,3.001,5.1,-9})
            {
                t+=30000;
                int latency=d<0?7350:345;
                Transfer(h,v,t,latency);
                long at=t+latency+251;
                Check(Math.Abs(h.Clock.Position(at)-v.Clock.Position(at))<.0001,"playback reference transit");
                Check(v.Revision==rev && v.Token==media,"same media no forced seek");
                var sample=new PlaybackSample(v.Token,v.Revision,at,h.Clock.Position(at)+d,2000,true,!paused,false);
                var report=new PlayerReport(sample,"",.5,1,50,at,Generation:generation);
                Check(!governor.Check(v,at,report,generation+1,false)&&!governor.Check(v,at,report,generation,true)&&
                    !governor.Check(v,at,report with{Interactive=true},generation,false)&&
                    !governor.Check(v,at,report with{Sample=sample with{At=t-1}},generation,false),"stale or interactive never reloads");
                bool needs=Math.Abs(d)>1;
                if(needs)expected++;
                Check(governor.Check(v,at+50,report,generation,false)==needs,$"threshold {d:F3}");
                Check(!governor.Check(v,at+51,report,generation,false)&&governor.Refreshes==expected,"one action, no tick repeats");
                if(needs) generation++;
            }
            Check(governor.Checks==19&&governor.Refreshes==12,"exact ±1 held; >1 including 1..3 refresh");
            h.RequestSync(t+8700);
            Transfer(h,v,t+8700);
            var again=new PlayerReport(new(v.Token,v.Revision,t+9050,0,2000,true,!paused,false),"",0,1,0,t+9050,Generation:generation);
            Check(!governor.Check(v,t+9100,again,generation,false),"no burst reload after recent refresh");
            Check(governor.Reacquired==1 && v.Revision==rev+1 && v.Token==media,
                "cooldown uses in-page positioning rather than ignoring a second seek");
        }
        Log("Drift gate: playing + paused, -9s .. -1.001/-1.000/-0.999 .. 0 .. +0.999/+1.000/+1.001 .. +5.1s, 7.35s transit, exact tolerance, stale samples and burst suppression OK.");
        WatchTests();
    }

    static void WatchTests()
    {
        const long t=50000;
        var h=new CinemaRoom(PartyOf(1,2));var v=new CinemaRoom(PartyOf(2,2));
        var governor=new ViewerAlignment();
        h.Join(pose,t);v.Join(null,t);h.Request(probe,t);
        h.Observe(new(h.Token,h.Revision,t,30,209,true,true,false));
        Transfer(h,v,t,300);
        var initial=v.Revision;
        var token=v.Token;
        var pending=v.Pending;
        int gen=0;
        bool Inspect(int ms,double lag,bool moving=true,bool busy=false,int? revision=null)
        {
            long at=t+ms;
            var sample=new PlaybackSample(token,revision??v.Revision,at,v.Clock.Position(at)+lag,209,true,moving,false);
            return governor.Check(v,at+5,new(sample,"",0,1,50,at,Generation:gen),gen,busy);
        }
        Check(!Inspect(400,-1.7,false)&&!Inspect(800,-1.7),"defer a startup stall");
        Check(!Inspect(1110,-1.7)&&governor.Refreshes==0&&governor.Reacquired==1&&v.Revision==initial+1,"startup overshoot seeks once without reloading");
        Check(!Inspect(2500,-1.6,revision:initial)&&!Inspect(2800,0),"old revision is not a fresh sample");
        Check(!Inspect(4000,-1.2)&&!Inspect(4140,-1.8)&&!Inspect(4290,-.07),"transient outlier recovers before confirmation");
        Check(!Inspect(5800,-1.2)&&!Inspect(6080,1.6)&&!Inspect(6500,.3),"opposite spikes are not sustained drift");
        Check(!Inspect(7900,-2,false)&&!Inspect(8290,-2,false)&&!Inspect(9200,-2,true,true),"buffer and interactive are not consumed");
        Check(!Inspect(9800,-1.6)&&Inspect(10100,-1.6),"sustained drift corrected before next broadcast");
        gen++;
        Check(governor.Refreshes==1&&governor.Checks==0&&v.Pending==pending&&h.Pending==0&&v.Token==token,"no network, no media switch");
        Check(!Inspect(11200,-1.4)&&!Inspect(11600,-1.4)&&governor.Refreshes==1,"same packet cannot cause a reload loop");
        Check(!Inspect(12000,0)&&!Inspect(14500,1.0)&&!Inspect(15900,-1.0),"exact seconds unchanged between broadcasts");
        Check(!Inspect(14200,-4),"out of order sample ignored");
        Check(!Inspect(35900,-4)&&!Inspect(36600,-4),"stale reference never reacts to local probes");
        h.RequestSync(t+37100);Transfer(h,v,t+37100);
        Check(!Inspect(37400,-1.6,false)&&governor.Checks==0,"buffering doesn't consume fresh snapshot");
        Check(Inspect(37800,1.6)&&governor.Refreshes==2,"first advancing sample used to catch up");
        gen++;
        Check(!Inspect(38900,-1.6)&&!Inspect(39300,-1.6)&&governor.Reacquired==2,"slow data after page reload corrected in page");
        int revision=v.Revision;
        Check(!Inspect(40800,-2.0)&&!Inspect(41200,-2.0)&&governor.Refreshes==2&&revision==v.Revision,"repeated stall has bounded cost");
        h.TogglePause(t+42000);Transfer(h,v,t+42200);
        Check(!Inspect(42500,-2.2)&&governor.Checks==1,"prior playing sample ignored after pause");
        Check(!Inspect(42900,-.4,false)&&governor.Checks==2,"new paused state evaluated");
        Check(!Inspect(44800,1.2,false)&&!Inspect(45100,1.2,false),"paused target isn't extrapolated");
        h.TogglePause(t+47000);h.Observe(new(h.Token,h.Revision,t+47150,75,209,true,true,false));
        Transfer(h,v,t+48000);
        Check(!Inspect(48300,-2.1,false)&&!Inspect(48600,1.000001)&&v.Revision==revision+1,"resume uses advancing sample with sub-ms overrun");
        Check(v.Token==token && v.Pending==pending && v.Session==h.Session,"corrections stay local");
        Check(!h.Due(t+53500),"event sends preserve original schedule");
        h.Observe(new(h.Token,h.Revision,t+53600,h.Clock.Position(t+53600)-1,209,true,true,false));
        Check(!h.Due(t+53600),"leader exact 1s does not schedule push");
        h.Observe(new(h.Token,h.Revision,t+54100,h.Clock.Position(t+54100)-1.001,209,true,true,false));
        Check(h.Due(t+54100),"leader >1s timeline discontinuity publishes");
        Transfer(h,v,t+54500);
        int priorChecks=governor.Checks, priorSeeks=governor.Reacquired;
        Check(!Inspect(54900,-2.8,false)&&!Inspect(90000,-2.8)&&!Inspect(90400,-2.8) &&
            governor.Checks==priorChecks && governor.Reacquired==priorSeeks,
            "do not act on a pending snapshot after a long buffer and missed broadcast");
        Transfer(h,v,t+91000);
        Check(Inspect(91500,-1.6) && governor.Checks==priorChecks+1,
            "act once after the next usable snapshot");
        governor.Clear();
        Check(governor.Refreshes==0&&governor.Reacquired==0&&governor.LocalProbes==0,"logout clears stats");
        Log("Viewer watch: delayed first play, between-snapshot +/-1.6s drift, stale samples, unstable sign, cooldown seek, no reload loop, no extra viewer packet.");
    }
}
