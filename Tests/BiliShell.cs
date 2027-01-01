using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Player;
internal static partial class Program
{
    // Optional explicit network check. Allow only the official top-level document, player JS and style.
    // All media, API playback requests, cookies from an existing profile, and analytics endpoints are excluded.
    static void ShellTest()
    {
        var root = AppContext.BaseDirectory;
        using var browser = new BrowserController(Path.Combine(Output,"shell-profile"),root,Log);
        var finished = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int documents=0, assets=0, denied=0;
        browser.InstallFixture = web =>
        {
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_,e) =>
            {
                var u=new Uri(e.Request.Uri);
                if (probe.AllowsNavigation(e.Request.Uri) && e.ResourceContext==CoreWebView2WebResourceContext.Document)
                { documents++;return; }
                if (u.Scheme=="https" && u.IdnHost.EndsWith(".hdslb.com",StringComparison.Ordinal) &&
                    u.AbsolutePath.StartsWith("/bfs/static/player/",StringComparison.Ordinal) &&
                    (e.ResourceContext is CoreWebView2WebResourceContext.Script or CoreWebView2WebResourceContext.Stylesheet) &&
                    (u.AbsolutePath.EndsWith(".js") || u.AbsolutePath.EndsWith(".css")))
                { assets++;return; }
                denied++;
                e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(),403,"Offline media","Cache-Control: no-store");
            };
            web.NavigationCompleted += async (_,e) =>
            {
                if(!e.IsSuccess) {finished.TrySetException(new Exception(e.WebErrorStatus.ToString()));return;}
                try
                {
                    await Task.Delay(1000);
                    var json=await web.ExecuteScriptAsync("""
                        (()=>{let rect=document.querySelector('#shinonome')?.getBoundingClientRect();
                        const p=window.player, names=['getCurrentTime','getDuration','pause','play','seek','setVolume','setMuted','setPlaybackRate','isPaused','currentTime','duration','volume','muted','playbackRate','paused'];
                        let node=document.querySelector("video,bwp-video"),tree=[];
                        while(node&&node.nodeType===1&&tree.length<12){let b=node.getBoundingClientRect();tree.push([node.tagName,String(node.className).slice(0,88),b.width,b.height]);node=node.parentElement;}
                        return {host:location.host,id:window.SEARCH_PARAM?.bvid,part:window.SEARCH_PARAM?.p,window:[window.innerWidth,window.innerHeight],surface:[rect?.width,rect?.height],
                          qualityUI:[...document.querySelectorAll('[class*="quality"]')].map(x=>x.className).slice(0,6),
                          dm:[...document.querySelectorAll('#shinonome [class*="danmaku"],#shinonome [class*="-dm-"]')].map(x=>[x.className?.toString().slice(0,65),getComputedStyle(x).visibility]).slice(0,20),
                          tree,controls:[...document.querySelectorAll('[class*="control"],[class*="toolbar"]')].map(x=>x.className).filter(x=>typeof x==="string").slice(0,6),
                          nano:typeof p,methods:names.filter(n=>p&&typeof p[n]!=='undefined'),mediaNode:document.querySelector('video,bwp-video')?.tagName??'pending'};
                        })()
                        """);
                    finished.TrySetResult(json);
                }
                catch(Exception ex){finished.TrySetException(ex);}
            };
        };
        browser.Submit(new(probe,1,1,default,true,false,0,10,0));
        var json=finished.Task.WaitAsync(TimeSpan.FromSeconds(42)).GetAwaiter().GetResult();
        Log("Official embed shell only (media denied): "+json);
        Log($"documents={documents} player-static={assets} blocked={denied} audio/video allowed=0");
        var e=JsonDocument.Parse(json).RootElement;
        Check(e.GetProperty("host").GetString()=="player.bilibili.com"&&e.GetProperty("id").GetString()==probe.Id &&
            e.GetProperty("part").GetInt32()==1,"BVID loaded into official player's query parser");
        Check(e.GetProperty("surface")[0].GetInt32()==1280 && e.GetProperty("surface")[1].GetInt32()==720,"official embedded surface is full-bleed");
        Check(e.GetProperty("nano").GetString()=="object","official player bootstrap");
        bool comments=false;
        foreach(var layer in e.GetProperty("dm").EnumerateArray())
            if(layer[0].GetString()=="bpx-player-row-dm-wrap" && layer[1].GetString()=="visible")comments=true;
        Check(probe.PlayerUri.Contains("&danmaku=1&") && comments,"official embed normal bullet layer");
    }
}
