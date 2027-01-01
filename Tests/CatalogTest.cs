using System;
using System.Net.Http;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    private sealed class ListingStub : HttpMessageHandler
    {
        public int Hits;
        public Uri? Address;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            Hits++;
            Address=request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Example)});
        }
    }
    private const string Example="""
        {"code":0,"data":{"bvid":"BV1UW411J74N","duration":209,"videos":2,"title":"独立测试\u0000\n项目\u202e","pages":[
        {"page":1,"part":"主片","duration":200},{"page":2,"part":"花絮","duration":9}]}}
        """;
    static void CatalogTest()
    {
        var detail=VideoCatalog.Parse(probe.Id,Encoding.UTF8.GetBytes(Example));
        var p2=probe with {Part=2};
        Check(detail!=null&&detail.Describe(probe).Seconds==200&&detail.Describe(p2).Seconds==9,"part duration");
        Check(detail!.Describe(p2).Short(40)=="独立测试项目 · 花絮" && detail.Describe(p2).Short(5)=="独立…","clean title and Unicode clipping");
        Check(VideoCatalog.Parse(probe.Id,"[]"u8.ToArray())==null &&
              VideoCatalog.Parse(probe.Id,"{bad"u8.ToArray())==null &&
              VideoCatalog.Parse(probe.Id,new byte[600000])==null &&
              VideoCatalog.Parse(movie.Id,Encoding.UTF8.GetBytes(Example))==null, "bad response fallback");
        var handler=new ListingStub();
        using var catalog=new VideoCatalog(handler);
        PlayItem[] entries=[new(probe,1),new(p2,2),new(movie,3)];
        catalog.Pump(entries,0);
        catalog.Pump(entries,1);
        Check(handler.Hits==1&&handler.Address?.AbsoluteUri=="https://api.bilibili.com/x/web-interface/view?bvid="+probe.Id&&catalog.Find(p2).Seconds==9,"canonical host and one query for two parts");
        for(int i=2;i<2500;i++)catalog.Pump(entries,i);
        Check(handler.Hits==1,"throttle");
        catalog.Pump(entries,2500);catalog.Pump(entries,2501);catalog.Pump(entries,5001);
        Check(handler.Hits==2&&!catalog.Find(movie).Known,"mismatched metadata cannot rename another BV");
        Log("Queue display metadata: strict matching, single-flight, per-part names/durations, controls removed and failure-to-BV fallback OK.");
    }
    static void CheckPublicListing()
    {
        // Optional online metadata only. VideoCatalog has no media endpoint or cookie store.
        using var catalog=new VideoCatalog();
        var start=Now;
        while(Now-start<9000&&!catalog.Find(probe).Known)
        {
            catalog.Pump([new(probe,1)],Now);Thread.Sleep(75);
        }
        var info=catalog.Find(probe);
        Check(info.Known&&info.PartCount==1&&info.Seconds==209,"public view metadata");
        Log($"Bilibili official public view endpoint -> {probe}, {info.Short(110)}, {info.Seconds}s, {info.PartCount} part; no media requests.");
    }
}