using System;
using System.Collections.Generic;
using System.Linq;

namespace XIVCinema.Core;

internal readonly record struct PlaybackSample(long Token, int Revision, long At, double Seconds,
    double Duration, bool Ready, bool Advancing, bool Ended);

/// <summary>
/// Main-thread state machine. A leader sends snapshots, never a list of remote commands.
/// A viewer cannot edit the queue, placement or clock until the server reflects an accepted request.
/// </summary>
internal sealed class CinemaRoom
{
    public const long SendSpacing = 3500, SyncPeriod = 30000, Timeout = 100000;
    public const double SyncTolerance = 1.0;
    // Subtracting two timeline doubles can put a mathematically exact 1 s
    // difference a fraction of a nanosecond over the boundary.
    public static bool OutsideTolerance(double delta) => Math.Abs(delta)>SyncTolerance+1e-9;
    public const long PlayingPeriod = SyncPeriod, QuietPeriod = SyncPeriod;
    private const long RequestLifetime = 15000;
    private readonly List<PlayItem> items = [];
    private readonly HashSet<ulong> votes = [];
    private readonly Dictionary<ulong, Video> choices = [];
    private readonly Queue<Intent> outbox = [];
    private readonly Dictionary<ulong, RequestWindow> received = [];
    private readonly HashSet<uint> retired = [];
    private readonly Dictionary<Video, SentOrder> requestedAt = [];
    private readonly Dictionary<ulong, SentOrder> pickedAt = [];
    private long ordinal;
    private uint? stampOffset;
    private SentOrder Sent(long at) => new(at,++ordinal);
    private long SentAt(long now, uint clockStamp, uint messageStamp)
    {
        // Keep one mapping, not a fresh one per packet. A one-frame shift in
        // our clock estimate must not change two senders' order or break a tie.
        stampOffset ??= unchecked(clockStamp-(uint)now);
        return now+Wire.Age(messageStamp,unchecked((uint)now+stampOffset.Value));
    }
    private readonly record struct Intent(Op Op, uint Session, long Created, Video? Request = null, ushort Track = 0);
    private bool dirty;
    private long nextSend, nextPulse, nextQuery, retry, lastSample = -1;
    private long queryRetry;
    private ushort outgoing, incoming;
    private uint lastHostStamp;
    private uint closing;
    public Party Party { get; private set; }
    public bool Shared { get; private set; }
    public bool Authority => !Shared || Party.IsLeader;
    public bool Waiting => Shared && !Authority && Session == 0;
    public uint Session { get; private set; }
    public ScreenPose? Screen { get; private set; }
    public ushort Track { get; private set; }
    public Timeline Clock { get; private set; }
    public RunState Status { get; private set; }
    public bool HasVideo => items.Count != 0;
    public PlayItem? Current => HasVideo ? items[0] : null;
    public IReadOnlyList<PlayItem> Playlist => items;
    public int VoteCount => votes.Count;
    public bool TwoThirds { get; private set; }
    public int RequiredVotes => Party.Threshold(TwoThirds);
    public int Score(int index) => index >= 1 && index < items.Count
        ? choices.Values.Count(v => v == items[index].Video) : 0;
    public bool Picked(int index) => index >= 1 && index < items.Count &&
        choices.TryGetValue(Party.Self,out var pick) && pick == items[index].Video;
    private SentOrder FirstVote(int index)
    {
        var first = SentOrder.Last;
        foreach (var (id,video) in choices)
            if (items[index].Video == video && pickedAt.TryGetValue(id,out var time) && time.CompareTo(first)<0)
                first = time;
        return first;
    }
    // The base list is chronological. Viewers receive the already-ranked list
    // and use its stable order, including with old XC2 hosts.
    public int[] Order() => Enumerable.Range(1,Math.Max(0,items.Count-1))
        .OrderByDescending(Score).ThenBy(FirstVote).ToArray();
    public bool HasVoted(ulong id) => votes.Contains(id);
    public long Token { get; private set; }
    public int Revision { get; private set; }
    public long SyncSerial { get; private set; }
    public long NextPulse => nextPulse;
    public long LastReceived { get; private set; } = -1;
    public long LastSubmitted { get; private set; } = -1;
    public int Pending => outbox.Count + (dirty || closing != 0 ? 1 : 0);
    public bool Due(long now) => now >= nextSend && Party.CanShare &&
        (closing != 0 && Party.IsLeader || Shared && (Authority ? Screen != null &&
            Session != 0 && (dirty || now >= nextPulse || retry != 0 && now >= retry) : outbox.Count != 0));
    public string Notice { get; private set; } = "先放置银幕，或输入 BV 直接播放。";

