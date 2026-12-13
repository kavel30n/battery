using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace SarjTray.Phone;

/// <summary>"Telefon ekle" penceresi: telefon kamerasıyla okutulacak QR kod ve eşleşmiş telefonlar.</summary>
public sealed class PhonePairWindow : Window
{
    static readonly Brush Bg = Freeze(Color.FromRgb(0x1E, 0x1E, 0x21));
    static readonly Brush Muted = Freeze(Color.FromRgb(0x9A, 0x9A, 0xA2));
    static readonly Brush Card = Freeze(Color.FromRgb(0x26, 0x26, 0x2A));
    static readonly Brush Green = Freeze(Color.FromRgb(0x34, 0xC7, 0x59));

    readonly Func<string?> _url;
    readonly Func<IReadOnlyList<(string Id, string Name, string Status)>> _phones;
    readonly Action _reset;
    readonly Action<string> _remove;
    readonly Image _qr = new() { Width = 240, Height = 240, Stretch = Stretch.Uniform };
    readonly TextBlock _urlText = new() { Foreground = Muted, FontSize = 11.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    readonly StackPanel _list = new();

    static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public PhonePairWindow(Func<string?> url, Func<IReadOnlyList<(string Id, string Name, string Status)>> phones, Action reset, Action<string> remove)
    {
        _url = url;
        _phones = phones;
        _reset = reset;
        _remove = remove;

        Title = "Telefon ekle · Şarj Durumu";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg;
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock { Text = "Telefonunuzu ekleyin", FontSize = 19, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock
        {
            Text = "Telefonun kamerasıyla QR kodu okutun; uygulama kurmanız gerekmez. Telefon ilk açılışta bir kez güvenlik uyarısı gösterir: “Gelişmiş → siteye devam et” deyin. Pil, sayfa açık kaldıkça anlık gönderilir. Telefon bu bilgisayarla aynı Wi-Fi ağında olmalı (Android: Chrome, Edge, Samsung Internet).",
            Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 16),
        });

        var qrBox = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(14), HorizontalAlignment = HorizontalAlignment.Center, Child = _qr };
        root.Children.Add(qrBox);
        root.Children.Add(_urlText);

        root.Children.Add(new TextBlock { Text = "Eşleşmiş telefonlar", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 8) });
        root.Children.Add(_list);

        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        var resetBtn = MakeButton("Tüm eşleşmeleri sıfırla", false);
        resetBtn.ToolTip = "Yeni bir QR kod oluşturur; eşleşmiş tüm telefonlar yeniden eşleştirilmelidir.";
        resetBtn.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Tüm telefonların eşleşmesi kaldırılacak ve yeni bir QR kod oluşturulacak. Devam edilsin mi?",
                    "Şarj Durumu", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _reset();
            Reload();
        };
        var close = MakeButton("Kapat", true);
        close.Click += (_, _) => Close();
        DockPanel.SetDock(resetBtn, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(resetBtn);
        buttons.Children.Add(close);
        root.Children.Add(buttons);

        Content = root;
        Reload();
    }

    internal static Button MakeButton(string text, bool primary)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(14, 7, 14, 7), Cursor = System.Windows.Input.Cursors.Hand,
            Foreground = Brushes.White, Background = primary ? Green : Card, BorderThickness = new Thickness(0), FontSize = 13,
        };
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        border.AppendChild(cp);
        template.VisualTree = border;
        b.Template = template;
        return b;
    }

    /// <summary>QR kodu ve telefon listesini yeniden çizer (rapor gelince de çağrılır).</summary>
    public void Reload()
    {
        var url = _url();
        if (url == null)
        {
            _qr.Source = null;
            _urlText.Text = "Bu bilgisayar bir yerel ağa bağlı görünmüyor. Wi-Fi ya da kablolu ağa bağlanıp tekrar deneyin.";
        }
        else
        {
            _qr.Source = RenderQr(url);
            _urlText.Text = url.Split('?')[0];
        }

        _list.Children.Clear();
        var phones = _phones();
        if (phones.Count == 0)
            _list.Children.Add(new TextBlock { Text = "Henüz eşleşmiş telefon yok.", Foreground = Muted, FontSize = 13 });
        foreach (var (id, name, status) in phones)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var remove = MakeButton("Kaldır", false);
            remove.Padding = new Thickness(10, 4, 10, 4);
            remove.FontSize = 12;
            remove.Click += (_, _) => { _remove(id); Reload(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = status, FontSize = 12, Foreground = Muted });
            row.Children.Add(text);
            _list.Children.Add(new Border { Background = Card, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6), Child = row });
        }
    }

    static BitmapImage RenderQr(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10, new byte[] { 0x14, 0x14, 0x16 }, new byte[] { 0xFF, 0xFF, 0xFF }, drawQuietZones: false);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }
}
