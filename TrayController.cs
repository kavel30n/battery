using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using SarjTray.Devices;
using SarjTray.UI;
using Forms = System.Windows.Forms;

namespace SarjTray;

public sealed class TrayController : IDisposable
{
    const int WM_DEVICECHANGE = 0x0219;
    // Alıcılı cihazlar açılınca Windows haber vermez: bağlanma bildirimi gecikmesin diye arka planda da sık kontrol et
    // (tam okuma ~0,1-0,3 sn sürüyor, bu sıklık sorun değil)
    static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    static readonly TimeSpan OpenInterval = TimeSpan.FromSeconds(3);
    /// <summary>Fare bu kadar süre ulaşılamaz kaldıysa (kapatıldı ya da uzun süre uyudu) dönüşünde bildirim göster.</summary>
    static readonly TimeSpan AwayThreshold = TimeSpan.FromSeconds(10);

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    readonly DeviceManager _manager = new();
    readonly Forms.NotifyIcon _tray = new();
    readonly PopupWindow _popup = new();
    readonly ToastWindow _toast = new();
    readonly DispatcherTimer _poll = new() { Interval = PollInterval };
    readonly DispatcherTimer _deviceChangeDebounce = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _connectRecheck = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly HashSet<string> _lowNotified = new();
    readonly HashSet<string> _fullNotified = new();
    readonly Dictionary<string, PowerState> _lastState = new();
    readonly Dictionary<string, DateTime> _stateSince = new();
    readonly ContextMenu _menu;
    Window? _menuHost;
    System.Drawing.Icon? _icon;
    bool _firstRefresh = true;
    bool _refreshing;

    public TrayController(bool showOnStart = false, bool menuOnStart = false)
    {
        _tray.Text = "Şarj Durumu";
        _tray.Icon = _icon = TrayIconRenderer.Render(null, false);
        _tray.Visible = true;
        _tray.MouseUp += OnTrayMouseUp;
        _menu = BuildMenu();

        _popup.RefreshRequested += async (_, _) => await RefreshAsync();
        _popup.ExitRequested += (_, _) => Application.Current.Shutdown();
        _toast.Clicked += (_, _) => { if (!_popup.IsVisible) TogglePopup(); };

        // Cihaz takılıp çıkarılınca otomatik yenile
        var hwnd = new WindowInteropHelper(_popup).EnsureHandle();
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        _deviceChangeDebounce.Tick += async (_, _) => { _deviceChangeDebounce.Stop(); await RefreshAsync(); };

        _connectRecheck.Tick += async (_, _) => { _connectRecheck.Stop(); await RefreshAsync(); };
        _poll.Tick += async (_, _) => await RefreshAsync();
        // Panel açılınca 5 sn'lik, kapanınca 30 sn'lik düzene geç
        _popup.IsVisibleChanged += (_, _) => Reschedule();
        _ = InitialRefreshAsync(showOnStart, menuOnStart);
    }

    async Task InitialRefreshAsync(bool show, bool menu)
    {
        try
        {
            await RefreshAsync();
            if (show) { _popup.StayOpen = true; TogglePopup(); }
            if (menu) ShowMenu();
            // SarjTray.exe --toast-test : bağlı cihazlar için bağlanma bildirimini hemen göster (test için)
            if (Environment.GetCommandLineArgs().Contains("--toast-test"))
                _toast.ShowDevices(_manager.Current.Where(d => d.IsActive && d.Level != null));
        }
        catch (Exception ex) { App.Log(ex); }
    }

    // ---------- Sağ tık menüsü (WPF, paneldeki koyu tasarımla aynı) ----------

