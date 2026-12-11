using System.Drawing;
using System.Drawing.Drawing2D;

namespace SarjTray.UI;

/// <summary>Tray ikonunun farklı durumlarını gerçek boyutta ve 8x büyütülmüş olarak tek PNG'ye çizer.</summary>
public static class IconPreview
{
    public static void Save(string path)
    {
        using var sheet = Render();
        sheet.Save(path);
    }

    static Bitmap Render()
    {
        var samples = new (int? level, bool charging)[] { (27, false), (68, true), (85, false), (45, false), (12, false), (100, true), (null, false) };
        const int size = 16, zoom = 8, pad = 12;
        int cell = size * zoom + pad;
        var sheet = new Bitmap(pad + (samples.Length + 1) * cell, size * zoom + 3 * pad + size);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.FromArgb(0x20, 0x20, 0x20)); // koyu görev çubuğu rengi
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        for (int i = 0; i < samples.Length; i++)
        {
            using var icon = TrayIconRenderer.Draw(size, samples[i].level, samples[i].charging);
            int x = pad + i * cell;
            g.DrawImage(icon, new Rectangle(x, pad, size * zoom, size * zoom));
            g.DrawImageUnscaled(icon, x, 2 * pad + size * zoom);
        }
        // Son hücre: güncelleme simgesi
        using (var upd = TrayIconRenderer.DrawUpdate(size))
        {
            int x = pad + samples.Length * cell;
            g.DrawImage(upd, new Rectangle(x, pad, size * zoom, size * zoom));
            g.DrawImageUnscaled(upd, x, 2 * pad + size * zoom);
        }
        return sheet;
    }
}
