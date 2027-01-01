using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    private sealed class PrivateFixture : IDisposable
    {
        public readonly BrowserController Browser;
        public volatile int Pid;
        public volatile int AccountLoads;
        public readonly string Profile;
        public PrivateFixture(string id,bool child=false)
        {
            string root=AppContext.BaseDirectory;
            Profile=Path.Combine(Output,"exit-"+id);
            Browser=new BrowserController(Profile,root,msg=>{ if (!child) Log(msg); }){SilentTest=true};
            var media=Convert.ToBase64String(File.ReadAllBytes(Path.Combine(root,"fixture.mp4")));
            var html=Encoding.UTF8.GetBytes("<!doctype html><html><body><div id='shinonome'><video muted preload='auto' src='data:video/mp4;base64,"+
                media+"'></video></div></body></html>");
            void Install(CoreWebView2 view,bool account)
            {
                if(!account) Pid=checked((int)view.BrowserProcessId);
                view.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
                view.WebResourceRequested+=(_,e)=>
                {
                    bool doc=e.ResourceContext==CoreWebView2WebResourceContext.Document;
                    if(account&&doc)AccountLoads++;
                    e.Response=view.Environment.CreateWebResourceResponse(new MemoryStream(!account&&doc?html:[]),
                        doc?200:404,doc?"OK":"Missing","Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                };
            }
            Browser.InstallFixture=v=>Install(v,false);
            Browser.InstallAccountFixture=v=>Install(v,true);
        }
        public void Start(bool accountOnly=false)
        {
            if (accountOnly) Browser.OpenWindow(LocalWindow.SignIn);
            else Browser.Submit(new(movie,1,1,new(1,Now,false),true,true,.4f,24,0));
            WaitReady(()=>Pid!=0 && (accountOnly?AccountLoads>0:Browser.Info.Sample.Advancing),"private fixture started");
        }
        public void WaitReady(Func<bool> condition,string label)
        {
            var until=Now+30000;
            while(!condition()&&Browser.Alive&&Now<until)Thread.Sleep(20);
            Check(condition(),label+": "+Browser.Info.Message);
        }
        public void Dispose() => Browser.Dispose();
    }

    static void ExitChild()
    {
        // The parent waits on the exact handle it gets while this fixture
        // is alive. Exercise OS-owned cleanup by deliberately skipping Dispose.
        using var fixture=new PrivateFixture("detached",true);
        fixture.Start();
        Console.WriteLine(fixture.Pid+" "+fixture.Browser.ExitGuard);
        Console.Out.Flush();
        if(Console.ReadLine()=="exit") Environment.Exit(0);
        throw new Exception("parent disconnected");
    }

    static void ExitTests()
    {
        using var sibling=new PrivateFixture("independent");
        sibling.Start();
        using var unaffected=Process.GetProcessById(sibling.Pid);
        foreach (string kind in new[]{"video","sign-in","quality","account-only","blocked-STA","reopen"})
        {
            using var fixture=new PrivateFixture("player");
            fixture.Start(kind=="account-only");
            var player=fixture.Browser;
            if(kind=="sign-in")
            {
                player.OpenWindow(LocalWindow.SignIn);
                fixture.WaitReady(()=>fixture.AccountLoads>0&&player.HasLivePopup,"account popup open");
            }
            if(kind=="quality")
            {
                player.OpenWindow(LocalWindow.Quality);
                fixture.WaitReady(()=>player.Info.Interactive && player.HasLivePopup,"quality popup open");
            }
            Check(fixture.Pid!=sibling.Pid && !PrivateBrowser.SameFolder(fixture.Profile,sibling.Profile),"isolated browser folder and process");
            using var owned=Process.GetProcessById(fixture.Pid);
            Check(!owned.HasExited && player.ExitGuard,"exclusive browser assigned to private exit guard");
            if(kind=="blocked-STA")Check(player.StallForTest(),"simulated hung player entered");
            var sw=Stopwatch.StartNew();
            player.RequestStop();player.RequestStop();
            long signal=sw.ElapsedMilliseconds;
            Check(signal<500,"nonblocking lifecycle signal");
            Check(owned.WaitForExit(5000),"browser process actually exited: "+kind);
            long elapsed=sw.ElapsedMilliseconds;
            if(kind=="blocked-STA")Check(elapsed>=2100 && elapsed<3800,"guard retired hung WebView2 before STA resumed");
            player.Dispose();player.Dispose();
            Check(!player.Alive && !player.WindowBusy,"player thread and popup retired");
            Check(!unaffected.HasExited && sibling.Browser.Alive,"independent browser survived");
            Log($"Exit {kind}: private process ended in {elapsed}ms; signal {signal}ms, private job YES, other profile alive.");
        }
        var app=Environment.ProcessPath!;
        var settings=new ProcessStartInfo(app){CreateNoWindow=true,UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden,
            RedirectStandardInput=true,RedirectStandardOutput=true};
        if(Path.GetFileNameWithoutExtension(app).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            settings.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        settings.ArgumentList.Add("exit-child");settings.ArgumentList.Add(Output);
        using var child=Process.Start(settings)!;
        try
        {
            var message=child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult()!.Split(' ');
            Check(message.Length==2 && message[1]=="True","child has private guard");
            using var disposable=Process.GetProcessById(int.Parse(message[0]));
            Check(!disposable.HasExited && disposable.Id!=sibling.Pid,"child browser validated");
            child.StandardInput.WriteLine("exit");child.StandardInput.Flush();
            Check(child.WaitForExit(6000)&&child.ExitCode==0,"synthetic host ended without disposing player");
            Check(disposable.WaitForExit(6000)&&!unaffected.HasExited,"child WebView2 ended on parent exit and sibling still alive");
            Log("Exit without Dispose: synthetic host quit; its browser exited, separate browser survived.");
        }
        finally { child.StandardInput.Close(); }
        sibling.Dispose();
        Check(unaffected.WaitForExit(5000),"comparison browser exits only on own shutdown");
        for(int i=0;i<4;i++)
        {
            using var early=new PrivateFixture("init-"+i);
            early.Browser.OpenWindow(LocalWindow.Manage);
            Thread.Sleep(20*i);
            early.Browser.RequestStop();
            Check(SpinWait.SpinUntil(()=>!early.Browser.Alive,18000),"cancel during startup "+i);
        }
        Log("No game or normal Edge involved. Real WebView2, offline HTML/MP4, isolated throwaway profiles; no personal profile access.");
    }

    // Real paused HTML video allows measuring exact drift boundaries without
    // relying on wall clock frame scheduling or waiting 30s between packets.
    static void BoundaryPlayback()
    {
        using var c=new PrivateFixture("timing");
        var b=c.Browser;
        var h=new CinemaRoom(PartyOf(1,2));
        var v=new CinemaRoom(PartyOf(2,2));
        var gate=new ViewerAlignment();
        long sent=Now-400000;
        h.Join(pose,sent);v.Join(null,sent);h.Request(movie,sent);h.TogglePause(sent);
        int gen=0;
        void Update()
        {
            if(gate.Check(v,Now,b.Info,gen,b.WindowBusy))gen++;
            b.Submit(new(movie,v.Token,v.Revision,v.Clock,false,false,0,30,gen));
        }
        void Announce(double seconds)
        {
            sent+=30000;
            h.Seek(seconds,sent);
            // The leader's network ticks are synthetic, the viewer's clock
            // and its sample timestamps are the actual local monotonic time.
            var stamp=Stamp(sent+185);
            Check(Wire.TryDecode(Send(h,sent),v.Party,1,stamp,out var packet) &&
                v.Receive(packet,1,Now,stamp),"synthetic host -> live viewer");
            Update();
        }
        void PumpUntil(Func<bool> done,string what)
        {
            long deadline=Now+6500;
            while(!done() && Now<deadline && b.Alive) { Thread.Sleep(20); Update(); }
            Check(done(),what+"; "+gate.LastAction+" gen="+gen+" checks="+gate.Checks+" t="+b.Info.Sample.Seconds);
        }
        Announce(5.0);
        c.WaitReady(()=>b.Info.Sample.Ready && !b.Info.Sample.Advancing && Math.Abs(b.Info.Sample.Seconds-5)<.001,"paused calibration");
        int seeks=b.SeekCount;
        foreach(var target in new[]{4.0,5.999,6.0,4.001,5.0})
        {
            Announce(target);
            var start=Now;
            do {Thread.Sleep(25);Update();}while(Now-start<335);
            Check(gen==0 && b.NavigationCount==1 && b.SeekCount==seeks && b.Info.Rate==1 &&
                Math.Abs(b.Info.Sample.Seconds-5)<.001,"actual pause held at "+target);
            Log(FormattableString.Invariant($"WebView2 target={target:F3}s actual={b.Info.Sample.Seconds:F3}s; delta={gate.LastDelta:F3}s, rate=1, extra seeks={b.SeekCount-seeks}, refreshes={gen}."));
        }
        Announce(6.001);
        PumpUntil(()=>b.Info.Generation==1&&b.Info.Sample.Ready&&Math.Abs(b.Info.Sample.Seconds-6.001)<.002,"drift > 1s restored after reload");
        for(int i=0;i<25;i++){Thread.Sleep(20);Update();}
        Check(gen==1&&b.NavigationCount==2&&b.SeekCount==seeks+1&&gate.Checks==6,"one new navigation and one restore seek");
        Log(FormattableString.Invariant($"WebView2 target=6.001s, delta={gate.LastDelta:F3}s; refreshes={gen}, time after restoration={b.Info.Sample.Seconds:F3}s. No duplicate navigation."));
        Announce(4.501);
        PumpUntil(()=>b.Info.Generation==1 && Math.Abs(b.Info.Sample.Seconds-4.501)<.002,"second host seek in 12s handled in-page");
        Check(b.NavigationCount==2 && gen==1 && gate.Reacquired==1 && b.SeekCount==seeks+2,"quick 1.5s adjustment without reloading twice");
        Log(FormattableString.Invariant($"WebView2 cooldown: delta={gate.LastDelta:F3}s; refreshes={gen}, in-page restores={gate.Reacquired}, actual={b.Info.Sample.Seconds:F3}s."));
    }
}
