using System;
using XIVCinema.Core;

namespace XIVCinema.Player;

/// <summary>
/// Local login refresh and local quality changes are NOT room play/pause/seek commands.
/// Keep the current timeline during a short reload. An interactive seek must never become
/// the party's new time. The host re-locks on real frames; a genuine stall still times out.
/// </summary>
internal sealed class LocalAlignment
{
    private long token=-1, protectUntil;
    private int revision;
    private long minSample;
    private double knownDuration;
    public void Clear()
    {
        token=-1;
        protectUntil=minSample=0;
        knownDuration=0;
    }

    public void Protect(CinemaRoom room, long now, PlayerReport info)
    {
        if(!room.Authority || room.Current==null || room.Status!=RunState.Playing)return;
        if (token!=room.Token) knownDuration=0;
        if (!info.Interactive && info.Sample.Ready && info.Sample.Token==room.Token && info.Sample.Revision==room.Revision)
            knownDuration=info.Sample.Duration;
        token=room.Token; revision=room.Revision;
        protectUntil=now+12000;
        minSample=now+1;
    }

    public void Apply(CinemaRoom room, long now, PlayerReport info, int generation, bool selecting)
    {
        if (!room.Authority || !room.HasVideo) { Clear(); return; }
        var s=info.Sample;
        if (token!=room.Token || revision!=room.Revision || room.Status!=RunState.Playing) Clear();
        if (selecting)
        {
            Protect(room,now,info);
            if (room.Status==RunState.Playing && knownDuration>0 && room.Clock.Position(now)>=knownDuration)
            { Clear(); room.Advance(); }
            return;
        }
        bool valid=!info.Interactive && info.Generation==generation && s.Ready &&
            s.Token==room.Token && s.Revision==room.Revision && now-s.At<2500;
        if(token==room.Token && now<protectUntil)
        {
            if(knownDuration>0 && room.Clock.Position(now)>=knownDuration)
            { Clear(); room.Advance(); return; }
            if(!valid || !s.Advancing || s.At<minSample || Math.Abs(s.Seconds-room.Clock.Position(s.At))>.38)
                return;
        }
        Clear();
        if(valid) room.Observe(s);
        else if (room.Status==RunState.Playing && (info.Generation!=generation || s.At==0 || now-s.At>=2500))
            room.Hold(now);
    }
}