using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;

namespace XIVCinema.Core;

internal enum Op : byte { State = 1, Add, Vote, Query, Close, Pick, Unpick }
internal enum RunState : byte { Idle, Loading, Playing, Paused }
internal readonly record struct PlayItem(Video Video, ulong Requester);
internal sealed record Snapshot(ScreenPose Screen, ushort Track, RunState Status, uint PositionMs, byte Votes,
    PlayItem[] Playlist, bool TwoThirds = false, uint Picks = 0);
internal sealed record Packet(Op Op, uint Roster, uint Session, ushort Sequence, uint Stamp,
    Snapshot? State = null, Video? Request = null, ushort VoteTrack = 0);

/// <summary>
/// One complete room snapshot per line. Strict, canonical base64url; no links, free text, commands or member IDs.
/// 15 header + 32 state + 8×10 videos + 2 check = 129 bytes = 172 base64 chars + "/p [XC2]".
/// </summary>
internal static class Wire
{
    public const string Prefix = "[XC2]";
    public const int MaxLineBytes = 180, MaxWaiting = 7;
    private const int MaxBytes = 129;
    // Parts 1..999 use 10 bits. Six high bits per entry hold packed next-up choices.
    // 1 waiting item needs 8 bits (12 available); 2 need 16 (18); 4-7 need 24 (30-48).
    public static int ChoiceBits(int total) => total <= 1 ? 0 : total <= 2 ? 1 : total <= 4 ? 2 : 3;
    public static int Choice(uint choices, int total, int slot)
    {
        int bits = ChoiceBits(total);
        return slot is >= 0 and < 8 ? (int)(choices >> (slot * bits)) & ((1 << bits) - 1) : 0;
    }
    public static bool Newer(ushort a, ushort b) => unchecked((short)(a - b)) > 0;
    public static int Age(uint now, uint stamped) => unchecked((int)(now - stamped));
    private static string ToText(ReadOnlySpan<byte> bytes) => Prefix + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Encode(Packet packet, Party party)
    {
        using var ms = new MemoryStream(MaxBytes);
        using var w = new BinaryWriter(ms, Encoding.ASCII, true);
        w.Write((byte)packet.Op);
        w.Write(packet.Roster);
        w.Write(packet.Session);
        w.Write(packet.Sequence);
        w.Write(packet.Stamp);
        switch (packet.Op)
        {
            case Op.State:
                var state = packet.State ?? throw new InvalidDataException();
                if (!state.Screen.Valid || state.Playlist.Length > 1 + MaxWaiting) throw new InvalidDataException();
                w.Write(state.Track);
                w.Write((byte)((byte)state.Status | (state.TwoThirds ? 4 : 0)));
                w.Write(state.PositionMs);
                w.Write(state.Votes);
                var pose = state.Screen;
                w.Write(pose.Scene.Territory);
                w.Write(pose.Scene.World);
                w.Write(pose.Scene.Instance);
                w.Write((int)MathF.Round(pose.Center.X * 100));
                w.Write((int)MathF.Round(pose.Center.Y * 100));
                w.Write((int)MathF.Round(pose.Center.Z * 100));
                w.Write((short)MathF.Round(pose.Yaw * 10000));
                w.Write((ushort)MathF.Round(pose.Width * 100));
                var choices = state.Picks;
                foreach (var it in state.Playlist)
                {
                    var slot = party.Index(it.Requester);
                    WriteVideo(w, it.Video, slot == -1 ? 15 : slot, (int)(choices & 63));
                    choices >>= 6;
                }
                if (choices != 0) throw new InvalidDataException("Invalid vote layout");
                break;
            case Op.Add: WriteVideo(w, packet.Request ?? throw new InvalidDataException(), 15); break;
            case Op.Pick:
                w.Write(packet.VoteTrack);
                WriteVideo(w, packet.Request ?? throw new InvalidDataException(), 15);
                break;
            case Op.Vote:
            case Op.Unpick: w.Write(packet.VoteTrack); break;
            case Op.Query:
            case Op.Close: break;
            default: throw new InvalidDataException();
        }
        w.Write(Check(ms.GetBuffer().AsSpan(0, (int)ms.Length)));
        if (ms.Length > MaxBytes) throw new InvalidDataException("消息过长");
        return ToText(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    private static ushort Check(ReadOnlySpan<byte> data)
    {
        // Fletcher-16 to distinguish malformed, filtered or truncated messages. Not an identity check.
        int a = 0, b = 0;
        foreach (var x in data) { a = (a + x) % 255; b = (b + a) % 255; }
        return (ushort)(a | b << 8);
    }

    private static void WriteVideo(BinaryWriter w, Video video, int slot, int choices = 0)
    {
        if (!video.Valid) throw new InvalidDataException();
        ulong packed = (uint)slot;
        for (var k = 2; k < 12; k++) packed = (packed << 6) | (uint)Video.Alphabet.IndexOf(video.Id[k]);
        w.Write(packed);
        w.Write((ushort)(video.Part | (choices << 10)));
    }

    private static PlayItem? ReadVideo(BinaryReader r, Party party, bool request, out int choices)
    {
        var packed = r.ReadUInt64();
        var raw = r.ReadUInt16();
        var part = (ushort)(raw & 1023);
        choices = raw >> 10;
        if (request && choices != 0) return null;
        Span<char> chars = stackalloc char[12];
        chars[0] = 'B'; chars[1] = 'V';
        for (var k = 11; k >= 2; k--)
        {
            int digit = (int)(packed & 63);
            if (digit >= Video.Alphabet.Length) return null;
            chars[k] = Video.Alphabet[digit];
            packed >>= 6;
        }
        var slot = (int)packed;
        if (slot != 15 && (request || slot >= party.Members.Length)) return null;
        var video = new Video(new string(chars), part);
        return video.Valid ? new(video, party.Slot(slot)) : null;
    }

    public static bool TryDecode(string? text, Party party, ulong sender, uint now, out Packet result)
    {
        result = null!;
        if (!party.CanShare || !party.Contains(sender) || text is null || text.Length is < 28 or > MaxLineBytes - 3
            || !text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var encoded = text.AsSpan(Prefix.Length);
        foreach (var c in encoded) if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) return false;
        string b64 = encoded.ToString().Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight((b64.Length + 3) / 4 * 4, '=');
        var bytes = new byte[MaxBytes];
        if (!Convert.TryFromBase64String(b64, bytes, out var size) || size < 17 || ToText(bytes.AsSpan(0, size)) != text ||
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(size - 2)) != Check(bytes.AsSpan(0, size - 2))) return false;
        using var ms = new MemoryStream(bytes, 0, size - 2, false);
        using var r = new BinaryReader(ms, Encoding.ASCII);
        var op = (Op)r.ReadByte();
        var roster = r.ReadUInt32();
        var session = r.ReadUInt32();
        var seq = r.ReadUInt16();
        var sent = r.ReadUInt32();
        var remaining = (int)(ms.Length - ms.Position);
        if (roster != party.Stamp || Age(now, sent) is < -5000 or > 30000 || seq == 0 ||
            (op == Op.Query) != (session == 0) || (op is Op.State or Op.Close) != (sender == party.Leader)) return false;
        Snapshot? snap = null;
        Video? request = null;
        ushort voteTrack = 0;
        switch (op)
        {
            case Op.State:
                if (remaining < 32 || (remaining - 32) % 10 != 0) return false;
                var count = (remaining - 32) / 10;
                if (count > MaxWaiting + 1) return false;
                var track = r.ReadUInt16();
                var flags = r.ReadByte();
                if (flags > 7) return false;
                bool twoThirds = (flags & 4) != 0;
                var status = (RunState)(flags & 3);
                var progress = r.ReadUInt32();
                var votes = r.ReadByte();
                if (status > RunState.Paused || progress > Timeline.MaxSeconds * 1000 ||
                    (status == RunState.Idle) != (count == 0) || (count == 0 && (progress != 0 || votes != 0)) ||
                    (count > 0 && track == 0) || votes >= (1 << party.Members.Length) || BitOperations.PopCount(votes) >= party.Threshold(twoThirds)) return false;
                var scene = new SceneKey(r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt32());
                var center = new Vector3(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()) / 100;
                var screen = new ScreenPose(scene, center, r.ReadInt16() / 10000f, r.ReadUInt16() / 100f);
                if (!screen.Valid) return false;
                var list = new PlayItem[count];
                ulong packedChoices = 0;
                for (int i = 0; i < count; i++)
                {
                    if (ReadVideo(r, party, false, out var picks) is not { } item) return false;
                    packedChoices |= (ulong)picks << (6 * i);
                    for (int j = 1; j < i; j++) if (list[j].Video == item.Video) return false;
                    list[i] = item;
                }
                if (packedChoices >> (ChoiceBits(count) * party.Members.Length) != 0) return false;
                for (int i = 0; i < party.Members.Length; i++)
                    if (Choice((uint)packedChoices, count, i) > Math.Max(0,count-1)) return false;
                snap = new(screen, track, status, progress, votes, list, twoThirds, (uint)packedChoices);
                break;
            case Op.Pick:
                if (remaining != 12 || (voteTrack = r.ReadUInt16()) == 0) return false;
                goto case Op.Add;
            case Op.Add:
                if (ms.Length-ms.Position != 10 || ReadVideo(r, party, true, out _) is not { } add) return false;
                request = add.Video; break;
            case Op.Unpick:
            case Op.Vote:
                if (remaining != 2 || (voteTrack = r.ReadUInt16()) == 0) return false;
                break;
            case Op.Query:
            case Op.Close:
                if (remaining != 0) return false;
                break;
            default: return false;
        }
        result = new(op, roster, session, seq, sent, snap, request, voteTrack);
        return true;
    }
}
