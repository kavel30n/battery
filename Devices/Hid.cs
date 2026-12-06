using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SarjTray.Devices;

public sealed record HidDeviceInfo(
    string Path,
    ushort VendorId,
    ushort ProductId,
    int Interface,
    ushort UsagePage,
    ushort Usage,
    int InputLength,
    int OutputLength,
    int FeatureLength);

/// <summary>Windows HID API üzerinde ince bir katman (hid.dll / setupapi).</summary>
public static class Hid
{
    const uint DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ_WRITE = 0x03, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    const int ERROR_IO_PENDING = 997;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ov, out int transferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);

    static readonly Regex InterfaceRx = new(@"mi_([0-9a-f]{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Takılı tüm HID koleksiyonlarını listeler.</summary>
    public static List<HidDeviceInfo> Enumerate(Func<ushort, bool>? vendorFilter = null)
    {
        var result = new List<HidDeviceInfo>();
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) return result;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                var buf = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buf, size, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(buf + 4);
                    if (string.IsNullOrEmpty(path)) continue;
                    var info = Describe(path, vendorFilter);
                    if (info != null) result.Add(info);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    static HidDeviceInfo? Describe(string path, Func<ushort, bool>? vendorFilter)
    {
        using var h = CreateFile(path, 0, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(h, ref attr)) return null;
        if (vendorFilter != null && !vendorFilter(attr.VendorID)) return null;
        if (!HidD_GetPreparsedData(h, out var pp)) return null;
        try
        {
            HidP_GetCaps(pp, out var caps);
            var m = InterfaceRx.Match(path);
            int iface = m.Success ? Convert.ToInt32(m.Groups[1].Value, 16) : -1;
            return new HidDeviceInfo(path, attr.VendorID, attr.ProductID, iface, caps.UsagePage, caps.Usage,
                caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength);
        }
        finally { HidD_FreePreparsedData(pp); }
    }

    /// <summary>Okuma/yazma için açar; olmazsa (fare/klavye koleksiyonları gibi) sadece feature erişimiyle açar.</summary>
    public static SafeFileHandle Open(string path, bool overlapped = false)
    {
        uint flags = overlapped ? FILE_FLAG_OVERLAPPED : 0;
        var h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return CreateFile(path, 0, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
    }

    public static bool SetFeature(SafeFileHandle h, byte[] buf) => HidD_SetFeature(h, buf, buf.Length);
    public static bool GetFeature(SafeFileHandle h, byte[] buf) => HidD_GetFeature(h, buf, buf.Length);

    public static bool Write(SafeFileHandle h, byte[] buf, int timeoutMs) => Io(h, buf, write: true, timeoutMs, out _);

    public static int Read(SafeFileHandle h, byte[] buf, int timeoutMs) => Io(h, buf, write: false, timeoutMs, out int n) ? n : -1;

    /// <summary>Zaman aşımlı overlapped okuma/yazma (handle FILE_FLAG_OVERLAPPED ile açılmış olmalı).</summary>
    static bool Io(SafeFileHandle h, byte[] buf, bool write, int timeoutMs, out int transferred)
    {
        transferred = 0;
        using var ev = new ManualResetEvent(false);
        var pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
        var ov = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        try
        {
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() }, ov, false);
            var ptr = pin.AddrOfPinnedObject();
            bool ok = write ? WriteFile(h, ptr, buf.Length, IntPtr.Zero, ov) : ReadFile(h, ptr, buf.Length, IntPtr.Zero, ov);
            if (!ok && Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return false;
            if (!ev.WaitOne(timeoutMs))
            {
                CancelIoEx(h, ov);
                GetOverlappedResult(h, ov, out _, true); // iptalin bitmesini bekle, sonra belleği serbest bırak
                return false;
            }
            return GetOverlappedResult(h, ov, out transferred, false);
        }
        finally
        {
            Marshal.FreeHGlobal(ov);
            pin.Free();
        }
    }
}
