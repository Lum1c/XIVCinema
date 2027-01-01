using System;
using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using XIVCinema.Core;

namespace XIVCinema.Player;

/// <summary>Single-producer/single-consumer buffer. Stale frames are dropped, never queued.</summary>
internal sealed class VideoFrame(long token, DisplayFormat format = default) : IDisposable
{
    private byte[]? bytes = ArrayPool<byte>.Shared.Rent(format.Bytes);
    public long Token { get; } = token;
    public DisplayFormat Format { get; } = format;
    public Span<byte> Pixels => (bytes ?? throw new ObjectDisposedException(nameof(VideoFrame))).AsSpan(0, Format.Bytes);
    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref bytes, null);
        if (buffer != null) ArrayPool<byte>.Shared.Return(buffer);
    }

    public static VideoFrame Decode(Stream jpeg, long token, DisplayFormat output = default)
    {
        using var bitmap = new Bitmap(jpeg, false);
        if (bitmap.Width != output.Width || bitmap.Height != output.Height)
        {
            if (bitmap.Width <= 0 || bitmap.Height <= 0 || bitmap.Width > 4096 || bitmap.Height > 4096)
                throw new InvalidDataException("WebView2 画面大小异常。");
            using var resized = new Bitmap(bitmap, output.Width, output.Height);
            return FromBitmap(resized, token);
        }
        return FromBitmap(bitmap, token);
    }

    public static unsafe VideoFrame FromBitmap(Bitmap bitmap, long token)
    {
        var output=new DisplayFormat(bitmap.Width==1920);
        if (bitmap.Width != output.Width || bitmap.Height != output.Height) throw new InvalidDataException();
        var frame = new VideoFrame(token,output);
        try
        {
            var bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int row = output.RowBytes;
                if (Math.Abs(bits.Stride) < row) throw new InvalidDataException("Invalid bitmap stride");
                var span = frame.Pixels;
                if (bits.Stride == row)
                    new ReadOnlySpan<byte>((void*)bits.Scan0, span.Length).CopyTo(span);
                else for (int i = 0; i < output.Height; i++)
                    new ReadOnlySpan<byte>((byte*)bits.Scan0 + i * bits.Stride, row).CopyTo(span[(i * row)..]);
            }
            finally { bitmap.UnlockBits(bits); }
            return frame;
        }
        catch { frame.Dispose(); throw; }
    }

    public unsafe VideoFrame Resize(DisplayFormat format)
    {
        fixed(byte* first=Pixels)
        {
            using var source=new Bitmap(Format.Width,Format.Height,Format.RowBytes,PixelFormat.Format32bppArgb,(nint)first);
            using var result=new Bitmap(source,format.Width,format.Height);
            return FromBitmap(result,Token);
        }
    }
}

internal sealed class Mailbox : IDisposable
{
    private VideoFrame? latest;
    public void Publish(VideoFrame value) => Interlocked.Exchange(ref latest, value)?.Dispose();
    public VideoFrame? Take() => Interlocked.Exchange(ref latest, null);
    public void Dispose() => Take()?.Dispose();
}
