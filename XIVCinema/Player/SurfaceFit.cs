using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using XIVCinema.Core;

namespace XIVCinema.Player;

/// <summary>
/// Correct a known off-screen composition shape only. Some cold starts produce a valid
/// 3/4-size visual at the top left of a full-size HWND, then return to native size.
/// Expand it locally without seeking, refreshing the site or re-encoding any frame.
/// This path is only used on the cinema's private frame worker.
/// </summary>
internal static class SurfaceFit
{
    public static VideoFrame Expand(VideoFrame source)
    {
        var output=new VideoFrame(source.Token,source.Format);
        try
        {
            Expand(source.Pixels,source.Format.RowBytes,source.Format,output.Pixels);
            return output;
        }
        catch{output.Dispose();throw;}
    }

    public static unsafe void Expand(ReadOnlySpan<byte> source,int pitch,DisplayFormat format,
        Span<byte> dst,bool scalar=false)
    {
        int w=format.Width,h=format.Height;
        int sw=w*3/4,sh=h*3/4;
        if(pitch<sw*4 || source.Length<(long)(sh-1)*pitch+sw*4 || dst.Length!=format.Bytes ||
            (w&3)!=0 || (h&3)!=0 || source.Overlaps(dst))
            throw new ArgumentException("Unexpected cinema row layout");
        var wx=Vector256.Create((short)1,1,1,1,3,3,3,3,5,5,5,5,7,7,7,7);
        var rx=Vector256.Create((short)7,7,7,7,5,5,5,5,3,3,3,3,1,1,1,1);
        var rounding=Vector256.Create((short)32);
        fixed(byte* data=source)
        fixed(byte* outp=dst)
        for(int y=0;y<h;y++)
        {
            int v=6*y-1,j=v>>3,t=v&7;
            var a=data+Math.Clamp(j,0,sh-1)*pitch;
            var b=data+Math.Clamp(j+1,0,sh-1)*pitch;
            var row=outp+(long)y*w*4;
            int x=0;
            if(Avx2.IsSupported && !scalar)
            {
                // Pixel centres at x * 3/4 - 1/8: four output pixels per three inputs.
                // Keep both interpolation passes in 16 bits; round once at the end.
                var top=Vector256.Create((short)(8-t));
                var bottom=Vector256.Create((short)t);
                for(;x<4;x++)Pixel(a,b,row,sw,x,t);
                for(int k=12;x<w-4;x+=4,k+=12)
                {
                    var a0=Avx2.ConvertToVector256Int16(a+k-4);
                    var a1=Avx2.ConvertToVector256Int16(a+k);
                    var b0=Avx2.ConvertToVector256Int16(b+k-4);
                    var b1=Avx2.ConvertToVector256Int16(b+k);
                    var va=Avx2.Add(Avx2.MultiplyLow(a0,wx),Avx2.MultiplyLow(a1,rx));
                    var vb=Avx2.Add(Avx2.MultiplyLow(b0,wx),Avx2.MultiplyLow(b1,rx));
                    var pixels=Avx2.Add(rounding,Avx2.Add(Avx2.MultiplyLow(va,top),Avx2.MultiplyLow(vb,bottom)));
                    var result=Avx2.ShiftRightLogical(pixels,6);
                    Sse2.Store(row+x*4,Sse2.PackUnsignedSaturate(result.GetLower(),result.GetUpper()));
                }
            }
            for(;x<w;x++)Pixel(a,b,row,sw,x,t);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void Pixel(byte* a,byte* b,byte* dst,int sw,int x,int t)
    {
        int u=x*6-1,i=u>>3,s=u&7;
        int left=Math.Clamp(i,0,sw-1)*4,right=Math.Clamp(i+1,0,sw-1)*4;
        for(int c=0;c<4;c++)
        {
            var upper=a[left+c]*(8-s)+a[right+c]*s;
            var lower=b[left+c]*(8-s)+b[right+c]*s;
            dst[x*4+c]=(byte)((upper*(8-t)+lower*t+32)>>6);
        }
    }
}
