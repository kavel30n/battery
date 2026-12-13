using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SarjTray.Devices;

namespace SarjTray.UI;

public partial class PopupWindow : Window
{
    public event EventHandler? RefreshRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? SettingsRequested;

    /// <summary>Tray ikonuna tıklayınca kapanıp hemen tekrar açılmasını önlemek için.</summary>
    public DateTime LastHidden { get; private set; }

    /// <summary>Test için: odak kaybında kapanma.</summary>
    public bool StayOpen { get; set; }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>Yenileme ikonu en az bu kadar döner (çok hızlı yenilemede de görülsün).</summary>
    static readonly TimeSpan MinSpin = TimeSpan.FromMilliseconds(700);

    readonly DispatcherTimer _ringTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    DateTime _nextRefresh;
    TimeSpan _interval = TimeSpan.FromSeconds(30);
    bool _busy;
    DateTime _spinUntil;
    bool _spinning;

    public PopupWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => { if (!StayOpen) HidePopup(); };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) HidePopup(); };
        _ringTimer.Tick += (_, _) => UpdateRing();
    }

    public void Update(IReadOnlyList<DeviceStatus> devices, DateTime updated)
    {
        var active = devices.Where(d => d.State != PowerState.Disconnected).Select(d => new DeviceViewModel(d)).ToList();
        var inactive = devices.Where(d => d.State == PowerState.Disconnected).Select(d => new DeviceViewModel(d)).ToList();
        ActiveList.ItemsSource = active;
        InactiveList.ItemsSource = inactive;
        InactiveHeader.Visibility = inactive.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = active.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatedText.Text = updated == default
            ? "Güncelleniyor…"
            : $"Son güncelleme {updated:HH:mm:ss}";
    }

    /// <summary>Bir sonraki otomatik yenilemenin zamanı (halka buna göre dolar).</summary>
    public void SetSchedule(DateTime next, TimeSpan interval)
    {
        _nextRefresh = next;
        _interval = interval;
    }

    public void SetBusy(bool busy)
    {
        _busy = busy;
        if (busy) _spinUntil = DateTime.Now + MinSpin;
        RefreshButton.IsEnabled = !busy;
        UpdateRing();
    }

    /// <summary>Halkayı çizer: geri sayımda dolar, yenilenirken yerini dönen ikona bırakır.</summary>
    void UpdateRing()
    {
        var now = DateTime.Now;
        bool spin = _busy || now < _spinUntil;

        if (spin != _spinning)
        {
            _spinning = spin;
            RingArc.Visibility = CountText.Visibility = spin ? Visibility.Collapsed : Visibility.Visible;
            RefreshIcon.Visibility = spin ? Visibility.Visible : Visibility.Collapsed;
            RefreshRotate.BeginAnimation(RotateTransform.AngleProperty, spin
                ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.8)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }
        if (spin) return;

        double remaining = Math.Max(0, (_nextRefresh - now).TotalSeconds);
        double fraction = _interval.TotalSeconds <= 0 ? 1 : 1 - remaining / _interval.TotalSeconds;
        RingArc.Data = Arc(Math.Clamp(fraction, 0, 1), 28, 2.5);

        // Fare üzerindeyken sayı yerine yenile ikonu: tıklanabildiği anlaşılsın
        bool hover = RefreshButton.IsMouseOver;
        CountText.Text = hover ? "" : Math.Ceiling(remaining).ToString("0");
        RefreshIcon.Visibility = hover ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.ToolTip = $"{Math.Ceiling(remaining):0} sn sonra yenilenecek · tıkla: şimdi yenile";
    }

    /// <summary>Saat 12 yönünden başlayıp saat yönünde ilerleyen yay.</summary>
    static Geometry Arc(double fraction, double size, double stroke)
    {
        double r = (size - stroke) / 2, c = size / 2;
        if (fraction >= 0.999) return new EllipseGeometry(new Point(c, c), r, r);
        if (fraction <= 0.001) return Geometry.Empty;

        double a = fraction * 2 * Math.PI;
        var start = new Point(c, c - r);
        var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        return g;
    }

    public void ShowPopup(bool autoStart)
    {
        AutoStartBox.IsChecked = autoStart;
        Opacity = 0;
        Show();
        UpdateLayout();
        PlaceNearTray();
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
        Activate();
        UpdateRing();
        _ringTimer.Start();

        Slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
    }

    public void HidePopup()
    {
        if (!IsVisible) return;
        LastHidden = DateTime.Now;
        _ringTimer.Stop();
        Hide();
    }

    /// <summary>Görev çubuğu hangi kenardaysa o köşeye, çalışma alanının içine yerleştirir.</summary>
    void PlaceNearTray()
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursor);
        var source = PresentationSource.FromVisual(this);
        double sx = source?.CompositionTarget.TransformFromDevice.M11 ?? 1;
        double sy = source?.CompositionTarget.TransformFromDevice.M22 ?? 1;

        var wa = screen.WorkingArea;
        var b = screen.Bounds;
        double left = wa.Left * sx, top = wa.Top * sy, right = wa.Right * sx, bottom = wa.Bottom * sy;
        double w = ActualWidth, h = ActualHeight;

        bool taskbarLeft = wa.Left > b.Left, taskbarTop = wa.Top > b.Top;
        // Tam piksele yuvarla: yarım piksel konum yazıları bulanıklaştırır
        Left = Math.Round(taskbarLeft ? left : right - w);
        Top = Math.Round(taskbarTop ? top : bottom - h);
    }

    void Refresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);

    void Exit_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);

    void Settings_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);

    void AutoStart_Click(object sender, RoutedEventArgs e) => AutoStart.Set(AutoStartBox.IsChecked == true);
}