    public CinemaRoom(Party party) => Party = party;
    private bool Say(string notice, bool success = false) { Notice = notice; return success; }
    private void Changed() { if (Shared && Authority && Session != 0) dirty = true; }
    private static ushort Next(ushort old) => old == ushort.MaxValue ? (ushort)1 : (ushort)(old + 1);

    private void ResetPlayback()
    {
        items.Clear();
        votes.Clear();
        choices.Clear();
        pickedAt.Clear();
        requestedAt.Clear();
        Screen = null;
        Clock = default;
        Status = RunState.Idle;
        Track = 0;
        Token++;
        Revision++;
    }

    private void Retire(uint session)
    {
        if (session == 0) return;
        if (retired.Count >= 32) retired.Clear();
        retired.Add(session);
    }

    private void ClearTransport(bool retire = true)
    {
        if (retire) Retire(Session);
        closing = Session = 0;
        incoming = 0;
        stampOffset=null;
        outbox.Clear(); received.Clear();
        dirty = false;
        nextPulse = retry = queryRetry = nextQuery = 0;
        LastReceived = -1;
    }

    private void HeadNewRoom()
    {
        Session = (uint)Random.Shared.NextInt64(1, (long)uint.MaxValue + 1);
        dirty = true;
    }

    public void Reconcile(Party next, long now)
    {
        var prior = Party;
        Party = next;
        bool groupChanged = next.Id != prior.Id || next.Self != prior.Self ||
            next.Id < 0 && !next.Members.Any(m => m.Id != next.Self && prior.Contains(m.Id));
        if (groupChanged || !next.CanShare || !next.IsLeader) closing = 0;
        if (groupChanged || prior.Leader != next.Leader) { retired.Clear(); lastHostStamp = 0; }
        if (!Shared)
        {
            if (next.Self != prior.Self) ResetPlayback();
            return;
        }
        if (!next.CanShare || groupChanged)
        {
            Leave(false);
            Say("小队已变更，已退出联映并丢弃待发消息。");
            return;
        }
        if (next.Stamp == prior.Stamp && next.Leader == prior.Leader) return;

        // Never transfer stale requests to a different roster. Votes are stored by actual member ID.
        outbox.Clear(); received.Clear();
        votes.RemoveWhere(id => !next.Contains(id));
        foreach (var id in choices.Keys.Where(id => !next.Contains(id)).ToArray())
        { choices.Remove(id); pickedAt.Remove(id); }
        if (prior.Leader != next.Leader)
        {
            bool canContinue = Session != 0 && Screen.HasValue && LastReceived >= 0 && now - LastReceived <= Timeout;
            ClearTransport();
            if (next.IsLeader && canContinue)
            {
                // Carry the last agreed order through a handover. The compact
                // snapshot has ranks rather than the previous leader's timestamps.
                for (int i=1;i<items.Count;i++)
                {
                    var video = items[i].Video;
                    var rank = Sent(now-30001);
                    requestedAt[video]=rank;
                    foreach (var (id,value) in choices) if(value==video) pickedAt[id]=rank;
                }
                HeadNewRoom();
                Revision++;
                if (votes.Count >= RequiredVotes) Advance();
                Say("你已成为队长，接管当前放映。");
            }
            else if (next.IsLeader)
            {
                Leave(false);
                Say("你已成为队长；确认银幕位置后可重新开房。");
            }
            else
            {
                ResetPlayback();
                Say("队长已变化，等待新队长的同步。");
            }
            return;
        }
        if (Authority)
        {
            if (votes.Count >= RequiredVotes) Advance();
            Changed();
        }
    }

