using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using XIVCinema.Core;
using XIVCinema.Player;

internal static partial class Program
{
    static readonly Video probe = new("BV1UW411J74N",1);
    static readonly SceneKey zone = new(1030, 1167, 2);
    static readonly ScreenPose pose = ScreenPose.Place(zone, new(-130.579f,7.16f,51), .72f,6.5f,4.5f,.5f,15);
    static readonly Member[] members = Enumerable.Range(1,8).Select(i=>new Member((ulong)i,"成员"+i,(uint)(1000 + i%3))).ToArray();
    static Party PartyOf(ulong me, int count=4, ulong host=1, long id=101, bool reverse=false)
    {
        var list = members.Take(count);
        return new(id,me,host,reverse ? list.Reverse() : list);
    }
    static Video Clip(int i) => new("BV"+i.ToString("D10",CultureInfo.InvariantCulture), (ushort)(i+1));
    static uint Stamp(long now) => unchecked((uint)(0xffffc000L + now));
    static string Send(CinemaRoom src,long now)
    {
        var text = src.Dequeue(now,Stamp(now));
        Check(text!=null,"a message is due");
        Check(Encoding.UTF8.GetByteCount("/p "+text)<=180,"limit");
        return text!;
    }
    static bool Deliver(string encoded, CinemaRoom dst, ulong who, long now)
    {
        return Wire.TryDecode(encoded,dst.Party,who,Stamp(now),out var packet) && dst.Receive(packet,who,now,Stamp(now));
    }
    static void Transfer(CinemaRoom a,CinemaRoom b,long now,int delay=185)
        => Check(Deliver(Send(a,now),b,a.Party.Self,now+delay),"transfer "+a.Party.Self+" -> "+b.Party.Self);
    static partial void CoreTests()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        foreach (var s in new[]{"BV1UW411J74N"," bv1UW411J74N ","https://www.bilibili.com/video/BV1UW411J74N?share_source=abc",
            "bilibili.com/video/BV1UW411J74N/",probe.PlayerUri,"https://m.bilibili.com/video/BV1UW411J74N"})
            Check(Video.TryParse(s, out var p) && p==probe && p.AllowsNavigation(probe.PlayerUri),"target parsed");
        foreach (var s in new[]{"BV1UW411J74N P2","BV1UW411J74N:2","BV1UW411J74N?p=2","https://www.bilibili.com/video/BV1UW411J74N/?p=2&t=70",
            "https://player.bilibili.com/player.html?bvid=BV1UW411J74N&p=2"})
            Check(Video.TryParse(s,out var p) && p.Id==probe.Id && p.Part==2 && p.PlayerUri.Contains("&p=2&"),"part parsed");
        foreach (var s in new[]{"", " ", "BV", "BV12345678901","BV🛰12345678","BV1UW411J74N P0","BV1UW411J74N?p=-1","BV1UW411J74N?p=2&p=4",
            "https://www.bilibili.com.evil.test/video/BV1UW411J74N","https://bilibili.com@example.test/video/BV1UW411J74N",
            "https://example.test@bilibili.com/video/BV1UW411J74N","https://evil.test/?bvid=BV1UW411J74N","file:///BV1UW411J74N","javascript:alert(1)",
            "https://b23.tv/invalid", "BV1UW411J74N\n/p text","/p [c]P https://example.test","BV1UW411J74N P1000",new string('a',1400)})
            Check(!Video.TryParse(s, out _),"reject "+s[..Math.Min(52,s.Length)]);
        Check(!probe.AllowsNavigation("https://www.bilibili.com/") && !probe.AllowsNavigation(probe.PlayerUri+"&cid=2"),"navigation allowlist");
        Log("Bilibili input: BV1UW411J74N, multi-P, canonical official player URL, 19 invalid inputs rejected");

