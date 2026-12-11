using System;
using System.Collections.Generic;
using System.IO;
using SarjTray.Devices;

namespace SarjTray;

/// <summary>
/// NotificationEngine'i sahte okumalarla dener: SarjTray.exe --simulate
/// Her adımda beklenen bildirim metni (ya da bildirim olmaması) kontrol edilir.
/// </summary>
public static class NotificationSimulator
{
    sealed record Step(string What, PowerState State, int? Level, double AfterSeconds, string? Expect);

    public static int Run(TextWriter o)
    {
        int fail = 0;
        fail += Scenario(o, "Kulaklık: kullanım → renk değişimleri → pil bitti", true, new Step[]
        {
            new("ilk okuma", PowerState.Discharging, 62, 0, null),
            new("%51", PowerState.Discharging, 51, 60, null),
            new("%49 turuncu", PowerState.Discharging, 49, 60, "Turuncu seviyeye düştü"),
            new("%50 titreşim", PowerState.Discharging, 50, 3, null),
            new("%49 tekrar", PowerState.Discharging, 49, 3, null),
            new("%20 kırmızı", PowerState.Discharging, 20, 600, "Kırmızı seviye · şarja takın"),
            new("%10 kritik", PowerState.Discharging, 10, 600, "Pil kritik · hemen şarja takın"),
            new("%8 (5 dk)", PowerState.Discharging, 8, 300, null),
            new("%5 (15 dk) hatırlatma", PowerState.Discharging, 5, 900, "Pil hâlâ kritik · şarja takın"),
            new("kapandı", PowerState.Off, null, 60, "Pili bitti · cihaz kapandı"),
            new("şarjla açıldı", PowerState.Charging, 6, 120, "Bağlandı · şarj oluyor"),
            new("%21 turuncu", PowerState.Charging, 21, 900, "Şarj turuncu seviyeye çıktı"),
            new("%50 yeşil", PowerState.Charging, 50, 900, "Şarj yeşil seviyeye çıktı"),
            new("%100 dolu", PowerState.Full, 100, 900, "Tamamen şarj oldu · kabloyu çıkarabilirsiniz"),
            new("hâlâ dolu", PowerState.Full, 100, 60, null),
            new("kablo çıkarıldı", PowerState.Discharging, 100, 60, "Şarjdan çıkarıldı · tam dolu"),
        });

        fail += Scenario(o, "Bluetooth: bağlan/kop, şarj yarıda kesildi", true, new Step[]
        {
            new("ilk okuma (bağlı değil)", PowerState.Disconnected, 70, 0, null),
            new("bağlandı", PowerState.Discharging, 70, 30, "Bağlandı"),
            new("şarja takıldı", PowerState.Charging, 70, 60, "Şarja takıldı"),
            new("yarıda çıkarıldı", PowerState.Discharging, 74, 60, "Şarj tamamlanmadan çıkarıldı"),
            new("koptu", PowerState.Disconnected, 74, 60, "Bağlantı kesildi"),
            new("hâlâ kopuk", PowerState.Disconnected, 74, 60, null),
        });

        fail += Scenario(o, "Razer fare: kısa uyku bildirimsiz, uzun yokluk bildirimli, düşük pilde kaybolma", true, new Step[]
        {
            new("ilk okuma", PowerState.Discharging, 30, 0, null),
            new("kısa uyku", PowerState.Asleep, null, 3, null),
            new("uyandı (3 sn)", PowerState.Discharging, 30, 3, null),
            new("uyku", PowerState.Asleep, null, 3, null),
            new("döndü (60 sn)", PowerState.Discharging, 30, 60, "Bağlandı"),
            new("%9 kritik", PowerState.Discharging, 9, 600, "Pil kritik · hemen şarja takın"),
            new("yanıt yok", PowerState.Asleep, null, 60, "Pili bitmiş olabilir · yanıt yok"),
            new("geri döndü", PowerState.Discharging, 9, 60, "Bağlandı · pil kritik"),
            new("tekrar yanıt yok", PowerState.Asleep, null, 60, null),
        });

        fail += Scenario(o, "Uygulama açılışı: ilk okumada bildirim yok", false, new Step[]
        {
            new("ilk okuma (dolu, şarjda)", PowerState.Full, 100, 0, null),
            new("hâlâ dolu", PowerState.Full, 100, 3, null),
        });

        o.WriteLine(fail == 0 ? "\nTÜM SENARYOLAR GEÇTİ" : $"\n{fail} ADIM BAŞARISIZ");
        return fail;
    }

    static int Scenario(TextWriter o, string title, bool rechargeable, IEnumerable<Step> steps)
    {
        o.WriteLine($"\n== {title}");
        var engine = new NotificationEngine();
        var now = new DateTime(2026, 1, 1, 12, 0, 0);
        bool first = true;
        int fail = 0;
        foreach (var s in steps)
        {
            now = now.AddSeconds(s.AfterSeconds);
            var d = new DeviceStatus("dev", "Test Cihazı", DeviceKind.Headset, s.Level, s.State, rechargeable, "Test");
            var events = engine.Process(new[] { d }, now, initial: first);
            first = false;
            string? got = events.Count > 0 ? events[0].Status : null;
            bool ok = got == s.Expect;
            if (!ok) fail++;
            o.WriteLine($"  {(ok ? "OK  " : "HATA")} {s.What,-26} → {got ?? "(bildirim yok)"}{(ok ? "" : $"   [beklenen: {s.Expect ?? "(bildirim yok)"}]")}");
        }
        return fail;
    }
}
