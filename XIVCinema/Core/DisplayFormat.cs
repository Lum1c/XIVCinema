using System;

namespace XIVCinema.Core;

/// <summary>Atlas UVs are invariant: 1280 + 4x4 trim pixels or 1920 + 4x6 trim pixels.</summary>
internal readonly record struct DisplayFormat(bool FullHD)
{
    public int Width => FullHD ? 1920 : ScreenMesh.Width;
    public int Height => FullHD ? 1080 : ScreenMesh.Height;
    public int Patch => FullHD ? 6 : 4;
    public int AtlasWidth => Width + Patch*4;
    public int RowBytes => Width*4;
    public int Bytes => RowBytes*Height;
    public static readonly DisplayFormat Hd = new(false);
    public static readonly DisplayFormat Fhd = new(true);
    public static DisplayFormat For(int length) => length == Fhd.Bytes ? Fhd :
        length == Hd.Bytes ? Hd : throw new ArgumentException("Unsupported video buffer length");
    public override string ToString() => FullHD ? "1920 × 1080" : "1280 × 720";
}