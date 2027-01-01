using System;
using System.Collections.Generic;
using System.Text;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Lumina.Text.ReadOnly;
using Lumina.Text.Payloads;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using XIVCinema.Core;
using static XIVCinema.XIVCinemaPlugin;

namespace XIVCinema.Game;

internal readonly record struct ChatTrace(string Header, string Description, string Line);

/// <summary>Only writes a complete, locally built, ASCII /p line. No URL, name or command from a chat payload.</summary>
internal sealed class PartyChat(XIVCinemaPlugin plugin) : IDisposable
{
    private readonly Queue<long> sent = [];
    private long next, lastSubmit, lastError;
    private string? echo;
    private readonly List<ChatTrace> trace = new(24);
    public IReadOnlyList<ChatTrace> Trace => trace;
    public bool Debug { get; private set; }
    public void SetDebug(bool enable)
    {
        Debug=enable;
        if (!enable) trace.Clear();
    }
    public void ResetSession()
    {
        echo=null;
        SetDebug(false);
    }

    // In-memory only. The textual trace is built from a successfully validated
    // XC2 frame, never from a player name, ordinary chat, or a browser message.
    private void Record(string action, Packet packet, string text, uint stamp)
    {
        if (!Debug) return;
        var summary=packet.Op switch
        {
            Op.State when packet.State is { } s =>
                $"快照 · {s.Status} · {(s.Playlist.Length==0?"空幕":s.Playlist[0].Video.ToString())}  {s.PositionMs/1000d:F3}s  ·  等候 {Math.Max(0,s.Playlist.Length-1)}" +
                $"  ·  地图 {s.Screen.Scene.Territory}  XYZ {s.Screen.Center.X:F2}, {s.Screen.Center.Y:F2}, {s.Screen.Center.Z:F2}  朝向 {s.Screen.Yaw:F4}  宽 {s.Screen.Width:F2}m",
            Op.Query => "请求完整快照",
            Op.Add => $"点播 · {packet.Request}",
            Op.Vote => $"跳过票 · 第 {packet.VoteTrack} 条",
            Op.Pick => $"优先票 · {packet.Request}",
            Op.Unpick => "撤回优先票",
            Op.Close => "房主结束联映",
            _ => "未知"
        };
        var header=$"{DateTime.Now:HH:mm:ss.fff}  {action}  #{packet.Sequence}  ·  发送戳 {packet.Stamp}  ·  差 {Wire.Age(stamp,packet.Stamp)}ms";
        if (trace.Count>=24) trace.RemoveAt(23);
        trace.Insert(0,new(header,summary,text));
    }
    public int Submitted { get; private set; }
    public int Echoed { get; private set; }
    public int Accepted { get; private set; }
    public int Hidden { get; private set; }
    public int Unresolved { get; private set; }
    public int Ignored { get; private set; }
    public long LastSubmit => lastSubmit;

    public void Start() => ChatGui.ChatMessage += OnMessage;
    public void Dispose() { ChatGui.ChatMessage -= OnMessage; ResetSession(); }

    public void Submit(CinemaRoom room, long now, uint timestamp)
    {
        if (now < next || !room.Due(now) || !ClientState.IsLoggedIn || GameState.Restricted ||
            !Framework.IsInFrameworkUpdateThread || Framework.IsFrameworkUnloading) return;
        while (sent.TryPeek(out var t) && now - t >= 60000) sent.Dequeue();
        if (sent.Count >= 8) return;
        // Do not spend the last line on an incidental update if doing so would
        // block the next timed snapshot. That snapshot includes all changes.
        if (sent.Count==7 && room.Shared && room.Authority && now<room.NextPulse &&
            sent.Peek()+60000>room.NextPulse) return;
        // Re-read right before transmitting so a pending snapshot never spills into a newly joined party.
        var check = GameState.ReadParty();
        if (check == null || check.Id != room.Party.Id || check.Stamp != room.Party.Stamp || check.Self != room.Party.Self) return;
        var body = room.Dequeue(now,timestamp);
        if (body == null) return;
        if (!Wire.TryDecode(body, check, check.Self, timestamp, out var packet)) { room.SendFailed(); return; }
        next = now + CinemaRoom.SendSpacing;
        sent.Enqueue(now);
        echo = body;
        lastSubmit = now;
        try
        {
            if (SubmitLine(body)) { Submitted++; Record("提交 /p",packet,body,timestamp); }
            else { room.SendFailed(); Record("提交失败",packet,body,timestamp); }
        }
        catch (Exception ex)
        {
            room.SendFailed();
            Record("提交异常",packet,body,timestamp);
            Log.Warning(ex, "XIVCinema：/p 同步提交失败。");
        }
    }

#if CINEMA_CHAT_TEST
    internal Func<string,bool> TestSink = _ => false;
    private bool SubmitLine(string body) => TestSink("/p "+body);
#else
    private static unsafe bool SubmitLine(string body)
    {
        var command = "/p " + body;
        if (Encoding.UTF8.GetByteCount(command) > Wire.MaxLineBytes || !body.StartsWith(Wire.Prefix, StringComparison.Ordinal)) return false;
        var module = UIModule.Instance();
        if (module == null) return false;
        var line = new Utf8String(command);
        try { module->ProcessChatBoxEntry(&line, 0, false); }
        finally { line.Dtor(); }
        return true;
    }
#endif

