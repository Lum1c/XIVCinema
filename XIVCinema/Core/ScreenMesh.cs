using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVCinema.Core;

internal readonly record struct MeshVertex(Vector3 Position, Vector3 Normal, Vector3 Tangent, Vector2 Uv);
internal readonly record struct ScreenTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public static ScreenTransform From(ScreenPose pose) => new(pose.Center, pose.Rotation, new Vector3(pose.Width / 16f));
    public Vector3 Transform(Vector3 p) => Position + Vector3.Transform(p * Scale, Rotation);
}

/// <summary>
/// A closed 16:9 shell. Two outward UV layouts keep text readable on the reverse side.
/// All quads use actual indices. The last 16 texture columns are reserved for trim materials.
/// </summary>
internal sealed record ScreenMesh(MeshVertex[] Vertices, ushort[] Indices)
{
    public const int Width = 1280, Height = 720, AtlasWidth = Width + 16;
    public const int VideoBytes = Width * Height * 4;
    public const float HalfDepth = .075f;
    public Vector3 ClipBoxCenter => Vector3.Zero;
    public Vector3 ClipBoxExtent => new(17f, 10f, 1f);
    public const uint Charcoal = 0xFF101722, Rim = 0xFF343E4A, Edge = 0xFF18222D, Light = 0xFF59DECB;
    public static ScreenMesh Build(bool flip = false)
    {
        var vertices = new List<MeshVertex>(96);
        var indices = new List<ushort>(144);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int swatch)
        {
            var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            var t = Vector3.Normalize(b - a);
            var uv = new Vector2((Width + 4 * swatch + 2f) / AtlasWidth, .5f);
            float left = 1f / AtlasWidth, right = (Width - 1f) / AtlasWidth;
            if (flip) (left, right) = (right, left);
            var first = vertices.Count;
            vertices.Add(new(a, n, t, swatch < 0 ? new(left, 1f) : uv));
            vertices.Add(new(b, n, t, swatch < 0 ? new(right, 1f) : uv));
            vertices.Add(new(c, n, t, swatch < 0 ? new(right, 0f) : uv));
            vertices.Add(new(d, n, t, swatch < 0 ? new(left, 0f) : uv));
            foreach (var k in new[] { 0, 1, 2, 0, 2, 3 }) indices.Add(checked((ushort)(first + k)));
        }
        static Vector3[] Rect(float margin, float z, int side)
        {
            var x = (8 + margin) * side;
            var y = 4.5f + margin;
            return [new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z)];
        }
        foreach (var sign in new[] { 1, -1 })
        {
            var inside = Rect(0, sign * HalfDepth, sign);
            var frame = Rect(.09f, sign * HalfDepth, sign);
            var bevel = Rect(.115f, sign * (HalfDepth - .025f), sign);
            Quad(inside[0], inside[1], inside[2], inside[3], -1);
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                Quad(frame[i], frame[j], inside[j], inside[i], 0);
                Quad(bevel[i], bevel[j], frame[j], frame[i], 1);
            }
            // A flush status light built into the bottom rail.
            var z = sign * (HalfDepth + .003f);
            Quad(new(-.16f * sign, -4.552f, z), new(.16f * sign, -4.552f, z),
                 new(.16f * sign, -4.535f, z), new(-.16f * sign, -4.535f, z), 3);
        }
        var front = Rect(.115f, HalfDepth - .025f, 1);
        var back = Rect(.115f, .025f - HalfDepth, 1);
        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) % 4;
            Quad(back[i], back[j], front[j], front[i], 2);
        }
        return new(vertices.ToArray(), indices.ToArray());
    }
}
