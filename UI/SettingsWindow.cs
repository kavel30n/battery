using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SarjTray.Phone;

namespace SarjTray.UI;

/// <summary>Ayarlar listesindeki bir cihaz satırı.</summary>
/// <param name="CanDelete">Silme düğmesi gösterilsin mi.</param>
/// <param name="DeleteHint">Silmenin ne yapacağını anlatan ipucu.</param>
public sealed record DeviceSetting(string Id, string Name, string Status, string Source, bool Hidden, bool CanDelete, string DeleteHint, bool IsPhone);

/// <summary>Ayarlar penceresi: cihazları gizle / göster / sil.</summary>
public sealed class SettingsWindow : Window
{
    static readonly Brush Bg = Freeze(Color.FromRgb(0x1E, 0x1E, 0x21));
    static readonly Brush Muted = Freeze(Color.FromRgb(0x9A, 0x9A, 0xA2));
    static readonly Brush Dim = Freeze(Color.FromRgb(0x6E, 0x6E, 0x76));
    static readonly Brush Card = Freeze(Color.FromRgb(0x26, 0x26, 0x2A));
    static readonly Brush HiddenCard = Freeze(Color.FromRgb(0x21, 0x21, 0x24));
    static readonly Brush Danger = Freeze(Color.FromRgb(0x5A, 0x26, 0x2A));
    static readonly Brush ButtonBg = Freeze(Color.FromRgb(0x36, 0x36, 0x3C));

    readonly Func<IReadOnlyList<DeviceSetting>> _devices;
    readonly Action<DeviceSetting, bool> _setHidden;
    readonly Action<DeviceSetting> _delete;
    readonly StackPanel _list = new();

    static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public SettingsWindow(Func<IReadOnlyList<DeviceSetting>> devices, Action<DeviceSetting, bool> setHidden, Action<DeviceSetting> delete, Action addPhone)
    {
        _devices = devices;
        _setHidden = setHidden;
        _delete = delete;

        Title = "Ayarlar · Şarj Durumu";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg;
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var root = new DockPanel { Margin = new Thickness(22) };

        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "Cihazlar", FontSize = 19, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = "Gizlenen cihaz panelde, tray simgesinde ve bildirimlerde görünmez; buradan yeniden gösterebilirsiniz. " +
                   "Silinen cihazın son bilinen pil değeri unutulur; telefonların eşleşmesi kaldırılır.",
            Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 16),
        });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        var add = PhonePairWindow.MakeButton("Telefon ekle (QR kod)…", false);
        add.Click += (_, _) => addPhone();
        var close = PhonePairWindow.MakeButton("Kapat", true);
        close.Click += (_, _) => Close();
        DockPanel.SetDock(add, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(add);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        root.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        Content = root;
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Reload();
    }

    /// <summary>Listeyi yeniden çizer (her yenilemede de çağrılır).</summary>
    public void Reload()
    {
        _list.Children.Clear();
        var devices = _devices();
        if (devices.Count == 0)
            _list.Children.Add(new TextBlock { Text = "Henüz görülen cihaz yok.", Foreground = Muted, FontSize = 13 });

        foreach (var d in devices)
        {
            var row = new DockPanel();

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var hide = Small(d.Hidden ? "Göster" : "Gizle", ButtonBg);
            hide.ToolTip = d.Hidden ? "Cihazı panelde ve bildirimlerde yeniden göster" : "Panelde, tray simgesinde ve bildirimlerde gösterme";
            hide.Click += (_, _) => { _setHidden(d, !d.Hidden); Reload(); };
            actions.Children.Add(hide);
            if (d.CanDelete)
            {
                var del = Small("Sil", Danger);
                del.Margin = new Thickness(6, 0, 0, 0);
                del.ToolTip = d.DeleteHint;
                del.Click += (_, _) =>
                {
                    string q = d.IsPhone
                        ? $"“{d.Name}” silinsin mi?\n\nTelefonun eşleşmesi kaldırılır; yeniden eklemek için QR kodu tekrar okutmanız gerekir."
                        : $"“{d.Name}” listeden silinsin mi?\n\n{d.DeleteHint}";
                    if (MessageBox.Show(this, q, "Şarj Durumu", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    _delete(d);
                    Reload();
                };
                actions.Children.Add(del);
            }
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            text.Children.Add(new TextBlock
            {
                Text = d.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = d.Hidden ? Muted : Brushes.White,
            });
            text.Children.Add(new TextBlock
            {
                Text = (d.Hidden ? "Gizli · " : "") + d.Status + (d.Source.Length > 0 ? " · " + d.Source : ""),
                FontSize = 12, Foreground = d.Hidden ? Dim : Muted, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(text);

            _list.Children.Add(new Border
            {
                Background = d.Hidden ? HiddenCard : Card, CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6), Child = row,
            });
        }
    }

    static Button Small(string text, Brush bg)
    {
        var b = PhonePairWindow.MakeButton(text, false);
        b.Background = bg;
        b.Padding = new Thickness(11, 4, 11, 4);
        b.FontSize = 12;
        return b;
    }
}
