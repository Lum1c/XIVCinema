using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using XIVCinema.Core;

namespace XIVCinema.Player;

/// <summary>Original still generated directly into the screen material, even before WebView2 starts.</summary>
internal static class Splash
{
    public static VideoFrame Create(bool loading)
    {
        const int w = ScreenMesh.Width, h = ScreenMesh.Height;
        using var image = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var bounds = new Rectangle(0, 0, w, h);
        using var sky = new LinearGradientBrush(bounds, Color.FromArgb(6, 21, 34), Color.FromArgb(32, 103, 115), 78f);
        g.FillRectangle(sky, bounds);
        var rnd = new Random(8437);
        using var star = new SolidBrush(Color.White);
        for (var i = 0; i < 215; i++)
        {
            star.Color = Color.FromArgb(rnd.Next(25, 180), 198, 235, 230);
            var r = rnd.Next(1, 4);
            g.FillEllipse(star, rnd.Next(w), rnd.Next(432), r, r);
        }

        using var orbit = new Pen(Color.FromArgb(48, 174, 246, 231), 1.6f);
        using var glow = new SolidBrush(Color.FromArgb(8, 239, 195, 138));
        for (var i = 0; i < 21; i++)
        {
            var r = 134 + i * 6;
            g.FillEllipse(glow, 927 - r, 315 - r, 2 * r, 2 * r);
        }
        g.DrawEllipse(orbit, 704, 92, 446, 446);
        g.DrawEllipse(orbit, 664, 52, 526, 526);
        using var sun = new LinearGradientBrush(new Rectangle(766, 150, 323, 330), Color.FromArgb(255, 234, 188), Color.FromArgb(235, 130, 94), 90);
        g.FillEllipse(sun, 777, 165, 300, 300);
        using var shine = new Pen(Color.FromArgb(150, 249, 198, 138), 2);
        for (var j = 0; j < 45; j++)
        {
            var x = 927 + rnd.Next(-150, 151);
            var y = 463 + rnd.Next(75);
            g.DrawLine(shine, x, y, x + rnd.Next(5, 65), y);
        }
        using var edge = new SolidBrush(Color.FromArgb(220, 248, 239));
        g.FillEllipse(edge, 1121, 135, 10, 10);
        void Ridge(int color, params PointF[] points)
        {
            using var brush = new SolidBrush(Color.FromArgb(255, Color.FromArgb(color)));
            g.FillPolygon(brush, points);
        }
        Ridge(0x21495A, new(0,410), new(175,448), new(310,402), new(484,467), new(668,331), new(758,396),
            new(805,380),new(892,448),new(975,425),new(1172,297),new(1280,360),new(1280,458),new(0,458));
        Ridge(0x153442, new(0,525),new(308,495),new(419,503),new(657,395),new(888,518),new(1000,549),new(1280,553),new(1280,h),new(0,h));
        Ridge(0x102D37, new(0,585),new(550,619),new(882,562),new(1037,493),new(1126,486),new(1280,378),new(1280,h),new(0,h));
        Ridge(0x091E2A, new(0,453),new(247,512),new(352,543),new(489,550),new(773,623),new(1077,607),new(1280,564),new(1280,h),new(0,h));
        using var dim = new LinearGradientBrush(bounds, Color.FromArgb(190, 4, 16, 28), Color.FromArgb(0, 6, 16, 26), 0f);
        g.FillRectangle(dim, bounds);
        using var ink = new SolidBrush(Color.FromArgb(241, 248, 242));
        using var accent = new SolidBrush(Color.FromArgb(119, 228, 210));
        using var thin = new SolidBrush(Color.FromArgb(181, 209, 214));
        using var label = new Font("Segoe UI", 25f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var headline = new Font("Microsoft YaHei UI", 71f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var line = new Font("Microsoft YaHei UI", 27f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 20f, FontStyle.Bold, GraphicsUnit.Pixel);
        g.FillPolygon(accent, new PointF[] { new(87,80), new(87,112), new(114,96) });
        g.DrawString("XIV CINEMA", label, ink, 128, 78);
        g.DrawString(loading ? "正在载入" : "等候点播", headline, ink, 75, 249);
        g.DrawString(loading ? "片源就绪后自动播放" : "输入 /cinema  打开点播台", line, thin, 83, 362);
        g.DrawLine(orbit, 84, 603, 1196, 603);
        g.DrawString("BILIBILI    /    16 : 9", small, accent, 82, 624);
        g.DrawString(loading ? "LOADING" : "STANDBY", small, thin, 1090, 624);
        g.Flush();
        return VideoFrame.FromBitmap(image, -1);
    }
}
