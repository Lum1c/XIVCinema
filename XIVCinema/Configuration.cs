using System;
using Dalamud.Configuration;

namespace XIVCinema;

/// <summary>Only local settings persist. Joining a party room and publishing chat always require a fresh opt-in.</summary>
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 4;
    public float ScreenWorldWidth { get; set; } = 6;
    public float Distance { get; set; } = 4.5f;
    public float Bottom { get; set; } = .5f;
    public float Turn { get; set; }
    public bool Mirror { get; set; }
    public float Brightness { get; set; } = .85f;
    public float Volume { get; set; } = .55f;
    public bool Muted { get; set; }
    public float Near { get; set; } = 3;
    public float Far { get; set; } = 25;
    public bool RoomStereo { get; set; } = true;
    public float SpeakerWidth { get; set; } = 1;
    public bool Lights { get; set; } = true;
    public bool OnlyNight { get; set; }
    public float LightPower { get; set; } = .85f;
    public float LightRange { get; set; } = 6.5f;
    public int TargetFps { get; set; } = 60;
    public bool FastFrames { get; set; } = true;
    public bool Danmaku { get; set; } = true;
    public bool HideProtocol { get; set; } = true;
    public bool TwoThirds { get; set; }
    public bool ShowTitles { get; set; } = true;
    public bool FullHD { get; set; }
    public bool UseWebPlayer { get; set; }
    internal Configuration Snapshot() => (Configuration)MemberwiseClone();
    public void Sanitize()
    {
        static float Safe(float v, float low, float high, float normal) => float.IsFinite(v) ? Math.Clamp(v,low,high) : normal;
        // Promote the old capture default/ceiling only once. A lower custom frame cap
        // and a 24/30 FPS choice made in this version are retained.
        if (Version<4 && (TargetFps==24 || TargetFps==30)) TargetFps=60;
        Version = 4;
        ScreenWorldWidth = Safe(ScreenWorldWidth,2,18,6);
        Distance = Safe(Distance,1,18,4.5f);
        Bottom = Safe(Bottom,-1,8,.5f);
        Turn = Safe(Turn,-180,180,0);
        Brightness = Safe(Brightness,.15f,1.8f,.85f);
        Volume = Safe(Volume,0,1,.55f);
        Near = Safe(Near,0,10,3);
        Far = Safe(Far,Near+1,60,25);
        SpeakerWidth = Safe(SpeakerWidth,0,1,1);
        LightPower = Safe(LightPower,0,2,.85f);
        LightRange = Safe(LightRange,2,12,6.5f);
        TargetFps = Math.Clamp(TargetFps,10,60);
    }
}
