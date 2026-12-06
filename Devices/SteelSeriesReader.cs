using System.Collections.Generic;
using System.Linq;

namespace SarjTray.Devices;

/// <summary>
/// SteelSeries Arctis Nova 5 / 5X (2.4 GHz alıcı).
/// Komut: 0x00 0xB0 → yanıt: B0 [durum] ?? [pil %] [şarj 0/1]. durum 0x02 = kulaklık kapalı.
/// </summary>
public static class SteelSeriesReader
{
    const ushort Vendor = 0x1038;

    static readonly Dictionary<ushort, string> Models = new()
    {
        [0x2232] = "Arctis Nova 5",
        [0x2253] = "Arctis Nova 5X",
    };

    public static IEnumerable<DeviceStatus> Read(IReadOnlyList<HidDeviceInfo> hids)
    {
        foreach (var group in hids.Where(d => d.VendorId == Vendor && Models.ContainsKey(d.ProductId)).GroupBy(d => d.ProductId))
        {
            var name = "SteelSeries " + Models[group.Key];
            var id = $"hid:1038:{group.Key:x4}";
            var dev = group.FirstOrDefault(d => d.Interface == 3 && d.UsagePage == 0xFFC0)
                      ?? group.FirstOrDefault(d => d.UsagePage == 0xFFC0);
            if (dev == null) continue;

            var status = Query(dev, id, name);
            if (status != null) yield return status;
        }
    }

    static DeviceStatus? Query(HidDeviceInfo dev, string id, string name)
    {
        using var h = Hid.Open(dev.Path, overlapped: true);
        if (h.IsInvalid) return null;

        var outBuf = new byte[System.Math.Max(dev.OutputLength, 2)];
        outBuf[0] = 0x00; // rapor kimliği
        outBuf[1] = 0xB0;
        if (!Hid.Write(h, outBuf, 500)) return null;

        var inBuf = new byte[System.Math.Max(dev.InputLength, 8)];
        // Kulaklık arada başka raporlar da gönderebilir; B0 yanıtını bekle.
        for (int attempt = 0; attempt < 8; attempt++)
        {
            System.Array.Clear(inBuf);
            int n = Hid.Read(h, inBuf, 400);
            if (n <= 0) break;
            int o = inBuf[0] == 0xB0 ? 0 : inBuf[1] == 0xB0 ? 1 : -1;
            if (o < 0 || o + 4 >= inBuf.Length) continue;

            byte connection = inBuf[o + 1];
            int level = inBuf[o + 3];
            bool charging = inBuf[o + 4] == 0x01;

            bool off = connection == 0x02;
            if (level > 100) return null;
            // Kapalıyken de şarj olabilir: o durumda pil değeri hâlâ geçerli.
            if (off && !charging)
                return new DeviceStatus(id, name, DeviceKind.Headset, null, PowerState.Off, true, "USB alıcı");

            var state = charging ? (level >= 100 ? PowerState.Full : PowerState.Charging) : PowerState.Discharging;
            return new DeviceStatus(id, name, DeviceKind.Headset, level, state, true, "USB alıcı", off ? "kulaklık kapalı" : null);
        }
        return null;
    }
}
