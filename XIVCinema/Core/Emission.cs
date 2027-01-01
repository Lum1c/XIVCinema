using System;
using System.Numerics;

namespace XIVCinema.Core;

internal readonly record struct Emitter(Vector3 Position, Vector3 Color, float Intensity, float Radius);

/// <summary>Local, linear-light radiance. No framebuffer readback; sample the very frame uploaded to the game.</summary>
internal readonly record struct Emission(Vector3 Left, Vector3 Lower, Vector3 Right)
{
    private static readonly float[] Srgb = BuildTable();
    private static float[] BuildTable()
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++)
        {
            float c = i / 255f;
            t[i] = c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
        }
        return t;
    }

    public Vector3 this[int i] => i switch { 0 => Left, 1 => Lower, 2 => Right, _ => throw new ArgumentOutOfRangeException() };

    public static Emission Sample(ReadOnlySpan<byte> pixels, bool flipHorizontal = false)
    {
        if (pixels.Length != ScreenMesh.VideoBytes && pixels.Length != DisplayFormat.Fhd.Bytes) return default;
        var format = DisplayFormat.For(pixels.Length);
        int step = format.FullHD ? 48 : 32;
        // 40x22 sample lattice. Ignore the outermost pixels; letterbox bars contribute no energy.
        Span<Vector3> rgb = stackalloc Vector3[3];
        Span<float> total = stackalloc float[3];
        rgb.Clear(); total.Clear();
        for (int y = step / 2; y < format.Height - step/4; y += step)
        for (int x = step / 2; x < format.Width; x += step)
        {
            int j = (y * format.Width + x) * 4;
            var c = new Vector3(Srgb[pixels[j+2]], Srgb[pixels[j+1]], Srgb[pixels[j]]);
            float u = (float)x / format.Width, v = (float)y / format.Height;
            float left = MathF.Max(0, 1 - 1.7f * u);
            float right = MathF.Max(0, 1 - 1.7f * (1 - u));
            float lower = (.14f + v * v) * (1 - MathF.Abs(u - .5f) * 1.6f);
            rgb[0] += c * left; total[0] += left;
            rgb[1] += c * lower; total[1] += lower;
            rgb[2] += c * right; total[2] += right;
        }
        static Vector3 Normalize(Vector3 x)
        {
            x = Vector3.Max(x - new Vector3(.0025f), Vector3.Zero);
            return new(MathF.Sqrt(x.X), MathF.Sqrt(x.Y), MathF.Sqrt(x.Z));
        }
        var a = Normalize(rgb[0] / total[0]);
        var b = Normalize(rgb[1] / total[1]);
        var c2 = Normalize(rgb[2] / total[2]);
        return flipHorizontal ? new(c2, b, a) : new(a, b, c2);
    }

    public static float DayFactor(float seconds, bool indoor, bool nightOnly)
    {
        if (!float.IsFinite(seconds)) return 0;
        float hour = (seconds / 3600f % 24f + 24f) % 24f;
        static float Ramp(float x) { float t = Math.Clamp(x, 0, 1); return t*t*(3-2*t); }
        float night = MathF.Max(1 - Ramp((hour - 4.5f) / 2.75f), Ramp((hour - 17.25f) / 2.75f));
        float baseLevel = nightOnly ? 0 : indoor ? .72f : .06f;
        return baseLevel + (1 - baseLevel) * night;
    }

    public Emission Smooth(Emission target, float seconds)
    {
        static Vector3 Mix(Vector3 old, Vector3 next, float dt)
        {
            float tau = next.LengthSquared() > old.LengthSquared() ? .24f : .38f;
            return Vector3.Lerp(old, next, 1 - MathF.Exp(-Math.Clamp(dt, 0, .15f) / tau));
        }
        return new(Mix(Left,target.Left,seconds), Mix(Lower,target.Lower,seconds), Mix(Right,target.Right,seconds));
    }

    // Emit from the display, not the camera. Point lights work on both viewing sides.
    public static Vector3 Source(ScreenPose screen, int slot)
    {
        var lower = screen.Center - Vector3.UnitY * (screen.Height * (slot == 1 ? .36f : .10f));
        return lower + screen.Right * ((slot - 1) * .31f * screen.Width);
    }

    public Emitter Describe(ScreenPose screen, int slot, float strength, float radius)
    {
        var rgb = this[slot];
        return new(Source(screen, slot), rgb * (slot == 1 ? 9f : 11.5f),
            rgb.LengthSquared() < .0001f ? 0f : Math.Clamp(strength, 0f, 2f),
            Math.Clamp(radius, 2f, 12f) * (slot == 1 ? .84f : 1f));
    }
}
