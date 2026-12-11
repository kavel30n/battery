using System;
using System.Collections.Generic;
using System.Linq;
using SarjTray.Devices;

namespace SarjTray;

/// <summary>Bildirim kartının vurgu rengi.</summary>
public enum ToastTone { Neutral, Good, Warn, Bad, Muted }

public enum NotifyCategory { Connection, Level, Charging }

/// <summary>Bir cihaz için gösterilecek bildirim.</summary>
/// <param name="Live">true ise kart açıkken gelen yeni okumalarla metni yeniden hesaplanır (bağlanma kartı).</param>
public sealed record DeviceEvent(
    DeviceStatus Device, string Status, ToastTone Tone, NotifyCategory Category, int Priority,
    bool Important = false, bool Live = false);

/// <summary>
/// Ardışık okumaları karşılaştırıp bildirim olaylarını üretir. Arayüzden bağımsızdır
/// (SarjTray.exe --simulate ile senaryolar konsolda denenebilir).
/// </summary>
public sealed class NotificationEngine
{
    /// <summary>Uykudaki cihaz en az bu kadar ulaşılamaz kaldıysa dönüşü "bağlandı" sayılır (kısa uykular bildirim çıkarmasın).</summary>
    public static readonly TimeSpan AwayThreshold = TimeSpan.FromSeconds(10);
    /// <summary>Pil kritikken (%10 ve altı) şarja takılana kadar bu aralıkla hatırlat.</summary>
    public static readonly TimeSpan CriticalReminder = TimeSpan.FromMinutes(15);

    sealed class Track
    {
        public PowerState State;
        public DateTime Since;
        public int? LastLevel;
        public BatteryBand? Band;
        public bool FullNotified;
        public bool EmptyNotified;
        public DateTime LastCritical;
    }

    readonly Dictionary<string, Track> _tracks = new();

    /// <summary>Durum geçişleri için (ör. tanı günlüğü).</summary>
    public event Action<string>? StateChanged;

    /// <summary>Yeni okumayı işler; cihaz başına en önemli tek olayı döndürür.</summary>
    /// <param name="initial">Uygulamanın ilk okuması: yalnızca durum kaydedilir, bildirim üretilmez.</param>
    public List<DeviceEvent> Process(IReadOnlyList<DeviceStatus> devices, DateTime now, bool initial)
    {
        var result = new List<DeviceEvent>();
        foreach (var d in devices)
        {
            var ev = ProcessDevice(d, now, initial);
            if (ev != null && !initial) result.Add(ev);
        }
        return result;
    }

