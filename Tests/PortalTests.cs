using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static void AlignmentTest()
    {
        var h=new CinemaRoom(PartyOf(1,2));
        var peer=new CinemaRoom(PartyOf(2,2));
        long t=90000;
        h.Join(pose,t); peer.Join(null,t);h.Request(probe,t);h.Request(Clip(1),t);h.Pick(1,t);
        var a=new LocalAlignment();
        PlayerReport Sample(long at,double pos,bool selecting=false,int gen=0) =>
            new(new(h.Token,h.Revision,at,pos,209,true,true,false),"",.5,1,24,at,640,360,true,selecting,gen);
        a.Apply(h,t,Sample(t,20),0,false);
        Check(h.Status==RunState.Playing,"authority started");
        Transfer(h,peer,t);
        var session=h.Session;
        var token=h.Token;
        var rev=h.Revision;
        a.Protect(h,t+900,Sample(t+900,20.9));
        a.Apply(h,t+970,PlayerReport.Idle,1,false);
        a.Apply(h,t+2000,Sample(t+2000,153,false,0),1,false);
        Check(h.Pending==0 && h.Status==RunState.Playing && h.Clock.Position(t+2500)==22.5,"old controller can't move party clock");
        a.Apply(h,t+3000,Sample(t+3000,23,false,1),1,false);
        a.Apply(h,t+4200,Sample(t+4200,180,true,1),1,true);
        a.Apply(h,t+7800,Sample(t+7800,5,true,1),1,true);
        Check(h.Session==session&&h.Token==token&&h.Revision==rev&&h.Playlist.Count==2&&h.Score(1)==1&&h.Pending==0,"account refresh does not reset queue or announce");
        h.RequestSync(t+8000);Transfer(h,peer,t+8000);
        Check(Math.Abs(peer.Clock.Position(t+8700)-28.7)<.05&&peer.Current==h.Current,"peer still observes canonical time during quality changes");
        a.Apply(h,t+8700,Sample(t+8700,29,false,1),1,false);
        Check(h.Status==RunState.Playing&&h.Clock.Seconds==29,"local controller re-lock");
        a.Protect(h,t+8800,Sample(t+8800,29.1,false,1));
        a.Apply(h,t+21050,PlayerReport.Idle,2,false);
        Check(h.Status==RunState.Loading,"real failure eventually holds");
        h.Seek(208.5,t+21100);
        a.Apply(h,t+21300,Sample(t+21300,208.5,false,2),2,false);
        a.Protect(h,t+21500,Sample(t+21500,208.7,false,2));
        a.Apply(h,t+21900,PlayerReport.Idle,3,false);
        Check(h.Current?.Video==Clip(1),"natural advance during refresh");
        Log("Local operations vs. XC2: optimistic 12s reload, stale samples and interactive seeks ignored, natural end, stale recovery, untouched party votes/queue.");
    }
    static void PortalTest()
    {
        foreach(string good in new[]{LocalWindows.SignIn,LocalWindows.Manage,"https://www.bilibili.com/","https://security.bilibili.com/"})
            Check(LocalWindows.IsAccountPage(good),"account navigation");
        foreach(string bad in new[]{"https://passport.bilibili.com.evil.invalid/","https://notbilibili.com/", "javascript:alert(1)","about:blank","file:///C:/",
            "http://passport.bilibili.com/","https://x@www.bilibili.com","https://www.bilibili.com:8888/","https://www.bilibili.com@evil.invalid/","https://passport.bilibili.com./"})
            Check(!LocalWindows.IsAccountPage(bad),"nonofficial navigation refused");
        var p2=probe with{Part=2};
        Check(p2.AllowsPlayer(p2.SiteUri,true)&&probe.AllowsPlayer(probe.SiteUri,true)&&probe.AllowsPlayer(probe.PlayerUri,false),"official pages");
        Check(!p2.AllowsPlayer(probe.SiteUri,true)&&!probe.AllowsPlayer(movie.SiteUri,true)&&
              !probe.AllowsPlayer(probe.SiteUri+"&p=2",true)&&!probe.AllowsPlayer(probe.SiteUri,false)&&
              !probe.AllowsPlayer(LocalWindows.SignIn,true),"cross-BV, cross-part, account and mixed-route rejection");
        var root=AppContext.BaseDirectory;
        var media=Convert.ToBase64String(File.ReadAllBytes(Path.Combine(root,"fixture.mp4")));
        var html=Encoding.UTF8.GetBytes("""
        <!doctype html><html><head><style>
          #playerWrap {height:200px;width:200px;transform:translate(123px,17px);overflow:hidden}
          #bilibili-player {width:192px;height:108px;padding:22px}
          .bpx-player-video-wrap {width:160px;height:90px}
          #other,.bpx-player-control-wrap {position:fixed;inset:0;background:#ff00fe;z-index:2147483647}
        </style></head><body>
          <video id="other" muted></video>
          <div id="playerWrap"><div id="bilibili-player"><div class="bpx-player-container">
          <div class="bpx-player-primary-area"><div class="bpx-player-video-area"><div class="bpx-player-video-perch">
          <div class="bpx-player-video-wrap"><video id="film" muted preload="auto" src="data:video/mp4;base64,
        """.TrimEnd()+media+"""
          "></video></div></div></div></div><div class="bpx-player-control-wrap"><button id="quality">local</button></div>
          </div></div></div>
        </body></html>
        """);
        byte[] emptyPortal=Encoding.UTF8.GetBytes("<!doctype html><html><body style='background:#ff00fe'></body></html>");
        using var web=new BrowserController(Path.Combine(Output,"portal-profile"),root,Log);
        int portalLoads=0,navigations=0,denied=0,ready=0;
        CoreWebView2? player=null;
        uint pid=0;
        bool separate=true;
        void Intercept(CoreWebView2 host,bool account)
        {
            host.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            host.WebResourceRequested+=(_,e)=>{
                bool ok=e.ResourceContext==CoreWebView2WebResourceContext.Document && (account ?
                    (e.Request.Uri==LocalWindows.SignIn||e.Request.Uri==LocalWindows.Manage):e.Request.Uri==movie.SiteUri);
                var body=account?emptyPortal:html;
                if(ok && account)Interlocked.Increment(ref portalLoads);
                else if(ok)Interlocked.Increment(ref navigations);
                else Interlocked.Increment(ref denied);
                e.Response=host.Environment.CreateWebResourceResponse(new MemoryStream(ok?body:[]),ok?200:404,ok?"OK":"No","Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
            if(!account) { player=host;pid=host.BrowserProcessId; }
            else
            {
                separate &= host.BrowserProcessId==pid && !ReferenceEquals(host,player) && host.IsMuted &&
                    !host.Settings.AreHostObjectsAllowed && !host.Settings.IsPasswordAutosaveEnabled && !host.Settings.IsWebMessageEnabled;
                host.NavigationCompleted+=(_,e)=>{if(e.IsSuccess) Interlocked.Increment(ref ready);};
            }
        }
        web.InstallFixture=w=>Intercept(w,false);
        web.InstallAccountFixture=w=>Intercept(w,true);
        void Until(string label,Func<bool> done,int timeout=6500)
        {
            var end=Now+timeout;
            while(Now<end && !done()) Thread.Sleep(36);
            if(!done())throw new Exception($"Portal timed out: {label}; report {web.Info}; window={web.Showing}; state={web.WindowMessage}; requests={portalLoads}/{navigations}/{ready}");
            Check(true,label);
        }
        string Inspect(string s)=>web.InspectForTest(s).GetAwaiter().GetResult();
        void VerifyFrame(string name)
        {
            VideoFrame? frame=null;
            var end=Now+3500;
            while(frame==null && Now<end) { frame=web.Take();if(frame==null)Thread.Sleep(55); }
            using(frame)
            {
                Check(frame!=null&&frame.Token==7&&frame.Format.FullHD,"FHD capture "+name);
                var bytes=frame!.Pixels;
                int active=0,privateChrome=0;
                for (int i=0;i<bytes.Length;i+=4)
                {
                    if (bytes[i]>240 && bytes[i+1]<15 && bytes[i+2]>240)privateChrome++;
                    if(Math.Max(Math.Max(bytes[i], bytes[i+1]), bytes[i+2])-Math.Min(Math.Min(bytes[i], bytes[i+1]),bytes[i+2])>54)active++;
                }
                Log($"Capture {name}: color={active}; magenta={privateChrome}; center={bytes[(540*1920+960)*4]:X2}/{bytes[(540*1920+960)*4+1]:X2}/{bytes[(540*1920+960)*4+2]:X2}; engine={web.Info.Engine} at {web.Info.Sample.Seconds:F2}s.");
                if(privateChrome>=540000 || active<=1200000)SaveImage(bytes,name+"-failed",1920,1080);
                Check(privateChrome<540000 && active>1200000,"only full video visible "+name);
                using var gpu=Device();
                gpu.Verify1080(bytes);
                SaveImage(bytes,name,1920,1080);
            }
        }
        web.OpenWindow(LocalWindow.SignIn);
        Until("login without playback",()=>ready==1&&web.Showing==LocalWindow.SignIn,30000);
        Check(navigations==0 && web.Take()==null && web.Info.Sample==default,"account controller never captured");
        web.CloseTestPopup(false);
        Until("login cancellation",()=>!web.WindowBusy);
        Check(!web.TakeRefresh(),"cancel did not force a reload");
        var plan=new PlaybackPlan(movie,7,3,new(1.25,Now,true),false,true,.66f,16,1,true,DisplayFormat.Fhd);
        web.Submit(plan);
        Until("full-HD site playback",()=>web.Info.Sample.Advancing&&web.Info.FrameAt>0,16000);
        Check(web.Info.SourceWidth==480&&web.Info.SourceHeight==270,"reports true low-res source");
        Check(Inspect("[innerWidth,innerHeight,document.querySelector('[data-xc-film]').id,getComputedStyle(document.querySelector('.bpx-player-control-wrap')).visibility]")==
            "[1920,1080,\"film\",\"hidden\"]","fullscreen film, not decoy");
        double first=web.Info.Sample.Seconds;
        web.OpenWindow(LocalWindow.SignIn);
        Until("isolated concurrent login",()=>ready==2&&web.Info.Sample.Seconds-first>.55,12000);
        VerifyFrame("portal-concurrent");
        Check(separate && portalLoads==2 && navigations==1,"distinct controller, same process/profile and still one video");
        web.CloseTestPopup(true);
        Until("single local reload indication",()=>!web.WindowBusy);
        Check(web.TakeRefresh()&&!web.TakeRefresh(),"one-shot local completion");
        web.Submit(plan=plan with{Reload=2});
        Until("resume current timeline, not time zero",()=>navigations==2&&web.Info.Generation==2&&web.Info.Sample.Advancing &&
            Math.Abs(web.Info.Sample.Seconds-plan.Target.Position(web.Info.Sample.At))<.30);
        Log(FormattableString.Invariant($"Portal: after confirmation viewer t={web.Info.Sample.Seconds:F3}s vs room {plan.Target.Position(web.Info.Sample.At):F3}s; actual source {web.Info.SourceWidth}x{web.Info.SourceHeight}, viewport 1920x1080."));
        web.OpenWindow(LocalWindow.Quality);
        Until("interactive controls",()=>web.Showing==LocalWindow.Quality&&web.Info.Interactive);
        Check(Inspect("getComputedStyle(document.querySelector('.bpx-player-control-wrap')).visibility")=="\"visible\"","official controls restored");
        Inspect("document.querySelector('#film').currentTime=.3; true");
        var during=web.Info.FrameAt;
        Thread.Sleep(430);
        Check(web.Take()==null && web.Info.FrameAt==during,"no frames while interactive");
        web.CloseTestPopup(true);
        Until("quality return + realign",()=>!web.WindowBusy&&!web.Info.Interactive&&web.Info.FrameAt>during&&web.Info.Sample.Advancing &&
            Math.Abs(web.Info.Sample.Seconds-plan.Target.Position(web.Info.Sample.At))<.29);
        Check(!web.TakeRefresh()&&navigations==2,"quality changes retain same video/controller");
        VerifyFrame("portal-resume");
        web.Submit(plan=plan with{Play=false,Revision=4,Target=new(4.125,Now,false)});
        Until("pause before management",()=>web.Info.Sample.Revision==4&&Math.Abs(web.Info.Sample.Seconds-4.125)<.09);
        web.OpenWindow(LocalWindow.Manage);
        Until("local manage",()=>ready==3&&web.Showing==LocalWindow.Manage);
        web.CloseTestPopup(true);
        Until("manage close",()=>!web.WindowBusy);
        Check(web.TakeRefresh(),"manage confirmation");
        web.Submit(plan=plan with{Reload=3});
        Until("pause survives management refresh",()=>navigations==3&&web.Info.Generation==3&&!web.Info.Sample.Advancing&&Math.Abs(web.Info.Sample.Seconds-4.125)<.09);
        Inspect("(()=>{let n=document.createElement('div');n.className='bili-mini-login';n.style='position:fixed;inset:0;background:#ff00fe;';document.body.appendChild(n);return true})()");
        Until("block account overlay",()=>!web.Info.Sample.Ready&&web.Info.Message.Contains("登录"));
        Thread.Sleep(390);
        Check(web.Info.Audio==0 && web.Take()==null,"consent overlay never captured, output silent");
        Inspect("document.querySelector('.bili-mini-login').remove();true");
        Until("resume from overlay",()=>web.Info.Sample.Ready && Math.Abs(web.Info.Sample.Seconds-4.125)<.09);
        web.OpenWindow(LocalWindow.Quality);
        Until("reopen local quality UI",()=>web.Showing==LocalWindow.Quality);
        web.Submit(null);
        Until("stop closes interactive player",()=>!web.WindowBusy && web.Info==PlayerReport.Idle);
        web.Dispose();
        Check(!web.Alive&&separate,"local lifecycle clean shutdown");
        Log($"Portal: independent official/local controller PASS, {portalLoads} blank simulated account pages, {navigations} test players, {denied} other requests blocked. No account actions, credential/network or live media used.");
    }
}
