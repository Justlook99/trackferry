using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TrackFerry.CoreBridge.Models;
using TrackFerry.Desktop.Design;
using TrackFerry.Desktop.Services;
using Windows.Foundation;
using Windows.UI;

namespace TrackFerry.Desktop.Controls;

/// <summary>
/// 1:1 复刻 Web 原版经典 .swim 渡口小鱼播放条：
/// - 轨道：青绿 (--teal) → 暖桃 (--peach) 经典双色渐变
/// - 游鱼：品牌原厂 Assets/brand/fish.png（54px 常态，拖动放大至 68px，播放时柔和游动）
/// - 交互：拖动仅更新本地预览不弹回，悬停/拖动显示精准时间气泡
/// </summary>
public sealed class FishProgressBar : UserControl
{
    private readonly global::Windows.UI.ViewManagement.UISettings _ui = new();
    private readonly Grid _root;
    private readonly Canvas _trackCanvas;
    private readonly Rectangle _bgTrack;
    private readonly Rectangle _bufferedTrack;
    private readonly Rectangle _playedTrack;
    private readonly Rectangle _shimmer;
    private readonly Image _fishImage;
    private readonly CompositeTransform _fishTransform;
    private readonly Border _hoverTooltip;
    private readonly TextBlock _hoverTimeText;

    private double _positionSeconds;
    private double _bufferedSeconds;
    private double _durationSeconds = 1.0;
    private bool _isCompact;
    private bool _isDragging;
    private bool _isHovered;
    private double _dragPreviewSeconds;
    private ThemePreset _themePreset = ThemePreset.Night;
    private double _swimPhase;
    private bool _isWaiting;
    private double _shimmerPhase;
    private long _lastUpdate;
    public bool MotionEnabled { get; set; } = true;

    public event EventHandler<double>? ScrubStarted;
    public event EventHandler<double>? ScrubChanged;
    public event EventHandler<double>? SeekCommitted;

