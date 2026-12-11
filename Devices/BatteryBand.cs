namespace SarjTray.Devices;

/// <summary>
/// Pil seviyesinin renk bandı. Tray simgesi, panel ve bildirimler aynı eşikleri kullanır.
/// Sıra önemli: küçük değer = daha düşük seviye.
/// </summary>
public enum BatteryBand
{
    /// <summary>%10 ve altı: kırmızı, kapanmak üzere.</summary>
    Critical,
    /// <summary>%11–20: kırmızı.</summary>
    Red,
    /// <summary>%21–49: turuncu.</summary>
    Amber,
    /// <summary>%50 ve üstü: yeşil.</summary>
    Green,
}

public static class BatteryBands
{
    public const int CriticalMax = 10;
    public const int RedMax = 20;
    public const int AmberMax = 49;

    public static BatteryBand For(int level) =>
        level <= CriticalMax ? BatteryBand.Critical
        : level <= RedMax ? BatteryBand.Red
        : level <= AmberMax ? BatteryBand.Amber
        : BatteryBand.Green;
}
