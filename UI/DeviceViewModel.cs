using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SarjTray.Devices;

namespace SarjTray.UI;

public sealed class DeviceViewModel
{
    public const int LowThreshold = BatteryBands.RedMax;

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static readonly Brush Green = Freeze(Color.FromRgb(0x34, 0xC7, 0x59));
    static readonly Brush Amber = Freeze(Color.FromRgb(0xFF, 0xB0, 0x20));
    static readonly Brush Red = Freeze(Color.FromRgb(0xFF, 0x5A, 0x5F));
    static readonly Brush Gray = Freeze(Color.FromRgb(0x9A, 0x9A, 0xA0));
    static readonly Brush Light = Freeze(Color.FromRgb(0xC8, 0xC8, 0xCE));
    static readonly Brush DimBar = Freeze(Color.FromRgb(0x6A, 0x6A, 0x72));

    static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public DeviceViewModel(DeviceStatus d, string? statusOverride = null, ToastTone? tone = null)
    {
        Name = ShortName(d.Name);
        Brand = d.Name.Length > Name.Length ? d.Name[..^Name.Length].Trim() : "";
        Source = d.Source;
        int level = d.Level ?? 0;
        bool hasLevel = d.Level != null;

        KindGlyph = d.Kind switch
        {
            DeviceKind.Headset => "",
            DeviceKind.Mouse => "",
            DeviceKind.Keyboard => "",
            DeviceKind.Gamepad => "",
            DeviceKind.Phone => "",
            _ => "",
        };

        // Bluetooth simgesi, Wi-Fi (telefon) ya da kablosuz alıcı simgesi
        SourceGlyph = d.Source == "Wi-Fi" ? "" : d.Source == "Bluetooth" ?"" : "";

        LevelText = hasLevel ? $"%{level}" : "—";
        IsCharging = d.State == PowerState.Charging;
        ShowBolt = d.IsCharging;

        // Tray simgesi ve bildirimlerle aynı eşikler (BatteryBands)
        Brush levelBrush = BatteryBands.For(level) switch
        {
            BatteryBand.Critical or BatteryBand.Red => Red,
            BatteryBand.Amber => Amber,
            _ => Green,
        };

        // Cihaz canlı değilse: "son bilinen %68 · 25 dk önce"
        string lastKnown = !hasLevel ? ""
                         : d.LevelTime is DateTime t ? $"son bilinen {Relative(t)}"
                         : "son bilinen değer";
        string Join(string a) => lastKnown.Length == 0 ? a : $"{a} · {lastKnown}";

        (StatusText, StatusBrush, BarBrush) = d.State switch
        {
            PowerState.Charging => ("Şarj oluyor", Green, Green),
            PowerState.Full => ("Tam dolu · şarjda", Green, Green),
            PowerState.Off => (hasLevel ? Join("Kapalı") : "Kapalı · alıcı takılı", Gray, DimBar),
            PowerState.Asleep => (Join("Uyku modunda"), Gray, DimBar),
            PowerState.Disconnected => (Join("Bağlı değil"), Gray, DimBar),
            _ when level <= LowThreshold => (d.Rechargeable ? "Pil azaldı — şarja takın" : "Pil azaldı — pili değiştirin", Red, levelBrush),
            _ => (d.Rechargeable ? "Pil kullanılıyor" : "Pil kullanılıyor (AA)", Gray, levelBrush),
        };

        if (statusOverride != null)
        {
            StatusText = statusOverride;
            StatusBrush = tone switch
            {
                ToastTone.Good => Green,
                ToastTone.Warn => Amber,
                ToastTone.Bad => Red,
                ToastTone.Muted => Gray,
                ToastTone.Neutral => Light,
                _ => d.IsCharging ? Green : level <= LowThreshold ? Red : Light,
            };
        }
        else if (d.Note != null) StatusText += " · " + d.Note;

        LastKnownTooltip = d.LevelTime is DateTime lt ? $"Okunma zamanı: {lt.ToString("d MMMM yyyy HH:mm", Tr)}" : null;

        int shown = hasLevel ? level : 0;
        FilledWidth = new GridLength(shown, GridUnitType.Star);
        EmptyWidth = new GridLength(100 - shown, GridUnitType.Star);
        LevelBrush = d.IsActive ? (d.IsCharging ? Green : levelBrush) : Gray;
        IconBackground = tone switch
        {
            ToastTone.Good => Freeze(Color.FromArgb(0x33, 0x34, 0xC7, 0x59)),
            ToastTone.Warn => Freeze(Color.FromArgb(0x33, 0xFF, 0xB0, 0x20)),
            ToastTone.Bad => Freeze(Color.FromArgb(0x33, 0xFF, 0x5A, 0x5F)),
            ToastTone.Muted => Freeze(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            _ => null,
        } ?? (d.IsCharging ?Freeze(Color.FromArgb(0x33, 0x34, 0xC7, 0x59))
                       : d.IsActive && level <= LowThreshold ? Freeze(Color.FromArgb(0x33, 0xFF, 0x5A, 0x5F))
                       : Freeze(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)));
        CardOpacity = d.IsActive ? 1.0 : 0.72;
    }

    /// <summary>"az önce", "12 dk önce", "bugün 14:05", "dün 21:20", "3 Ekim 21:20"</summary>
    public static string Relative(DateTime t)
    {
        var now = DateTime.Now;
        var diff = now - t;
        if (diff.TotalMinutes < 1) return "az önce";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} dk önce";
        if (t.Date == now.Date) return $"bugün {t:HH:mm}";
        if (t.Date == now.Date.AddDays(-1)) return $"dün {t:HH:mm}";
        return t.ToString(t.Year == now.Year ? "d MMM HH:mm" : "d MMM yyyy", Tr);
    }

    public static string ShortName(string name)
    {
        foreach (var brand in new[] { "SteelSeries ", "Razer ", "Logitech ", "Corsair ", "HyperX " })
            if (name.StartsWith(brand, StringComparison.OrdinalIgnoreCase)) return name[brand.Length..];
        return name;
    }

    public string Name { get; }
    public string Brand { get; }
    public string Tooltip => LastKnownTooltip == null
        ? (string.IsNullOrEmpty(Brand) ? Source : $"{Brand} · {Source}")
        : $"{(string.IsNullOrEmpty(Brand) ? "" : Brand + " · ")}{Source}\n{LastKnownTooltip}";
    public string? LastKnownTooltip { get; }
    public string Source { get; }
    public string KindGlyph { get; }
    public string SourceGlyph { get; }
    public string LevelText { get; }
    public string StatusText { get; private set; }
    public Brush StatusBrush { get; private set; }
    public Brush BarBrush { get; }
    public Brush LevelBrush { get; }
    public Brush IconBackground { get; }
    public GridLength FilledWidth { get; }
    public GridLength EmptyWidth { get; }
    public bool IsCharging { get; }
    public bool ShowBolt { get; }
    public double CardOpacity { get; }
}