    private static ulong Resolve(Party party, ReadOnlySpan<byte> sender)
    {
        // Read the character link's numeric home world directly. A RowRef lookup here
        // would unnecessarily involve the game data service in the chat callback.
        var name = new ReadOnlySeStringSpan(sender);
        bool linked=false;
        ulong id=0;
        foreach (var piece in name)
        {
            if (piece.MacroCode != MacroCode.Link) continue;
            if (!piece.TryGetExpression(out var kind) || !kind.TryGetUInt(out uint type)) return 0;
            if (type == (uint)LinkMacroPayloadType.Terminator) continue;
            // Chinese API 15 has a fifth expression (extra numeric field after type);
            // on earlier clients the same homeworld and character name are #2 and #4.
            ReadOnlySeExpressionSpan home,player;
            if (piece.ExpressionCount == 5)
            {
                if (!piece.TryGetExpression(out _,out _,out home,out _,out player)) return 0;
            }
            else if (piece.ExpressionCount != 4 || !piece.TryGetExpression(out _,out home,out _,out player)) return 0;
            if (type != (uint)LinkMacroPayloadType.Character || linked || !home.TryGetUInt(out uint world)
                || world == 0 || !player.TryGetString(out var character)) return 0;
            linked=true;
            id=party.Resolve(character.ExtractText(),world);
        }
        return linked ? id : party.ResolvePlain(name.ExtractText());
    }

    private void OnMessage(IHandleableChatMessage message)
    {
        if (message.LogKind is not (XivChatType.Party or XivChatType.CrossParty)) return;
        try
        {
            var raw = message.OriginalMessage.Data.Span;
            if (raw.Length is < 28 or > 300 || raw.IndexOf("[XC2]"u8) < 0) return;
            // The original payload is read inside this callback and not retained.
            var text = raw.StartsWith("[XC2]"u8) && !raw.Contains((byte)2)
                ? Encoding.ASCII.GetString(raw) : new ReadOnlySeStringSpan(raw).ExtractText();
            if (!text.StartsWith(Wire.Prefix, StringComparison.Ordinal)) return;
            lock (plugin.Gate)
            {
                if (plugin.Room is not { } room || plugin.Disposed || !plugin.PartyReady || !room.Party.CanShare) return;
                var party = room.Party;
                if (Framework.IsInFrameworkUpdateThread)
                {
                    var live = GameState.ReadParty();
                    if (live == null || live.Stamp != party.Stamp || live.Id != party.Id || live.Self != party.Self) return;
                }
                long now = Environment.TickCount64;
                uint stamp = plugin.StampNow(now);
                var sender = message.OriginalSender.Data.Span;
                var who = Resolve(party,sender);
                if (who == 0 && text == echo && now - lastSubmit < 20000 &&
                    (message.SourceKind == XivChatRelationKind.LocalPlayer || sender.IsEmpty))
                    who = party.Self;
                if (who == 0) { Unresolved++; return; }
                if (!Wire.TryDecode(text, party, who, stamp, out var packet)) { Ignored++; return; }
                if (!Debug && plugin.Config.HideProtocol) { message.PreventOriginal(); Hidden++; }
                if (who == party.Self)
                {
                    if (text == echo) Echoed++;
                    Record("本人回显",packet,text,stamp);
                    return;
                }
                bool joined=room.Shared;
                bool accepted=joined && room.Receive(packet, who, now, stamp);
                if (accepted) Accepted++;
                Record(accepted?"收到并采用":joined?"未采用":"未加入",packet,text,stamp);
            }
        }
        catch (Exception ex)
        {
            if (Environment.TickCount64 - lastError > 15000)
            {
                lastError = Environment.TickCount64;
                Log.Warning($"XIVCinema：无法读取小队同步帧 ({ex.GetType().Name})。");
            }
        }
    }
}
