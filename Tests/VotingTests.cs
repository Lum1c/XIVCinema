using System;
using System.Linq;
using XIVCinema.Core;

internal static partial class Program
{
    static void TestPriority()
    {
        static int Index(CinemaRoom room,Video video)=>room.Order().Single(j=>room.Playlist[j].Video==video);
        static PlayItem[] Ranked(CinemaRoom room)=>room.Order().Select(i=>room.Playlist[i]).ToArray();
        const long t=120000;
        for(int size=2;size<=8;size++)
        for(int waiting=1;waiting<=7;waiting++)
        {
            var party=Enumerable.Range(1,size).Select(i=>new CinemaRoom(PartyOf((ulong)i,size,1,240,i%2==0))).ToArray();
            var lead=party[0];
            lead.Join(pose,t,true);
            lead.Request(probe,t);
            for(int i=1;i<=waiting;i++) lead.Request(Clip(i),t);
            var m=Send(lead,t);
            foreach(var peer in party.Skip(1))
                Check(peer.Join(null,t)&&Deliver(m,peer,1,t+180)&&peer.RequiredVotes==(2*size+2)/3,"2/3 threshold snapshot");
            for(int i=0;i<size;i++)
            {
                int index=(size-1-i)%waiting+1;
                Check(party[i].Pick(index,t+420),"one vote per member");
                if (i!=0) Transfer(party[i],lead,t+500);
            }
            m=Send(lead,t+3500);
            foreach(var peer in party.Skip(1))
                Check(Deliver(m,peer,1,t+3650),"votes reach peer");
            for(int i=0;i<size;i++)
            {
                var client=party[i];
                Check(client.Picked(Index(client,Clip((size-1-i)%waiting+1))),"slot-to-member mapping after ranking");
                Check(Ranked(client).SequenceEqual(Ranked(lead)) && client.Order().Sum(client.Score)==size,"all scores & stable rank");
                foreach (var index in client.Order())
                    Check(client.Score(index)==lead.Score(Index(lead,client.Playlist[index].Video)),"score kept on correct BV and part");
            }
            if(waiting==7) Check(m.Length+3==180,"full queue with vote data stays 180 bytes");
            var voter=party[1];
            int original=(size-2)%waiting+1;
            Check(voter.Pick(Index(voter,Clip(original)),t+4400),"unpick queued");
            Transfer(voter,lead,t+4500);
            Check(lead.Order().Sum(lead.Score)==size-1,"retraction counted");
            var again=Send(lead,t+7100);
            Check(Deliver(again,voter,1,t+7380)&&!voter.Picked(Index(voter,Clip(original))),"unpick reflected");
            voter.Pick(Index(voter,Clip(waiting)),t+8400);Transfer(voter,lead,t+8500);
            Check(lead.Order().Sum(lead.Score)==size,"repick");
            var result=lead.Playlist[lead.Order()[0]];
            lead.Advance();
            Check(lead.Current==result&&lead.Order().Sum(lead.Score)==0,"winner first and votes reset");
        }

        var h=new CinemaRoom(PartyOf(1,8));
        var v=new CinemaRoom(PartyOf(7,8));
        h.Join(pose,t,true); v.Join(null,t);
        h.Request(probe,t); h.Request(Clip(1),t); h.Request(Clip(2),t); h.Request(Clip(3),t);
        Transfer(h,v,t); v.Pick(2,t+1000);Transfer(v,h,t+1200);
        Check(h.Score(2)==1&&h.Order()[0]==2,"vote promotes second");
        h.Pick(1,t+1250);
        Check(h.Order()[0]==2,"same score: earliest active vote beats request order");
        h.Pick(3,t+1400);
        Check(h.Score(1)==0&&h.Score(3)==1,"switch votes");
        h.Remove(2);
        Check(h.Score(2)==1&&h.Order()[0]==2,"reindex and purge deleted candidate");
        Transfer(h,v,t+3500);
        Check(!v.Picked(2),"deletion purges old choice");
        v.Leave(true);
        Check(v.Join(null,t+5600),"voluntary local rejoin");
        Transfer(v,h,t+5600); Transfer(h,v,t+7050);
        Check(!v.Waiting&&v.Current==h.Current,"not retired on voluntary rejoin");
        v.Pick(1,t+9490);
        var stale=Send(v,t+9590);
        h.Advance();
        Check(!Deliver(stale,h,7,t+9700),"a vote in transit cannot affect another track");
        Check(h.Current?.Video==Clip(3)&&h.Playlist[1].Video==Clip(1),"nonwinner stays FIFO");
        h.Request(Clip(2),t);h.Pick(2,t+9710);h.ClearWaiting();
        Check(h.Playlist.Count==1&&h.Score(2)==0,"clear includes picks");
        var p=PartyOf(1,8);
        string Bad(uint picks)=>Wire.Encode(new(Op.State,p.Stamp,44,7,Stamp(t),new(pose,1,RunState.Playing,450,0,
            [new(probe,1),new(Clip(1),3),new(Clip(2),4)],false,picks)),p);
        Check(!Wire.TryDecode(Bad(3),p,1,Stamp(t),out _),"invalid vote index rejected");
        Check(!Wire.TryDecode(Bad(1u<<16),p,1,Stamp(t),out _),"unused high bits rejected");
        Log("Next-up votes: 49 combinations (2..8 members x 1..7 waiting), 2/3 option, first active vote, rank/owner mapping, switch, withdraw, stale vote, same-room rejoin OK.");
    }
}
