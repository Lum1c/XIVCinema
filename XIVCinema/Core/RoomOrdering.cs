using System;
using System.Collections.Generic;

namespace XIVCinema.Core;

// One per sender, only on the current leader, and reset on a roster/room change.
// Message sequence numbers from two different clients are NOT comparable.
// An earlier Add can legitimately arrive after a later Add/Query. A late Pick,
// in contrast, must never undo a more recent Pick or withdrawal.
internal sealed class RequestWindow
{
    private readonly List<(Op Op, ushort Sequence, uint Stamp)> seen = [];
    private (ushort Track, ushort Sequence, uint Stamp)? preference;

    public bool Admit(Packet packet, uint now)
    {
        seen.RemoveAll(s => Wire.Age(now, s.Stamp) > 30000);
        if (seen.Count >= 32) return false;
        foreach (var e in seen)
        {
            int dt = Wire.Age(packet.Stamp, e.Stamp);
            if (packet.Sequence == e.Sequence && (dt == 0 || packet.Op != Op.Query && Math.Abs(dt) < 3000))
                return false;
            if (packet.Op == Op.Add && e.Op == Op.Add && Math.Abs(dt) < 3000) return false;
        }
        if (packet.Op is Op.Pick or Op.Unpick)
        {
            if (preference is { } last && last.Track == packet.VoteTrack)
            {
                int dt = Wire.Age(packet.Stamp, last.Stamp);
                if (dt < 0 || (dt == 0 && !Wire.Newer(packet.Sequence, last.Sequence))) return false;
            }
            // A withdrawal may arrive before the vote it cancels.
            preference = (packet.VoteTrack, packet.Sequence, packet.Stamp);
        }
        seen.Add((packet.Op,packet.Sequence,packet.Stamp));
        return true;
    }
}

// Rebase the sender's wrapping server-ms stamp onto the leader's monotonic
// clock. Break exact same-ms ties by the order seen by that single leader.
internal readonly record struct SentOrder(long At, long Ordinal) : IComparable<SentOrder>
{
    public int CompareTo(SentOrder other) => At != other.At ? At.CompareTo(other.At) : Ordinal.CompareTo(other.Ordinal);
    public static readonly SentOrder Last = new(long.MaxValue, long.MaxValue);
}
