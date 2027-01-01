using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Player;
internal static partial class Program
{
    // Optional second public shell check. Clean isolated test directory. Only the approved
    // document and static JS/CSS. Never reads inline page state, media addresses, or accounts.
    static void SiteShell()
    {
        using var browser=new BrowserController(Path.Combine(Output,"site-profile"),AppContext.BaseDirectory,Log){SilentTest=true};
        var finished=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int docs=0,assets=0,denied=0;
        browser.InstallFixture=web=>
        {
            web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested+=(_,e)=>
            {
                if(e.ResourceContext==CoreWebView2WebResourceContext.Document && probe.AllowsPlayer(e.Request.Uri,true)){docs++;return;}
                var u=new Uri(e.Request.Uri);
                if(u.Scheme=="https" && u.IdnHost.EndsWith(".hdslb.com",StringComparison.Ordinal) &&
                    (e.ResourceContext is CoreWebView2WebResourceContext.Script or CoreWebView2WebResourceContext.Stylesheet) &&
                    u.AbsolutePath.StartsWith("/bfs/static/",StringComparison.Ordinal) &&
                    (u.AbsolutePath.EndsWith(".css")||u.AbsolutePath.EndsWith(".js")))
                {assets++;return;}
                denied++;
                e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(),403,"No media","Cache-Control: no-store");
            };
            web.NavigationCompleted+=async (_,e)=>{
                try
                {
                    if(!e.IsSuccess)throw new Exception(e.WebErrorStatus.ToString());
                    await Task.Delay(2200);
                    var json=await web.ExecuteScriptAsync("""
                    (()=>{let box=e=>{if(!e)return null;let r=e.getBoundingClientRect();return [r.left,r.top,r.width,r.height]};
                      const stage=document.querySelector("[data-xc-stage]");
                      return {host:location.host,player:!!document.querySelector("#bilibili-player"),
                       wrap:!!document.querySelector("#playerWrap"),surface:box(stage),
                       film:box(document.querySelector("[data-xc-film]")),video:box(document.querySelector("#bilibili-player video")),
                       quality:!!stage?.querySelector('[class*="quality"]'),bar:!!stage?.querySelector('.bpx-player-control-wrap'),
                       dm:[...stage?.querySelectorAll('[class*="danmaku"],[class*="-dm-"],[class*="sending"],[class*="switch"],[class*="dmcontrol"]')??[]].slice(0,35).map(n=>{
                         let s=getComputedStyle(n);
                         return [n.tagName,n.className?.toString().slice(0,62),n.parentElement?.className?.toString().slice(0,52),!!n.checked,box(n),s.position,s.visibility,s.zIndex,s.display,s.transform];
                       }),
                       body:document.body.childElementCount};
                    })()
                    """);
                    finished.TrySetResult(json);
                }catch(Exception ex){finished.TrySetException(ex);}
            };
        };
        browser.Submit(new(probe,1,1,default,true,false,0,10,0,true));
        var data=finished.Task.WaitAsync(TimeSpan.FromSeconds(38)).GetAwaiter().GetResult();
        Log($"Official site shell only; docs={docs}, static={assets}, denied={denied}, media allowed=0. "+data);
        using var doc=JsonDocument.Parse(data);
        var root=doc.RootElement;
        Check(root.GetProperty("host").GetString()=="www.bilibili.com"&&docs==1,"official site host");
        Check(root.GetProperty("player").GetBoolean()||root.GetProperty("wrap").GetBoolean(),"official page container");
        var surface=root.GetProperty("surface");
        Check(surface.ValueKind==JsonValueKind.Array&&surface[2].GetDouble()>=1279&&surface[3].GetDouble()>=719,"full-bleed website player");
        var film=root.GetProperty("film");
        Check(film.ValueKind==JsonValueKind.Array && Math.Abs(film[0].GetDouble())<1 && Math.Abs(film[1].GetDouble())<1 &&
            Math.Abs(1280-film[2].GetDouble())<1 && Math.Abs(720-film[3].GetDouble())<1,"full-bleed media, not just its container");
        bool rows=false,notSending=false,noCards=false;
        foreach(var layer in root.GetProperty("dm").EnumerateArray())
        {
            if(layer[1].GetString()=="bpx-player-row-dm-wrap")
                rows=layer[4][2].GetDouble()>=1279 && layer[4][3].GetDouble()>=719 && layer[6].GetString()=="visible";
            if(layer[1].GetString()=="bpx-player-sending-area")
                notSending=layer[8].GetString()=="none" && layer[6].GetString()=="hidden";
            if(layer[1].GetString()=="bpx-player-cmd-dm-wrap")noCards=layer[6].GetString()=="hidden";
        }
        Check(rows&&notSending&&noCards,"official comment layer fills screen, send UI and command cards excluded");

        // A second independent check on the actual public layout. Do not fetch a video
        // or comment stream. Bind a silent, local chart to the empty video and insert a
        // solid marker into the row layer. No screenshots, comment text or account data.
        var src=Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"fixture.mp4")));
        var ok=browser.InspectForTest("""
        (()=>{let v=document.querySelector('[data-xc-film]'),r=document.querySelector('.bpx-player-row-dm-wrap');
        if(!v||!r||v.tagName!=='VIDEO')return false;
        const marker=document.createElement('div');marker.className='bili-danmaku-x-dm';
        marker.style.cssText='position:absolute;left:12px;top:28px;width:450px;height:60px;background:#06e29e;opacity:1';
        r.appendChild(marker);v.muted=true;v.src='data:video/mp4;base64,
        """.TrimEnd()+src+"';v.load();return true})()").GetAwaiter().GetResult();
        Check(ok=="true","offline marker mounted in official layout");
        int markerPixels=0;
        var end=Now+7000;
        while(Now<end && markerPixels<16000)
        {
            using var frame=browser.Take();
            if(frame!=null)markerPixels=Green(frame.Pixels,frame.Format.Width);
            else System.Threading.Thread.Sleep(40);
        }
        Log($"Official site DOM + local silent chart, synthetic row pixels={markerPixels}, {browser.Info.Engine}; live media/comments allowed=0.");
        Check(browser.Info.SourceWidth==480 && markerPixels>=16000 && browser.Info.Danmaku,"official CSS permits a rendered local bullet");
        browser.OpenWindow(LocalWindow.Quality);
        var query="""
        (()=>{const r=document.querySelector('.bpx-player-dm-switch input.bui-danmaku-switch-input');
        if(!r)return false; const b=r.getBoundingClientRect();
        return getComputedStyle(r).visibility==='visible' && b.width>0 && b.height>0 && b.left>=0 &&
            b.right<=innerWidth+1 && b.top>=0 && b.bottom<=innerHeight+1})()
        """;
        bool inView=false;end=Now+5500;
        while(Now<end && !inView)
        {
            System.Threading.Thread.Sleep(100);
            if(browser.Showing==LocalWindow.Quality)inView=browser.InspectForTest(query).GetAwaiter().GetResult()=="true";
        }
        Check(inView && browser.Take()==null,"official switch in bounds in private window, no projection while interactive");
        browser.CloseTestPopup(true);
    }
}
