using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace XIVCinema.Core;

internal readonly record struct Member(ulong Id, string Name, uint World)
{
    public bool Valid => Id != 0 && !string.IsNullOrWhiteSpace(Name) && World is > 0 and <= ushort.MaxValue;
}

internal sealed class Party
{
    public readonly long Id;
    public readonly ulong Self, Leader;
    public readonly Member[] Members; // deterministic, not the client's "me first" display order
    public readonly uint Stamp;
    public bool CanShare => Id != 0 && Members.Length is >= 2 and <= 8 && Leader != 0;
    public int Needed => Members.Length / 2 + 1;
    public int Threshold(bool twoThirds) => twoThirds ? (Members.Length * 2 + 2) / 3 : Needed;
    public bool IsLeader => Self == Leader;
    public bool Contains(ulong id) => Index(id) >= 0;
    public int Index(ulong id) => Array.FindIndex(Members, x => x.Id == id);
    public string Name(ulong id) => Index(id) is var i && i >= 0 ? Members[i].Name : "已离队";
    public ulong Slot(int slot) => (uint)slot < (uint)Members.Length ? Members[slot].Id : 0;

    public Party(long id, ulong self, ulong leader, IEnumerable<Member> members)
    {
        Id = id;
        Self = self;
        Leader = leader;
        Members = members.OrderBy(x => x.World).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
        if (Members.Length is < 1 or > 8 || Members.Any(x => !x.Valid) || !Contains(self) || !Contains(leader) ||
            Members.Select(m => m.Id).Distinct().Count() != Members.Length ||
            Members.Select(m => (m.Name, m.World)).Distinct().Count() != Members.Length)
            throw new ArgumentException("小队信息未就绪。");

        // A routing label, not authentication. Actual sender authority comes from the game's party channel.
        var hash = 2166136261u;
        void Feed(ulong v) { for (var i = 0; i < 8; i++) { hash = unchecked((hash ^ (byte)v) * 16777619u); v >>= 8; } }
        Feed(unchecked((ulong)id));
        Feed((ulong)Index(leader));
        foreach (var member in Members)
        {
            Feed(member.World);
            foreach (var b in Encoding.UTF8.GetBytes(member.Name)) hash = unchecked((hash ^ b) * 16777619u);
            Feed(0);
        }
        Stamp = hash == 0 ? 1 : hash;
    }

    // Never accept a partial name or a sender string from the packet itself.
    public ulong Resolve(string? name, uint world)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        var candidate = 0UL;
        foreach (var member in Members)
        {
            if (world != 0 && world != member.World || !string.Equals(name, member.Name, StringComparison.Ordinal)) continue;
            if (candidate != 0) return 0;
            candidate = member.Id;
        }
        return candidate;
    }

    public ulong ResolvePlain(string? value)
    {
        if (string.IsNullOrEmpty(value)) return 0;
        var s = value.AsSpan().Trim();
        while (!s.IsEmpty && (s[0] is >= '\uE000' and <= '\uF8FF' or >= '\u2460' and <= '\u2467' || char.IsWhiteSpace(s[0])))
            s = s[1..];
        return Resolve(s.ToString(), 0);
    }
}

/// <summary>Milliseconds for chat transit only. Seeks, deadlines and cooldowns use local monotonic time.</summary>
internal sealed class ServerClock
{
    long lastSecond, lastTick, baseMs, baseTick;
    public uint Sample(long now, long serverSecond, long localUnixMs)
    {
        if (serverSecond < 1_500_000_000 || serverSecond > 4_200_000_000) return unchecked((uint)localUnixMs);
        if (lastSecond == 0 || now - lastTick > 1500 || Math.Abs(serverSecond - lastSecond) > 2)
        {
            baseMs = Math.Abs(localUnixMs / 1000 - serverSecond) <= 1 ? localUnixMs : serverSecond * 1000 + 500;
            baseTick = now;
        }
        else if (serverSecond == lastSecond + 1 && now - lastTick <= 250)
        {
            baseTick = (now + lastTick) / 2;
            baseMs = serverSecond * 1000;
        }
        lastSecond = serverSecond;
        lastTick = now;
        return unchecked((uint)(baseMs + now - baseTick));
    }
}
