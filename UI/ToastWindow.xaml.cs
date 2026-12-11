using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SarjTray.Devices;

namespace SarjTray.UI;

/// <summary>
/// Cihaz bağlanınca, koptuğunda ya da pil/şarj durumu değişince görev çubuğu köşesinde
/// birkaç saniye görünen kompakt bildirim. Fare üzerindeyken kapanmaz; tıklanınca ana paneli açar.
/// </summary>
public partial class ToastWindow : Window
{
    static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);
    /// <summary>Pil azaldı / bitti gibi önemli bildirimler daha uzun kalır.</summary>
    static readonly TimeSpan ImportantDuration = TimeSpan.FromSeconds(9);

    public event EventHandler? Clicked;
    /// <summary>Güncelleme kartına tıklandı.</summary>
    public event EventHandler? UpdateClicked;

    readonly DispatcherTimer _hideTimer = new() { Interval = Duration };
    readonly List<DeviceEvent> _items = new();
    UpdateViewModel? _update;
    bool _closing;

    public ToastWindow()
    {
        InitializeComponent();
        _hideTimer.Tick += (_, _) => FadeOut();
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => { if (IsVisible) Restart(); };
        MouseLeftButtonUp += (_, e) =>
        {
            bool onUpdate = (e.OriginalSource as FrameworkElement)?.DataContext is UpdateViewModel
                         || (e.OriginalSource as FrameworkContentElement)?.DataContext is UpdateViewModel;
            HideNow();
            (onUpdate ? UpdateClicked : Clicked)?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>Güncelleme kartını gösterir (cihaz kartlarının üstünde).</summary>
    public void ShowUpdate(string title, string status, string badge)
    {
        bool wasVisible = IsVisible && !_closing;
        if (!wasVisible) _items.Clear();
        _update = new UpdateViewModel(title, status, badge);
        Present(wasVisible, important: true);
    }

    /// <summary>Bağlanma bildirimi gösterir (--toast-test için).</summary>
    public void ShowDevices(IEnumerable<DeviceStatus> devices) =>
        ShowEvents(devices.Select(d => new DeviceEvent(d, NotificationEngine.ConnectedStatus(d), NotificationEngine.ConnectedTone(d),
            NotifyCategory.Connection, 1, Live: true)));

    /// <summary>Bildirimleri gösterir (açıksa listeye ekler; aynı cihazın eski kartının yerini alır).</summary>
    public void ShowEvents(IEnumerable<DeviceEvent> events)
    {
        var list = events.ToList();
        if (list.Count == 0) return;

        bool wasVisible = IsVisible && !_closing;
        if (!wasVisible) { _items.Clear(); _update = null; }
        foreach (var e in list)
        {
            _items.RemoveAll(x => x.Device.Id == e.Device.Id);
            _items.Add(e);
        }
        Present(wasVisible, important: false);
    }

    void Present(bool wasVisible, bool important)
    {
        Render();

        // Süre: açık kartlardan biri önemliyse uzun
        var duration = important || _update != null || _items.Any(e => e.Important) ? ImportantDuration : Duration;
        if (_hideTimer.Interval != duration) _hideTimer.Interval = duration;

        _closing = false;
        BeginAnimation(OpacityProperty, null);
        if (!wasVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
            Place();
            Slide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }
        else
        {
            Opacity = 1;
            UpdateLayout();
            Place();
        }
        if (!IsMouseOver) Restart();
    }

    /// <summary>Açıkken gelen yeni okumalarla (ör. Windows pil değerini birkaç sn geç günceller) kartları tazeler.</summary>
    public void Refresh(IReadOnlyList<DeviceStatus> devices)
    {
        if (!IsVisible || _closing) return;
        bool changed = false;
        for (int i = 0; i < _items.Count; i++)
        {
            var e = _items[i];
            var now = devices.FirstOrDefault(d => d.Id == e.Device.Id);
            if (now == null || !now.IsActive || !e.Device.IsActive || now == e.Device) continue;
            _items[i] = e with { Device = now, Status = e.Live ? NotificationEngine.ConnectedStatus(now) : e.Status };
            changed = true;
        }
        if (changed) Render();
    }

    void Render()
    {
        var list = new List<object>();
        if (_update != null) list.Add(_update);
        list.AddRange(_items.Select(e => new DeviceViewModel(e.Device, e.Status, e.Tone)));
        List.ItemsSource = list;
    }

    void Restart()
    {
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    void FadeOut()
    {
        _hideTimer.Stop();
        _closing = true;
        var anim = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(250));
        anim.Completed += (_, _) => { if (_closing) HideNow(); };
        BeginAnimation(OpacityProperty, anim);
    }

    public void HideNow()
    {
        _hideTimer.Stop();
        _update = null;
        _closing = false;
        BeginAnimation(OpacityProperty, null);
        Hide();
    }

    /// <summary>Ana ekranda, görev çubuğu hangi kenardaysa o köşeye yerleştirir.</summary>
    void Place()
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
        var source = PresentationSource.FromVisual(this);
        double sx = source?.CompositionTarget.TransformFromDevice.M11 ?? 1;
        double sy = source?.CompositionTarget.TransformFromDevice.M22 ?? 1;

        var wa = screen.WorkingArea;
        var b = screen.Bounds;
        bool taskbarLeft = wa.Left > b.Left, taskbarTop = wa.Top > b.Top;
        Left = Math.Round(taskbarLeft ? wa.Left * sx : wa.Right * sx - ActualWidth);
        Top = Math.Round(taskbarTop ? wa.Top * sy : wa.Bottom * sy - ActualHeight);
    }

    /// <summary>Tasarım kontrolü için: örnek bağlanma bildirimlerini PNG'ye çizer (pencere açmadan).</summary>
    public static void SavePreview(string path)
    {
        var t = new ToastWindow();
        t._items.AddRange(new[]
        {
            new DeviceStatus("a", "SteelSeries Arctis Nova 5", DeviceKind.Headset, 79, PowerState.Discharging, true, "USB alıcı"),
            new DeviceStatus("b", "Xbox Wireless Controller", DeviceKind.Gamepad, 15, PowerState.Discharging, true, "Bluetooth"),
            new DeviceStatus("c", "Galaxy Buds2 Pro", DeviceKind.Headset, 54, PowerState.Charging, true, "Bluetooth"),
        }.Select(d => new DeviceEvent(d, NotificationEngine.ConnectedStatus(d),
            NotificationEngine.ConnectedTone(d), NotifyCategory.Connection, 1)));
        SaveImage(t, path);
    }

    /// <summary>Tasarım kontrolü için: pil/şarj olay bildirimi örneklerini PNG'ye çizer.</summary>
    public static void SaveAlertsPreview(string path)
    {
        var t = new ToastWindow();
        t._items.AddRange(new[]
        {
            new DeviceEvent(new DeviceStatus("a", "SteelSeries Arctis Nova 5", DeviceKind.Headset, 100, PowerState.Full, true, "USB alıcı"),
                "Tamamen şarj oldu · kabloyu çıkarabilirsiniz", ToastTone.Good, NotifyCategory.Charging, 5),
            new DeviceEvent(new DeviceStatus("b", "Razer DeathAdder V2 X HyperSpeed", DeviceKind.Mouse, 49, PowerState.Discharging, true, "HyperSpeed alıcı"),
                "Turuncu seviyeye düştü", ToastTone.Warn, NotifyCategory.Level, 3),
            new DeviceEvent(new DeviceStatus("c", "Xbox Wireless Controller", DeviceKind.Gamepad, 9, PowerState.Discharging, true, "Bluetooth"),
                "Pil kritik · hemen şarja takın", ToastTone.Bad, NotifyCategory.Level, 4),
            new DeviceEvent(new DeviceStatus("d", "Galaxy Buds2 Pro", DeviceKind.Headset, 62, PowerState.Disconnected, true, "Bluetooth"),
                "Bağlantı kesildi", ToastTone.Muted, NotifyCategory.Connection, 2),
        });
        SaveImage(t, path);
    }

    /// <summary>Tasarım kontrolü için: güncelleme bildirimi örneğini PNG'ye çizer.</summary>
    public static void SaveUpdatePreview(string path)
    {
        var t = new ToastWindow();
        t._update = new UpdateViewModel("Şarj Durumu için güncelleme var", "Sürüm 1.2.0 yayınlandı · güncellemek için tıklayın", "v1.2.0");
        t._items.Add(new DeviceEvent(new DeviceStatus("a", "SteelSeries Arctis Nova 5", DeviceKind.Headset, 79, PowerState.Discharging, true, "USB alıcı"),
            "Bağlandı", ToastTone.Neutral, NotifyCategory.Connection, 1));
        SaveImage(t, path);
    }

    static void SaveImage(ToastWindow t, string path)
    {
        t.Render();
        var root = (FrameworkElement)t.Content;
        t.Content = null;
        var host = new System.Windows.Controls.Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x5A, 0x7A)),
            Width = t.Width, Child = root,
        };
        System.Windows.Documents.TextElement.SetFontFamily(host, t.FontFamily);
        System.Windows.Documents.TextElement.SetForeground(host, t.Foreground);
        host.Resources.MergedDictionaries.Add(t.Resources);
        host.Measure(new Size(t.Width, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();

        const double scale = 2;
        var bmp = new RenderTargetBitmap((int)(host.ActualWidth * scale), (int)(host.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(host);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
        t.Close();
    }
}