    DeviceEvent? ProcessDevice(DeviceStatus d, DateTime now, bool initial)
    {
        int? level = d.IsActive ? d.Level : null;
        bool full = d.IsActive && (d.State == PowerState.Full || (d.IsCharging && level >= 100));

        if (!_tracks.TryGetValue(d.Id, out var t))
        {
            _tracks[d.Id] = new Track
            {
                State = d.State, Since = now, LastLevel = level,
                Band = level is int l0 ? BatteryBands.For(l0) : null,
                FullNotified = full,
            };
            StateChanged?.Invoke($"{d.Name}: - → {d.State} (%{d.Level})");
            // Yeni görülen (ör. ilk kez eşleşen) cihaz
            return !initial && d.IsActive && d.Level != null ? Connected(d) : null;
        }

        var prev = t.State;
        var since = t.Since;
        bool prevActive = prev is PowerState.Discharging or PowerState.Charging or PowerState.Full;
        if (prev != d.State)
        {
            t.State = d.State;
            t.Since = now;
            StateChanged?.Invoke($"{d.Name}: {prev} → {d.State} (%{d.Level}, önceki durumda {(now - since).TotalSeconds:0} sn)");
        }

        var events = new List<DeviceEvent>();
        string action = d.Rechargeable ? "şarja takın" : "pili değiştirin";

        // ---- Bağlantı ----
        // Bluetooth cihazı bağlandı, alıcılı kulaklık açıldı ya da fare uzun uykudan döndü.
        // Razer alıcısı "kapalı" ile "uykuda"yı ayırt edemiyor; kısa uykular bildirim çıkarmasın.
        bool cameBack = !prevActive && d.IsActive &&
                        (prev is PowerState.Disconnected or PowerState.Off || now - since >= AwayThreshold);
        if (cameBack && d.Level != null)
            events.Add(Connected(d));

        if (prevActive && !d.IsActive)
        {
            bool wasDraining = prev == PowerState.Discharging;
            if (wasDraining && t.LastLevel <= BatteryBands.CriticalMax && !t.EmptyNotified)
            {
                // Pil kritikken cihaz kayboldu: büyük ihtimalle pili bitti
                t.EmptyNotified = true;
                events.Add(new DeviceEvent(d,
                    d.State == PowerState.Asleep ? "Pili bitmiş olabilir · yanıt yok" : "Pili bitti · cihaz kapandı",
                    ToastTone.Bad, NotifyCategory.Level, 6, Important: true));
            }
            else if (d.State is PowerState.Off or PowerState.Disconnected)
            {
                events.Add(new DeviceEvent(d, "Bağlantı kesildi", ToastTone.Muted, NotifyCategory.Connection, 2));
            }
            // Uykuya geçmek olağan: bildirim yok
        }

        if (level is int lvl)
        {
            var band = BatteryBands.For(lvl);

            if (cameBack || t.Band == null)
            {
                // Uzun aradan sonra ilk okuma: kaçırılan değişiklikleri tek tek bildirme
                t.Band = band;
                t.FullNotified = full;
            }
            else
            {
                // ---- Şarj kablosu ----
                if (prevActive && prev == PowerState.Discharging && d.IsCharging && !full)
                    events.Add(new DeviceEvent(d, "Şarja takıldı", ToastTone.Good, NotifyCategory.Charging, 2));
                if (prevActive && prev is PowerState.Charging or PowerState.Full && d.State == PowerState.Discharging)
                {
                    bool wasFull = prev == PowerState.Full || t.LastLevel >= 100;
                    events.Add(wasFull
                        ? new DeviceEvent(d, "Şarjdan çıkarıldı · tam dolu", ToastTone.Good, NotifyCategory.Charging, 2)
                        : new DeviceEvent(d, "Şarj tamamlanmadan çıkarıldı", ToastTone.Neutral, NotifyCategory.Charging, 2));
                }

                // ---- Tamamen doldu ----
                if (full && !t.FullNotified)
                {
                    t.FullNotified = true;
                    events.Add(new DeviceEvent(d, "Tamamen şarj oldu · kabloyu çıkarabilirsiniz",
                        ToastTone.Good, NotifyCategory.Charging, 5, Important: true));
                }

                // ---- Renk seviyesi değişti ----
                // Pil kullanılırken yalnızca aşağı, şarj olurken yalnızca yukarı geçişler sayılır:
                // 50↔49 gibi titreşimler tekrar tekrar bildirim çıkarmaz.
                var old = t.Band.Value;
                if (d.State == PowerState.Discharging && band < old)
                {
                    events.Add(band switch
                    {
                        BatteryBand.Critical => new DeviceEvent(d, $"Pil kritik · hemen {action}", ToastTone.Bad, NotifyCategory.Level, 4, Important: true),
                        BatteryBand.Red => new DeviceEvent(d, $"Kırmızı seviye · {action}", ToastTone.Bad, NotifyCategory.Level, 3, Important: true),
                        _ => new DeviceEvent(d, "Turuncu seviyeye düştü", ToastTone.Warn, NotifyCategory.Level, 3),
                    });
                    t.Band = band;
                    if (band == BatteryBand.Critical) t.LastCritical = now;
                }
                else if (d.IsCharging && band > old)
                {
                    if (!full) // %100'e atlarsa "tamamen doldu" yeter
                        events.Add(band switch
                        {
                            BatteryBand.Green => new DeviceEvent(d, "Şarj yeşil seviyeye çıktı", ToastTone.Good, NotifyCategory.Level, 3),
                            BatteryBand.Amber => new DeviceEvent(d, "Şarj turuncu seviyeye çıktı", ToastTone.Warn, NotifyCategory.Level, 3),
                            _ => new DeviceEvent(d, "Şarj kırmızı seviyeye çıktı", ToastTone.Warn, NotifyCategory.Level, 3),
                        });
                    t.Band = band;
                }
                else if (d.State == PowerState.Discharging && band == BatteryBand.Critical && now - t.LastCritical >= CriticalReminder)
                {
                    // Kritik seviyede hatırlatma
                    events.Add(new DeviceEvent(d, $"Pil hâlâ kritik · {action}", ToastTone.Bad, NotifyCategory.Level, 4, Important: true));
                    t.LastCritical = now;
                }
            }

            if (d.State == PowerState.Discharging && lvl < 98) t.FullNotified = false;
            if (d.IsCharging) t.EmptyNotified = false;
            t.LastLevel = lvl;
        }

        return events.OrderByDescending(e => e.Priority).FirstOrDefault();
    }

    static DeviceEvent Connected(DeviceStatus d) =>
        new(d, ConnectedStatus(d), ConnectedTone(d),
            NotifyCategory.Connection, 1, Live: true);

    public static ToastTone ConnectedTone(DeviceStatus d) =>
        d.IsCharging ? ToastTone.Good : d.Level <= BatteryBands.RedMax ? ToastTone.Bad : ToastTone.Neutral;

    public static string ConnectedStatus(DeviceStatus d) => d.State switch
    {
        PowerState.Charging => "Bağlandı · şarj oluyor",
        PowerState.Full => "Bağlandı · tam dolu",
        _ when d.Level <= BatteryBands.CriticalMax => "Bağlandı · pil kritik",
        _ when d.Level <= BatteryBands.RedMax => "Bağlandı · pil azaldı",
        _ => "Bağlandı",
    };
}