    public FishProgressBar()
    {
        Height = 44;
        IsTabStop = true;

        _root = new Grid { Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)) };
        _trackCanvas = new Canvas { VerticalAlignment = VerticalAlignment.Center, Height = 44 };

        _bgTrack = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2 };
        _bufferedTrack = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2 };
        _playedTrack = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2 };
        // 对齐 Web .swim-shimmer：换歌、缓冲时一道光沿轨道扫过
        _shimmer = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Visibility = Visibility.Collapsed, IsHitTestVisible = false };

        _fishTransform = new CompositeTransform { CenterX = 28, CenterY = 20 };
        _fishImage = new Image
        {
            Source = BrandAssets.Load("brand/fish.png"),
            Width = 54,
            Height = 38,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
            RenderTransform = _fishTransform,
        };

        _hoverTimeText = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        _hoverTooltip = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3, 8, 3),
            Visibility = Visibility.Collapsed,
            Child = _hoverTimeText,
            IsHitTestVisible = false,
        };

        _trackCanvas.Children.Add(_bgTrack);
        _trackCanvas.Children.Add(_bufferedTrack);
        _trackCanvas.Children.Add(_playedTrack);
        _trackCanvas.Children.Add(_shimmer);
        _trackCanvas.Children.Add(_fishImage);
        _trackCanvas.Children.Add(_hoverTooltip);

        _root.Children.Add(_trackCanvas);
        Content = _root;

        ApplyThemeColors();

        SizeChanged += (_, _) => RedrawGeometry();
        PointerEntered += OnPointerEnteredBar;
        PointerExited += OnPointerExitedBar;
        PointerPressed += OnPointerPressedBar;
        PointerMoved += OnPointerMovedBar;
        PointerReleased += OnPointerReleasedBar;
        PointerCaptureLost += OnPointerCaptureLostBar;
    }

    public bool IsCompact
    {
        get => _isCompact;
        set
        {
            _isCompact = value;
            Height = value ? 14 : 44;
            _trackCanvas.Height = Height;
            _bgTrack.Height = value ? 3 : 4;
            _bufferedTrack.Height = value ? 3 : 4;
            _playedTrack.Height = value ? 3 : 4;
            _fishImage.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            RedrawGeometry();
        }
    }

    public ThemePreset ThemePreset
    {
        get => _themePreset;
        set
        {
            _themePreset = value;
            ApplyThemeColors();
        }
    }

    /// <summary>正在换歌或缓冲：轨道上扫光，鱼摆得快一点（对齐 Web 的 searching）。</summary>
    public bool IsWaiting
    {
        get => _isWaiting;
        set
        {
            if (_isWaiting == value) return;
            _isWaiting = value;
            if (value) _shimmerPhase = 0;
        }
    }

    public void UpdateProgress(double positionSeconds, double bufferedSeconds, double durationSeconds, bool isPlaying)
    {
        _durationSeconds = Math.Max(0.1, durationSeconds);
        _bufferedSeconds = Math.Clamp(bufferedSeconds, 0, _durationSeconds);
        if (!_isDragging)
        {
            _positionSeconds = Math.Clamp(positionSeconds, 0, _durationSeconds);
        }

        var stamp = System.Diagnostics.Stopwatch.GetTimestamp();
        var seconds = Math.Min(0.1, System.Diagnostics.Stopwatch.GetElapsedTime(_lastUpdate, stamp).TotalSeconds);
        _lastUpdate = stamp;
        var animate = MotionEnabled && _ui.AnimationsEnabled;
        _shimmer.Visibility = _isWaiting && animate ? Visibility.Visible : Visibility.Collapsed;
        if (_isWaiting && animate)
        {
            _shimmerPhase = (_shimmerPhase + seconds * 1.5) % 1.4;
            _swimPhase += seconds * 12;
            _fishTransform.Rotation = Math.Sin(_swimPhase) * 7;
            _fishTransform.TranslateY = Math.Sin(_swimPhase * 1.4) * 2;
        }
        else if (isPlaying && animate)
        {
            _swimPhase += seconds * 5;
            _fishTransform.Rotation = Math.Sin(_swimPhase) * 4.2;
            _fishTransform.TranslateY = Math.Sin(_swimPhase * 1.4) * 1.4;
        }
        else
        {
            _fishTransform.Rotation = 0;
            _fishTransform.TranslateY = 0;
        }

        var targetScale = !animate ? 1 : _isDragging ? 1.12 : _isHovered ? 1.04 : 1;
        _fishTransform.ScaleX = targetScale;
        _fishTransform.ScaleY = targetScale;

        RedrawGeometry();
    }

    private void ApplyThemeColors()
    {
        var p = DesignTokens.ForPreset(_themePreset);
        _bgTrack.Fill = new SolidColorBrush(Color.FromArgb(42, p.Ink.R, p.Ink.G, p.Ink.B));
        _bufferedTrack.Fill = new SolidColorBrush(Color.FromArgb(78, p.Ink.R, p.Ink.G, p.Ink.B));

        // 1:1 复刻 Web .swim i: linear-gradient(90deg, var(--teal), var(--peach))
        var teal = p.IsDark ? Color.FromArgb(255, 86, 188, 198) : Color.FromArgb(255, 47, 127, 138);
        var peach = p.IsDark ? Color.FromArgb(255, 255, 190, 158) : Color.FromArgb(255, 224, 146, 112);
        var grad = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };
        grad.GradientStops.Add(new GradientStop { Color = teal, Offset = 0.0 });
        grad.GradientStops.Add(new GradientStop { Color = peach, Offset = 1.0 });
        _playedTrack.Fill = grad;

        var glow = Color.FromArgb(p.IsDark ? (byte)150 : (byte)170, 255, 255, 255);
        var shine = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        shine.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.0 });
        shine.GradientStops.Add(new GradientStop { Color = glow, Offset = 0.5 });
        shine.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 1.0 });
        _shimmer.Fill = shine;

        _hoverTooltip.Background = new SolidColorBrush(p.Elevated);
        _hoverTooltip.BorderBrush = new SolidColorBrush(p.Line);
        _hoverTooltip.BorderThickness = new Thickness(1);
        _hoverTimeText.Foreground = new SolidColorBrush(p.Ink);
    }

    private void RedrawGeometry()
    {
        var w = _trackCanvas.ActualWidth;
        var h = _trackCanvas.ActualHeight;
        if (w <= 4 || h <= 4) return;

        var scale = XamlRoot?.RasterizationScale ?? 1;
        double Snap(double value) => Math.Round(value * scale) / scale;
        var barH = Snap(_isCompact ? 3.0 : (_isDragging || _isHovered ? 5.5 : 4.0));
        _bgTrack.Height = barH;
        _bgTrack.RadiusX = barH / 2;
        _bgTrack.RadiusY = barH / 2;
        _bufferedTrack.Height = barH;
        _bufferedTrack.RadiusX = barH / 2;
        _bufferedTrack.RadiusY = barH / 2;
        _playedTrack.Height = barH;
        _playedTrack.RadiusX = barH / 2;
        _playedTrack.RadiusY = barH / 2;

        var trackY = Snap((h - barH) * 0.5);
        var activePos = _isDragging ? _dragPreviewSeconds : _positionSeconds;
        var ratio = Math.Clamp(activePos / _durationSeconds, 0.0, 1.0);
        var bufRatio = Math.Clamp(_bufferedSeconds / _durationSeconds, 0.0, 1.0);

        _bgTrack.Width = w;
        Canvas.SetLeft(_bgTrack, 0);
        Canvas.SetTop(_bgTrack, trackY);

        _bufferedTrack.Width = Snap(w * bufRatio);
        Canvas.SetLeft(_bufferedTrack, 0);
        Canvas.SetTop(_bufferedTrack, trackY);

        var playedW = Snap(w * ratio);
        _playedTrack.Width = playedW;
        Canvas.SetLeft(_playedTrack, 0);
        Canvas.SetTop(_playedTrack, trackY);

        if (_isWaiting)
        {
            _shimmer.Width = Math.Max(24, w * 0.28);
            _shimmer.Height = barH;
            _shimmer.RadiusX = barH / 2;
            _shimmer.RadiusY = barH / 2;
            Canvas.SetLeft(_shimmer, (_shimmerPhase - 0.3) * w);
            Canvas.SetTop(_shimmer, trackY);
        }

        if (!_isCompact)
        {
            // 对齐 Web transform: translate(-72%, -50%)，让鱼头精准领游在进度末端
            var fishLeft = playedW - _fishImage.Width * 0.72;
            Canvas.SetLeft(_fishImage, fishLeft);
            Canvas.SetTop(_fishImage, (h - _fishImage.Height) * 0.5);
        }
    }

    private double PointToSeconds(Point pt)
    {
        var w = Math.Max(1.0, _trackCanvas.ActualWidth);
        var ratio = Math.Clamp(pt.X / w, 0.0, 1.0);
        return ratio * _durationSeconds;
    }

    private void UpdateHoverTooltip(Point pt, double seconds)
    {
        if (_isCompact) return;
        _hoverTimeText.Text = TrackItem.FormatTime(TimeSpan.FromSeconds(seconds));
        _hoverTooltip.Visibility = Visibility.Visible;
        var tipX = Math.Clamp(pt.X - 24, 0, Math.Max(0, _trackCanvas.ActualWidth - 52));
        Canvas.SetLeft(_hoverTooltip, tipX);
        Canvas.SetTop(_hoverTooltip, -20);
    }

    private void OnPointerEnteredBar(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = true;
        var pt = e.GetCurrentPoint(_trackCanvas).Position;
        UpdateHoverTooltip(pt, PointToSeconds(pt));
        RedrawGeometry();
    }

    private void OnPointerExitedBar(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        if (!_isDragging)
        {
            _hoverTooltip.Visibility = Visibility.Collapsed;
        }
        RedrawGeometry();
    }

    private void OnPointerPressedBar(object sender, PointerRoutedEventArgs e)
    {
        CapturePointer(e.Pointer);
        var pt = e.GetCurrentPoint(_trackCanvas).Position;
        _isDragging = true;
        _dragPreviewSeconds = PointToSeconds(pt);
        UpdateHoverTooltip(pt, _dragPreviewSeconds);
        RedrawGeometry();
        ScrubStarted?.Invoke(this, _dragPreviewSeconds);
        e.Handled = true;
    }

    private void OnPointerMovedBar(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_trackCanvas).Position;
        var sec = PointToSeconds(pt);
        UpdateHoverTooltip(pt, sec);
        if (_isDragging)
        {
            _dragPreviewSeconds = sec;
            RedrawGeometry();
            ScrubChanged?.Invoke(this, _dragPreviewSeconds);
        }
    }

    private void OnPointerReleasedBar(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        // 先结束拖动再放开指针：放开会立刻触发 PointerCaptureLost，顺序反了一次拖动会提交两遍
        FinishDrag();
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerCaptureLostBar(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag();
        }
    }

    private void FinishDrag()
    {
        _isDragging = false;
        _positionSeconds = _dragPreviewSeconds;
        _hoverTooltip.Visibility = Visibility.Collapsed;
        RedrawGeometry();
        SeekCommitted?.Invoke(this, _dragPreviewSeconds);
    }
}
