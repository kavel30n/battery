# Şarj Durumu

Kablosuz kulaklık, fare ve Bluetooth cihazlarınızın pil seviyesini Windows görev çubuğunda gösteren küçük bir tray uygulaması.

## ⬇️ İndir

**[SarjTray-Setup.exe dosyasını indir](https://github.com/kavel30n/battery/releases/latest/download/SarjTray-Setup.exe)**

Tüm sürümler: [Releases](https://github.com/kavel30n/battery/releases) · Tanıtım sayfası: [kavel30n.github.io/battery](https://kavel30n.github.io/battery/)

> Setup imzasız olduğu için Windows SmartScreen uyarı verebilir: **Ek bilgi → Yine de çalıştır**.

## Özellikler

- Görev çubuğunda en düşük pil seviyesini gösteren simge
- Tıklayınca tüm cihazları listeleyen panel (şarj oluyor / kapalı / son bilinen değer)
- Cihaz bağlanınca, açılınca ya da bağlantısı kesilince kompakt bildirim
- Pil rengi değişince bildirim: yeşil (%50+) → turuncu (%21–49) → kırmızı (%11–20) → kritik (%10 ve altı, 15 dk'da bir hatırlatma)
- Pil kritikken cihaz kapanırsa "Pili bitti" bildirimi
- Şarja takıldı, turuncu/yeşil seviyeye çıktı, tamamen doldu, şarjdan çıkarıldı bildirimleri
- Önemli bildirimlerde ses; her bildirim türü sağ tık menüsünden ayrı ayrı kapatılabilir
- Otomatik güncelleme denetimi (açılışta ve 6 saatte bir): yeni sürüm varsa bildirim, tray simgesi mor güncelleme simgesiyle dönüşümlü gösterilir, tek tıkla indirilip kurulur
- Android telefonun pili Wi-Fi üzerinden: QR kodla eşleşme, telefon diğer cihazlar gibi listede ve bildirimlerde
- Windows açılışında otomatik başlatma
- .NET kurulumu gerektirmez

![Bağlanma bildirimi](docs/toast.png) ![Pil ve şarj bildirimleri](docs/alerts.png)

## Desteklenen cihazlar

| Cihaz | Bağlantı |
|---|---|
| SteelSeries Arctis Nova 5 / 5X | 2.4 GHz USB alıcı |
| Razer DeathAdder V2 X HyperSpeed | 2.4 GHz HyperSpeed alıcı |
| Pil bilgisi veren Bluetooth cihazları (kulaklık, kumanda, telefon…) | Bluetooth |
| Android telefonlar (Android 8+, Şarj Durumu telefon uygulaması) | Wi-Fi (aynı yerel ağ) |

## Telefon (Wi-Fi)

1. Tray simgesine sağ tıklayın → **Telefon ekle (QR kod)**.
2. QR kodu telefonun kamerasıyla okutun. Açılan sayfadan uygulamayı indirip kurun (APK bilgisayardan iner), sonra **Bu bilgisayarla eşleştir**'e dokunun.
3. Uygulamada **Pil optimizasyonunu kapat** deyin; aksi halde Android ekran kapalıyken uygulamayı uyutabilir.

Nasıl çalışır: Windows uygulaması yerel ağda küçük bir HTTP sunucusu açar (TCP 47800, keşif için UDP 47801). Telefon, pil yüzdesi ya da şarj durumu değişince ve 3 dakikada bir durumu gizli anahtarla bu sunucuya gönderir; 12 dakika haber gelmezse telefon "bağlı değil" görünür. Bilgisayarın IP adresi değişirse telefon onu UDP yayınıyla yeniden bulur. Sunucu, ilk kez "Telefon ekle" denene kadar açılmaz.

Android uygulamasının kaynak kodu `phone-app/` klasöründedir (Java, dış kütüphane yok). `setup\build-setup.ps1` Android SDK bulursa APK'yı da derleyip setup'a ekler.

## Kurulum

1. `SarjTray-Setup.exe` dosyasını indirip çalıştırın.
2. Kurulum klasörünü seçin (varsayılan: `%LOCALAPPDATA%\Programs\SarjTray`, yönetici izni gerekmez).
3. İsterseniz "Windows açılışında otomatik başlat" ve masaüstü kısayolu seçeneklerini işaretleyin.

Kaldırmak için: **Ayarlar → Uygulamalar → Şarj Durumu → Kaldır**.

## Kaynaktan derleme

Gerekenler: Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download), setup için [Inno Setup 6](https://jrsoftware.org/isdl.php).

```powershell
dotnet run -c Release          # uygulamayı çalıştır
.\setup\build-setup.ps1        # setup\Output\SarjTray-Setup.exe üretir
```

Geliştirme için komut satırı seçenekleri:

| Seçenek | Açıklama |
|---|---|
| `--list` | Cihazları konsola yazar |
| `--show` | Paneli açık başlatır |
| `--toast-test` | Bağlanma bildirimini hemen gösterir |
| `--toast-preview <png>` | Bildirim örneklerini PNG'ye çizer |
| `--alerts-preview <png>` | Pil/şarj bildirimi örneklerini PNG'ye çizer |
| `--simulate` | Bildirim senaryolarını sahte okumalarla dener |
| `--pair` | "Telefon ekle" penceresini açık başlatır |
| `--fake-update <sürüm>` | GitHub yerine bu sürümü "yayınlanmış" sayar (güncelleme bildirimini denemek için) |
| `--update-preview <png>` | Güncelleme bildirimi örneğini PNG'ye çizer |
| `--icon-preview <png>` | Tray simgesi örneklerini PNG'ye çizer |
| `--export-ico <ico>` | Uygulama simgesini üretir |
| `--probe <dosya> <sn>` | Razer alıcısının ham yanıtlarını kaydeder |