    ContextMenu BuildMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        menu.Closed += (_, _) => _menuHost?.Hide();
        return menu;
    }

    void ShowMenu()
    {
        _popup.HidePopup();
        _menu.Items.Clear();

        // Üstte cihaz özetleri
        foreach (var d in _manager.Current.Where(d => d.State != PowerState.Disconnected))
        {
            _menu.Items.Add(new MenuItem
            {
                Header = $"{DeviceViewModel.ShortName(d.Name)}   {Describe(d)}",
                Tag = d.IsCharging ? "" : "",
                IsEnabled = false,
            });
        }
        if (_menu.Items.Count > 0) _menu.Items.Add(new Separator());

        AddItem("Cihazları göster", "", TogglePopup);
        AddItem("Şimdi yenile", "", () => _ = RefreshAsync());
        _menu.Items.Add(new Separator());
        var auto = new MenuItem { Header = "Windows ile başlat", IsCheckable = true, IsChecked = AutoStart.IsEnabled() };
        auto.Click += (_, _) => AutoStart.Set(auto.IsChecked);
        _menu.Items.Add(auto);
        _menu.Items.Add(new Separator());
        AddItem("Çıkış", "", () => Application.Current.Shutdown());

        // Menünün dışına tıklanınca kapanabilmesi için uygulama ön planda olmalı
        _menuHost ??= new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false, Topmost = true, Width = 1, Height = 1, Left = -100, Top = -100, ResizeMode = ResizeMode.NoResize,
        };
        _menuHost.Show();
        SetForegroundWindow(new WindowInteropHelper(_menuHost).Handle);
        _menuHost.Activate();
        _menu.PlacementTarget = _menuHost;
        _menu.IsOpen = true;
    }

    void AddItem(string header, string glyph, Action action)
    {
        var item = new MenuItem { Header = header, Tag = glyph };
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
    }

    static string Describe(DeviceStatus d) => d.State switch
    {
        PowerState.Off => d.Level is int l ? $"kapalı (son %{l})" : "kapalı",
        PowerState.Asleep => $"uykuda (son %{d.Level})",
        PowerState.Charging => $"%{d.Level} şarj oluyor",
        PowerState.Full => "tam dolu",
        _ => $"%{d.Level}",
    };

    // ---------- Tray olayları ----------

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE)
        {
            _deviceChangeDebounce.Stop();
            _deviceChangeDebounce.Start();
        }
        return IntPtr.Zero;
    }

    void OnTrayMouseUp(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button == Forms.MouseButtons.Left) TogglePopup();
        else if (e.Button == Forms.MouseButtons.Right) ShowMenu();
    }

    void TogglePopup()
    {
        if (_popup.IsVisible) { _popup.HidePopup(); return; }
        // İkona tıklama, pencerenin odağını kaybettirip onu zaten kapatmış olabilir
        if ((DateTime.Now - _popup.LastHidden).TotalMilliseconds < 350) return;

        _popup.Update(_manager.Current, _manager.LastUpdated);
        _popup.ShowPopup(AutoStart.IsEnabled());
        if ((DateTime.Now - _manager.LastUpdated) > OpenInterval) _ = RefreshAsync();
    }

    /// <summary>Panel açıkken sık, kapalıyken seyrek yenile.</summary>
    TimeSpan CurrentInterval => _popup.IsVisible ? OpenInterval : PollInterval;

    /// <summary>Bir sonraki yenilemeyi son güncellemeden itibaren geçerli aralığa göre kurar.</summary>
    void Reschedule()
    {
        if (_refreshing) return; // yenileme bitince zaten kurulacak
        var interval = CurrentInterval;
        var due = _manager.LastUpdated == default ? DateTime.Now : _manager.LastUpdated + interval;
        var wait = due - DateTime.Now;
        if (wait < TimeSpan.FromMilliseconds(200)) wait = TimeSpan.FromMilliseconds(200);
        _poll.Stop();
        _poll.Interval = wait;
        _poll.Start();
        _popup.SetSchedule(DateTime.Now + wait, interval);
    }

    async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        _poll.Stop();
        _popup.SetBusy(true);
        try
        {
            var devices = await _manager.RefreshAsync();
            UpdateTray(devices);
            Notify(devices);
            _toast.Refresh(devices);
            _popup.Update(devices, _manager.LastUpdated);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            _tray.Text = Truncate("Şarj Durumu — hata: " + ex.Message);
        }
        finally
        {
            // Geri sayım her yenilemeden sonra baştan başlar (elle yenileme dahil)
            _refreshing = false;
            Reschedule();
            _popup.SetBusy(false);
            _firstRefresh = false;
        }
    }

    void UpdateTray(IReadOnlyList<DeviceStatus> devices)
    {
        var withLevel = devices.Where(d => d.Level != null && d.State is not (PowerState.Disconnected or PowerState.Off)).ToList();
        var lowest = withLevel.OrderBy(d => d.Level).FirstOrDefault();

        var old = _icon;
        _tray.Icon = _icon = TrayIconRenderer.Render(
            lowest?.Level,
            lowest?.IsCharging == true);
        old?.Dispose();

        var sb = new StringBuilder();
        foreach (var d in devices.Where(d => d.State != PowerState.Disconnected))
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(DeviceViewModel.ShortName(d.Name)).Append(": ").Append(Describe(d));
        }
        _tray.Text = Truncate(sb.Length == 0 ? "Şarj Durumu — cihaz yok" : sb.ToString());
    }

    void Notify(IReadOnlyList<DeviceStatus> devices)
    {
        var connected = new List<DeviceStatus>();
        foreach (var d in devices)
        {
            _lastState.TryGetValue(d.Id, out var prev);
            bool hadPrev = _lastState.ContainsKey(d.Id);
            _lastState[d.Id] = d.State;
            var now = DateTime.Now;
            var since = _stateSince.TryGetValue(d.Id, out var s) ? s : now;
            if (!hadPrev || prev != d.State)
            {
                _stateSince[d.Id] = now;
                LogState($"{d.Name}: {(hadPrev ? prev.ToString() : "-")} → {d.State} (%{d.Level}, önceki durumda {(now - since).TotalSeconds:0} sn)");
            }

            // Cihaz bağlandı: Bluetooth cihazı bağlandı/yeni eşleşti, alıcılı kulaklık açıldı ya da
            // fare geri geldi. Razer alıcısı "kapalı" ile "uykuda"yı ayırt edemiyor; kısa uykular
            // bildirim çıkarmasın diye en az AwayThreshold kadar ulaşılamamış olmalı.
            bool cameBack = prev is PowerState.Disconnected or PowerState.Off
                         || (prev == PowerState.Asleep && now - since >= AwayThreshold);
            if (!_firstRefresh && d.IsActive && d.Level != null && (!hadPrev || cameBack))
                connected.Add(d);
            if (d.Level is not int level || !d.IsActive) continue;
            string name = DeviceViewModel.ShortName(d.Name);

            // Pil azaldı
            if (d.State == PowerState.Discharging && level <= DeviceViewModel.LowThreshold)
            {
                if (_lowNotified.Add(d.Id))
                    Balloon($"{name} pili azaldı", $"Kalan pil %{level}. " + (d.Rechargeable ? "Şarja takmayı unutmayın." : "Pili değiştirmeniz gerekebilir."), Forms.ToolTipIcon.Warning);
            }
            else if (d.IsCharging || level > DeviceViewModel.LowThreshold + 5)
            {
                _lowNotified.Remove(d.Id);
            }

            // Tam doldu
            if (d.IsCharging && level >= 100)
            {
                if (_fullNotified.Add(d.Id) && !_firstRefresh)
                    Balloon($"{name} tamamen şarj oldu", "Şarj kablosunu çıkarabilirsiniz.", Forms.ToolTipIcon.Info);
            }
            else if (!d.IsCharging) _fullNotified.Remove(d.Id);

            // Şarja takıldı
            if (hadPrev && prev == PowerState.Discharging && d.State == PowerState.Charging)
                Balloon($"{name} şarj oluyor", $"Şu an %{level}.", Forms.ToolTipIcon.Info);
        }

        if (connected.Count > 0)
        {
            _toast.ShowDevices(connected);
            // Windows güncel pil değerini bağlantıdan birkaç sn sonra yazar: kısa süre sonra tekrar oku
            _connectRecheck.Stop();
            _connectRecheck.Start();
        }
    }

    /// <summary>Cihaz durum geçişlerini %TEMP%\SarjTray-states.log dosyasına yazar (bildirim sorunlarını incelemek için).</summary>
    static void LogState(string line)
    {
        try
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SarjTray-states.log");
            if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 256 * 1024) System.IO.File.Delete(path);
            System.IO.File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}\n");
        }
        catch { }
    }

    void Balloon(string title, string text, Forms.ToolTipIcon icon) => _tray.ShowBalloonTip(5000, title, text, icon);

    static string Truncate(string s) => s.Length <= 127 ? s : s[..124] + "…";

    public void Dispose()
    {
        _poll.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        _icon?.Dispose();
        _menuHost?.Close();
        _toast.Close();
        _popup.Close();
    }
}