        var a = new Party(100,1,1,[new(1,"小星",10),new(2,"小星",11)]);
        Check(a.Resolve("小星",0)==0 && a.Resolve("小星",11)==2 && a.Resolve("星",11)==0,"same-name/world");
        var b = PartyOf(3,4,1,101,true);
        Check(b.Stamp==PartyOf(1).Stamp && b.ResolvePlain("\uE030  成员3")==3 && b.ResolvePlain("成员3附加文本")==0,"canonical roster");
        var p8=PartyOf(1,8);
        var queue = new List<PlayItem>{new(probe,1)};
        for(int i=1;i<8;i++) queue.Add(new(new Video("BVzZ901azD3N",(ushort)(992+i)),(ulong)(i+1)));
        var packet=new Packet(Op.State,p8.Stamp,123,65535,Stamp(13000),
            new(pose,55,RunState.Playing,246250,15,queue.ToArray()));
        var full = Wire.Encode(packet,p8);
        Check(full.Length+3==180 && Wire.TryDecode(full,PartyOf(6,8,1,101,true),1,Stamp(13330),out _),"full frame fits chat");
        Check(Wire.TryDecode(full,p8,1,Stamp(13922),out var reader) && reader.State!.Playlist.SequenceEqual(queue),"all 8 titles + owners");
        var decoded = reader.State!;
        Check(Vector3.Distance(decoded.Screen.Center,pose.Center) < .009 && decoded.Screen.Scene == pose.Scene &&
              Math.Abs(decoded.Screen.Yaw-pose.Yaw)<.00006 && decoded.Screen.Width==pose.Width,"pose precision");
        Check(!Wire.TryDecode(full,p8,2,Stamp(13922),out _),"non-leader state");
        Check(!Wire.TryDecode(full,p8,9,Stamp(13922),out _),"outside member");
        Check(!Wire.TryDecode(full,PartyOf(1,8,1,910),1,Stamp(13922),out _),"wrong party");
        Check(!Wire.TryDecode(full,p8,1,Stamp(50000),out _),"expired");
        Check(!Wire.TryDecode(full,p8,1,Stamp(100),out _),"future");
        Check(Wire.Age(34,uint.MaxValue-9)==44 && Wire.Newer(1,65535) && !Wire.Newer(3,4),"clock and seq rollover");
        for(int i=0;i<full.Length;i++)
        {
            var bytes=full.ToCharArray();
            bytes[i]=bytes[i]=='B'?'A':'B';
            Check(!Wire.TryDecode(new string(bytes),p8,1,Stamp(13101),out _),"corruption "+i);
            Check(!Wire.TryDecode(full[..i],p8,1,Stamp(13101),out _),"truncation "+i);
        }
        var rnd=new Random(1407);
        for(int i=0;i<2000;i++)
        {
            var t=new byte[rnd.Next(0,155)];rnd.NextBytes(t);
            var fake=Wire.Prefix+Convert.ToBase64String(t).TrimEnd('=').Replace('/','_').Replace('+','-');
            Check(!Wire.TryDecode(fake,p8,1,Stamp(13922),out _),"random noise");
        }
        Log($"Wire: UTF-8 line={full.Length+3}/180 for 8 videos, 8 owners, votes/scene/time. Mutations, truncations, wrong sender/party and 2,000 malformed messages rejected.");
        var server = new ServerClock();
        var ts = server.Sample(1000,1800000000,1800000000980);
        var ts2 = server.Sample(1030,1800000001,1800000001010);
        Check(Wire.Age(ts2,ts) is >=25 and <=50,"game time boundary");
        var ts3=server.Sample(1050,1800000001,1900000001010);
        Check(Wire.Age(ts3,ts2)==20,"wall clock jump immune");
        TestRoom();
        TestParties();
        TestPriority();
        TestLightAndAudio();
        TestMesh();
        CultureInfo.CurrentCulture = previous;
    }

    static void TestRoom()
    {
        long t=50000;
        var h=new CinemaRoom(PartyOf(1));
        var viewer=new CinemaRoom(PartyOf(2,reverse:true));
        var guest=new CinemaRoom(PartyOf(3));
        var no=new CinemaRoom(PartyOf(4));
        Check(h.Place(pose) && h.Request(probe,t),"solo play");
        Check(h.Dequeue(t,Stamp(t))==null,"no publishing in local mode");
        Check(h.Join(pose,t)&&viewer.Join(null,t)&&guest.Join(null,t),"consent");
        var opened=Send(h,t);
        Check(!Deliver(opened,no,1,t+80)&&!no.HasVideo,"nonparticipant ignores");
        Check(Deliver(opened,viewer,1,t+80)&&Deliver(opened,guest,1,t+80),"joined");
        Check(!Deliver(opened,viewer,1,t+90),"no echo/replay");
        Check(viewer.Current?.Video == probe && viewer.Status==RunState.Loading,"loading state");
        Check(!viewer.Place(pose) && !viewer.Advance() && !viewer.Seek(3,t) && !viewer.ClearWaiting(),"authority");
        Check(viewer.Request(Clip(2),t+500),"viewer add");
        Check(viewer.Playlist.Count==1,"no speculative insert");
        var add=Send(viewer,t+700);
        Check(Deliver(add,h,2,t+850)&&!Deliver(add,h,2,t+900),"duplicate request idempotence");
        h.Observe(new(h.Token,h.Revision,t+2200,12.25,209,true,true,false));
        Check(h.Dequeue(t+3499,Stamp(t+3499))==null,"cooldown not bypassed");
        t+=3500;
        var s=Send(h,t);
        Check(Deliver(s,viewer,1,t+260) && Deliver(s,guest,1,t+270),"snapshot coalescing");
        Check(viewer.Playlist.Count==2&&viewer.Playlist[1].Requester==2 && viewer.Playlist[1].Video.Part==3,"queue owner+part");
        Check(Math.Abs(viewer.Clock.Position(t+260)-13.81)<.002,"clock transit");
        Check(h.TogglePause(t+700),"pause");
        t+=3500;Transfer(h,viewer,t);
        Check(!viewer.Clock.Running&&Math.Abs(viewer.Clock.Position(t+8200)-14.25)<.01,"pause stays paused");
        Check(h.Seek(71.25,t+800),"seek while paused");
        t+=3500;Transfer(h,viewer,t);
        Check(viewer.Status==RunState.Paused&&viewer.Clock.Position(t+800)==71.25,"paused seek");
        Check(h.TogglePause(t+700),"resume");
        h.Observe(new(h.Token,h.Revision,t+1400,71.9,209,true,true,false));
        t+=3500; var playing=Send(h,t);
        Check(Deliver(playing,viewer,1,t+215)&&Deliver(playing,guest,1,t+215),"resume sync");
        Check(viewer.Status==RunState.Playing&&Math.Abs(viewer.Clock.Position(t+250)-74.25)<.001,"advances");
        var oldTrack=h.Track;
        Check(h.Vote(t+500) && !h.Vote(t+510),"one vote");
        Check(viewer.Vote(t+550),"client vote");
        var v=Send(viewer,t+550);
        Check(Deliver(v,h,2,t+650)&&!Deliver(v,h,2,t+700),"vote deduplicated");
        Check(h.Track==oldTrack&&h.VoteCount==2&&h.Party.Needed==3,"exactly half is not majority");
        Check(guest.Vote(t+700),"third vote");
        Transfer(guest,h,t+750);
        Check(h.Current?.Video==Clip(2)&&h.VoteCount==0,"majority auto advance");
        Check(!Deliver(v,h,2,t+2110),"old vote");
        t+=3500;Transfer(h,viewer,t);
        Check(viewer.Track!=oldTrack&&viewer.Current?.Video==Clip(2)&&viewer.VoteCount==0,"vote outcome broadcast");
        h.Request(Clip(3),t);h.Request(Clip(4),t);h.Request(Clip(5),t);
        Check(h.Remove(2) && !viewer.Remove(1),"remove authority");
        t+=3500;Transfer(h,viewer,t);
        Check(viewer.Playlist.SequenceEqual(h.Playlist)&&viewer.Playlist.Count==3,"remove sync");
        Check(h.ClearWaiting(),"clear");
        t+=3500; var lost=Send(h,t);
        Check(viewer.Playlist.Count>h.Playlist.Count,"dropped packet");
        t+=CinemaRoom.QuietPeriod; Transfer(h,viewer,t);
        Check(viewer.Playlist.Count==1 && !Deliver(lost,viewer,1,t+300),"heartbeat repair");
        var late=new CinemaRoom(PartyOf(4));
        Check(late.Join(null,t+4000),"late viewer joins");Transfer(late,h,t+4010);
        t+=4600; Transfer(h,late,t);
        Check(late.Current==h.Current && late.Screen!=null,"late join snapshot");
        var old = new PlaybackSample(h.Token,h.Revision,t+1000,209,209,true,false,true);
        h.Observe(old);
        Check(!h.HasVideo && h.Screen.HasValue,"ended keeps screen");
        h.Request(Clip(5),t+1300);
        h.Observe(old);
        Check(h.Current?.Video==Clip(5),"stale end ignored");
        t+=3500; Transfer(h,viewer,t);
        viewer.Tick(t+CinemaRoom.Timeout+400);
        Check(!viewer.HasVideo&&viewer.Waiting&&viewer.Screen==null,"timeout mutes and removes");
        t+=CinemaRoom.Timeout+600; Transfer(h,viewer,t);
        Check(viewer.HasVideo&&viewer.Current==h.Current,"leader restored");
        h.Leave(true); t+=3500; Transfer(h,viewer,t);
        Check(!viewer.Shared&&viewer.Screen==null && !viewer.HasVideo,"close");
        Log("4-client simulation: manual opt-in, no solo chat, add/skip/3-of-4 majority, pause, seek, delayed arrival, rejoin, drop repair, local end and close OK.");
    }

    static void TestParties()
    {
        const long t=200000;
        for(int count=2;count<=8;count++)
        {
            var rooms=Enumerable.Range(1,count).Select(i=>new CinemaRoom(PartyOf((ulong)i,count,1,555,i%2==0))).ToArray();
            for(int i=0;i<count;i++) Check(rooms[i].Join(i==0?pose:null,t),"join "+count);
            var h=rooms[0];
            h.Request(probe,t);
            for(int n=1;n<=7;n++) Check(h.Request(Clip(n),t),"fill queue");
            Check(!h.Request(Clip(8),t),"queue bound");
            var state=Send(h,t);
            foreach(var client in rooms.Skip(1))
                Check(Deliver(state,client,1,t+100)&&client.Playlist.SequenceEqual(h.Playlist),"ordered roster");
            var goal=count/2+1;
            for(int j=0;j<goal;j++)
            {
                Check(rooms[j].Vote(t+900),"vote");
                if(j!=0) Transfer(rooms[j],h,t+1000);
                Check((h.Current!.Value.Video==probe)==(j<goal-1),"threshold");
            }
            var next=Send(h,t+4000);
            foreach(var client in rooms.Skip(1))
                Check(Deliver(next,client,1,t+4120)&&client.Current==h.Current,"consistent new track");
            foreach (var c in rooms) c.Reconcile(PartyOf(c.Party.Self,count,2,555),t+6100);
            var newHost=rooms[1];
            Check(newHost.Authority&&newHost.Shared&&newHost.HasVideo,"new leader adopted");
            var takeover=Send(newHost,t+6500);
            foreach (var c in rooms.Where(c=>c!=newHost))
                Check(Deliver(takeover,c,2,t+6575)&&c.Playlist.SequenceEqual(newHost.Playlist),"takeover");
            foreach (var c in rooms) c.Reconcile(PartyOf(c.Party.Self,count,2,556),t+7000);
            Check(rooms.All(c=>!c.Shared&&!c.HasVideo&&c.Pending==0),"no carry across new party");
        }
        var lead=new CinemaRoom(PartyOf(1));var peer=new CinemaRoom(PartyOf(2));
        lead.Join(pose,t);peer.Join(null,t);lead.Request(Clip(3),t);lead.Request(Clip(5),t);
        Transfer(lead,peer,t);
        lead.Vote(t);peer.Vote(t+450);Transfer(peer,lead,t+450);
        lead.Reconcile(PartyOf(1,3),t+800);
        Check(lead.Current?.Video==Clip(5),"membership recomputes threshold");
        var solo=new CinemaRoom(PartyOf(1,1,1,0));
        Check(!solo.Join(pose,t)&&solo.Dequeue(t,Stamp(t))==null,"no /p for solo");
        Log("All party sizes 2..8: 7 waiting items, strict majority, member leave, leader takeover, no old-party transport OK.");
    }

    static void TestLightAndAudio()
    {
        var facing=ScreenPose.Place(zone,Vector3.Zero,0,6,4,.5f,0);
        Check(facing.Valid && Vector3.Dot(facing.Normal,-Vector3.UnitZ)>.999 && facing.Center.Z==4,"fixed pose");
        Check(Math.Abs(facing.DistanceTo(facing.Center + facing.Right*3 + facing.Normal*2)-2)<1e-4,"edge distance");
        Check(Math.Abs(facing.DistanceTo(facing.Center + facing.Right*6 + facing.Normal*4)-5)<1e-4,"off-axis distance");
        Check(AudioFalloff.Level(2,3,25,.7f,false)==.7f && AudioFalloff.Level(2,3,25,.7f,true)==0 &&
              AudioFalloff.Level(25,3,25,.7f,false)==0 && AudioFalloff.Level(float.NaN,3,25,1,false)==0,"hard mute");
        float last=1;
        for(int i=0;i<=600;i++){var v=AudioFalloff.Level(i*.1f,3,25,1,false);Check(v<=last && v is >=0 and <=1,"monotonic audio");last=v;}
        Check(Adjustment.For(5,5.05,true)==new Adjustment(null,1) && Adjustment.For(5,6,true).Rate>1 &&
              Adjustment.For(5,4,true).Rate<1 && Adjustment.For(5,8,true).Seek==8 &&
              Adjustment.For(5,5.19,false).Seek==5.19,"speed + seek thresholds");
        Check(Emission.DayFactor(0,false,false)==1 && Emission.DayFactor(23*3600,false,false)==1 &&
              Emission.DayFactor(12*3600,false,true)==0 && Emission.DayFactor(12*3600,false,false)<.1f &&
              Emission.DayFactor(12*3600,true,false)>.6f,"night/day interior");
        byte[] pix=new byte[ScreenMesh.VideoBytes];
        Check(Emission.Sample(pix)==default, "black emits nothing");
        for(int i=0;i<pix.Length;i+=4)pix[i+(i/4%ScreenMesh.Width<640?2:0)]=255;
        var color=Emission.Sample(pix);
        Check(color.Left.X>.9f && color.Left.X>color.Right.X*3 && color.Right.Z>.9f && color.Right.Y==0 && color.Lower.X>.5f,"spatial radiance and BGRA");
        Check(Emission.Sample(pix,true).Right==color.Left,"UV flip changes light sampling");
        var rise=default(Emission).Smooth(color,.07f);
        Check(rise.Left.X>0 && rise.Left.X<.45 && rise.Smooth(default,.12f).Left.X<rise.Left.X,"anti flash");
        Check((Emission.Source(pose,2)-Emission.Source(pose,0)).Length()>.6f*pose.Width && Emission.Source(pose,1).Y<Emission.Source(pose,0).Y,"light layout follows transform");
        Log("Sound: 601 distance samples monotonic; 3m near, 25m silence; mute, local correction, Eorzea day/night, BGR-to-linear, 3 emission zones, anti-flash OK.");
    }

    static void TestMesh()
    {
        const string path="vfx/xivcinema/display_00000000000000000000000000000000.atex";
        var bytes=ScreenAvfx.Build(path);
        var root=AvfxBinaryWriter.ReadChunks(bytes).Single();
        var body=AvfxBinaryWriter.ReadChunks(root.Payload);
        int Get(List<AvfxBinaryWriter.ChunkEntry> list,string name)=>BinaryPrimitives.ReadInt32LittleEndian(list.Single(i=>i.Tag==name).Payload);
        Check(root.Tag=="AVFX" && Get(body,"MdCn")==1 && Get(body,"TxCn")==1 && Get(body,"DwLy")==3,"AVFX root");
        var particle=AvfxBinaryWriter.ReadChunks(body.Single(x=>x.Tag=="Ptcl").Payload);
        Check(Get(particle,"DsDt")==1&&Get(particle,"DsDw")==1&&Get(particle,"DsSp")==0&&Get(particle,"PrVT")==13&&Get(particle,"CulT")==0,"native Z-test, Z-write, double-sided mesh");
        var tc2=AvfxBinaryWriter.ReadChunks(particle.Single(x=>x.Tag=="TC2").Payload);
        Check(Get(tc2,"TxNo")==0 && Get(tc2,"bEna")==1,"texture slot");
        Check(Encoding.ASCII.GetString(body.Single(x=>x.Tag=="Tex").Payload)==path+"\0","dynamic material path");
        var mesh=ScreenMesh.Build();
        var model=AvfxBinaryWriter.ReadChunks(body.Single(x=>x.Tag=="Modl").Payload);
        var verts=model.Single(x=>x.Tag=="VDrw").Payload;
        var idx=model.Single(x=>x.Tag=="VIdx").Payload;
        Check(mesh.Vertices.Length==96 && mesh.Indices.Length==144 && verts.Length==96*36&&idx.Length==144*2,"complete indexed triangles");
        for(int i=0;i<mesh.Indices.Length;i++)
        {
            var k=BinaryPrimitives.ReadUInt16LittleEndian(idx.AsSpan(2*i));
            Check(k==mesh.Indices[i]&&k<mesh.Vertices.Length,"index bounds");
        }
        for(var i=0;i<mesh.Indices.Length;i+=3)
        {
            var a=mesh.Vertices[mesh.Indices[i]];var b=mesh.Vertices[mesh.Indices[i+1]];var c=mesh.Vertices[mesh.Indices[i+2]];
            Check(Vector3.Cross(b.Position-a.Position,c.Position-a.Position).LengthSquared()>1e-8f,"nondegenerate triangles");
        }
        Check(mesh.Vertices[0].Normal.Z>.999f && mesh.Vertices[40].Normal.Z<-.999f &&
            mesh.Vertices[0].Position.X==-mesh.Vertices[40].Position.X && mesh.Vertices[0].Uv.X==mesh.Vertices[40].Uv.X,"opposite readable faces");
        var transform=ScreenTransform.From(pose);
        Check(Math.Abs(Vector3.Distance(transform.Transform(mesh.Vertices[0].Position),transform.Transform(mesh.Vertices[1].Position))-pose.Width)<.0001,"scale in game units");
        File.WriteAllBytes(Path.Combine(Output,"screen-test.avfx"),bytes);
        using var idle=Splash.Create(false); SaveImage(idle.Pixels,"standby");
        Log($"Native asset: {bytes.Length} bytes, 96 vertices, 48 indexed triangles, front/back UV, panel thickness, depth test/write ON, HUD-free. AVFX tree read back OK.");
    }
}
