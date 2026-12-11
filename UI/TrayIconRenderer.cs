using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace SarjTray.UI;

/// <summary>
/// Tray ikonu: pil seviyesine göre renklenen kutu, içinde en düşük pil yüzdesi.
/// Rakamlar elle tasarlanmış 6x10 piksel yazı tipiyle, kenar yumuşatması olmadan çizilir:
/// 16 pikselde her piksel tam yerine oturur, bulanıklık olmaz.
/// Yeşil ≥ %50, turuncu %21–49, kırmızı ≤ %20; şarj oluyorsa mavi. %100 = ✓
/// </summary>
public static class TrayIconRenderer
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    static readonly Color Green = Color.FromArgb(0x22, 0xA8, 0x4A);
    static readonly Color Amber = Color.FromArgb(0xE8, 0x86, 0x0C);
    static readonly Color Red = Color.FromArgb(0xE0, 0x34, 0x3A);
    static readonly Color Blue = Color.FromArgb(0x1A, 0x7F, 0xE0);
    static readonly Color Gray = Color.FromArgb(0x5A, 0x5A, 0x62);

    // 2 piksel kalınlığında çizgilerle 6x10 rakamlar
    static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['0'] = new[] { ".####.", "######", "##..##", "##..##", "##..##", "##..##", "##..##", "##..##", "######", ".####." },
        ['1'] = new[] { "..##..", ".###..", "####..", "..##..", "..##..", "..##..", "..##..", "..##..", "######", "######" },
        ['2'] = new[] { ".####.", "######", "##..##", "....##", "...###", "..###.", ".###..", "###...", "######", "######" },
        ['3'] = new[] { ".####.", "######", "##..##", "....##", "..###.", "..###.", "....##", "##..##", "######", ".####." },
        ['4'] = new[] { "...###", "..####", ".##.##", "##..##", "##..##", "######", "######", "....##", "....##", "....##" },
        ['5'] = new[] { "######", "######", "##....", "#####.", "######", "....##", "....##", "##..##", "######", ".####." },
        ['6'] = new[] { ".####.", "######", "##....", "#####.", "######", "##..##", "##..##", "##..##", "######", ".####." },
        ['7'] = new[] { "######", "######", "....##", "...##.", "...##.", "..##..", "..##..", ".##...", ".##...", ".##..." },
        ['8'] = new[] { ".####.", "######", "##..##", "##..##", ".####.", "######", "##..##", "##..##", "######", ".####." },
        ['9'] = new[] { ".####.", "######", "##..##", "##..##", "######", ".#####", "....##", "##..##", "######", ".####." },
        ['-'] = new[] { "......", "......", "......", "......", "######", "######", "......", "......", "......", "......" },
    };

    // %100 için onay işareti (10x10)
    static readonly string[] Check =
    {
        "..........", "........##", ".......###", "......###.", "##...###..",
        "###.###...", ".#####....", "..###.....", "...#......", "..........",
    };

    /// <summary>Güncelleme simgesinin rengi (pil renklerinden ayırt edilsin diye mor).</summary>
    static readonly Color Violet = Color.FromArgb(0x7C, 0x4D, 0xFF);

    // Güncelleme simgesi: aşağı ok ve altında çizgi (indir), 10x12
    static readonly string[] UpdateGlyph =
    {
        "....##....", "....##....", "....##....", "....##....", ".#..##..#.", "###.##.###",
        ".########.", "..######..", "...####...", "....##....", "..........", "##########",
    };

    /// <summary>Yeni sürüm varken pil simgesiyle dönüşümlü gösterilen güncelleme simgesi.</summary>
    public static Icon RenderUpdate()
    {
        int size = Math.Max(16, System.Windows.Forms.SystemInformation.SmallIconSize.Width);
        using var bmp = DrawUpdate(size);
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    public static Bitmap DrawUpdate(int size)
    {
        int s = Math.Max(1, size / 16);
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using (var path = RoundedRect(new RectangleF(0, 0, size, size), 3f * s))
        using (var brush = new SolidBrush(Violet))
            g.FillPath(brush, path);

        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;
        using var fg = new SolidBrush(Color.White);
        int x0 = (size - UpdateGlyph[0].Length * s) / 2;
        int y0 = (size - UpdateGlyph.Length * s) / 2;
        for (int row = 0; row < UpdateGlyph.Length; row++)
            for (int col = 0; col < UpdateGlyph[row].Length; col++)
                if (UpdateGlyph[row][col] == '#')
                    g.FillRectangle(fg, x0 + col * s, y0 + row * s, s, s);
        return bmp;
    }

    public static Color Background(int? level, bool charging) =>
        level is not int l ? Gray
        : charging ? Blue
        : SarjTray.Devices.BatteryBands.For(l) <= SarjTray.Devices.BatteryBand.Red ? Red
        : SarjTray.Devices.BatteryBands.For(l) == SarjTray.Devices.BatteryBand.Amber ? Amber
        : Green;

    public static Icon Render(int? level, bool charging)
    {
        int size = Math.Max(16, System.Windows.Forms.SystemInformation.SmallIconSize.Width);
        using var bmp = Draw(size, level, charging);
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    public static Bitmap Draw(int size, int? level, bool charging)
    {
        int s = Math.Max(1, size / 16); // yüksek DPI'da tam sayı katıyla büyüt
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);

        var bg = Background(level, charging);

        // Kutu: köşeleri hafif yumuşatılmış, kenarları piksele oturan dolgu
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using (var path = RoundedRect(new RectangleF(0, 0, size, size), 3f * s))
        using (var brush = new SolidBrush(bg))
            g.FillPath(brush, path);

        // Rakamlar: kenar yumuşatma kapalı, düz piksel blokları
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;
        var fg = Color.White;
        using var fgBrush = new SolidBrush(fg);

        var rows = new List<string[]>();
        if (level >= 100) rows.Add(Check);
        else foreach (char ch in level is int l ? l.ToString() : "-") rows.Add(Glyphs[ch]);

        // 6 + 2 + 6 = 14 piksel: 16'lık kutuda iki yanda eşit 1'er piksel kalır (tam ortalı)
        const int gap = 2;
        int width = 0;
        foreach (var glyph in rows) width += glyph[0].Length;
        width += gap * (rows.Count - 1);
        int height = rows[0].Length;

        int x0 = (size - width * s) / 2;
        int y0 = (size - height * s) / 2;
        int x = x0;
        foreach (var glyph in rows)
        {
            for (int row = 0; row < glyph.Length; row++)
                for (int col = 0; col < glyph[row].Length; col++)
                    if (glyph[row][col] == '#')
                        g.FillRectangle(fgBrush, x + col * s, y0 + row * s, s, s);
            x += (glyph[0].Length + gap) * s;
        }
        return bmp;
    }

    static GraphicsPath RoundedRect(RectangleF r, float radius)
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
