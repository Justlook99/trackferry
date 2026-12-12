using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TrackFerry.Desktop.Services;
using Windows.Graphics;
using WinRT.Interop;

namespace TrackFerry.Desktop.SystemIntegration;

/// <summary>
/// 托盘右键菜单：自绘的小窗口，跟主题走——顶部是正在放的歌和播放键，下面是带图标、快捷键提示和勾选状态的菜单项。
/// 点菜单外面、按 Esc 都会收起。
/// </summary>
public sealed class TrayMenuWindow : Window
{
    public sealed record Item(string Glyph, string Label, string? Hint, bool Checked, Action Invoke);

    private const double MenuWidth = 268;
    private const double HeaderHeight = 64;
    private const double TransportHeight = 46;
    private const double ItemHeight = 34;
    private const double SeparatorHeight = 9;
    private const double PadY = 6;

    private readonly AppServices _services = AppServices.Instance;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private bool _shown;

    public TrayMenuWindow()
    {
        Title = "TrackFerry";
        ExtendsContentIntoTitleBar = true;
        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));
        _appWindow.IsShownInSwitchers = false;
        if (_appWindow.Presenter is OverlappedPresenter op)
        {
            op.SetBorderAndTitleBar(true, false);
            op.IsResizable = false;
            op.IsMinimizable = false;
            op.IsMaximizable = false;
            op.IsAlwaysOnTop = true;
        }
        // 圆角、细边框交给系统画，和 Windows 11 的菜单一致
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(_hwnd, 33, ref round, sizeof(int));
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && _shown) Hide();
        };
    }

    /// <summary>在鼠标位置弹出（贴着任务栏往上展开），内容每次按当前状态重建。</summary>
    public void ShowAt(int cursorX, int cursorY, IReadOnlyList<Item?> items)
    {
        var p = _services.ThemeManager.CurrentPalette;
        var root = new Grid
        {
            RequestedTheme = p.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Background = new SolidColorBrush(p.SheetSolid with { A = 255 }), // 菜单不透明：半透明底在系统深色下会把字吞掉
            Padding = new Thickness(6, PadY, 6, PadY)
        };
        root.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Escape) Hide();
        };
        var stack = new StackPanel();
        root.Children.Add(stack);
        stack.Children.Add(BuildHeader(p));
        stack.Children.Add(BuildTransport(p));
        stack.Children.Add(Separator(p));

        double height = PadY * 2 + HeaderHeight + TransportHeight + SeparatorHeight;
        foreach (var item in items)
        {
            if (item is null)
            {
                stack.Children.Add(Separator(p));
                height += SeparatorHeight;
                continue;
            }
            stack.Children.Add(BuildItem(item, p));
            height += ItemHeight;
        }
        Content = root;
        try { SystemBackdrop = null; } catch { }

        var scale = Math.Max(1.0, Win32Interop.GetDpiForWindow(_hwnd) / 96.0);
        var w = (int)Math.Ceiling(MenuWidth * scale);
        var h = (int)Math.Ceiling((height + 2) * scale);
        var area = DisplayArea.GetFromPoint(new PointInt32(cursorX, cursorY), DisplayAreaFallback.Nearest).WorkArea;
        // 默认在鼠标左上方展开（任务栏在底部时最自然），放不下再翻到另一侧
        var x = cursorX - w;
        if (x < area.X) x = cursorX;
        var y = cursorY - h;
        if (y < area.Y) y = cursorY;
        x = Math.Clamp(x, area.X, Math.Max(area.X, area.X + area.Width - w));
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Y + area.Height - h));
        _appWindow.MoveAndResize(new RectInt32(x, y, w, h));
        _appWindow.Show(true);
        Activate();
        Win32Interop.SetForegroundWindow(_hwnd);
        _shown = true;
    }

    public void Hide()
    {
        _shown = false;
        _appWindow.Hide();
    }

    private FrameworkElement BuildHeader(Design.TrackFerryPalette p)
    {
        var store = _services.PlaybackStore;
        var t = store.CurrentTrack;
        var g = new Grid { Height = HeaderHeight, ColumnSpacing = 12, Padding = new Thickness(8, 8, 8, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cover = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(p.Elevated),
            Child = t is null
                ? new Image { Source = BrandAssets.AppTile(), Stretch = Stretch.UniformToFill }
                : new Image { Source = BrandAssets.CoverFor(t.CoverUri, t.AlbumTitle ?? t.Title), Stretch = Stretch.UniformToFill }
        };
        g.Children.Add(cover);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        info.Children.Add(new TextBlock
        {
            Text = t?.Title ?? "TrackFerry",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(p.Ink),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var output = store.ActiveOutputTarget;
        var sub = t is null ? "还没有在放的歌" : t.ArtistName;
        if (t is not null && output.Kind != CoreBridge.Models.OutputTargetKind.LocalDesktop) sub += $" · {output.Name}";
        info.Children.Add(new TextBlock
        {
            Text = sub,
            FontSize = 12,
            Foreground = new SolidColorBrush(p.Ink3),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(info, 1);
        g.Children.Add(info);
        return g;
    }

    private FrameworkElement BuildTransport(Design.TrackFerryPalette p)
    {
        var store = _services.PlaybackStore;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 14,
            Height = TransportHeight,
            Padding = new Thickness(0, 2, 0, 6)
        };
        row.Children.Add(RoundButton(p, new FontIcon { Glyph = "", FontSize = 14, Foreground = new SolidColorBrush(p.Ink) }, false, "上一首  Ctrl+Alt+←", () => _ = store.PreviousAsync()));
        row.Children.Add(RoundButton(p, new Controls.PlayGlyph { IsPlaying = store.IsPlaying, Size = 12, Foreground = new SolidColorBrush(OnStone(p)) }, true,
            store.IsPlaying ? "暂停  Ctrl+Alt+空格" : "播放  Ctrl+Alt+空格", () => _ = store.TogglePlayPauseAsync()));
        row.Children.Add(RoundButton(p, new FontIcon { Glyph = "", FontSize = 14, Foreground = new SolidColorBrush(p.Ink) }, false, "下一首  Ctrl+Alt+→", () => _ = store.NextAsync()));
        return row;
    }

    private static global::Windows.UI.Color OnStone(Design.TrackFerryPalette p) => p.IsDark ? p.Bg : Microsoft.UI.Colors.White;

    private Border RoundButton(Design.TrackFerryPalette p, UIElement glyph, bool primary, string tip, Action click)
    {
        var idle = primary ? new SolidColorBrush(p.Stone) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hover = primary
            ? new SolidColorBrush(p.Stone) { Opacity = 0.86 }
            : new SolidColorBrush(global::Windows.UI.Color.FromArgb(p.IsDark ? (byte)30 : (byte)16, p.Ink.R, p.Ink.G, p.Ink.B));
        var b = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = idle,
            Child = glyph
        };
        if (glyph is FrameworkElement fe)
        {
            fe.HorizontalAlignment = HorizontalAlignment.Center;
            fe.VerticalAlignment = VerticalAlignment.Center;
        }
        ToolTipService.SetToolTip(b, tip);
        b.PointerEntered += (_, _) => b.Background = hover;
        b.PointerExited += (_, _) => b.Background = idle;
        // 切歌、暂停后菜单不收起，方便连按
        b.Tapped += (_, _) =>
        {
            click();
            _ = RefreshTransportSoonAsync(b, p, primary);
        };
        return b;
    }

    private async Task RefreshTransportSoonAsync(Border b, Design.TrackFerryPalette p, bool primary)
    {
        await Task.Delay(250);
        if (!_shown || Content is not Grid { Children: [StackPanel stack] }) return;
        stack.Children[0] = BuildHeader(p);
        if (primary && b.Child is Controls.PlayGlyph g) g.IsPlaying = _services.PlaybackStore.IsPlaying;
    }

    private FrameworkElement BuildItem(Item item, Design.TrackFerryPalette p)
    {
        var hover = new SolidColorBrush(global::Windows.UI.Color.FromArgb(p.IsDark ? (byte)26 : (byte)14, p.Ink.R, p.Ink.G, p.Ink.B));
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var g = new Grid
        {
            Height = ItemHeight,
            Padding = new Thickness(10, 0, 10, 0),
            ColumnSpacing = 12,
            CornerRadius = new CornerRadius(6),
            Background = clear
        };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new FontIcon
        {
            Glyph = item.Glyph,
            FontSize = 14,
            Foreground = new SolidColorBrush(item.Checked ? p.Stone : p.Ink2),
            VerticalAlignment = VerticalAlignment.Center
        });
        var label = new TextBlock
        {
            Text = item.Label,
            FontSize = 13,
            Foreground = new SolidColorBrush(p.Ink),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(label, 1);
        g.Children.Add(label);
        FrameworkElement? right = item.Checked
            ? new FontIcon { Glyph = "", FontSize = 12, Foreground = new SolidColorBrush(p.Stone) }
            : item.Hint is { Length: > 0 } hint
                ? new TextBlock { Text = hint, FontSize = 11.5, Foreground = new SolidColorBrush(p.Ink3) }
                : null;
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
        }
        g.PointerEntered += (_, _) => g.Background = hover;
        g.PointerExited += (_, _) => g.Background = clear;
        g.Tapped += (_, _) =>
        {
            Hide();
            item.Invoke();
        };
        return g;
    }

    private static FrameworkElement Separator(Design.TrackFerryPalette p) => new Border
    {
        Height = 1,
        Margin = new Thickness(8, 4, 8, 4),
        Background = new SolidColorBrush(p.Line)
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