    public bool Join(ScreenPose? hostScreen, long now, bool twoThirds = false)
    {
        if (!Party.CanShare) return Say("需要 2–8 人的有效小队。");
        if (Shared) return RequestSync(now);
        if (Party.IsLeader && (hostScreen is not { Valid: true } pose || !pose.SharedAnchor().Valid))
            return Say("当前地图未就绪，不能开房。");
        ClearTransport();
        Shared = true;
        if (Party.IsLeader)
        {
            Screen = hostScreen!.Value.SharedAnchor();
            TwoThirds = twoThirds;
            HeadNewRoom();
            return Say("已开房。播放、位置、进度和队列将通过 /p 同步。", true);
        }
        ResetPlayback();
        queryRetry = now + 18000;
        return RequestSync(now);
    }

    public void Leave(bool announce)
    {
        var x = announce && Shared && Authority && Party.CanShare ? Session : 0;
        // A viewer may opt out and back into the same ongoing screening.
        // Only retire ended/replaced sessions; Receive explicitly retires host close packets.
        ClearTransport(Authority);
        closing = x;
        Shared = false;
        TwoThirds = false;
        ResetPlayback();
        Say("已收起银幕并停止播放。");
    }

    public bool Place(ScreenPose pose)
    {
        if (!Authority || !pose.Valid) return Say("只有房主可以在就绪的地图中放置屏幕。");
        if (Shared) pose = pose.SharedAnchor();
        if (!pose.Valid) return Say("银幕坐标超出范围。");
        Screen = pose;
        Changed();
        return Say("已固定在当前地图；移动角色不会带走银幕。", true);
    }

    public bool Request(Video video, long now)
    {
        if (!video.Valid) return Say("请输入 12 位 BV 号或 B 站视频链接。");
        if (!Screen.HasValue || Waiting) return Say("请先放置银幕或等待队长开房。");
        if (items.Count >= Wire.MaxWaiting + 1) return Say("队列已满，最多等候 7 个视频。");
        if (Authority) return Accept(video, Party.Self, Sent(now));
        if (outbox.Count >= 3 || outbox.Any(m => m.Op == Op.Add && m.Request == video)) return Say("请求仍在等待发送。");
        outbox.Enqueue(new(Op.Add, Session, now, video));
        return Say("已提交点播，以队长回传的队列为准。", true);
    }

    private bool Accept(Video video, ulong requester, SentOrder order)
    {
        // Never rewind what has already started. A late but earlier duplicate
        // of a waiting entry can correct its owner/order, not add a second copy.
        if (requestedAt.TryGetValue(video,out var previous))
        {
            if (order.CompareTo(previous)>=0) return Say("该分 P 已在等候队列中。");
            items.RemoveAt(items.FindIndex(1,it=>it.Video==video));
        }
        if (items.Count >= Wire.MaxWaiting + 1) return Say("队列已满。");
        if (items.Count == 0)
        {
            items.Add(new(video, requester));
            StartCurrent();
        }
        else
        {
            int i=1;
            while (i<items.Count && requestedAt[items[i].Video].CompareTo(order)<=0) i++;
            items.Insert(i,new(video,requester));
            requestedAt[video]=order;
        }
        Changed();
        return Say($"{video} 已{(items.Count == 1 ? "开始载入" : "加入队列")}。", true);
    }

    private void StartCurrent()
    {
        votes.Clear();
        choices.Clear();
        pickedAt.Clear();
        if (HasVideo) requestedAt.Remove(items[0].Video);
        Track = Next(Track);
        Token++;
        Revision++;
        lastSample = -1;
        Clock = default;
        Status = HasVideo ? RunState.Loading : RunState.Idle;
    }

    public bool Advance()
    {
        if (!Authority || !HasVideo) return false;
        if (items.Count > 2 && choices.Count > 0)
        {
            int first = Order()[0];
            var best = items[first];
            items.RemoveAt(first);
            items.Insert(1,best);
        }
        items.RemoveAt(0);
        StartCurrent();
        Changed();
        return Say(HasVideo ? "正在切换到下一条。" : "队列已播完。", true);
    }

