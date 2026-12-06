using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SarjTray.Devices;

/// <summary>
/// Razer kablosuz fareler. 90 baytlık Razer feature raporu ile
/// 0x07/0x80 (pil seviyesi, 0-255) ve 0x07/0x84 (şarj durumu) sorgulanır.
/// </summary>
public static class RazerReader
{
    const ushort Vendor = 0x1532;
    const int ReportLength = 91; // 1 bayt rapor kimliği + 90 bayt

    sealed record Model(string Name, DeviceKind Kind, byte TransactionId, bool Rechargeable);

    static readonly Dictionary<ushort, Model> Models = new()
    {
        // AA pil ile çalışır: şarj durumu sorgulanmaz.
        [0x009C] = new("Razer DeathAdder V2 X HyperSpeed", DeviceKind.Mouse, 0x1F, false),
    };

    /// <summary>Son okumada ulaşılamayan (kapalı/uykuda) cihazlar.</summary>
    static readonly HashSet<string> WasUnreachable = new();
    /// <summary>Ulaşılamaz durumdan ilk yanıt verdiği an (sahte %100 okumalarını elemek için).</summary>
    static readonly Dictionary<string, DateTime> WokeAt = new();
    static readonly TimeSpan FakeFullWindow = TimeSpan.FromSeconds(10);

    enum Status : byte { New = 0, Busy = 1, Success = 2, Failure = 3, Timeout = 4, NotSupported = 5 }

    public static IEnumerable<DeviceStatus> Read(IReadOnlyList<HidDeviceInfo> hids)
    {
        foreach (var group in hids.Where(d => d.VendorId == Vendor && Models.ContainsKey(d.ProductId)).GroupBy(d => d.ProductId))
        {
            var model = Models[group.Key];
            var id = $"hid:1532:{group.Key:x4}";
            var candidates = group.Where(d => d.FeatureLength >= ReportLength)
                                  .OrderBy(d => d.Interface == 0 ? 0 : 1)
                                  .ToList();
            DeviceStatus? result = null;
            foreach (var dev in candidates)
            {
                result = Query(dev, id, model);
                if (result != null) break;
            }
            if (result != null) yield return result;
        }
    }

    /// <summary>Tanı için: her aday arayüzden ham pil yanıtını metin olarak döner.</summary>
    public static string Probe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var dev in Hid.Enumerate(v => v == Vendor).Where(d => Models.ContainsKey(d.ProductId) && d.FeatureLength >= ReportLength))
        {
            using var h = Hid.Open(dev.Path);
            if (h.IsInvalid) { sb.Append($"[mi{dev.Interface}: açılamadı] "); continue; }
            var req = new byte[ReportLength];
            req[2] = Models[dev.ProductId].TransactionId; req[6] = 0x02; req[7] = 0x07; req[8] = 0x80;
            byte crc = 0; for (int i = 3; i <= 88; i++) crc ^= req[i]; req[89] = crc;
            bool set = Hid.SetFeature(h, req);
            Thread.Sleep(90);
            var resp = new byte[ReportLength];
            bool get = Hid.GetFeature(h, resp);
            sb.Append($"[mi{dev.Interface} set={set} get={get} st={resp[1]:X2} cls={resp[7]:X2} id={resp[8]:X2} args={resp[9]:X2} {resp[10]:X2}] ");
        }
        return sb.ToString();
    }

    static DeviceStatus? Query(HidDeviceInfo dev, string id, Model model)
    {
        using var h = Hid.Open(dev.Path);
        if (h.IsInvalid) return null;

        var (st, battery) = Send(h, model.TransactionId, 0x07, 0x80);
        var asleep = new DeviceStatus(id, model.Name, model.Kind, null, PowerState.Asleep, model.Rechargeable, "HyperSpeed alıcı");
        if (st is Status.Timeout or Status.Failure)
        {
            WasUnreachable.Add(id);
            return asleep;
        }
        if (st != Status.Success || battery == null) return null;
        // Fare yeni açıldığında/uyandığında alıcı birkaç saniye boyunca geçici olarak 0xFF (%100) döner,
        // gerçek değer sonra gelir. Uyanıştan sonraki FakeFullWindow süresince 0xFF'i yok say
        // (pil gerçekten doluysa bu süre dolunca kabul edilir).
        if (WasUnreachable.Remove(id)) WokeAt[id] = DateTime.Now;
        if (WokeAt.TryGetValue(id, out var woke))
        {
            if (battery[1] == 0xFF && DateTime.Now - woke < FakeFullWindow) return asleep;
            WokeAt.Remove(id);
        }

        int level = (int)Math.Round(battery[1] * 100.0 / 255.0);
        var state = PowerState.Discharging;
        if (model.Rechargeable)
        {
            var (cs, charge) = Send(h, model.TransactionId, 0x07, 0x84);
            if (cs == Status.Success && charge != null && charge[1] == 1)
                state = level >= 100 ? PowerState.Full : PowerState.Charging;
        }
        return new DeviceStatus(id, model.Name, model.Kind, level, state, model.Rechargeable, "HyperSpeed alıcı");
    }

    /// <summary>Komutu gönderir, (durum, argümanlar) döner.</summary>
    static (Status, byte[]?) Send(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte tid, byte cmdClass, byte cmdId)
    {
        var req = new byte[ReportLength];
        // req[0] = rapor kimliği 0; aşağıdaki indeksler 90 baytlık yükün +1 kaydırılmış hali
        req[2] = tid;        // transaction id
        req[6] = 0x02;       // veri boyutu
        req[7] = cmdClass;
        req[8] = cmdId;
        byte crc = 0;
        for (int i = 3; i <= 88; i++) crc ^= req[i];
        req[89] = crc;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (!Hid.SetFeature(h, req)) return (Status.Failure, null);
            Thread.Sleep(attempt == 0 ? 40 : 90);
            var resp = new byte[ReportLength];
            if (!Hid.GetFeature(h, resp)) continue;
            var st = (Status)resp[1];
            if (st == Status.Busy) continue;
            if (resp[7] != cmdClass || resp[8] != cmdId) continue;
            return (st, resp.AsSpan(9, 4).ToArray());
        }
        return (Status.Timeout, null);
    }
}
