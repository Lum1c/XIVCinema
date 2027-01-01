using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    // Two actual WebView2 instances. All web requests are satisfied locally; no game chat.
    static void DuetTest()
    {
        var root=AppContext.BaseDirectory;
        var media=Convert.ToBase64String(File.ReadAllBytes(Path.Combine(root,"fixture.mp4")));
        byte[] html=Encoding.UTF8.GetBytes("""
            <!DOCTYPE html><html><head><style>
            .bpx-player-video-wrap {width:332px;height:130px}
            .bpx-player-control-wrap {position:fixed;inset:0;background:#ff00fe;z-index:8}
            </style></head><body><div id="shinonome"><div class="bpx-player-primary-area"><div class="bpx-player-video-area">
            <div class="bpx-player-video-perch"><div class="bpx-player-video-wrap"><video controls loop muted preload="auto" src="data:video/mp4;base64,
            """.TrimEnd()+media+"""
            "></video></div></div></div></div><div class="bpx-player-control-wrap"></div></div></body></html>
            """);
        int requests=0;
        BrowserController NewPlayer(string id)
        {
            var controller=new BrowserController(Path.Combine(Output,"duet-"+id),root,msg=>Log(id+" "+msg));
            controller.InstallFixture=web=>
            {
                web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
                web.WebResourceRequested+=(_,e)=>
                {
                    bool accept=e.ResourceContext==CoreWebView2WebResourceContext.Document && (e.Request.Uri==movie.PlayerUri || e.Request.Uri==Clip(1).PlayerUri);
                    e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(accept?html:[]),accept?200:404,accept?"OK":"Not found","Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                    if(accept) Interlocked.Increment(ref requests);
                };
            };
            return controller;
        }
        using var one=NewPlayer("leader");
        using var two=NewPlayer("viewer");
        var h=new CinemaRoom(PartyOf(1,2));
        var v=new CinemaRoom(PartyOf(2,2,reverse:true));
        long t=Now;
        h.Join(pose,t); v.Join(null,t); h.Request(movie,t); h.Request(Clip(1),t);
        float clientGain=.25f;
        int reload=0;
        var viewerSync=new ViewerAlignment();
        int local=0;
        void Apply(BrowserController browser,CinemaRoom room,float volume)
        {
            browser.Submit(room.Current is { } cur ? new(cur.Video,room.Token,room.Revision,room.Clock,room.Authority,
                room.Authority?room.Status!=RunState.Paused:room.Status==RunState.Playing,volume,20,reload+(room.Authority?0:local)) : null);
        }
        void Step()
        {
            h.Observe(one.Info.Sample);
            if (viewerSync.Check(v,Now,two.Info,reload+local,two.WindowBusy)) local++;
            Apply(one,h,.55f); Apply(two,v,clientGain);
            Thread.Sleep(25);
        }
        static double At(PlaybackSample s,long now)=>s.Seconds+(s.Advancing?(now-s.At)*.001:0);
        double Gap()=>Math.Abs(At(one.Info.Sample,Now)-At(two.Info.Sample,Now));
        void Until(string msg,Func<bool> condition,int timeout=6500)
        {
            var end=Now+timeout;
            while(!condition()&&Now<end)
            {
                Step();
                if(!one.Alive || (v.HasVideo&&!two.Alive))break;
            }
            Log(FormattableString.Invariant($"Duet {msg}: lead={one.Info.Sample.Seconds:F3}s {one.Info.Message}, peer={two.Info.Sample.Seconds:F3}s {two.Info.Message}; |delta|~{Gap():F3}s; gains={one.Info.Audio:F2}/{two.Info.Audio:F2}"));
            Check(condition(),msg);
        }
        void Transmit()
        {
            while(Now<h.LastSubmitted+CinemaRoom.SendSpacing) Step();
            var message=Send(h,Now);
            long arrival=Now+275;
            while(Now<arrival)Step();
            Check(Deliver(message,v,1,Now),"duet packet");
        }
        Until("leader ready",()=>h.Status==RunState.Playing&&one.Info.Sample.Seconds>.55,35000);
        Transmit();
        Until("late join after 275ms transit",()=>two.Info.Sample.Advancing&&Gap()<.23&&two.Info.Fps>0,11500);
        using(var frame=two.Take())
        {
            Check(frame!=null&&frame.Token==v.Token,"peer texture");
            int bars=0;
            for(int j=0;j<frame!.Pixels.Length;j+=4)if(frame.Pixels[j+1]<20&&frame.Pixels[j]>234&&frame.Pixels[j+2]>234)bars++;
            Check(bars<400000,"full-size footage, no test controls covering picture");
            SaveImage(frame.Pixels,"duet-fullscreen");
        }
        clientGain=AudioFalloff.Level(28,3,25,.8f,false);
        Until("peer out of range",()=>two.Info.Sample.Advancing&&two.Info.Audio==0&&one.Info.Audio>.5);
        clientGain=.38f;
        while(Now<h.LastSubmitted+CinemaRoom.SendSpacing) Step();
        var seeks=two.SeekCount;
        Check(h.TogglePause(Now),"host paused");
        Transmit();
        Until("pause within tolerance",()=>!two.Info.Sample.Advancing&&two.Info.Sample.Ready&&two.Info.Audio==0&&one.Info.Audio==0&&viewerSync.Checks>0);
        Check(two.NavigationCount==1&&two.SeekCount==seeks&&local==0&&two.Info.Rate==1,"no time adjustment on small pause difference");
        double goal=two.Info.Sample.Seconds-1.55;
        Check(h.Seek(goal,Now),"new paused target shifted just 1.55s");
        Transmit();
        Until("refresh only the drifting viewer",()=>two.Info.Generation==1&&!two.Info.Sample.Advancing&&two.Info.Audio==0&&
            Math.Abs(two.Info.Sample.Seconds-goal)<.1&&Gap()<.1&&one.Info.Audio==0);
        Check(local==1&&two.NavigationCount==2&&one.NavigationCount==1,"exactly one new viewer page");
        while(Now<h.LastSubmitted+CinemaRoom.SendSpacing) Step();
        Check(h.TogglePause(Now),"duet unpause");
        Until("resume locally",()=>h.Status==RunState.Playing&&one.Info.Sample.Seconds>goal+.15);
        Transmit();
        Until("resume follower",()=>two.Info.Sample.Advancing&&Gap()<=1.0&&two.Info.Audio>.37);
        reload++;
        Until("both reloaded",()=>requests>=5&&one.Info.Sample.Advancing&&two.Info.Sample.Advancing&&Gap()<.25,8000);
        Until("natural advance on host",()=>h.Current?.Video==Clip(1),14000);
        Until("next local player",()=>h.Status==RunState.Playing&&one.Info.Sample.Seconds<3);
        Transmit();
        Until("auto-next on peer",()=>two.Info.Sample.Token==v.Token&&v.Current==h.Current&&two.Info.Sample.Advancing&&Gap()<.25&&requests==7);
        h.Leave(true);v.Leave(false);
        Until("room closed",()=>one.Info==PlayerReport.Idle&&two.Info==PlayerReport.Idle);
        one.Dispose();two.Dispose();
        Check(!one.Alive&&!two.Alive,"duet WebView shutdown");
        Log("Duet: 2 real offscreen browsers + 7 local navigations incl. 1 drift refresh + real room wire codec, no internet media, simulated /p transport.");
    }
}
