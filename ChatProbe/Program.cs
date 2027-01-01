using System;
using System.Numerics;
using System.Linq;
using System.Text;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Lumina.Text.ReadOnly;
using XIVCinema.Core;
using XIVCinema.Game;

// Compile PartyChat.cs with the native submit method excluded. All sends go to an in-memory sink.
namespace XIVCinema {
    internal sealed class TestMessage(XivChatType channel,byte[] sender,string text) : IHandleableChatMessage
    {
        public XivChatType LogKind=>channel;
        public XivChatRelationKind SourceKind=>default;
        public XivChatRelationKind TargetKind=>default;
        public ReadOnlySeString OriginalSender=>new(sender);
        public ReadOnlySeString OriginalMessage=>new(Encoding.UTF8.GetBytes(text));
        public SeString Sender{get;set;}=new();
        public SeString Message{get;set;}=new();
        public bool SenderModified=>false;
        public bool MessageModified=>false;
        public int Timestamp=>0;
        public bool IsHandled{get;private set;}
        public void PreventOriginal()=>IsHandled=true;
    }
    internal sealed class MockGame
    {
        public bool IsFrameworkUnloading=>false;
        public bool IsLoggedIn=>true;
        public bool IsInFrameworkUpdateThread=>true;
        public event Action<IHandleableChatMessage>? ChatMessage;
        public bool Deliver(TestMessage m) {ChatMessage?.Invoke(m);return m.IsHandled;}
        public void Warning(Exception e,string s)=>Console.WriteLine(s+e);
        public void Warning(string s)=>Console.WriteLine(s);
        public bool HideProtocol=true;
    }
    internal sealed class XIVCinemaPlugin
    {
        public static readonly MockGame Log=new(),Framework=new(),ClientState=new(),ChatGui=new();
        public readonly MockGame Config=new();
        public CinemaRoom? Room;
        public readonly object Gate=new();
        public bool Disposed=>false;
        public bool PartyReady=>true;
        public uint StampNow(long _)=>112000;
    }
    internal static class Program
    {
        static int n;
        static void Test(bool x,string s){if(!x)throw new Exception("FAIL "+s);n++;Console.WriteLine("OK "+s);}
        static byte[] Name(string name)=>Encoding.UTF8.GetBytes(name);
        static byte[] Player(string name,uint world)=>new SeString(new PlayerPayload(name,world)).Encode();
        static void Main()
        {
            var members=new Member[]{new(20,"霜降",1081),new(30,"放映员",1082),new(10,"霜降",1083),new(50,"Cine Guest",1084)};
            var roster=new Party(211,30,20,members);
            var hostParty=new Party(211,20,20,members);
            var lead=new CinemaRoom(hostParty);
            var peer=new CinemaRoom(roster);
            GameState.Current=roster;
            var plugin=new XIVCinemaPlugin{Room=peer};
            using var chat=new PartyChat(plugin);
            chat.Start();
            var t=Environment.TickCount64;
            lead.Join(new ScreenPose(new(12,1081,1),new(12,1.5f,9),0,5),t);
            lead.Request(new("BV1UW411J74N",1),t);
            var encoded=lead.Dequeue(t,109000)!;
            bool Send(byte[] sender,string s,XivChatType channel=XivChatType.Party)=>XIVCinemaPlugin.ChatGui.Deliver(new(channel,sender,s));
            Test(!Send(Name("霜降"),"[XC2]这是正常的聊天内容，并不是数据包。"),"ordinary message unchanged");
            Test(!Send(Name("霜降"),encoded)&&!peer.HasVideo,"ambiguous same names fail closed");
            var real=Player("霜降",1081);
            foreach(var part in new ReadOnlySeStringSpan(real))
                if(part.Type==ReadOnlySePayloadType.Macro) Console.WriteLine($"API 15 test sender: {part.MacroCode} expressions={part.ExpressionCount}");
            Test(!Send(real,encoded,XivChatType.Say),"non-party channel untouched");
            Test(!Send(Player("霜降",1083),encoded),"same name and wrong world not leader");
            Test(!Send(real,encoded[..^2]),"truncated message retained");
            Test(!Send(real.Concat(Player("放映员",1082)).ToArray(),encoded),"multiple player links rejected");
            Test(Send(real,encoded)&&!peer.HasVideo,"valid frame locally hidden, no playback without opt-in");
            // Synthetic four-expression link for the older format, with no display-text fallback.
            byte[] legacy=Convert.FromHexString("02270E01F2043901FF07E99C9CE9998D03");
            Test(Send(legacy,encoded),"legacy 4-expression sender");
            peer.Join(null,t);
            Test(Send(real,encoded,XivChatType.CrossParty)&&peer.HasVideo&&chat.Accepted==1,"cross-party: Lumina link -> exact name/homeworld -> accepted");
            Test(Send(real,encoded)&&chat.Accepted==1,"repeat hidden without state change");
            GameState.Current=hostParty;plugin.Room=lead;
            var add=new Packet(Op.Add,hostParty.Stamp,lead.Session,3,110000,Request:new("BV1999999999",7));
            var request=Wire.Encode(add,hostParty);
            Test(Send(Name("\uE031 Cine Guest"),request)&&lead.Playlist.Count==2,"plain party-number glyph + ASCII name");
            var vote=new Packet(Op.Vote,hostParty.Stamp,lead.Session,4,110400,VoteTrack:lead.Track);
            var voteLine=Wire.Encode(vote,hostParty);
            Test(!Send(Name("Cine Guest2"),voteLine)&&lead.VoteCount==0,"partial name not accepted");
            plugin.Config.HideProtocol=false;
            Test(!Send(Player("放映员",1082),voteLine)&&lead.VoteCount==1,"no-hide option still counts valid vote");
            plugin.Config.HideProtocol=true;
            GameState.Current=new Party(212,20,20,members);
            Test(!Send(Player("Cine Guest",1084),voteLine)&&lead.VoteCount==1,"roster recheck prevents stale receipt");
            GameState.Current=hostParty;
            int calls=0;
            string submitted="";
            chat.TestSink=cmd=>{calls++;submitted=cmd;return true;};
            Test(!chat.Debug && chat.Trace.Count==0,"DEBUG opt-in only");
            chat.SetDebug(true);
            Test(calls==0 && plugin.Config.HideProtocol && chat.Trace.Count==0,"debug does not send or alter hide setting");
            int hidden=chat.Hidden;
            Test(!Send(real,encoded)&&chat.Hidden==hidden && chat.Trace.Single().Line==encoded,
                "actual XC2 original message visible in DEBUG");
            Test(!Send(real,"normal conversation")&&!Send(real,"[XC2]not a valid packet, just a normal message.")&&chat.Trace.Count==1,
                "ordinary chat and malformed text absent from trace");
            chat.Submit(lead,t+4000,112000);
            Test(calls==1 && submitted=="/p "+chat.Trace[0].Line && chat.Trace[0].Header.Contains("提交") &&
                chat.Trace[0].Description.Contains("BV1UW411J74N") && chat.Trace[0].Description.Contains("XYZ"),
                "exact outgoing /p body and readable placement from mock sink");
            Test(!Send(real,submitted[3..]) && chat.Echoed==1 && chat.Trace[0].Header.Contains("回显"),
                "own echo is not lost or retransmitted");
            Test(!Send(Player("Cine Guest",1084),voteLine)&&lead.VoteCount==2&&chat.Trace[0].Header.Contains("收到并采用"),
                "debug leaves vote processing intact");
            for (int i=0;i<32;i++) Send(Player("Cine Guest",1084),voteLine);
            Test(chat.Trace.Count==24 && chat.Trace[0].Header.Contains("未采用") && lead.VoteCount==2 &&
                chat.Trace.All(x=>!(x.Header+x.Description+x.Line).Contains("Cine Guest")),"bounded raw cache, no sender names");
            chat.SetDebug(false);
            Test(chat.Trace.Count==0 && Send(real,encoded) && chat.Hidden==hidden+1 && calls==1,"debug off restores hiding and clears cache");
            plugin.Config.HideProtocol=false;
            chat.SetDebug(true);
            Send(real,encoded);
            chat.ResetSession();
            Test(!chat.Debug && chat.Trace.Count==0 && !Send(real,encoded) && calls==1,"logout clears raw history, honors original show setting");
            for(int i=1;i<=7;i++)
            {
                long at=t+4000+i*3500;
                lead.RequestSync(at); chat.Submit(lead,at,(uint)(109000+at-t));
            }
            Test(calls==7 && lead.NextPulse==t+30000,"last available line reserved for scheduled 30s state");
            chat.Submit(lead,t+30000,139000);
            Test(calls==8 && lead.NextPulse==t+60000,"scheduled state includes all coalesced changes");
            lead.RequestSync(t+33600);
            chat.Submit(lead,t+33600,142600);
            Test(calls==8,"8/minute cap applies even with explicit sync");
            chat.Submit(lead,t+64000,173000);
            Test(calls==9 && lead.NextPulse==t+90000,"rate limit recovery: no replay burst");
            chat.Dispose(); GameState.Current=hostParty;
            Test(!Send(Player("Cine Guest",1084),voteLine)&&lead.VoteCount==2,"unsubscribed on dispose");
            Console.WriteLine($"PASS chat: {n} assertions; real Dalamud/Lumina types, synthetic local callback. No game, /p or external connection.");
        }
    }
}
namespace XIVCinema.Game {
    internal static class GameState {
        public static bool Restricted=>false;
        public static Party? Current;
        public static Party? ReadParty()=>Current;
    }
}
