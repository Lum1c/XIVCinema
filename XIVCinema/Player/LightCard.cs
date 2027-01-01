using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;
using XIVCinema.Core;

namespace XIVCinema.Player;

// Local static picture for checking geometry, text orientation and light response without
// a browser, a network connection, a media source or a party. Never part of a room packet.
internal static class LightCard
{
    public static unsafe VideoFrame Create()
    {
        const int w=ScreenMesh.Width, h=ScreenMesh.Height;
        using var image = new Bitmap(w,h,PixelFormat.Format32bppArgb);
        var data=image.LockBits(new(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
        try
        {
            var rng=new Random(174);
            var left=new Vector3(.035f,.80f,1f);
            var right=new Vector3(1f,.31f,.065f);
            var middle=new Vector3(.41f,.13f,.65f);
            var tints = new Vector3[w];
            var phase = new float[w];
            for (int x=0;x<w;x++)
            {
                float u=(float)x/w;
                tints[x]=u<.5f ? Vector3.Lerp(left,middle,MathF.Pow(u*2,2.5f)) :
                    Vector3.Lerp(right,middle,MathF.Pow((1-u)*2,2.5f));
                phase[x]=.18f*MathF.Cos(5.85f*u+1.9f) + .04f*MathF.Sin(14.2f*u+.2f);
            }
            for(int y=0;y<h;y++)
            {
                var row=(uint*)((byte*)data.Scan0+y*data.Stride);
                float v=(float)y/h;
                float wave=1-.24f*MathF.Cos(4.4f*v);
                for(int x=0;x<w;x++)
                {
                    var color=tints[x];
                    float ribbon=(v-.50f) + phase[x];
                    float streak = MathF.Exp(-MathF.Abs(ribbon)*10f);
                    float wash=.10f+.6f*MathF.Exp(-MathF.Abs(ribbon)*2f)+.53f*streak;
                    float grain=(rng.NextSingle()-.5f)*.024f;
                    var result = (color*wash*wave + new Vector3(.008f,.016f,.056f)+
                        new Vector3(.8f,.92f,1f)*(.32f*streak*streak)+new Vector3(grain));
                    result=Vector3.Clamp(result,Vector3.Zero,Vector3.One)*255;
                    row[x] = 0xFF000000u | ((uint)result.X<<16) | ((uint)result.Y<<8) | (uint)result.Z;
                }
            }
        }
        finally { image.UnlockBits(data); }

        using var g=Graphics.FromImage(image);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        using var ink=new SolidBrush(Color.FromArgb(252,250,242));
        using var label=new Font("Segoe UI",22,FontStyle.Bold,GraphicsUnit.Pixel);
        using var display=new Font("Microsoft YaHei UI",54,FontStyle.Bold,GraphicsUnit.Pixel);
        using var fine=new Pen(Color.FromArgb(105,255,255,255),1.3f);
        var stars=new Random(58);
        for(int i=0;i<200;i++)
        {
            var size=stars.NextSingle()*2f+.65f;
            g.FillEllipse(ink,stars.Next(w),stars.Next(0,500),size,size);
        }
        for(int i=0;i<21;i++)
        {
            float y=395+i*9;
            g.DrawBezier(fine,-120,y,215+i*18,y+320,774,y-515,1380,y-84);
        }
        // The central reticle should stay round when the material spans the display.
        g.DrawEllipse(fine,430,150,420,420);
        g.DrawEllipse(fine,461,181,358,358);
        for(int i=0;i<60;i++)
        {
            float a=MathF.Tau*i/60;
            var d=new Vector2(MathF.Cos(a),MathF.Sin(a));
            float t=i%5==0?196:204;
            g.DrawLine(fine,640+t*d.X,360+t*d.Y,640+210*d.X,360+210*d.Y);
        }
        using var labelBackground=new SolidBrush(Color.FromArgb(190,8,17,36));
        g.FillEllipse(labelBackground,465,185,350,350);
        using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        g.DrawString("XIV  CINEMA",label,ink,640,290,center);
        g.DrawString("光照测试",display,ink,640,355,center);
        g.DrawString("16 : 9    /    720p",label,ink,640,423,center);
        g.DrawString("01    /    CYAN",label,ink,54,43);
        g.DrawString("02    /    AMBER",label,ink,1057,43);
        g.DrawLine(fine,56,620,1224,620);
        for(int i=0;i<10;i++)
        {
            int c=(int)MathF.Round(i*255/9f);
            using var patch=new SolidBrush(Color.FromArgb(c,c,c));
            g.FillRectangle(patch,425+i*43,650,43,24);
        }
        g.DrawString("L    +",label,ink,50,643);
        g.DrawString("+    R",label,ink,1171,643);
        g.Flush();
        return VideoFrame.FromBitmap(image,-2);
    }
}
