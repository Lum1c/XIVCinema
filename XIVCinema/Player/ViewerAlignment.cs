using System;
using XIVCinema.Core;

namespace XIVCinema.Player;

// Framework thread only. XC2 still broadcasts every 30 s. We can use the
// time already supplied by the leader between packets without sending /p.
internal sealed class ViewerAlignment
{
    public const double Tolerance = CinemaRoom.SyncTolerance;
    private const long RefreshGuard=12000, WatchPeriod=1000, ConfirmDelay=220;
    private long consumed=-1, lastToken=-1, retryAfter, sampleAt=-1, nextWatch;
    private long lastReloadSerial=-1, lastSeekSerial=-1;
    private int localGeneration=-1, suspect;
    private bool postLoad;

    public int Checks { get; private set; }
    public int Refreshes { get; private set; }
    public int Reacquired { get; private set; }
    public int LocalProbes { get; private set; }
    public double? LastDelta { get; private set; }
    public bool Refreshed { get; private set; }
    public string LastAction { get; private set; }="等待快照";

    public void Clear()
    {
        consumed=lastToken=sampleAt=lastReloadSerial=lastSeekSerial=-1;
        localGeneration=-1;
        nextWatch=retryAfter=0; suspect=0; postLoad=false;
        Checks=Refreshes=Reacquired=LocalProbes=0;
        LastDelta=null; Refreshed=false; LastAction="等待快照";
    }

    public bool Check(CinemaRoom room, long now, PlayerReport info, int generation, bool windowOpen)
    {
        if (!room.Shared || room.Authority || room.Waiting || !room.HasVideo)
        {
            if (lastToken!=-1) Clear();
            return false;
        }
        if (lastToken!=room.Token)
        {
            lastToken=room.Token; retryAfter=0; LastDelta=null; Refreshed=false;
            consumed=room.SyncSerial;
            lastReloadSerial=lastSeekSerial=-1;
            localGeneration=generation; sampleAt=-1;
            suspect=0; postLoad=true; nextWatch=0;
            LastAction="首次定位";
        }
        if (generation!=localGeneration || info.Interactive)
        {
            // A new generation or a reparented quality player has its own
            // restore. Simply opening an account window doesn't navigate.
            localGeneration=generation;
            postLoad=true; suspect=0; nextWatch=0;
        }
        if (windowOpen || info.Interactive) { suspect=0; return false; }
        if (room.Status is not (RunState.Playing or RunState.Paused)) return false;
        // A buffering player can leave the first comparison pending for a
        // whole broadcast interval. Never refresh from that old reference.
        if (room.LastReceived<0 || now-room.LastReceived>CinemaRoom.SyncPeriod+CinemaRoom.SendSpacing)
        { suspect=0; return false; }
        var s=info.Sample;
        if (info.Generation!=generation || !s.Ready || s.Token!=room.Token || s.Revision!=room.Revision ||
            s.At<room.LastReceived || s.At<=sampleAt || s.At>now || now-s.At>1500 ||
            !double.IsFinite(s.Seconds) || s.Seconds<0 || !double.IsFinite(s.Duration) || s.Duration<=0)
            return false;

        // Don't consume the new clock on the old play/pause state or a buffering
        // sample. Accept a local end only if the leader is actually earlier.
        bool running=room.Status==RunState.Playing;
        double desired=room.Clock.Position(s.At);
        if (running && desired>=s.Duration && s.Ended) return false;
        if (running!=s.Advancing && !s.Ended) return false;
        sampleAt=s.At;
        bool fresh=consumed!=room.SyncSerial;
        double delta=s.Seconds-desired;
        if (fresh)
        {
            consumed=room.SyncSerial;
            Checks++;
            LastDelta=delta; Refreshed=false; LastAction="容差内，保持播放";
            nextWatch=s.At+WatchPeriod; suspect=0; postLoad=false;
            if (!CinemaRoom.OutsideTolerance(delta)) return false;
        }
        else
        {
            // Paused clocks don't drift except while recovering a new page.
            if ((!running && !postLoad) || s.At<nextWatch) return false;
            LocalProbes++;
            if (!CinemaRoom.OutsideTolerance(delta))
            {
                suspect=0; nextWatch=s.At+WatchPeriod; postLoad=false;
                return false;
            }
            // Require a second, distinct sample on the same side of the limit.
            // This prevents one delayed browser callback causing a reload.
            if (suspect!=Math.Sign(delta))
            {
                suspect=Math.Sign(delta); nextWatch=s.At+ConfirmDelay;
                return false;
            }
            suspect=0; nextWatch=s.At+WatchPeriod;
            LastDelta=delta; Refreshed=false;
        }

        // A reload that itself needed a second to buffer must not be followed
        // by a reload loop. Seek once inside the new page instead. The same
        // rule lets a second deliberate leader seek through the 12s guard.
        if ((postLoad && lastSeekSerial!=room.SyncSerial) || now<retryAfter || lastReloadSerial==room.SyncSerial)
        {
            if (lastSeekSerial==room.SyncSerial)
            {
                LastAction="等待新快照";
                return false;
            }
            lastSeekSerial=room.SyncSerial;
            postLoad=false;
            room.ReacquireViewer();
            Reacquired++;
            LastAction="已在本机重新定位";
            return false;
        }
        lastReloadSerial=room.SyncSerial;
        retryAfter=now+RefreshGuard;
        Refreshes++; Refreshed=true; LastAction="已刷新本机";
        return true;
    }
}
