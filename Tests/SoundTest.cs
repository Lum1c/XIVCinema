using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    // Source -> analyser -> always-zero gain -> output. This never requires audible playback.
    // Attenuation is applied by the same browser controller and HTMLMediaElement used in the plugin.
    static void SoundTest()
    {
        var root=AppContext.BaseDirectory;
        string clip=Convert.ToBase64String(File.ReadAllBytes(Path.Combine(root,"noise.mp4")));
        byte[] html=Encoding.UTF8.GetBytes("""
            <!doctype html><html><head></head><body><div id="shinonome"><video id="meter" muted playsinline></video></div>
            <script>
            const video=document.getElementById("meter");
            const ctx=new AudioContext();
            const sink=ctx.createGain(); sink.gain.value=0;
            const meterNode=ctx.createAnalyser();meterNode.fftSize=4096;
            ctx.createMediaElementSource(video).connect(meterNode);
            meterNode.connect(sink);sink.connect(ctx.destination);
            const arr=new Float32Array(4096);
            window.measure=()=>{meterNode.getFloatTimeDomainData(arr);return {
              value:Math.sqrt(arr.reduce((a,x)=>a+x*x,0)/arr.length),
              muted:video.muted,volume:video.volume,context:ctx.state,output:sink.gain.value
            }};
            video.ontimeupdate=()=>{if(video.currentTime>3.5)video.currentTime=0.3};
            ctx.resume();video.src="data:video/mp4;base64,
            """.TrimEnd()+clip+"\";</script></body></html>");
        using var web=new BrowserController(Path.Combine(Output,"meter-profile"),root,Log);
        web.InstallFixture=host=>
        {
            host.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            host.WebResourceRequested+=(_,e)=>{
                var ok=e.Request.Uri==movie.PlayerUri;
                e.Response=host.Environment.CreateWebResourceResponse(new MemoryStream(ok?html:[]),ok?200:404,ok?"OK":"No","Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
        };
        double Take(string tag, float distance,bool mute=false)
        {
            var gain=AudioFalloff.Level(distance,3,25,.8f,mute);
            web.Submit(new(movie,1,1,default,true,true,gain,12,0));
            long deadline=Now+15000;
            while(Now<deadline&&(!web.Info.Sample.Advancing||Math.Abs(web.Info.Audio-gain)>.001))Thread.Sleep(40);
            Check(web.Info.Sample.Advancing&&Math.Abs(web.Info.Audio-gain)<.001,"gain received "+tag);
            Thread.Sleep(225);
            double[] rms=new double[5];
            for(int i=0;i<rms.Length;i++)
            {
                using var obj=JsonDocument.Parse(web.InspectForTest("window.measure()").GetAwaiter().GetResult());
                var data=obj.RootElement;
                Check(data.GetProperty("output").GetDouble()==0&&data.GetProperty("context").GetString()=="running","always silent sink");
                Check(data.GetProperty("muted").GetBoolean()==(gain==0)&&Math.Abs(data.GetProperty("volume").GetDouble()-gain)<.001,"DOM gain "+tag);
                rms[i]=data.GetProperty("value").GetDouble();
                Thread.Sleep(65);
            }
            Array.Sort(rms);
            Log(FormattableString.Invariant($"Sound {tag}: d={distance:F1} m, gain={gain:F3}, analyser median RMS={rms[2]:F6}, physical sink gain=0"));
            return rms[2];
        }
        var near=Take("near",2);
        var middle=Take("middle",14);
        var far=Take("beyond",28);
        var mute=Take("muted",2,true);
        var resume=Take("resume",2);
        Check(near>.002&&middle/near is >.37 and <.63,"half volume on actual samples");
        Check(far<.000001&&mute<.000001,"no distant/explicit mute signal");
        Check(resume/near is >.75 and <1.25,"audio restoration");
        Log("PASS sound metering: generated broadband test noise only; no signal sent to speakers.");
    }
}