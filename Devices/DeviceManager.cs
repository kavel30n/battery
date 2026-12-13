using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SarjTray.Devices;

/// <summary>
/// Tüm okuyucuları çalıştırır. Her cihazın son okunan pil değerini ve zamanını
/// diske kaydeder; cihaz kapalı/uykuda/bağlı değilken bu "son bilinen" değer gösterilir.
/// </summary>
public sealed class DeviceManager
{
    sealed record HistoryEntry(int Level, DateTime Time);

    static readonly string HistoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SarjTray", "history.json");

    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<string, HistoryEntry> _history = LoadHistory();

    /// <summary>Gösterilen cihazlar (gizlenen/silinenler hariç): panel, tray simgesi ve bildirimler bunu kullanır.</summary>
    public IReadOnlyList<DeviceStatus> Current { get; private set; } = Array.Empty<DeviceStatus>();
    /// <summary>Görülen tüm cihazlar, gizlenenler dahil (Ayarlar penceresi için).</summary>
    public IReadOnlyList<DeviceStatus> All { get; private set; } = Array.Empty<DeviceStatus>();
    public DateTime LastUpdated { get; private set; }

    /// <summary>Okuyucuların dışındaki cihazlar (ör. Wi-Fi ile pil bildiren telefonlar).</summary>
    public Func<IEnumerable<DeviceStatus>>? ExtraDevices { get; set; }
    /// <summary>false dönen cihaz Current'a girmez (gizlenen/silinen cihazlar).</summary>
    public Func<DeviceStatus, bool>? Filter { get; set; }

    /// <summary>Cihazın son bilinen pil değerini unutur.</summary>
    public void Forget(string id)
    {
        if (_history.Remove(id)) SaveHistory();
        All = All.Where(d => d.Id != id).ToList();
        Current = Current.Where(d => d.Id != id).ToList();
    }

    /// <summary>Filtre değişince (gizle/göster) okuma yapmadan listeyi yeniden süzer.</summary>
    public void Reapply() => Current = All.Where(d => Filter?.Invoke(d) != false).ToList();

    public async Task<IReadOnlyList<DeviceStatus>> RefreshAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var list = new List<DeviceStatus>();

            list.AddRange(await Task.Run(() =>
            {
                var hids = Hid.Enumerate(v => v is 0x1038 or 0x1532);
                var r = new List<DeviceStatus>();
                try { r.AddRange(SteelSeriesReader.Read(hids)); } catch (Exception ex) { App.Log(ex); }
                try { r.AddRange(RazerReader.Read(hids)); } catch (Exception ex) { App.Log(ex); }
                return r;
            }));

            try { list.AddRange(await Task.Run(BluetoothReader.ReadAsync)); } catch (Exception ex) { App.Log(ex); }
            try { if (ExtraDevices != null) list.AddRange(ExtraDevices()); } catch (Exception ex) { App.Log(ex); }

            var now = DateTime.Now;
            bool changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                _history.TryGetValue(d.Id, out var h);

                if (d.IsActive && d.Level is int lvl)
                {
                    // Canlı değer: geçmişi güncelle (diske en fazla dakikada bir yaz)
                    if (h == null || h.Level != lvl || (now - h.Time).TotalMinutes >= 1)
                    {
                        _history[d.Id] = new HistoryEntry(lvl, now);
                        changed = true;
                    }
                    list[i] = d with { LevelTime = now };
                }
                else if (d.Level is int known)
                {
                    // Cihazın kendi bildirdiği eski değer (Bluetooth): bizdeki daha yeniyse onu kullan
                    if (h != null && (d.LevelTime == null || h.Time > d.LevelTime))
                        list[i] = d with { Level = h.Level, LevelTime = h.Time };
                    else if (d.LevelTime is DateTime t && (h == null || t > h.Time))
                    {
                        _history[d.Id] = new HistoryEntry(known, t);
                        changed = true;
                    }
                }
                else if (h != null)
                {
                    // Kapalı / uykuda: son bilinen değeri göster
                    list[i] = d with { Level = h.Level, LevelTime = h.Time };
                }
            }
            if (changed) SaveHistory();

            All = list
                .OrderBy(d => d.IsActive ? 0 : d.State == PowerState.Disconnected ? 2 : 1)
                .ThenBy(d => d.Kind)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            Reapply();
            LastUpdated = now;
            return Current;
        }
        finally { _gate.Release(); }
    }

    static Dictionary<string, HistoryEntry> LoadHistory()
    {
        try
        {
            if (File.Exists(HistoryPath))
                return JsonSerializer.Deserialize<Dictionary<string, HistoryEntry>>(File.ReadAllText(HistoryPath)) ?? new();
        }
        catch (Exception ex) { App.Log(ex); }
        return new();
    }

    void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
            File.WriteAllText(HistoryPath, JsonSerializer.Serialize(_history, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { App.Log(ex); }
    }
}
