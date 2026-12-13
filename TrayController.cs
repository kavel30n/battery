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
using SarjTray.Phone;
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

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    readonly DeviceManager _manager = new();
    readonly Forms.NotifyIcon _tray = new();
    readonly PopupWindow _popup = new();
    readonly ToastWindow _toast = new();
    readonly DispatcherTimer _poll = new() { Interval = PollInterval };
    readonly DispatcherTimer _deviceChangeDebounce = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _connectRecheck = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly NotificationEngine _notifier = new();
    readonly Settings _settings = Settings.Load();
    readonly ContextMenu _menu;
    Window? _menuHost;
    System.Drawing.Icon? _icon;
    bool _firstRefresh = true;
    bool _refreshing;

    // ---- Güncelleme ----
    /// <summary>Açılıştan bu kadar sonra ilk denetim (açılışı yavaşlatmasın).</summary>
    static readonly TimeSpan UpdateFirstCheck = TimeSpan.FromSeconds(20);
    static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    /// <summary>Kullanıcı güncellemeyi yapmadıysa bildirim bu aralıkla tekrar gösterilir.</summary>
    static readonly TimeSpan UpdateRemindInterval = TimeSpan.FromHours(24);
    /// <summary>Simge dönüşümü: pil simgesi 4 sn, güncelleme simgesi 1,5 sn.</summary>
    static readonly TimeSpan BatteryIconTime = TimeSpan.FromSeconds(4);
    static readonly TimeSpan UpdateIconTime = TimeSpan.FromSeconds(1.5);

    readonly DispatcherTimer _updateCheck = new() { Interval = UpdateFirstCheck };
    readonly DispatcherTimer _iconBlink = new();
    UpdateInfo? _update;
    Version? _notifiedVersion;
    DateTime _notifiedAt;
    bool _showingUpdateIcon;
    bool _installing;
    int? _iconLevel;
    bool _iconCharging;
    string _deviceTooltip = "Şarj Durumu";

    // ---- Telefon (Wi-Fi) ----
    readonly PhoneServer _phoneServer;
    PhonePairWindow? _pairWindow;

    // ---- Ayarlar (cihaz gizle / sil) ----
    SettingsWindow? _settingsWindow;
    /// <summary>Silindikten sonra bağlantısı kesik görülen cihazlar: yeniden bağlanınca listeye geri döner.</summary>
    readonly HashSet<string> _deletedSeenInactive = new();

    public TrayController(bool showOnStart = false, bool menuOnStart = false)
    {
        _tray.Text = "Şarj Durumu";
        _tray.Icon = _icon = TrayIconRenderer.Render(null, false);
        _tray.Visible = true;
        _tray.MouseUp += OnTrayMouseUp;
        _menu = BuildMenu();

        _popup.RefreshRequested += async (_, _) => await RefreshAsync();
        _popup.ExitRequested += (_, _) => Application.Current.Shutdown();
        _popup.SettingsRequested += (_, _) => ShowSettingsWindow();
        _manager.Filter = IsVisible;
        _toast.Clicked += (_, _) => { if (!_popup.IsVisible) TogglePopup(); };
        _notifier.StateChanged += LogState;
        _toast.UpdateClicked += (_, _) => _ = InstallUpdateAsync();

        _phoneServer = new PhoneServer(() => _settings.PhoneToken, _settings.PcId);
        _phoneServer.SetBlocked(_settings.RemovedPhones);
        _phoneServer.Reported += r => Application.Current.Dispatcher.BeginInvoke(() => OnPhoneReported(r));
        _phoneServer.Unblocked += id => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_settings.RemovedPhones.Remove(id)) _settings.Save();
        });
        _manager.ExtraDevices = PhoneDevices;
        if (_settings.PhoneServerEnabled) _phoneServer.Start();

        _updateCheck.Tick += async (_, _) =>
        {
            _updateCheck.Interval = UpdateCheckInterval;
            if (_settings.CheckUpdates) await CheckForUpdateAsync(manual: false);
        };
        _updateCheck.Start();
        _iconBlink.Tick += (_, _) =>
        {
            _showingUpdateIcon = !_showingUpdateIcon && _update != null;
            _iconBlink.Interval = _showingUpdateIcon ? UpdateIconTime : BatteryIconTime;
            ApplyIcon();
        };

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
            // SarjTray.exe --pair : "Telefon ekle" penceresini açık başlat
            if (Environment.GetCommandLineArgs().Contains("--pair")) ShowPairWindow();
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

        if (_update != null)
        {
            AddItem(_installing ? "Güncelleme indiriliyor…" : $"Güncelle: sürüm {_update.Version}", "", () => _ = InstallUpdateAsync());
            _menu.Items.Add(new Separator());
        }

        AddItem("Cihazları göster", "", TogglePopup);
        AddItem(_settings.Phones.Count == 0 ? "Telefon ekle (QR kod)…" : "Telefonlar…", "", ShowPairWindow);
        AddItem("Ayarlar (cihazları gizle / sil)…", "\uE713", ShowSettingsWindow);
        AddItem("Şimdi yenile","", () => _ = RefreshAsync());
        _menu.Items.Add(new Separator());

        // Bildirim tercihleri
        _menu.Items.Add(new MenuItem { Header = "Bildirimler", Tag = "", IsEnabled = false });
        AddToggle("Bağlandı / bağlantı kesildi", () => _settings.NotifyConnection, v => _settings.NotifyConnection = v);
        AddToggle("Pil seviyesi (renk değişince)", () => _settings.NotifyLevel, v => _settings.NotifyLevel = v);
        AddToggle("Şarj takıldı / çıkarıldı / doldu", () => _settings.NotifyCharging, v => _settings.NotifyCharging = v);
        AddToggle("Önemli bildirimlerde ses", () => _settings.Sound, v => _settings.Sound = v);
        _menu.Items.Add(new Separator());

        var auto = new MenuItem { Header = "Windows ile başlat", IsCheckable = true, IsChecked = AutoStart.IsEnabled() };
        auto.Click += (_, _) => AutoStart.Set(auto.IsChecked);
        _menu.Items.Add(auto);
        AddToggle("Güncellemeleri otomatik denetle", () => _settings.CheckUpdates, v => _settings.CheckUpdates = v);
        AddItem($"Güncellemeleri şimdi denetle (sürüm {UpdateChecker.Current})", "", () => _ = CheckForUpdateAsync(manual: true));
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

    void AddToggle(string header, Func<bool> get, Action<bool> set)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = get() };
        item.Click += (_, _) => { set(item.IsChecked); _settings.Save(); };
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
            _settingsWindow?.Reload();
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

        _iconLevel = lowest?.Level;
        _iconCharging = lowest?.IsCharging == true;
        ApplyIcon();

        var sb = new StringBuilder();
        foreach (var d in devices.Where(d => d.State != PowerState.Disconnected))
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(DeviceViewModel.ShortName(d.Name)).Append(": ").Append(Describe(d));
        }
        _deviceTooltip = sb.Length == 0 ? "Şarj Durumu — cihaz yok" : sb.ToString();
        ApplyTooltip();
    }

    /// <summary>Güncelleme varsa ve sırası geldiyse güncelleme simgesini, yoksa pil simgesini çizer.</summary>
    void ApplyIcon()
    {
        var old = _icon;
        _tray.Icon = _icon = _update != null && _showingUpdateIcon
            ? TrayIconRenderer.RenderUpdate()
            : TrayIconRenderer.Render(_iconLevel, _iconCharging);
        old?.Dispose();
    }

    void ApplyTooltip() =>
        _tray.Text = Truncate(_update != null ? $"Güncelleme var: sürüm {_update.Version}\n{_deviceTooltip}" : _deviceTooltip);

    // ---------- Telefon (Wi-Fi) ----------

    /// <summary>Eşleşmiş telefonları cihaz listesine ekler; uzun süre rapor gelmeyen telefon "bağlı değil" görünür.</summary>
    IEnumerable<DeviceStatus> PhoneDevices()
    {
        var reports = _phoneServer.Reports.ToDictionary(r => r.Id);
        var now = DateTime.Now;
        foreach (var (id, savedName) in _settings.Phones.ToList())
        {
            reports.TryGetValue(id, out var r);
            string name = r?.Name ?? savedName;
            if (r != null && r.IsOnline(now))
            {
                var state = r.Full ? PowerState.Full : r.Charging ? PowerState.Charging : PowerState.Discharging;
                yield return new DeviceStatus("phone:" + id, name, DeviceKind.Phone, r.Level, state, true, r.Web ? "Wi-Fi · anlık" : "Wi-Fi");
            }
            else
                yield return new DeviceStatus("phone:" + id, name, DeviceKind.Phone, null, PowerState.Disconnected, true, r?.Web == true ? "Wi-Fi · anlık" : "Wi-Fi");
        }
    }

    void OnPhoneReported(PhoneReport r)
    {
        if (!_settings.Phones.TryGetValue(r.Id, out var name) || name != r.Name)
        {
            // Uygulama yeniden kurulunca telefon yeni bir kimlikle gelebilir: aynı adlı eski kaydı bununla değiştir,
            // yoksa aynı telefon listede iki kez görünür.
            if (name == null)
                foreach (var old in _settings.Phones.Where(p => p.Key != r.Id && string.Equals(p.Value, r.Name, StringComparison.CurrentCultureIgnoreCase)).Select(p => p.Key).ToList())
                {
                    _settings.Phones.Remove(old);
                    _phoneServer.Forget(old);
                }
            _settings.Phones[r.Id] = r.Name;
            _settings.Save();
        }
        _pairWindow?.Reload();
        // Bildirimler hemen çıksın: kısa gecikmeyle yenile (art arda raporlar tek yenilemede birleşir)
        _deviceChangeDebounce.Stop();
        _deviceChangeDebounce.Start();
    }

    void ShowPairWindow()
    {
        _popup.HidePopup();
        // İlk kullanımda sunucuyu aç ve anahtarı kalıcı yap
        if (!_settings.PhoneServerEnabled) _settings.PhoneServerEnabled = true;
        _settings.Save();
        if (!_phoneServer.IsRunning) _phoneServer.Start();
        if (_phoneServer.Error != null)
        {
            MessageBox.Show(_phoneServer.Error, "Şarj Durumu", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_pairWindow != null) { _pairWindow.Activate(); return; }
        _pairWindow = new PhonePairWindow(
            url: () => _phoneServer.IsRunning && PhoneServer.LocalAddresses().FirstOrDefault() is System.Net.IPAddress ip ? _phoneServer.PairUrl(ip) : null,
            phones: PhoneList,
            reset: () =>
            {
                _settings.PhoneToken = Settings.NewToken();
                _settings.Phones.Clear();
                _settings.RemovedPhones.Clear();
                _settings.Save();
                _phoneServer.SetBlocked(Array.Empty<string>());
                _phoneServer.ForgetAll();
                _ = RefreshAsync();
            },
            remove: RemovePhone);
        _pairWindow.Closed += (_, _) => _pairWindow = null;
        _pairWindow.Show();
        _pairWindow.Activate();
    }

    IReadOnlyList<(string Id, string Name, string Status)> PhoneList()
    {
        var reports = _phoneServer.Reports.ToDictionary(r => r.Id);
        var now = DateTime.Now;
        return _settings.Phones.Select(p =>
        {
            reports.TryGetValue(p.Key, out var r);
            string status = r == null ? "Henüz rapor gelmedi (telefon aynı Wi-Fi'de mi?)"
                : !r.IsOnline(now) ? $"Bağlı değil · son %{r.Level}, {DeviceViewModel.Relative(r.Time)}"
                : $"%{r.Level}{(r.Full ? " · tam dolu" : r.Charging ? " · şarj oluyor" : "")} · {DeviceViewModel.Relative(r.Time)}";
            return (p.Key, r?.Name ?? p.Value, status);
        }).ToList();
    }

    void RemovePhone(string id)
    {
        _settings.Phones.Remove(id);
        _settings.HiddenDevices.Remove("phone:" + id);
        if (!_settings.RemovedPhones.Contains(id)) _settings.RemovedPhones.Add(id);
        _settings.Save();
        _phoneServer.Block(id);
        _manager.Forget("phone:" + id);
        _ = RefreshAsync();
    }

    // ---------- Ayarlar: cihaz gizle / sil ----------

    /// <summary>Gizlenen cihazlar hiç görünmez; silinen cihaz bağlantısı kesilip yeniden bağlanınca geri gelir.</summary>
    bool IsVisible(DeviceStatus d)
    {
        if (_settings.HiddenDevices.ContainsKey(d.Id)) return false;
        if (!_settings.DeletedDevices.Contains(d.Id)) return true;
        if (!d.IsActive) { _deletedSeenInactive.Add(d.Id); return false; }
        if (!_deletedSeenInactive.Remove(d.Id)) return false;
        _settings.DeletedDevices.Remove(d.Id);
        _settings.Save();
        return true;
    }

    void ShowSettingsWindow()
    {
        _popup.HidePopup();
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(DeviceSettings, SetHidden, DeleteDevice, ShowPairWindow);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    IReadOnlyList<DeviceSetting> DeviceSettings()
    {
        var list = new List<DeviceSetting>();
        var seen = new HashSet<string>();
        foreach (var d in _manager.All)
        {
            if (_settings.DeletedDevices.Contains(d.Id) && !_settings.HiddenDevices.ContainsKey(d.Id)) continue;
            seen.Add(d.Id);
            bool phone = d.Id.StartsWith("phone:");
            string status = d.State == PowerState.Disconnected
                ? (d.Level is int l ? $"bağlı değil · son %{l}" : "bağlı değil")
                : Describe(d);
            list.Add(new DeviceSetting(d.Id, d.Name, status, d.Source, _settings.HiddenDevices.ContainsKey(d.Id),
                CanDelete: true,
                DeleteHint: phone ? "Telefonun eşleşmesini kaldır"
                    : d.IsActive ? "Listeden kaldırır ve son bilinen değeri unutur; cihaz kapanıp yeniden bağlandığında tekrar görünür."
                    : "Listeden kaldırır ve son bilinen değeri unutur; cihaz yeniden bağlandığında tekrar görünür.",
                IsPhone: phone));
        }
        // Şu an görülmeyen gizli cihazlar (ör. alıcısı çıkarılmış): yine de geri açılabilsin
        foreach (var (id, name) in _settings.HiddenDevices)
            if (seen.Add(id))
                list.Add(new DeviceSetting(id, name, "şu an görülmüyor", "", true, CanDelete: false, DeleteHint: "", IsPhone: id.StartsWith("phone:")));
        return list;
    }

    void SetHidden(DeviceSetting d, bool hidden)
    {
        if (hidden) _settings.HiddenDevices[d.Id] = d.Name;
        else _settings.HiddenDevices.Remove(d.Id);
        _settings.Save();
        ApplyFilter();
    }

    void DeleteDevice(DeviceSetting d)
    {
        if (d.IsPhone) { RemovePhone(d.Id["phone:".Length..]); return; }
        _settings.HiddenDevices.Remove(d.Id);
        if (!_settings.DeletedDevices.Contains(d.Id)) _settings.DeletedDevices.Add(d.Id);
        _settings.Save();
        _deletedSeenInactive.Remove(d.Id);
        _manager.Forget(d.Id);
        ApplyFilter();
    }

    /// <summary>Gizle/sil sonrası paneli ve simgeyi okuma beklemeden günceller.</summary>
    void ApplyFilter()
    {
        _manager.Reapply();
        var devices = _manager.Current;
        UpdateTray(devices);
        _toast.Refresh(devices);
        _popup.Update(devices, _manager.LastUpdated);
    }

    // ---------- Güncelleme ----------

    async Task CheckForUpdateAsync(bool manual)
    {
        try
        {
            var info = await UpdateChecker.CheckAsync();
            SetUpdate(info);
            if (info == null)
            {
                if (manual) _toast.ShowUpdate("Şarj Durumu güncel", $"Kullandığınız sürüm ({UpdateChecker.Current}) en son sürüm.", "✓");
                return;
            }
            var now = DateTime.Now;
            if (manual || info.Version != _notifiedVersion || now - _notifiedAt >= UpdateRemindInterval)
            {
                _notifiedVersion = info.Version;
                _notifiedAt = now;
                _toast.ShowUpdate("Şarj Durumu için güncelleme var",
                    $"Sürüm {info.Version} yayınlandı · güncellemek için tıklayın", $"v{info.Version}");
                if (_settings.Sound) System.Media.SystemSounds.Asterisk.Play();
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
            if (manual) _toast.ShowUpdate("Güncelleme denetlenemedi", "İnternet bağlantınızı kontrol edip tekrar deneyin.", "!");
        }
    }

    void SetUpdate(UpdateInfo? info)
    {
        _update = info;
        if (info != null)
        {
            if (!_iconBlink.IsEnabled) { _showingUpdateIcon = false; _iconBlink.Interval = BatteryIconTime; _iconBlink.Start(); }
        }
        else
        {
            _iconBlink.Stop();
            _showingUpdateIcon = false;
            ApplyIcon();
        }
        ApplyTooltip();
    }

    async Task InstallUpdateAsync()
    {
        if (_update is not UpdateInfo info || _installing) return;
        _installing = true;
        try
        {
            if (info.DownloadUrl == null) { UpdateChecker.OpenPage(info); return; }
            _toast.ShowUpdate("Güncelleme indiriliyor…", $"Sürüm {info.Version} indirilip kurulacak. Uygulama kısa süre kapanıp yeniden açılacak.", $"v{info.Version}");
            await UpdateChecker.DownloadAndInstallAsync(info);
            // Kurulum uygulamayı zaten kapatır; dosya kilidi kalmasın diye biz de çıkalım
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            _toast.ShowUpdate("Güncelleme indirilemedi", "İndirme sayfası açılıyor; setup'ı oradan indirebilirsiniz.", "!");
            try { UpdateChecker.OpenPage(info); } catch (Exception ex2) { App.Log(ex2); }
        }
        finally { _installing = false; }
    }

    void Notify(IReadOnlyList<DeviceStatus> devices)
    {
        var events = _notifier.Process(devices, DateTime.Now, initial: _firstRefresh)
            .Where(e => e.Category switch
            {
                NotifyCategory.Connection => _settings.NotifyConnection,
                NotifyCategory.Level => _settings.NotifyLevel,
                NotifyCategory.Charging => _settings.NotifyCharging,
                _ => true,
            })
            .ToList();
        if (events.Count == 0) return;

        _toast.ShowEvents(events);

        if (_settings.Sound)
        {
            if (events.Any(e => e.Important && e.Tone == ToastTone.Bad)) System.Media.SystemSounds.Exclamation.Play();
            else if (events.Any(e => e.Important)) System.Media.SystemSounds.Asterisk.Play();
        }

        // Windows güncel pil değerini bağlantıdan birkaç sn sonra yazar: kısa süre sonra tekrar oku
        if (events.Any(e => e.Live))
        {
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


    static string Truncate(string s) => s.Length <= 127 ? s : s[..124] + "…";

    public void Dispose()
    {
        _poll.Stop();
        _updateCheck.Stop();
        _iconBlink.Stop();
        _phoneServer.Dispose();
        _pairWindow?.Close();
        _settingsWindow?.Close();
        _tray.Visible = false;
        _tray.Dispose();
        _icon?.Dispose();
        _menuHost?.Close();
        _toast.Close();
        _popup.Close();
    }
}
