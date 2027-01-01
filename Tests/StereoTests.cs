using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static readonly Vector3 chair=new(0,1.5f,4.5f);
    static StereoMix Pan(Vector3 ears, Vector3 right, bool mirror=false,float width=1) => StereoMix.Place(stage,ears,right,mirror,width);
    static void StereoGeometry()
    {
        var right=Vector3.UnitX;
        var center=Pan(chair,right);
        Check(center.Enabled && center.LL>center.LR && center.RR>center.RL && Math.Abs(center.Pan)<.00001,"symmetric front speakers");
        Check(Pan(chair with{X=6},right).Pan<-.43 && Pan(chair with{X=-6},right).Pan>.43,"avatar passes either edge");
        Check(Pan(chair,Vector3.UnitZ).Pan<-.6 && Pan(chair,-Vector3.UnitZ).Pan>.6,"turning view moves soundscape");
        var reverse=Pan(chair,-right);
        var back=Pan(chair with{Z=-4.5f},-right);
        Check(reverse.LL<reverse.LR && reverse.HighHz<center.HighHz && reverse.Left<center.Left,"behind head reversal");
        Check(back.LL>back.LR && back.HighHz<10000 && back.Left<center.Left,"back face softer, readable UVs");
        var mirror=Pan(chair,right,true);
        Check(mirror.LL==center.RL && mirror.LR==center.RR && mirror.RL==center.LL && mirror.RR==center.LR,"mirror swaps the two input rows");
        Check(Pan(chair,right,false,0).LL==Pan(chair,right,false,0).RL,"coincident speakers");
        Check(Pan(chair with{Z=25},right).LL<center.LL,"perspective narrows width");
        Check(Pan(chair,Vector3.Zero)==StereoMix.Dry && Pan(new(float.NaN,0,0),right)==StereoMix.Dry,"bad geometry fallback");
        Check(StereoMix.ViewRight(0,0,MathF.PI).X>.99f && StereoMix.ViewRight(float.NaN,0,0).X<-.99f,"avatar heading fallback");
        var rng=new Random(769);
        for(int i=0;i<1500;i++)
        {
            float R(float k)=>(float)(rng.NextDouble()*2-1)*k;
            float yaw=R(MathF.PI);
            var forward=new Vector3(MathF.Sin(yaw),0,MathF.Cos(yaw));
            var view=Matrix4x4.CreateLookAt(chair,chair+forward,Vector3.UnitY);
            var r=StereoMix.ViewRight(view.M11,view.M31,0);
            Check(Vector3.Dot(forward,Vector3.Cross(Vector3.UnitY,r))>.9999,"camera right axis");
            var m=Pan(new(R(40),R(8),R(40)),r,i%2==1,R(2));
            Check(m.Enabled && m.Left is >=0 and <=1.00001f && m.Right is >=0 and <=1.00001f &&
                Math.Abs(m.Pan)<=1 && m.HighHz is >=3800 and <=21000 && m.LL>=0 && m.LR>=0 && m.RL>=0 && m.RR>=0,
                "matrix peak bound + finite at every orientation");
        }
        Log("Stereo: 1,500 independent camera/position checks. Screen front, behind TV, behind listener, mirror, near, far, width and mono bounds OK.");
    }

    static void StereoTest()
    {
        var root=AppContext.BaseDirectory;
        byte[] Page(string file)
        {
            string data=Convert.ToBase64String(File.ReadAllBytes(Path.Combine(root,file)));
            return Encoding.UTF8.GetBytes("""
            <!doctype html><html><head></head><body><div id="shinonome"><video muted preload="auto"></video></div>
            <script>
            const film=document.querySelector("video");
            film.ontimeupdate=()=>{if(film.currentTime>3.2)film.currentTime=.3};
            // Observe the production stereo bus just before the destination.
            // This test WebView alone is muted at process level; the physical sink also has zero gain.
            const Base=window.AudioContext;
            window.AudioContext=class extends Base {
              constructor(opt) {
                super(opt);
                this.zero=this.createGain();this.zero.gain.value=0;this.zero.connect(super.destination);
                this.bus=this.createGain();this.bus.connect(this.zero);
                const split=this.createChannelSplitter(2); this.bus.connect(split);
                const meter=[0,1].map(i=>{const n=this.createAnalyser();n.fftSize=4096;split.connect(n,i);n.connect(this.zero);return n});
                const buf=new Float32Array(4096);
                const rms=n=>{n.getFloatTimeDomainData(buf);return Math.sqrt(buf.reduce((t,x)=>t+x*x,0)/buf.length)};
                window.levels=()=>[rms(meter[0]),rms(meter[1]),this.zero.gain.value];
              }
              get destination(){return this.bus}
            };
            film.src="data:video/mp4;base64,
            """.TrimEnd()+data+"\";</script></body></html>");
        }
        var mono=Page("noise.mp4");
        var leftOnly=Page("noise-left.mp4");
        using var player=new BrowserController(Path.Combine(Output,"stereo-profile"),root,Log){SilentTest=true};
        int requests=0;
        player.InstallFixture=host=>
        {
            host.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            host.WebResourceRequested+=(_,e)=>{
                var accepted=e.Request.Uri==movie.PlayerUri || e.Request.Uri==Clip(1).PlayerUri;
                var page=e.Request.Uri==movie.PlayerUri?mono:leftOnly;
                if(accepted) Interlocked.Increment(ref requests);
                e.Response=host.Environment.CreateWebResourceResponse(new MemoryStream(accepted?page:[]),accepted?200:404,accepted?"OK":"No","Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
        };
        (double L,double R) Sample(string caseName,StereoMix mix,float gain=.72f,bool stereo=false)
        {
            var t=stereo?2:1;
            var v=stereo?Clip(1):movie;
            long before=Now;
            player.Submit(new(v,t,1,default,true,true,gain,12,0,Stereo:mix));
            long deadline=Now+16500;
            bool Arrived()=>player.Info.Sample.Token==t && player.Info.Sample.At>before+80 && player.Info.Sample.Advancing &&
                player.Info.Spatial==mix.Enabled && Math.Abs(player.Info.Audio-gain)<.001;
            while(Now<deadline && !Arrived())Thread.Sleep(35);
            if(!Arrived())Log("Stereo state: "+player.Info.ToString());
            Check(Arrived(),"stereo state "+caseName);
            Thread.Sleep(280);
            double[] l=new double[5],r=new double[5];
            for(int i=0;i<l.Length;i++)
            {
                string json=player.InspectForTest("window.levels()").GetAwaiter().GetResult();
                var sample=JsonSerializer.Deserialize<double[]>(json)!;
                Check(sample!=null && sample.Length==3 && sample[2]==0,"muted physical destination "+caseName);
                l[i]=sample![0];r[i]=sample[1];
                Thread.Sleep(43);
            }
            Array.Sort(l);Array.Sort(r);
            Log(FormattableString.Invariant($"Stereo {caseName,-22} | measured RMS L={l[2]:F6} R={r[2]:F6} | pan={mix.Pan,+6:F3} | lowpass={mix.HighHz:F0} Hz | master={gain:F2}"));
            return (l[2],r[2]);
        }
        var c=Pan(chair,Vector3.UnitX);
        var front=Sample("mono / facing TV",c);
        Check(front.L>.002 && Math.Abs(front.R/front.L-1)<.07,"mono upmixed equally");
        var onLeft=Sample("mono / TV on left",Pan(chair,Vector3.UnitZ));
        var onRight=Sample("mono / TV on right",Pan(chair,-Vector3.UnitZ));
        Check(onLeft.L>onLeft.R*3 && onRight.R>onRight.L*3,"turning the view across the TV");
        var close=Sample("mono / near right end",Pan(chair with{ X=6 },Vector3.UnitX));
        Check(close.L>close.R*2,"sound reaches from avatar's left");
        var rear=Sample("mono / behind TV",Pan(chair with{ Z=-4.5f },-Vector3.UnitX));
        Check(rear.L>.001 && rear.L<front.L*.86 && Math.Abs(rear.R/rear.L-1)<.1,"back lobe reduced with high roll-off");
        var muted=Sample("mono / muted",c,0);
        Check(muted.L<.000001 && muted.R<.000001,"mute all wet paths");
        var l=Sample("L-only / facing TV",c,stereo:true);
        var r=Sample("L-only / turned around",Pan(chair,-Vector3.UnitX),stereo:true);
        Check(l.L>l.R*1.6 && r.R>r.L*1.6,"stereo content: L-only track changes ears when camera reversed");
        var mirror=Sample("L-only / mirrored TV",Pan(chair,Vector3.UnitX,true),stereo:true);
        Check(mirror.R>mirror.L*1.6,"mirror speaker assignment");
        var dry=Sample("L-only / dry original",StereoMix.Dry,stereo:true);
        Check(dry.L>.002&&dry.R<.00005,"dry stereo true bypass");
        var again=Sample("L-only / re-enable",c,stereo:true);
        Check(again.L>again.R*1.6 && requests==2,"restore stereo without navigation");
        Log("Stereo metering PASS: real Web Audio L/R analysers; generated mono and left-only noise; silent output, no external media.");
    }
}
