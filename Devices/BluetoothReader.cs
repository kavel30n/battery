using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;

namespace SarjTray.Devices;

/// <summary>
/// Windows'un Bluetooth sürücüsünün sakladığı pil yüzdesini okur
/// (DEVPKEY_Bluetooth_Battery). Kulaklıklar, kumandalar, telefonlar vb.
/// </summary>
public static class BluetoothReader
{
    [StructLayout(LayoutKind.Sequential)]
    struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }

    const int CR_SUCCESS = 0, CM_GETIDLIST_FILTER_ENUMERATOR = 0x1, CM_GETIDLIST_FILTER_PRESENT = 0x100;
    const int DEVPROP_TYPE_BYTE = 0x03, DEVPROP_TYPE_FILETIME = 0x10, DEVPROP_TYPE_STRING = 0x12, DEVPROP_TYPE_STRING_LIST = 0x2012;

    static readonly DEVPROPKEY BatteryKey = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
    static readonly DEVPROPKEY BatteryTimeKey = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 7);
    static readonly DEVPROPKEY FriendlyNameKey = new("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
    static readonly DEVPROPKEY CategoryKey = new("78C34FC8-104A-4ACA-9EA4-524D52996E57", 90);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_Size(out int len, string filter, int flags);
    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List(string filter, char[] buf, int len, int flags);
    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNode(out int devInst, string id, int flags);
    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_Property(int devInst, ref DEVPROPKEY key, out int type, byte[]? buf, ref int size, int flags);

    static readonly Regex AddressRx = new(@"(?:DEV_|&|_)([0-9A-F]{12})(?=_C|\\|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex DevNodeRx = new(@"^(BTHENUM|BTHLE)\\DEV_", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    sealed class Entry
    {
        public string? Name;
        public string? Category;
        public int? Battery;
        public bool IsLe;
        public DateTime? BatteryTime;
    }

    public static async Task<List<DeviceStatus>> ReadAsync()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
        {
            foreach (var id in DeviceIds(enumerator))
            {
                var m = AddressRx.Match(id);
                if (!m.Success) continue;
                if (CM_Locate_DevNode(out int inst, id, 0) != CR_SUCCESS) continue;
                var addr = m.Groups[1].Value.ToUpperInvariant();
                if (!entries.TryGetValue(addr, out var e)) entries[addr] = e = new Entry();

                var battery = GetByte(inst, BatteryKey);
                if (battery is >= 0 and <= 100)
                {
                    e.Battery = Math.Max(e.Battery ?? 0, battery.Value);
                    var t = GetFileTime(inst, BatteryTimeKey);
                    if (t != null && (e.BatteryTime == null || t > e.BatteryTime)) e.BatteryTime = t;
                }

                if (DevNodeRx.IsMatch(id))
                {
                    e.Name ??= GetString(inst, FriendlyNameKey);
                    if (id.StartsWith("BTHLE", StringComparison.OrdinalIgnoreCase)) e.IsLe = true;
                    e.Category ??= GetString(inst, CategoryKey);
                }
            }
        }

        var withBattery = entries.Where(kv => kv.Value.Battery != null && !string.IsNullOrWhiteSpace(kv.Value.Name)).ToList();
        var connected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in withBattery)
            if (await IsConnectedAsync(kv.Key, kv.Value.IsLe)) connected.Add(kv.Key);

        // Aynı cihaz hem klasik hem LE adresiyle görünebilir (ör. telefonlar): bağlı olanı, yoksa LE olanı tut.
        return withBattery
            .GroupBy(kv => kv.Value.Name!, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.OrderByDescending(kv => connected.Contains(kv.Key)).ThenByDescending(kv => kv.Value.IsLe).First())
            .Select(kv =>
            {
                var e = kv.Value;
                bool isConnected = connected.Contains(kv.Key);
                return new DeviceStatus(
                    "bt:" + kv.Key, e.Name!, Classify(e.Category, e.Name!), e.Battery,
                    isConnected ? PowerState.Discharging : PowerState.Disconnected,
                    true, "Bluetooth", LevelTime: isConnected ? DateTime.Now : e.BatteryTime);
            })
            .ToList();
    }

    static DeviceKind Classify(string? category, string name)
    {
        var s = ((category ?? "") + " " + name).ToLowerInvariant();
        if (s.Contains("gamepad") || s.Contains("gaming") || s.Contains("controller") || s.Contains("kumanda")) return DeviceKind.Gamepad;
        if (s.Contains("phone") || s.Contains("iphone") || s.Contains("galaxy") || s.Contains("telefon")) return DeviceKind.Phone;
        if (s.Contains("mouse") || s.Contains("fare")) return DeviceKind.Mouse;
        if (s.Contains("keyboard") || s.Contains("klavye")) return DeviceKind.Keyboard;
        if (s.Contains("audio") || s.Contains("head") || s.Contains("buds") || s.Contains("airpods") || s.Contains("kulak")) return DeviceKind.Headset;
        return DeviceKind.Other;
    }

    /// <summary>Cihaz şu an gerçekten bağlı mı? (eşleşmiş ama kapalı cihazları ayırmak için)</summary>
    static async Task<bool> IsConnectedAsync(string hexAddress, bool isLe)
    {
        ulong addr = Convert.ToUInt64(hexAddress, 16);
        try
        {
            var query = isLe ? LeStatusAsync(addr) : ClassicStatusAsync(addr);
            var done = await Task.WhenAny(query, Task.Delay(2000));
            return done == query && await query;
        }
        catch { return false; }
    }

    static async Task<bool> LeStatusAsync(ulong addr)
    {
        using var d = await BluetoothLEDevice.FromBluetoothAddressAsync(addr);
        return d?.ConnectionStatus == BluetoothConnectionStatus.Connected;
    }

    static async Task<bool> ClassicStatusAsync(ulong addr)
    {
        using var d = await BluetoothDevice.FromBluetoothAddressAsync(addr);
        return d?.ConnectionStatus == BluetoothConnectionStatus.Connected;
    }

    static IEnumerable<string> DeviceIds(string enumerator)
    {
        int flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
        if (CM_Get_Device_ID_List_Size(out int len, enumerator, flags) != CR_SUCCESS || len <= 1) return Array.Empty<string>();
        var buf = new char[len];
        if (CM_Get_Device_ID_List(enumerator, buf, len, flags) != CR_SUCCESS) return Array.Empty<string>();
        return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    static byte[]? GetRaw(int inst, DEVPROPKEY key, out int type)
    {
        int size = 0;
        CM_Get_DevNode_Property(inst, ref key, out type, null, ref size, 0);
        if (size <= 0) return null;
        var buf = new byte[size];
        return CM_Get_DevNode_Property(inst, ref key, out type, buf, ref size, 0) == CR_SUCCESS ? buf : null;
    }

    static int? GetByte(int inst, DEVPROPKEY key)
    {
        var b = GetRaw(inst, key, out int type);
        return b != null && type == DEVPROP_TYPE_BYTE && b.Length >= 1 ? b[0] : null;
    }

    static DateTime? GetFileTime(int inst, DEVPROPKEY key)
    {
        var b = GetRaw(inst, key, out int type);
        if (b == null || type != DEVPROP_TYPE_FILETIME || b.Length < 8) return null;
        try { return DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 0)).ToLocalTime(); } catch { return null; }
    }

    static string? GetString(int inst, DEVPROPKEY key)
    {
        var b = GetRaw(inst, key, out int type);
        if (b == null || (type != DEVPROP_TYPE_STRING && type != DEVPROP_TYPE_STRING_LIST)) return null;
        var s = Encoding.Unicode.GetString(b).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return s.Length == 0 ? null : string.Join(";", s);
    }
}