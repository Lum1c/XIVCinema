using System;
using System.Globalization;
using System.Numerics;

namespace XIVCinema.Core;

/// <summary>No script, URL, title or cookie is shared. Everything is reduced to a BV and part.</summary>
internal readonly record struct Video(string Id, ushort Part)
{
    public const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    public const int MaxPart = 999;
    public bool Valid => Part is >= 1 and <= MaxPart && IsBv(Id);
    public override string ToString() => Part == 1 ? Id : $"{Id} · P{Part}";
    public string PlayerUri => Valid
        ? FormattableString.Invariant($"https://player.bilibili.com/player.html?isOutside=true&bvid={Id}&p={Part}&autoplay=1&muted=1&danmaku=1&poster=0")
        : throw new InvalidOperationException("Invalid BV");
    public string SiteUri => Valid
        ? FormattableString.Invariant($"https://www.bilibili.com/video/{Id}/?p={Part}")
        : throw new InvalidOperationException("Invalid BV");
    public string Address(bool site) => site ? SiteUri : PlayerUri;
    public bool AllowsPlayer(string? target, bool site)
    {
        if (!site) return AllowsNavigation(target);
        return Uri.TryCreate(target,UriKind.Absolute,out var uri) && uri.Scheme==Uri.UriSchemeHttps &&
            uri.IdnHost=="www.bilibili.com" && uri.IsDefaultPort && uri.UserInfo.Length==0 &&
            uri.AbsolutePath.TrimEnd('/') == "/video/"+Id && TryParse(target,out var parsed) && parsed==this;
    }

    private static bool IsBv(string? id)
    {
        if (id is not { Length: 12 } || !id.StartsWith("BV", StringComparison.Ordinal)) return false;
        foreach (var c in id.AsSpan(2)) if (!char.IsAsciiLetterOrDigit(c)) return false;
        return true;
    }

    public static bool TryParse(string? input, out Video result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(input) || input.Length > 1024) return false;
        var s = input.Trim();
        foreach (var c in s) if (char.IsControl(c) || c == '\\') return false;
        string? id = null;
        var embedded = false;
        string query;
        if (s.StartsWith("BV", StringComparison.OrdinalIgnoreCase))
        {
            var index = s.IndexOfAny(['?', ' ', ':', '#']);
            id = "BV" + s[2..(index < 0 ? s.Length : index)];
            query = index < 0 ? "" : s[(index + 1)..].Trim();
            if (index >= 0 && s[index] != '?')
            {
                if (query.StartsWith('p') || query.StartsWith('P')) query = query[1..];
                query = "p=" + query;
            }
        }
        else
        {
            if (!s.Contains("://", StringComparison.Ordinal)) s = "https://" + s;
            if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
                !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
            query = uri.Query.TrimStart('?');
            if (uri.IdnHost is "bilibili.com" or "www.bilibili.com" or "m.bilibili.com")
            {
                var path = uri.AbsolutePath.TrimEnd('/');
                if (!path.StartsWith("/video/", StringComparison.Ordinal)) return false;
                id = path[7..];
            }
            else if (uri.IdnHost == "player.bilibili.com" && uri.AbsolutePath == "/player.html") embedded = true;
            else return false;
        }
        ushort part = 1;
        bool gotPart = false;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var sep = pair.IndexOf('=');
            var key = sep < 0 ? pair : pair[..sep];
            var value = sep < 0 ? "" : pair[(sep + 1)..];
            if (key is "p" or "page")
            {
                if (gotPart || !ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out part)
                    || part is < 1 or > MaxPart) return false;
                gotPart = true;
            }
            if (key == "bvid")
            {
                if (!embedded || id != null) return false;
                id = value;
            }
        }
        if (!IsBv(id)) return false;
        result = new Video(id!, part);
        return true;
    }

    public bool AllowsNavigation(string? target)
        => Uri.TryCreate(target, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
           u.IdnHost == "player.bilibili.com" && u.AbsolutePath == "/player.html" &&
           u.Query == new Uri(PlayerUri).Query && u.IsDefaultPort && u.UserInfo.Length == 0;
}

internal readonly record struct SceneKey(ushort Territory, ushort World, uint Instance)
{
    public bool Valid => Territory != 0 && World != 0;
}

/// <summary>The anchor is the centre, not a billboard or a moving offset from an actor.</summary>
internal readonly record struct ScreenPose(SceneKey Scene, Vector3 Center, float Yaw, float Width)
{
    public float Height => Width * 9f / 16f;
    public Quaternion Rotation => Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw);
    public Vector3 Normal => Vector3.Transform(Vector3.UnitZ, Rotation);
    public Vector3 Right => Vector3.Transform(Vector3.UnitX, Rotation);
    public bool Valid => Scene.Valid && float.IsFinite(Yaw) && MathF.Abs(Yaw) <= MathF.PI + .001f &&
        Width is >= 2 and <= 18 && MathF.Abs(Center.X) < 20000 && MathF.Abs(Center.Y) < 20000 && MathF.Abs(Center.Z) < 20000;

    // Resolve from the leader's actor exactly once. Even the leader renders the
    // quantized world transform, never a new offset from a moving party member.
    public ScreenPose SharedAnchor() => new(Scene,
        new Vector3(MathF.Round(Center.X*100),MathF.Round(Center.Y*100),MathF.Round(Center.Z*100))/100,
        MathF.Round(Yaw*10000)/10000, MathF.Round(Width*100)/100);

    public static ScreenPose Place(SceneKey scene, Vector3 player, float heading, float width, float distance, float bottom, float turn)
    {
        var forward = new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading));
        var pos = player + forward * distance + Vector3.UnitY * (bottom + width * 9f / 32f);
        return new ScreenPose(scene, pos, MathF.IEEERemainder(heading + MathF.PI + turn * MathF.PI / 180, MathF.Tau), width);
    }

    // Nearest point on the rectangle: a listener at a wide screen's edge is still close.
    public float DistanceTo(Vector3 ears)
    {
        var d = ears - Center;
        var x = MathF.Max(0, MathF.Abs(Vector3.Dot(d, Right)) - Width * .5f);
        var y = MathF.Max(0, MathF.Abs(d.Y) - Height * .5f);
        var z = Vector3.Dot(d, Normal);
        return MathF.Sqrt(x * x + y * y + z * z);
    }
}

internal static class AudioFalloff
{
    public static float Level(float distance, float near, float far, float volume, bool muted)
    {
        if (muted || !float.IsFinite(distance) || !float.IsFinite(near) || !float.IsFinite(far) ||
            !float.IsFinite(volume) || far <= near || distance >= far) return 0;
        var t = Math.Clamp((distance - near) / (far - near), 0f, 1f);
        return Math.Clamp(volume, 0f, 1f) * (1 - t * t * (3 - 2 * t));
    }
}

internal readonly record struct Timeline(double Seconds, long At, bool Running)
{
    public const int MaxSeconds = 7 * 24 * 60 * 60;
    public double Position(long now) => Math.Clamp(Seconds + (Running ? Math.Max(0L, now - At) * 0.001 : 0), 0, MaxSeconds);
    public Timeline Freeze(long now) => new(Position(now), now, false);
}

internal readonly record struct Adjustment(double? Seek, double Rate)
{
    public static Adjustment For(double actual, double desired, bool running, bool force = false)
    {
        var error = desired - actual;
        var gap = Math.Abs(error);
        if (gap > (force || !running ? 0.08 : 1.25)) return new(desired, 1);
        if (!running || gap <= .12) return new(null, 1);
        return new(null, 1 + Math.Clamp(error * .09, -.065, .065));
    }
}
