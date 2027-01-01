using System;
using System.Numerics;

namespace XIVCinema.Core;

/// <summary>
/// Two world-fixed emitters. Matrix rows are inputs: LL/LR are the left speaker's contribution
/// at the two ears; RL/RR are the right one's. Distance and hard mute are a separate master.
/// </summary>
internal readonly record struct StereoMix(bool Enabled, float LL, float LR, float RL, float RR, float HighHz)
{
    public static readonly StereoMix Dry = new(false, 1, 0, 0, 1, 22000);
    public float Left => Enabled ? LL + RL : 1;
    public float Right => Enabled ? LR + RR : 1;
    public float Pan => (Right - Left) / Math.Max(Left + Right, .001f);

    // A horizontal right vector from the active view matrix. Zooming the camera cannot
    // change the avatar's distance or gain. The fallback looks in the avatar's heading.
    public static Vector3 ViewRight(float m11, float m31, float heading)
    {
        var r = new Vector3(m11, 0, m31);
        if (r.LengthSquared() is > .01f and < 4f) return Vector3.Normalize(r);
        if (!float.IsFinite(heading)) return Vector3.UnitX;
        return new(-MathF.Cos(heading), 0, MathF.Sin(heading));
    }

    public static StereoMix Place(ScreenPose screen, Vector3 ears, Vector3 cameraRight, bool mirror, float separation)
    {
        if (!screen.Valid || !float.IsFinite(ears.LengthSquared()) || !float.IsFinite(separation) ||
            !(cameraRight.LengthSquared() is > .1f and < 4f)) return Dry;
        var right = Vector3.Normalize(cameraRight);
        var forward = Vector3.Cross(Vector3.UnitY, right);
        var toTV = screen.Center - ears;
        var along = Vector3.Dot(-toTV, screen.Normal);
        var distance = MathF.Sqrt(.36f + toTV.LengthSquared());
        var facingAway = Math.Clamp(-Vector3.Dot(forward, toTV) / distance, 0, 1);
        var rear = Math.Clamp(-along / distance, 0, 1);
        var oblique = 1 - Math.Clamp(MathF.Abs(along) / distance, 0, 1);

        // Match the double-sided readable UVs (and optional flip). Blend the two sides
        // through the plane instead of hard-swapping channels when crossing it.
        var orientation = Math.Clamp(along / .60f, -1f, 1f) * (mirror ? -1 : 1);
        var offset = screen.Right * (screen.Width * .42f * Math.Clamp(separation, 0f, 1f) * orientation);
        var lowRail = toTV - Vector3.UnitY * (screen.Height * .27f);
        var l = lowRail - offset;
        var r = lowRail + offset;
        var dl = MathF.Sqrt(l.LengthSquared() + .36f);
        var dr = MathF.Sqrt(r.LengthSquared() + .36f);
        var closest = Math.Min(dl,dr);

        Vector2 PanSpeaker(Vector3 relative, float range)
        {
            // Equal-power pan with a small opposite-ear component even at 90 degrees.
            float pan = Math.Clamp(Vector3.Dot(right, relative) / range, -1, 1) * .955f;
            var angle = (pan + 1) * (MathF.PI / 4);
            var localGain = MathF.Sqrt((closest + 2f) / (range + 2f));
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * localGain;
        }
        var a = PanSpeaker(l,dl);
        var b = PanSpeaker(r,dr);
        // For correlated L/R (including mono upmix) neither ear can exceed the master.
        var peak = MathF.Max(1,MathF.Max(a.X + b.X,a.Y + b.Y));
        var scale = (1 - .21f * rear - .12f * facingAway - .10f * oblique) / peak;
        float cutoff = Math.Clamp(21000 - 14200 * rear - 10500 * facingAway - 6200 * oblique, 3800, 21000);
        return new(true,a.X * scale,a.Y * scale,b.X * scale,b.Y * scale,cutoff);
    }
}