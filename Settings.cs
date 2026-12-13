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

    // ---- Telefon (Wi-Fi) ----
    /// <summary>Telefon sunucusu açık mı (ilk kez "Telefon ekle" denince açılır: telefonu olmayanlara güvenlik duvarı sorusu çıkmasın).</summary>
    public bool PhoneServerEnabled { get; set; }
    /// <summary>Telefonların raporlarını doğrulayan gizli anahtar (QR kodda bulunur). Sıfırlanınca tüm eşleşmeler düşer.</summary>
    public string PhoneToken { get; set; } = NewToken();
    /// <summary>Bu bilgisayarın kimliği: telefon, ağ adresi değişince bilgisayarı bununla bulur.</summary>
    public string PcId { get; set; } = Guid.NewGuid().ToString("N")[..12];
    /// <summary>Eşleşmiş telefonlar (kimlik → ad).</summary>
    public System.Collections.Generic.Dictionary<string, string> Phones { get; set; } = new();
    /// <summary>Kaldırılan telefonlar: QR ile yeniden eşleşene kadar raporları kabul edilmez.</summary>
    public System.Collections.Generic.List<string> RemovedPhones { get; set; } = new();

    // ---- Cihaz listesi ----
    /// <summary>Gizlenen cihazlar: panelde, tray simgesinde ve bildirimlerde yer almaz (Ayarlar'dan geri açılır).
    /// Kimlik → ad (cihaz şu an bağlı değilken de listede gösterebilmek için).</summary>
    public System.Collections.Generic.Dictionary<string, string> HiddenDevices { get; set; } = new();
    /// <summary>Listeden silinen (telefon dışı) cihazlar: yeniden bağlanıp pil bildirene kadar görünmez.</summary>
    public System.Collections.Generic.List<string> DeletedDevices { get; set; } = new();

    public static string NewToken() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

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
