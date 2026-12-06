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
/// Cihaz bağlanınca görev çubuğu köşesinde birkaç saniye görünen kompakt bildirim.
/// Fare üzerindeyken kapanmaz; tıklanınca ana paneli açar.
/// </summary>
public partial class ToastWindow : Window
{
    static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);

    public event EventHandler? Clicked;

    readonly DispatcherTimer _hideTimer = new() { Interval = Duration };
    readonly List<DeviceStatus> _items = new();
    bool _closing;

    public ToastWindow()
    {
        InitializeComponent();
        _hideTimer.Tick += (_, _) => FadeOut();
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => { if (IsVisible) Restart(); };
        MouseLeftButtonUp += (_, _) => { HideNow(); Clicked?.Invoke(this, EventArgs.Empty); };
    }

    public static string StatusFor(DeviceStatus d) => d.State switch
    {
        PowerState.Charging => "Bağlandı · şarj oluyor",
        PowerState.Full => "Bağlandı · tam dolu",
        _ when d.Level <= DeviceViewModel.LowThreshold => "Bağlandı · pil azaldı",
        _ => "Bağlandı",
    };

    /// <summary>Yeni bağlanan cihazları gösterir (açıksa listeye ekler).</summary>
    public void ShowDevices(IEnumerable<DeviceStatus> devices)
    {
        bool wasVisible = IsVisible && !_closing;
        if (!wasVisible) _items.Clear();
        foreach (var d in devices)
        {
            _items.RemoveAll(x => x.Id == d.Id);
            _items.Add(d);
        }
        Render();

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
            var now = devices.FirstOrDefault(d => d.Id == _items[i].Id);
            if (now != null && now.IsActive && now != _items[i]) { _items[i] = now; changed = true; }
        }
        if (changed) Render();
    }

    void Render() => List.ItemsSource = _items.Select(d => new DeviceViewModel(d, StatusFor(d))).ToList();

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

    /// <summary>Tasarım kontrolü için: örnek bildirimleri PNG'ye çizer (pencere açmadan).</summary>
    public static void SavePreview(string path)
    {
        var t = new ToastWindow();
        t._items.AddRange(new[]
        {
            new DeviceStatus("a", "SteelSeries Arctis Nova 5", DeviceKind.Headset, 79, PowerState.Discharging, true, "USB alıcı"),
            new DeviceStatus("b", "Xbox Wireless Controller", DeviceKind.Gamepad, 15, PowerState.Discharging, true, "Bluetooth"),
            new DeviceStatus("c", "Galaxy Buds2 Pro", DeviceKind.Headset, 54, PowerState.Charging, true, "Bluetooth"),
        });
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
