using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using XIVCinema.Core;
using XIVCinema.Player;

namespace XIVCinema;

/// <summary>Controls only. The projection is a game object, not part of this window or its draw list.</summary>
internal sealed class MainWindow : Window
{
    private static readonly Vector4 Mint = new(.40f,.90f,.79f,1);
    private static readonly Vector4 Amber = new(1,.76f,.44f,1);
    private static readonly Vector4 Muted = new(.61f,.70f,.76f,1);
    private static readonly Vector4 Orange = new(1,.53f,.43f,1);
    private readonly XIVCinemaPlugin p;
    private string input = "";
    private float seek;
    private bool dragging;
    private long trackToken = -1;

    public MainWindow(XIVCinemaPlugin plugin) : base("XIV CINEMA   /   小队影院###XIVCinemaMain")
    {
        p = plugin;
        Size = new Vector2(610, 610);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new(465,400), MaximumSize = new(920,1120) };
    }

    private static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Clamp(seconds,0,Timeline.MaxSeconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }
    private static void Sub(string s) => ImGui.TextColored(Muted,s);
    private static void Heading(string s) { ImGui.Spacing(); ImGui.TextColored(Mint,s); }
    private static bool Primary(string s)
    {
        ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.08f,.36f,.34f,1));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(.10f,.48f,.43f,1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive,new Vector4(.08f,.29f,.28f,1));
        try { return ImGui.Button(s); }
        finally { ImGui.PopStyleColor(3); }
    }
    private void Change(float original, string name, float min, float max, string format, Action<float> update)
    {
        ImGui.SetNextItemWidth(-145);
        if (!ImGui.SliderFloat(name,ref original,min,max,format)) return;
        update(original);
        p.SaveLater();
    }
    private void Option(bool original, string name, Action<bool> update)
    {
        if (!ImGui.Checkbox(name,ref original)) return;
        update(original);
        p.SaveLater();
    }

    public override void Draw()
    {
        long now = Environment.TickCount64;
        if (p.Room is not { } room)
        {
            Heading("等待角色进入游戏");
            ImGui.TextWrapped("地图和小队信息就绪后可开始放映。未加入联映时不会发布聊天数据。");
            return;
        }
        var mode = !room.Shared ? "本机放映" : room.Authority ? "小队联映  /  房主" : room.Waiting ? "等待房主" : "小队联映  /  观众";
        ImGui.TextColored(room.Shared ? Mint : Amber,mode);
        ImGui.SameLine(); Sub("  ·  " + (room.Party.CanShare ? $"{room.Party.Members.Length} 人队伍" : "单人"));
        if (room.Screen.HasValue)
        {
            ImGui.SameLine();
            if (ImGui.Button(room.Shared && !room.Authority ? "退出联映" : "结束放映")) p.PackUp();
        }
        if (p.Screen.Fault != null)
        {
            ImGui.TextColored(Orange,"场景未就绪");
            ImGui.TextWrapped(p.Screen.Fault);
            if (ImGui.Button("重建原生银幕")) p.Rebuild();
        }
        else Sub(p.Screen.Status);

        if (ImGui.BeginTabBar("##CinemaTabs"))
        {
            if (ImGui.BeginTabItem("放映台")) { Playback(room,now); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("小队联映")) { Sharing(room,now); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("账号与画质")) { Personal(room); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("银幕与光照")) { Display(room); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("声音")) { Sound(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("诊断")) { Diagnostics(room,now); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextWrapped(p.LocalMessage ?? room.Notice);
    }

    private void Playback(CinemaRoom room,long now)
    {
        var c = p.Config;
        Heading("BILIBILI    /    点播");
        ImGui.SetNextItemWidth(-95);
        var go = ImGui.InputTextWithHint("##BV","BV 号、BV号 P2 或 B 站视频链接",ref input,1024,ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((Primary(room.HasVideo ? "加入队列" : "立即点播") || go) && p.Play(input)) input="";
        if (!room.Shared && room.Party.CanShare) Sub("现在只在本机播放。和队友一起看，请先去「小队联映」。");
        if (room.Authority && (room.Screen == null || room.Screen.Value.Scene != p.World.Scene))
        {
            if (ImGui.Button("在我面前放置空银幕")) p.Place();
            ImGui.SameLine(); Sub("也可以直接点播，自动放置。");
        }
        else if (room.Waiting) Sub("队长先开启联映，你会自动收到完整进度。");
        ImGui.Separator();
        if (room.Current is { } current)
        {
            var report = p.Report;
            var sample = report.Sample;
            if (trackToken != room.Token) { trackToken = room.Token; dragging = false; }
            Heading($"{current.Video}   /   {room.Party.Name(current.Requester)}");
            var label=p.Details(current.Video);
            if (label.Known)
            {
                ImGui.TextUnformatted(label.Short(54));
                if (label.PartCount > 0 && current.Video.Part > label.PartCount)
                    ImGui.TextColored(Amber,$"此视频只有 {label.PartCount} 个分 P。请核对分 P 或切换下一条。");
            }
            bool hasDuration = sample.Token == room.Token && sample.Ready && sample.Duration > 0;
            double duration = hasDuration ? sample.Duration : 0;
            if (!dragging) seek = (float)room.Clock.Position(now);
            var time = $"{Time(seek)}   /   {(hasDuration ? Time(duration) : "--:--")}";
            ImGui.SetNextItemWidth(-1);
            if (room.Authority && hasDuration)
            {
                ImGui.SliderFloat("##playhead",ref seek,0,(float)duration,time);
                dragging = ImGui.IsItemActive();
                if (ImGui.IsItemDeactivatedAfterEdit()) { room.Seek(seek,now); dragging=false; }
            }
            else ImGui.ProgressBar(duration > 0 ? Math.Clamp(seek/(float)duration,0,1) : 0,new Vector2(-1,0),time);
            var status = room.Status switch
            {
                RunState.Loading => "缓冲",
                RunState.Paused => "暂停",
                _ => "播放",
            };
            Sub($"房间：{status}    本机：{report.Message}");
            if (room.Authority)
            {
                if (Primary(room.Status == RunState.Paused ? "继续" : "暂停")) room.TogglePause(now);
                ImGui.SameLine();
                if (ImGui.Button("下一条")) room.Advance();
                ImGui.SameLine();
            }
            if (room.Shared)
            {
                ImGui.BeginDisabled(room.HasVoted(room.Party.Self));
                if (ImGui.Button($"投票跳过  {room.VoteCount}/{room.RequiredVotes}")) room.Vote(now);
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.Button(room.Authority ? "广播进度" : "重新同步")) room.RequestSync(now);
                ImGui.SameLine();
            }
            if (ImGui.Button("重载本机")) p.Reload();
        }
        else { Heading("当前未播放"); Sub("银幕可独立待机，点播后切换为视频。"); }
        ImGui.Spacing();
        ImGui.SetNextItemWidth(-135);
        float gain = c.Volume * 100;
        if (ImGui.SliderFloat("##quickvol",ref gain,0,100,"音量  %.0f%%")) { c.Volume = gain / 100; p.SaveLater(); }
        ImGui.SameLine(); Option(c.Muted,"本机静音",v=>c.Muted=v);
        Option(c.Danmaku,"显示弹幕",x=>c.Danmaku=x);
        ImGui.SameLine();
        if (ImGui.SmallButton("画质 / 官方弹幕开关")) p.Personal(LocalWindow.Quality);
        if(room.HasVideo && c.Danmaku && p.Report.OfficialDmOff)
            ImGui.TextColored(Amber,"B 站弹幕已关，请在官方窗口底栏打开。");
        if(room.HasVideo) Sub($"{p.Report.PathLabel}   ·   片源 {p.Report.FilmRate} / 取帧 {p.Report.Fps} / 上传 {p.Screen.UploadFps} FPS");
        ImGui.Separator();
        int waiting = Math.Max(0,room.Playlist.Count-1);
        Heading($"接下来    {waiting} / {Wire.MaxWaiting}");
        if (waiting == 0) Sub("队列为空，视频播完后回到待机画面。");
        else
        {
            if (room.Authority)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("清空等候")) room.ClearWaiting();
            }
            if (room.Shared) ImGui.TextWrapped("每人一张优先票，可改选或撤回。票多优先，同票看最早有效票；无票按点播发送顺序。");
            int rank = 0;
            foreach (int i in room.Order())
            {
                var item = room.Playlist[i];
                if (room.Shared)
                {
                    if (ImGui.SmallButton($"{(room.Picked(i) ? "撤票" : "优先")} {room.Score(i)}##pick{item.Video}")) room.Pick(i,now);
                    ImGui.SameLine();
                }
                if (room.Authority)
                {
                    if (ImGui.SmallButton($"移除##queue{item.Video}")) { room.Remove(i); break; }
                    ImGui.SameLine();
                }
                var details = p.Details(item.Video);
                var title = details.Known ? details.Short(26) : item.Video.ToString();
                var duration = details.Seconds>0 ? $"    {Time(details.Seconds)}" : "";
                ImGui.TextUnformatted($"{++rank:00}   {title}{duration}");
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"{item.Video}   /   {room.Party.Name(item.Requester)}");
                    if(details.Known) ImGui.TextUnformatted(details.Short(85));
                    ImGui.EndTooltip();
                }
            }
        }
    }

    private void Sharing(CinemaRoom room,long now)
    {
        var party = room.Party;
        Heading($"队长    /    {party.Name(party.Leader)}");
        if (!p.PartyReady) ImGui.TextColored(Amber,"正在更新小队，暂停发送。");
        ImGui.TextWrapped("队长用 /cinema host 在角色面前开房，队员用 /cinema party 加入。同一场景共享固定银幕，队长移动后银幕不动。");
        ImGui.Spacing();
        ImGui.TextColored(Amber,"开启后会自动向 /p 发布联映数据。");
        ImGui.TextWrapped("所有人都需安装新版并主动开启。仅本地隐藏协议行；没装插件的队友和服务器仍可见。请先征得队友同意。");
        if (!room.Shared)
        {
            if (party.IsLeader) Option(p.Config.TwoThirds,"跳过需要全队 2/3 票（默认过半）",v=>p.Config.TwoThirds=v);
            ImGui.BeginDisabled(!party.CanShare || !p.PartyReady);
            if (Primary(party.IsLeader ? "在我面前放置并开房" : "加入队长的联映")) p.Join();
            ImGui.EndDisabled();
            if (!party.CanShare) Sub("组建 2–8 人小队后可开启。");
        }
        else
        {
            if (room.Authority)
            {
                if (ImGui.Button("按我的位置重新放置")) p.Place();
                ImGui.SameLine();
            }
            if (Primary(room.Authority ? "发送完整快照" : "请求完整快照")) room.RequestSync(now);
            ImGui.SameLine();
            if (ImGui.Button(room.Authority ? "关闭房间" : "退出房间")) p.PackUp();
        }
        if (room.Screen is { } anchor)
            Sub($"固定坐标  {anchor.Center.X:F2}, {anchor.Center.Y:F2}, {anchor.Center.Z:F2}    宽 {anchor.Width:F2} m");
        ImGui.TextWrapped($"房主每 30 秒同步。偏差不超过 {ViewerAlignment.Tolerance:0} 秒不调整；超出后只校正有偏差的本机。两次同步之间的本机检查不发消息。");
        ImGui.BeginDisabled(p.Transport.Debug);
        Option(p.Config.HideProtocol,"本机自动隐藏有效的影院协议行",v=>p.Config.HideProtocol=v);
        ImGui.EndDisabled();
        DebugSwitch();
        ImGui.Separator();
        Heading($"小队成员    /    {party.Members.Length}");
        foreach (var member in party.Members)
        {
            var role = (member.Id == party.Leader ? "  ·  队长" : "") + (member.Id == party.Self ? "  ·  我" : "");
            var vote = room.HasVoted(member.Id) ? "  ·  已投跳过" : "";
            ImGui.TextUnformatted($"{member.Name}  @{member.World}{role}{vote}");
        }
        if (room.Shared && !room.Waiting) Sub($"跳过门槛：{room.RequiredVotes} 票（{(room.TwoThirds ? "2/3" : "过半")}）    ·    队列由队长确认");
    }

    private void Display(CinemaRoom room)
    {
        var c=p.Config;
        Heading("世界坐标    /    固定 16 : 9");
        if (room.Screen is { } s) Sub($"当前银幕  {s.Width:0.0} × {s.Height:0.0} m    地图 {s.Scene.Territory}    世界 {s.Scene.World}");
        ImGui.BeginDisabled(!room.Authority);
        Change(c.ScreenWorldWidth,"宽度",2,18,"%.1f m", x=>c.ScreenWorldWidth=x);
        Change(c.Distance,"前方距离",1,18,"%.1f m", x=>c.Distance=x);
        Change(c.Bottom,"底缘离地",-1,8,"%.1f m", x=>c.Bottom=x);
        Change(c.Turn,"额外转角",-180,180,"%.0f°", x=>c.Turn=x);
        if (Primary(room.Screen.HasValue ? "在我面前重新放置" : "放置银幕")) p.Place();
        ImGui.EndDisabled();
        if (!room.Authority) Sub("位置和尺寸跟随队长，下面的显示设置只影响自己。");
        ImGui.Separator();
        Heading("本机画面");
        Option(c.FastFrames,"D3D11 高速取帧",x=>c.FastFrames=x);
        ImGui.SameLine();
        Option(c.Danmaku,"显示弹幕",x=>c.Danmaku=x);
        Option(c.ShowTitles,"从 B 站获取本机队列标题和时长",v=>c.ShowTitles=v);
        Change(c.Brightness,"银幕亮度",.15f,1.8f,"%.2f ×",x=>c.Brightness=x);
        Option(c.Mirror,"水平翻转",v=>c.Mirror=v);
        ImGui.SameLine();
        int fps=c.TargetFps;
        ImGui.SetNextItemWidth(142);
        if (ImGui.SliderInt("帧率上限",ref fps,10,60,"%d FPS")) { c.TargetFps=fps; p.SaveLater(); }
        Sub($"{p.Report.PathLabel}    片源 {p.Report.FilmRate} / 取帧 {p.Report.Fps} / 上传 {p.Screen.UploadFps} FPS");
        if(c.FastFrames && p.Report.Engine=="兼容 JPEG")
            ImGui.TextColored(Amber,"当前电脑未启用高速路径，已切换兼容取帧。");
        ImGui.TextWrapped("高速模式只取影院自己的离屏播放器，跳过 JPEG 编解码。若黑屏，可关掉此项。");
        Heading("屏幕溢光    /    游戏场景点光源");
        if (!room.HasVideo && !room.Shared)
        {
            if (ImGui.Button(p.TestingLights ? "返回待机" : "显示双色测试图")) p.ToggleLightCard();
            ImGui.SameLine(); Sub("仅本机，无需联网。");
        }
        Option(c.Lights,"照亮地面和墙面",v=>c.Lights=v);
        ImGui.SameLine();
        Option(c.OnlyNight,"仅夜间",v=>c.OnlyNight=v);
        ImGui.BeginDisabled(!c.Lights);
        Change(c.LightPower,"溢光强度",0,2,"%.2f ×",x=>c.LightPower=x);
        Change(c.LightRange,"光照半径",2,12,"%.1f m",x=>c.LightRange=x);
        ImGui.EndDisabled();
        if (p.Screen.LightWarning != null) ImGui.TextWrapped(p.Screen.LightWarning);
        else Sub($"ET  {TimeSpan.FromSeconds(p.World.EtSeconds):hh\\:mm}    /    {p.Screen.LightCount} 盏灯    /    强度 {p.Screen.LightStrength:0.00}");
    }

    private void Personal(CinemaRoom room)
    {
        var c=p.Config;
        var info=p.Report;
        Heading("01   /   在此电脑登录哔哩哔哩");
        ImGui.TextWrapped("用自己的手机在官方页面扫码。完成后点「我已完成，刷新本机」，播放器会按房间进度接回。");
        if (Primary("打开 B 站登录")) p.Personal(LocalWindow.SignIn);
        ImGui.SameLine();
        if (ImGui.Button("管理账号 / 退出登录")) p.Personal(LocalWindow.Manage);
        if(p.LocalWindowOpen)
        {
            ImGui.SameLine();
            if(ImGui.Button("关窗口")) p.ClosePersonal();
        }
        if (p.AccountMessage is {} msg) { ImGui.Spacing(); ImGui.TextWrapped(msg); }
        ImGui.Spacing();
        Sub("账号窗口不投屏。登录仅存在本机独立的浏览器资料里。");
        ImGui.TextWrapped("队友各自登录、各自选画质。仅同步点播与放映信息，不共享账号、授权或画质。");
        ImGui.Separator();
        Heading("02   /   选择官方播放器");
        ImGui.BeginDisabled(p.LocalWindowOpen);
        if (ImGui.RadioButton("外链播放器",!c.UseWebPlayer) && c.UseWebPlayer)
        { c.UseWebPlayer=false; p.SaveLater(); if(room.HasVideo)p.Reload(); }
        ImGui.SameLine();
        if (ImGui.RadioButton("官网正片（更多画质选项）",c.UseWebPlayer) && !c.UseWebPlayer)
        { c.UseWebPlayer=true; p.SaveLater(); if(room.HasVideo)p.Reload(); }
        ImGui.EndDisabled();
        ImGui.TextWrapped("外链没有画质菜单时试试官网正片。点播后，在本机播放器底栏选择 B 站提供的档位，再点「返回银幕」。");
        ImGui.BeginDisabled(!room.HasVideo || !p.Screen.Active);
        if (Primary("选择画质 / 官方弹幕开关")) p.Personal(LocalWindow.Quality);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("按进度刷新")) p.Reload();
        ImGui.Spacing();
        ImGui.TextWrapped("可用档位取决于片源和账号权限。画质窗口打开时仅本机银幕定格，房间计时继续。");
        ImGui.Separator();
        Heading("03   /   银幕纹理");
        Option(c.Danmaku,"显示官方弹幕",v=>c.Danmaku=v);
        ImGui.SameLine();
        Sub(info.CommentState(c.Danmaku));
        ImGui.TextWrapped("没有弹幕时可打开上方官方窗口，确认弹幕总开关与屏蔽设置。弹幕来自本机 B 站，不向队伍发弹幕文本。");
        ImGui.BeginDisabled(p.LocalWindowOpen);
        Option(c.FullHD,"1080p 纹理（默认 720p）",x=>{c.FullHD=x;if(room.HasVideo)p.Reload();});
        ImGui.EndDisabled();
        var source=info.SourceWidth>0&&info.SourceHeight>0?$"{info.SourceWidth} × {info.SourceHeight}":"等待解码";
        Sub($"片源  {source}    /    纹理  {new DisplayFormat(c.FullHD)}    /    {info.PathLabel}");
        ImGui.TextWrapped("纹理分辨率不是片源清晰度。帧率和高速取帧见「银幕与光照」。提高上限不会给低帧率视频补帧。");
    }

    private void Sound()
    {
        var c = p.Config;
        Heading("本机声音    /    以角色位置为准");
        Option(c.Muted,"静音，继续同步进度",v=>c.Muted=v);
        Change(c.Volume*100,"主音量",0,100,"%.0f%%",x=>c.Volume=x/100f);
        Change(c.Near,"原音量范围",0,10,"%.1f m",x=>c.Near=x);
        Change(c.Far,"完全无声距离",c.Near+1,60,"%.1f m",x=>c.Far=x);
        ImGui.Spacing();
        var where = float.IsFinite(p.Distance) ? $"距银幕  {p.Distance:0.0} m" : "不在银幕附近";
        Sub(where);
        ImGui.ProgressBar((float)Math.Clamp(p.Report.Audio,0,1),new(-1,0),$"有效音量  {p.Report.Audio:P0}");
        ImGui.TextWrapped("距离按角色耳部到屏幕矩形最近点计算，走到宽银幕的边缘也能听清。离开当前场景、收屏或达到无声距离时静音。");
        ImGui.Separator();
        Heading("银幕双扬声器    /    方位跟随镜头");
        Option(c.RoomStereo,"空间立体声",v=>c.RoomStereo=v);
        ImGui.SameLine();
        if(!c.RoomStereo) Sub("原声 + 距离衰减");
        else if(p.Report.Spatial) ImGui.TextColored(Mint,"正在按左右扬声器混音");
        else if(p.Report.Sample.Ready) ImGui.TextColored(Amber,"当前播放器使用原声");
        else Sub("待播放");
        ImGui.BeginDisabled(!c.RoomStereo);
        Change(c.SpeakerWidth*100,"扬声器间距",0,100,"%.0f%%",x=>c.SpeakerWidth=x/100);
        ImGui.EndDisabled();
        if (p.Report.Spatial)
        {
            var m=p.Speakers;
            var l=(float)p.Report.Audio*m.Left;
            var r=(float)p.Report.Audio*m.Right;
            ImGui.ProgressBar(Math.Clamp(l,0,1),new(-1,0),$"左侧增益    {l:P0}");
            ImGui.ProgressBar(Math.Clamp(r,0,1),new(-1,0),$"右侧增益    {r:P0}");
        }
        ImGui.TextWrapped("声音来自银幕两侧。转头时声像移动，背面更柔和。滑到 0% 合为中央声源。若片源不允许混音则保留原声；异常时关闭此项后重载。");
    }

    private void DebugSwitch()
    {
        bool enabled=p.Transport.Debug;
        if (ImGui.Checkbox("DEBUG   /   在小队聊天显示影院报文原文",ref enabled))
            p.Transport.SetDebug(enabled);
        if (enabled) ImGui.TextColored(Amber,"只在本机显示，详见「诊断」。关闭或退出角色后清空记录。");
    }

    private void Diagnostics(CinemaRoom room,long now)
    {
        var info = p.Report;
        static string Ago(long then,long tick) => then <= 0 ? "—" : $"{Math.Max(0,tick-then)/1000.0:0.0}s 前";
        Heading("XIVCINEMA   0.6.0    /    API 15");
        ImGui.TextWrapped(p.Screen.Status);
        ImGui.TextUnformatted($"原生实例：{(p.Screen.Active?"已创建":"未创建")}    材质上传：{p.Screen.UploadedFrames} 帧    {Ago(p.Screen.LastUpload,now)}");
        ImGui.TextUnformatted($"浏览器：{info.Message}    {info.PathLabel}    片源 {info.FilmRate} / 取帧 {info.Fps} / 上传 {p.Screen.UploadFps} FPS");
        Sub($"浏览器丢帧 {info.LostRate}/秒    ·    {info.CommentState(p.Config.Danmaku)}");
        Sub($"{(p.Config.UseWebPlayer?"官网正片":"外链播放器")}   ·   {info.SourceWidth} × {info.SourceHeight}   ·   {(info.Spatial?"空间立体声":"原声")}");
        Sub($"WebView2   ·   {p.ExitStatus}");
        if (info.Sample.Ready)
        {
            var drift = info.Sample.Seconds - room.Clock.Position(info.Sample.At);
            ImGui.TextUnformatted($"进度偏差：{drift:+0.00;-0.00;0.00}s    播放速率：{info.Rate:0.000} ×");
        }
        if (ImGui.Button("重建银幕和灯光")) p.Rebuild();
        ImGui.SameLine(); if (ImGui.Button("重新加载播放器")) p.Reload();
        Heading("小队通信    /    XC2");
        var t = p.Transport;
        ImGui.TextUnformatted($"排队 {room.Pending}    已提交 {t.Submitted}    自己回显 {t.Echoed}    已接收 {t.Accepted}");
        ImGui.TextUnformatted($"已隐藏 {t.Hidden}    发件人未识别 {t.Unresolved}    忽略 {t.Ignored}");
        ImGui.TextUnformatted($"最后提交：{Ago(t.LastSubmit,now)}    上次房主快照：{Ago(room.LastReceived,now)}");
        ImGui.TextWrapped("每 30 秒广播一次；操作会合并，间隔至少 3.5 秒，限频时可能延后。已提交不等于服务器已送达。");
        if (room.Shared && room.Authority && room.NextPulse>0)
            Sub($"下次例行广播   {Math.Max(0,room.NextPulse-now)/1000d:F1}s");
        else if (room.Shared && !room.Authority)
        {
            var v=p.Viewer;
            Sub($"快照核对 {v.Checks} 次    本机检查 {v.LocalProbes} 次    容差 ±{ViewerAlignment.Tolerance:0.000} 秒");
            Sub($"刷新 {v.Refreshes} 次    页内重新定位 {v.Reacquired} 次");
            if (v.LastDelta is double delta)
                ImGui.TextColored(CinemaRoom.OutsideTolerance(delta)?Amber:Mint,$"上次判定 {delta:+0.000;-0.000;0.000}s   ·   {v.LastAction}");
        }
        DebugSwitch();
        if (t.Debug)
        {
            Heading($"最近报文   /   {t.Trace.Count} 条");
            if (t.Trace.Count==0) Sub("等待有效的 [XC2] 报文。打开 DEBUG 本身不会发消息。");
            foreach (var entry in t.Trace)
            {
                ImGui.Separator();
                ImGui.TextColored(Mint,entry.Header);
                ImGui.TextWrapped(entry.Description);
                ImGui.TextWrapped(entry.Line);
            }
        }
        Heading("快捷命令");
        ImGui.TextUnformatted("/cinema bv BV号 P2     /cinema place     /cinema mute");
        ImGui.TextUnformatted("/cinema login    /cinema quality    /cinema stereo");
        ImGui.TextUnformatted("/cinema fps 60    /cinema dm    /cinema fast");
        ImGui.TextUnformatted("/cinema party    /cinema sync    /cinema vote    /cinema off");
        ImGui.TextUnformatted("/cinema host    /cinema debug on    /cinema debug off");
    }
}
