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
- Android telefonun pili Wi-Fi üzerinden: QR kodu okutmak yeterli, uygulama kurmak gerekmez
- Ayarlar ekranından cihazları gizleme ve listeden silme
- Windows açılışında otomatik başlatma
- .NET kurulumu gerektirmez

![Bağlanma bildirimi](docs/toast.png) ![Pil ve şarj bildirimleri](docs/alerts.png)

## Desteklenen cihazlar

| Cihaz | Bağlantı |
|---|---|
| SteelSeries Arctis Nova 5 / 5X | 2.4 GHz USB alıcı |
| Razer DeathAdder V2 X HyperSpeed | 2.4 GHz HyperSpeed alıcı |
| Pil bilgisi veren Bluetooth cihazları (kulaklık, kumanda, telefon…) | Bluetooth |
| Android telefonlar (Chrome, Edge ya da Samsung Internet; uygulama gerekmez) | Wi-Fi (aynı yerel ağ) |

## Telefon (Wi-Fi)

Uygulama kurmanız gerekmez (anlık mod):

1. Tray simgesine sağ tıklayın → **Telefon ekle (QR kod)**.
2. QR kodu telefonun kamerasıyla okutun. Telefon ilk açılışta bir kez "bağlantınız gizli değil" uyarısı gösterir: **Gelişmiş → siteye devam et** deyin (sertifika bilgisayarınızda üretilir, internete çıkmaz).
3. Açılan sayfa pil durumunu, açık kaldığı sürece bilgisayara gönderir. Gerekirse sayfadaki **Ekranı açık tut** düğmesini kullanın.

Tarayıcının pil API'si yalnızca HTTPS sayfalarda çalıştığı için güvenlik uyarısı bu yöntemde kaçınılmaz. Android'de Chrome, Edge ve Samsung Internet desteklenir; iPhone (Safari) ve Firefox pil bilgisini vermez. Sayfa kapatılınca ya da ekran kilitlenince telefon yaklaşık 1 dakika sonra "bağlı değil" görünür.

Nasıl çalışır: Windows uygulaması yerel ağda küçük bir sunucu açar (TCP 47800; aynı port HTTP ve kendinden imzalı HTTPS konuşur, keşif için UDP 47801). Sayfa, pil yüzdesi ya da şarj durumu değişince ve 20 saniyede bir durumu gizli anahtarla gönderir. Sunucu, ilk kez "Telefon ekle" denene kadar açılmaz.

Daha önce kurulmuş Android uygulaması (kaynak kodu `phone-app/`) arka planda çalışmayı sürdürür; QR sayfasının altındaki bağlantıyla yeniden eşleştirilebilir. Uygulama artık setup'a eklenmiyor.

## Cihazları gizleme ve silme

Panelde **Ayarlar** düğmesine ya da sağ tık menüsünde **Ayarlar (cihazları gizle / sil)** seçeneğine tıklayın:

- **Gizle**: cihaz panelde, tray simgesinde ve bildirimlerde görünmez; aynı yerden yeniden gösterilebilir.
- **Sil**: son bilinen pil değeri unutulur ve cihaz listeden kalkar; yeniden bağlandığında tekrar görünür. Telefonlarda eşleşme kaldırılır (yeniden eklemek için QR kodu okutun).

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