    public bool Remove(int index)
    {
        if (!Authority || index < 1 || index >= items.Count) return false;
        foreach (var id in choices.Where(x=>x.Value == items[index].Video).Select(x=>x.Key).ToArray())
        { choices.Remove(id); pickedAt.Remove(id); }
        requestedAt.Remove(items[index].Video);
        items.RemoveAt(index);
        Changed();
        return true;
    }

    public bool ClearWaiting()
    {
        if (!Authority || items.Count <= 1) return false;
        items.RemoveRange(1, items.Count - 1);
        choices.Clear();
        pickedAt.Clear(); requestedAt.Clear();
        Changed();
        return true;
    }

    public bool Vote(long now)
    {
        if (!Shared || !HasVideo || Waiting || votes.Contains(Party.Self)) return false;
        if (Authority) return CountVote(Party.Self);
        if (outbox.Any(x => x.Op == Op.Vote) || outbox.Count >= 3) return false;
        outbox.Enqueue(new(Op.Vote, Session, now, Track: Track));
        return Say("已申请跳过，等待队长计票。", true);
    }

    private bool CountVote(ulong who)
    {
        if (!HasVideo || !votes.Add(who)) return false;
        if (votes.Count >= RequiredVotes) return Advance();
        Changed();
        return Say($"跳过投票：{votes.Count}/{RequiredVotes}", true);
    }

    // One transferable vote per member. A retraction removes its priority too.
    public bool Pick(int index, long now)
    {
        if (!Shared || Waiting || index < 1 || index >= items.Count) return false;
        Video? desired = Picked(index) ? null : items[index].Video;
        if (Authority) return SetChoice(Party.Self,desired,Sent(now));
        if (outbox.Any(x => x.Op is Op.Pick or Op.Unpick) || outbox.Count >= 3)
            return Say("上一票尚未发送，请稍候。");
        outbox.Enqueue(new(desired == null ? Op.Unpick : Op.Pick,Session,now,desired,Track));
        return Say("已申请修改下一条选票，等待队长确认。",true);
    }

    private bool SetChoice(ulong who, Video? desired, SentOrder order)
    {
        if (!HasVideo) return false;
        if (desired is { } v)
        {
            if (!items.Skip(1).Any(x => x.Video == v)) return false;
            if (choices.TryGetValue(who,out var old) && old==v) return false;
            choices[who] = v;
            pickedAt[who] = order;
        }
        else { pickedAt.Remove(who); if (!choices.Remove(who)) return false; }
        Changed();
        return Say("已更新下一条选票。同票看最早有效票，未投票按点播发送顺序。",true);
    }

    public bool TogglePause(long now)
    {
        if (!Authority || !HasVideo) return false;
        Clock = Clock.Freeze(now);
        Status = Status == RunState.Paused ? RunState.Loading : RunState.Paused;
        Revision++;
        Changed();
        return true;
    }

    public bool Seek(double seconds, long now)
    {
        if (!Authority || !HasVideo || !double.IsFinite(seconds)) return false;
        Clock = new(Math.Clamp(seconds, 0, Timeline.MaxSeconds), now, false);
        if (Status != RunState.Paused) Status = RunState.Loading;
        Revision++;
        Changed();
        return true;
    }

    public void Observe(PlaybackSample sample)
    {
        if (!Authority || !HasVideo || sample.Token != Token || sample.Revision != Revision ||
            !sample.Ready || sample.At <= lastSample || !double.IsFinite(sample.Seconds) ||
            sample.Seconds is < 0 or > Timeline.MaxSeconds) return;
        lastSample = sample.At;
        if (sample.Ended && Status != RunState.Paused) { Advance(); return; }
        if (Status == RunState.Paused) return;
        var next = sample.Advancing ? RunState.Playing : RunState.Loading;
        if (next != Status || OutsideTolerance(sample.Seconds - Clock.Position(sample.At))) Changed();
        Status = next;
        Clock = new(sample.Seconds, sample.At, sample.Advancing);
    }

