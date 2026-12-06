using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

namespace SarjTray.UI;

/// <summary>Uygulama/setup simgesini (çok boyutlu .ico): yeşil zemin üzerinde şimşekli pil.</summary>
public static class AppIconExporter
{
    public static void Save(string path)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        {
            using var bmp = Draw(sizes[i]);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            images[i] = ms.ToArray();
        }

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); // ICONDIR
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)                               // ICONDIRENTRY
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(images[i].Length);
            w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float u = size / 32f; // 32'lik ızgarada tasarlandı

        // Zemin: yuvarlatılmış kare, yeşil degrade
        using (var bg = Rounded(new RectangleF(0, 0, size, size), 7 * u))
        using (var brush = new LinearGradientBrush(new PointF(0, 0), new PointF(0, size),
                   Color.FromArgb(0x3D, 0xD6, 0x68), Color.FromArgb(0x1F, 0xA8, 0x4A)))
            g.FillPath(brush, bg);

        // Pil gövdesi (yatay) + uç
        float stroke = System.Math.Max(1.5f, 2.2f * u);
        var body = new RectangleF(5 * u, 10 * u, 19 * u, 12 * u);
        using (var pen = new Pen(Color.White, stroke))
        using (var p = Rounded(body, 2.6f * u))
            g.DrawPath(pen, p);
        using (var tip = Rounded(new RectangleF(24.6f * u, 13.5f * u, 2.6f * u, 5 * u), 1f * u))
            g.FillPath(Brushes.White, tip);

        // Şimşek
        var bolt = new[]
        {
            new PointF(16.2f * u, 11.2f * u), new PointF(10.6f * u, 16.8f * u), new PointF(14.2f * u, 16.8f * u),
            new PointF(12.6f * u, 20.8f * u), new PointF(18.4f * u, 15.0f * u), new PointF(14.8f * u, 15.0f * u),
        };
        g.FillPolygon(Brushes.White, bolt);
        return bmp;
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
