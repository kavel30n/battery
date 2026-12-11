using System;
using System.IO;
using System.Text.Json;

namespace SarjTray;

/// <summary>Kullanıcı tercihleri: %APPDATA%\SarjTray\settings.json</summary>
public sealed class Settings
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SarjTray", "settings.json");

    /// <summary>Cihaz bağlandı / bağlantı kesildi bildirimleri.</summary>
    public bool NotifyConnection { get; set; } = true;
    /// <summary>Pil renk seviyesi değişti (yeşil → turuncu → kırmızı → kritik), pil bitti bildirimleri.</summary>
    public bool NotifyLevel { get; set; } = true;
    /// <summary>Şarja takıldı, şarjdan çıkarıldı, tamamen doldu bildirimleri.</summary>
    public bool NotifyCharging { get; set; } = true;
    /// <summary>Önemli bildirimlerde (pil azaldı/bitti, tam doldu) ses çal.</summary>
    public bool Sound { get; set; } = true;
    /// <summary>Açılışta ve 6 saatte bir GitHub'da yeni sürüm var mı diye bak.</summary>
    public bool CheckUpdates { get; set; } = true;

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) { App.Log(ex); }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { App.Log(ex); }
    }
}