    // If the web player disappears mid-load or the map changes, don't advertise fictitious progress.
    public void Hold(long now)
    {
        if (!Authority || Status != RunState.Playing) return;
        Clock = Clock.Freeze(now);
        Status = RunState.Loading;
        Revision++;
        Changed();
    }

    public bool RequestSync(long now)
    {
        if (!Shared) return false;
        if (Authority) { Changed(); return Say("将按发送间隔广播最新快照。", true); }
        if (now < nextQuery || outbox.Any(x => x.Op == Op.Query) || outbox.Count >= 3)
            return Say("同步已排队或仍在冷却。");
        nextQuery = now + 12000;
        outbox.Enqueue(new(Op.Query, 0, now));
        return Say("已请求队长的完整进度和队列。", true);
    }

    // Reacquire a moving reference after a local page load or a stall. This
    // changes only the local seek generation; no packet, track or clock edit.
    public void ReacquireViewer()
    {
        if (Shared && !Authority && !Waiting && HasVideo) Revision++;
    }

    public void Tick(long now)
    {
        if (!Shared || Authority) return;
        if (Waiting && queryRetry != 0 && now >= queryRetry) { queryRetry = 0; RequestSync(now); }
        if (LastReceived < 0 || now - LastReceived <= Timeout) return;
        // Keep the last sequence watermark to allow the same leader to recover without accepting older frames.
        ResetPlayback();
        Session = 0;
        LastReceived = -1;
        outbox.Clear();
        Say("队长同步超时，已停止本地播放。可手动请求重同步。");
    }

    private Snapshot Capture(long now)
    {
        // Transmit priority by permutation, not extra bytes. Picks always name
        // their NEW indices so all viewers see the same answer even at 8/8.
        var ranked = items.ToArray();
        if (choices.Count>0)
        {
            int n=1;
            foreach (int i in Order()) ranked[n++]=items[i];
        }
        byte mask = 0;
        foreach (var id in votes) if (Party.Index(id) is >= 0 and var idx) mask |= (byte)(1 << idx);
        uint picks = 0;
        foreach (var (member,video) in choices)
        {
            int slot = Party.Index(member), index = Array.FindIndex(ranked,1,x => x.Video == video);
            if (slot >= 0 && index > 0) picks |= (uint)index << (slot * Wire.ChoiceBits(items.Count));
        }
        return new(Screen!.Value, Track, Status, (uint)Math.Round(Clock.Position(now) * 1000), mask, ranked,TwoThirds,picks);
    }

    /// <summary>Call only when the current party and send conditions have just been revalidated.</summary>
    public string? Dequeue(long now, uint timestamp)
    {
        if (!Due(now)) return null;
        var seq = Next(outgoing);
        Packet? packet = null;
        if (closing != 0 && Party.IsLeader)
        {
            packet = new(Op.Close, Party.Stamp, closing, seq, timestamp);
            closing = 0;
        }
        else if (!Shared) return null;
        else if (Authority)
        {
            if (Screen == null || Session == 0) return null;
            stampOffset ??= unchecked(timestamp-(uint)now);
            packet = new(Op.State, Party.Stamp, Session, seq, timestamp, Capture(now));
            dirty = false;
            retry = 0;
            // Extra updates for placement, votes, requests, etc. do not postpone
            // the 30-second cadence. Coalesce delays, never replay missed ticks.
            if (nextPulse == 0) nextPulse = now + SyncPeriod;
            else if (now >= nextPulse) nextPulse += ((now-nextPulse)/SyncPeriod+1)*SyncPeriod;
        }
        else while (outbox.TryDequeue(out var msg))
        {
            if (now - msg.Created > RequestLifetime || (msg.Op != Op.Query && msg.Session != Session)
                || msg.Op is Op.Vote or Op.Pick or Op.Unpick && (!HasVideo || msg.Track != Track)
                || msg.Op == Op.Vote && HasVoted(Party.Self)
                || msg.Op == Op.Pick && !items.Skip(1).Any(x => x.Video == msg.Request)) continue;
            packet = new(msg.Op, Party.Stamp, msg.Session, seq, timestamp, Request: msg.Request, VoteTrack: msg.Track);
            break;
        }
        if (packet == null) return null;
        var text = Wire.Encode(packet, Party);
        outgoing = seq;
        LastSubmitted = now;
        nextSend = now + SendSpacing;
        return text;
    }

