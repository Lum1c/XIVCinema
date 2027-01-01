using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using CinemaVerification;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    private static readonly ScreenPose stage = new(zone, new(0,2.2f,0), 0, 6f);
    private static readonly Vector3 seat = new(3.35f,3.38f,7.75f);
    // Decode the actual AVFX vertex / index bytes, rather than drawing an unrelated test quad.
    static MeshVertex[] Decode(string path, bool flip=false)
    {
        var bytes=ScreenAvfx.Build(path,flip);
        var root=AvfxBinaryWriter.ReadChunks(bytes).Single();
        var body=AvfxBinaryWriter.ReadChunks(root.Payload);
        var model=AvfxBinaryWriter.ReadChunks(body.Single(x=>x.Tag=="Modl").Payload);
        var v=model.Single(x=>x.Tag=="VDrw").Payload;
        var ix=model.Single(x=>x.Tag=="VIdx").Payload;
        var result=new MeshVertex[ix.Length/2];
        float HalfAt(int offset)=>(float)BinaryPrimitives.ReadHalfLittleEndian(v.AsSpan(offset));
        for(int i=0; i<result.Length; i++)
        {
            int p=BinaryPrimitives.ReadUInt16LittleEndian(ix.AsSpan(i*2))*ScreenAvfx.VertexByteStride;
            Vector3 Sn(int offset)=>new((v[offset]-128)/127f,(v[offset+1]-128)/127f,(v[offset+2]-128)/127f);
            result[i]=new(new(HalfAt(p), HalfAt(p+2), HalfAt(p+4)),Sn(p+8),Sn(p+12),new(HalfAt(p+20),HalfAt(p+22)));
        }
        return result;
    }

    static byte[] Draw(Direct3D driver,MeshVertex[] vertices,Emission rgb,float energy,Vector3 eye,
        bool rev=true, int marker=0, bool markerFirst=false, bool scenery=true)
    {
        var data = Direct3D.Data();
        var view = Matrix4x4.CreateLookAt(eye,new Vector3(0,1.95f,0),Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(.70f,16f/9,.1f,100);
        if (rev) proj*=new Matrix4x4(1,0,0,0, 0,1,0,0, 0,0,-1,0, 0,0,1,1);
        var cam = view*proj;
        MemoryMarshal.Cast<Vector4,Matrix4x4>(data.AsSpan(0,4))[0]=cam;
        for(int i=0;i<3;i++)
        {
            var source=rgb.Describe(stage,i,energy,6.5f);
            data[4+i]=new(source.Position,source.Radius);
            data[7+i]=new(source.Color*source.Intensity,1);
        }
        data[10]=new(eye,1);
        int j=12;
        void Add(Vector3 pos, Vector3 normal,Vector2 uv,int surface)
        {
            data[j++]=new(pos,surface); data[j++]=new(normal,0); data[j++]=new(uv,0,0);
        }
        void Face(Vector3 a, Vector3 b,Vector3 c,Vector3 d,int surface)
        {
            var normal=Vector3.Normalize(Vector3.Cross(b-a,c-a));
            Add(a,normal,default,surface);Add(b,normal,default,surface);Add(c,normal,default,surface);
            Add(a,normal,default,surface);Add(c,normal,default,surface);Add(d,normal,default,surface);
        }
        void Marker()
        {
            if (marker==0) return;
            float z=marker==2 ? -1f : 1;
            Face(new(-.42f,.92f,z),new(.42f,.92f,z),new(.42f,2.91f,z),new(-.42f,2.91f,z),9);
        }
        if (markerFirst) Marker();
        var tx=ScreenTransform.From(stage);
        foreach (var v in vertices)
            Add(tx.Transform(v.Position),Vector3.Transform(v.Normal,stage.Rotation),v.Uv,0);
        if (scenery)
        {
            // Camera-independent test room. Draw it AFTER the screen so that Z-write is exercised.
            const float z=-1.44f;
            Face(new(-10,0,z),new(-10,0,14),new(10,0,14),new(10,0,z),1);
            Face(new(-10,0,z),new(10,0,z),new(10,10,z),new(-10,10,z),2);
            Face(new(-4.5f,0,z),new(-4.5f,8,z),new(-4.5f,8,12),new(-4.5f,0,12),3);
            Face(new(-4.5f,0,z+.04f),new(9,0,z+.04f),new(9,.14f,z+.04f),new(-4.5f,.14f,z+.04f),3);
            Face(new(-4.46f,0,z),new(-4.46f,.14f,z),new(-4.46f,.14f,9),new(-4.46f,0,9),3);
        }
        if (!markerFirst) Marker();
        return driver.Render(data,(j-12)/3,rev);
    }

    static Direct3D Device()
    {
        try { var result=new Direct3D(true); Log("Driver: D3D11 HARDWARE");return result; }
        catch(COMException ex) { Log("Hardware unavailable: "+ex.HResult+" -> WARP");return new Direct3D(false); }
    }

    static byte[] ProjectCapture(Direct3D gpu,VideoFrame frame,string name)
    {
        var mesh=Decode("vfx/xivcinema/display_00000000000000000000000000000000.atex");
        gpu.Upload(frame.Pixels);
        gpu.VerifyUpload(frame.Pixels);
        var radiance=Emission.Sample(frame.Pixels);
        var rendered=Draw(gpu,mesh,radiance,.85f*.85f,seat);
        SaveImage(rendered,name);
        return rendered;
    }

    static partial void GpuTests()
    {
        using var gpu=Device();
        const string path="vfx/xivcinema/display_1234567890abcdef1234567890abcdef.atex";
        var geometry=Decode(path);
        var flip=Decode(path,true);
        using var splash=Splash.Create(false);
        using(var artwork=new Artwork())
        {
            foreach (long token in new long[]{-1L,0L,3333L})
            {
                Check(System.Threading.SpinWait.SpinUntil(()=>artwork.TryGet(token,DisplayFormat.Fhd)!=null,4500),"Full HD artwork ready");
                var art=artwork.TryGet(token,DisplayFormat.Fhd)!;
                Check(art.Format==DisplayFormat.Fhd && art.Pixels.Length==1920*1080*4,"Full HD frame layout");
                gpu.Verify1080(art.Pixels);
                Check(Emission.Sample(art.Pixels).Left.Length()>0,"Full HD color extraction");
            }
            Log("Full HD: 3 actual 1944x1080 D3D11 atlas uploads, staging byte/trim comparisons + wrong-size rejection passed.");
        }
        gpu.Upload(splash.Pixels);
        gpu.VerifyUpload(splash.Pixels);
        var colors=Emission.Sample(splash.Pixels);
        var night=Draw(gpu,geometry,colors,.85f*.85f*Emission.DayFactor(0,false,false),seat);
        var noon=Draw(gpu,geometry,colors,.85f*.85f*Emission.DayFactor(43200,false,false),seat);
        var off=Draw(gpu,geometry,colors,0,seat);
        var black=Draw(gpu,geometry,default,1,seat);
        Check(black.AsSpan().SequenceEqual(off),"zero radiance exactly equals disabled lights");
        SaveImage(night,"night");SaveImage(off,"lights-off");
        int floor=0,wall=0,noonDelta=0,nightDelta=0;
        for (int i=0;i<night.Length;i+=4)
        {
            int diff = night[i]+night[i+1]+night[i+2]-off[i]-off[i+1]-off[i+2];
            int mid = noon[i]+noon[i+1]+noon[i+2]-off[i]-off[i+1]-off[i+2];
            nightDelta+=diff; noonDelta+=mid;
            if (diff<35) continue;
            int y=i/4/Direct3D.W;
            if (y>590) floor++;
            else if(y<300) wall++;
        }
        Log($"AVFX bytes -> DX11 offscreen room: {wall} lit pixels above y300; {floor} below y590; extra RGB night/day {nightDelta}/{noonDelta}");
        Check(floor>2000&&wall>2000&&nightDelta>noonDelta*3&&noonDelta>0,"light reaches wall and floor; day reduction");
        var front=new Vector3(0,1.95f,7f);
        var back=front with { Z=-7 };
        foreach (var reverse in new[]{false,true})
        {
            var reference=Draw(gpu,geometry,colors,0,front,reverse,scenery:false);
            var rear=Draw(gpu,geometry,colors,0,back,reverse,scenery:false);
            int diff=0;
            for(int i=0;i<reference.Length;i++) if (Math.Abs(reference[i]-rear[i])>1) diff++;
            Log($"Rear text orientation: {diff} components differ by >1/255 from front (reverse-Z={reverse})");
            Check(diff<reference.Length/1000,"front/back readable at same pose");
            foreach(var first in new[]{false,true})
            {
                var behind=Draw(gpu,geometry,colors,0,front,reverse,2,first,false);
                Check(reference.AsSpan().SequenceEqual(behind),"behind hidden");
                var near=Draw(gpu,geometry,colors,0,front,reverse,1,first,false);
                int count=0;
                for(int i=0;i<near.Length;i+=4)if(near[i+2]==255&&near[i+1]<10&&near[i]>175)count++;
                Check(count>12000,"near occludes");
                Log($"Z { (reverse?"GREATER_EQUAL":"LESS_EQUAL") } marker-{(first?"first":"last")}: foreground={count}px, background=0px");
            }
        }
        var pattern=new byte[ScreenMesh.VideoBytes];
        for(int j=0;j<pattern.Length;j+=4)
        {
            bool warm=j/4%1280<640;
            pattern[j]=(byte)(warm ? 18 : 252);pattern[j+1]=(byte)(warm?84:147);pattern[j+2]=(byte)(warm?255:20);pattern[j+3]=255;
        }
        gpu.Upload(pattern);gpu.VerifyUpload(pattern);
        var screen=Draw(gpu,geometry,Emission.Sample(pattern),.9f,seat);
        var reflected=Draw(gpu,flip,Emission.Sample(pattern,true),.9f,seat);
        SaveImage(screen,"two-colors");SaveImage(reflected,"two-colors-flipped");
        int a=0,b=0;
        for(int i=600*1280*4;i<screen.Length;i+=4)
        {
            if (screen[i]-reflected[i]>5&&screen[i+2]-reflected[i+2]<-5)a++;
            if (screen[i]-reflected[i]<-5&&screen[i+2]-reflected[i+2]>5)b++;
        }
        Log($"Floor samples exchanging red/blue bias after mirrored upload: {a}/{b}");
        Check(a>500&&b>500,"floor colors follow each side");
        gpu.Upload(splash.Pixels);gpu.VerifyUpload(splash.Pixels);
        Check(night.AsSpan().SequenceEqual(Draw(gpu,geometry,colors,.85f*.85f,seat)),"reusable material restored without artifacts");
        using var card = LightCard.Create();
        gpu.Upload(card.Pixels);gpu.VerifyUpload(card.Pixels);
        var test = Emission.Sample(card.Pixels);
        Check(test.Left.Z > test.Left.X*1.6f && test.Right.X>test.Right.Z*1.5f,"local color card drives two-sided light");
        SaveImage(Draw(gpu,geometry,test,0,seat),"card-off");
        SaveImage(Draw(gpu,geometry,test,.85f*.85f,seat),"card-on");
        SaveImage(card.Pixels,"light-card");
        Log("Real D3D11 texture upload + readback, same dynamic resource reused. Test scene shader only; not a running game.");
    }
}