    public void SendFailed()
    {
        if (Shared && Authority) retry = LastSubmitted + 12000;
        Say("队伍聊天提交失败。请检查频道状态后手动重同步。");
    }

    public bool Receive(Packet msg, ulong sender, long now, uint stamp)
    {
        if (!Shared || sender == Party.Self || !Party.Contains(sender) || msg.Roster != Party.Stamp ||
            Wire.Age(stamp, msg.Stamp) is < -5000 or > 30000) return false;
        if (Authority)
        {
            if (msg.Op is not (Op.Add or Op.Vote or Op.Query or Op.Pick or Op.Unpick) || (msg.Op != Op.Query && msg.Session != Session)) return false;
            if (msg.Op is Op.Pick or Op.Unpick or Op.Vote && (!HasVideo || msg.VoteTrack != Track)) return false;
            if (!received.TryGetValue(sender,out var window)) received[sender]=window=new();
            if (!window.Admit(msg,stamp)) return false;
            var order=Sent(SentAt(now,stamp,msg.Stamp));
            switch (msg.Op)
            {
                case Op.Query:
                    Changed(); // coalesced and rate-limited even for someone arriving just after a broadcast
                    return true;
                case Op.Add when msg.Request is { Valid: true } video:
                    return Accept(video, sender, order);
                case Op.Vote when msg.VoteTrack == Track:
                    return CountVote(sender);
                case Op.Pick when msg.VoteTrack == Track && msg.Request is { Valid:true } choice:
                    return SetChoice(sender,choice,order);
                case Op.Unpick when msg.VoteTrack == Track:
                    return SetChoice(sender,null,order);
                default: return false;
            }
        }
        if (sender != Party.Leader || retired.Contains(msg.Session) || msg.Session == 0 ||
            msg.Op is not (Op.State or Op.Close) || lastHostStamp != 0 && Wire.Age(msg.Stamp, lastHostStamp) < 0) return false;
        bool sameSession = Session == msg.Session;
        if (sameSession && incoming != 0 && !Wire.Newer(msg.Sequence, incoming)) return false;
        if (msg.Op == Op.Close)
        {
            if (Session != 0 && !sameSession) return false;
            Retire(msg.Session);
            Leave(false);
            lastHostStamp = msg.Stamp;
            return Say("队长已结束本次联映。", true);
        }
        if (msg.State is not { } s) return false;
        var changed = !sameSession || s.Track != Track || (s.Playlist.Length == 0) != !HasVideo ||
                      (s.Playlist.Length > 0 && s.Playlist[0].Video != Current?.Video);
        if (!sameSession) { Retire(Session); outbox.Clear(); }
        var age = s.Status == RunState.Playing ? Math.Max(0, Wire.Age(stamp, msg.Stamp)) : 0;
        var target = new Timeline(s.PositionMs / 1000.0, now - age, s.Status == RunState.Playing);
        // Revision forces a seek. A same-track snapshot only changes the reference;
        // ViewerAlignment compares it with real local playback, not our prior estimate.
        if (changed) { Token++; Revision++; }
        SyncSerial++;
        Clock = target;
        Session = msg.Session;
        incoming = msg.Sequence;
        lastHostStamp = msg.Stamp;
        LastReceived = now;
        queryRetry = 0;
        Screen = s.Screen;
        Track = s.Track;
        Status = s.Status;
        items.Clear(); items.AddRange(s.Playlist);
        votes.Clear();
        choices.Clear();
        requestedAt.Clear(); pickedAt.Clear();
        TwoThirds = s.TwoThirds;
        for (var i = 0; i < Party.Members.Length; i++)
        {
            if ((s.Votes & (1 << i)) != 0) votes.Add(Party.Slot(i));
            var index = Wire.Choice(s.Picks,items.Count,i);
            if (index > 0 && index < items.Count) choices[Party.Slot(i)] = items[index].Video;
        }
        return Say("已跟随队长。进度自动校准，音量仅本机生效。", true);
    }
}
