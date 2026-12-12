using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TrackFerry.CoreBridge.Models;
using TrackFerry.Desktop.Controls;
using TrackFerry.Desktop.Design;
using TrackFerry.Desktop.Services;
using Windows.UI;

namespace TrackFerry.Desktop.Pages;

public sealed partial class NowPlayingImmersivePage : Page
{
    private sealed class FloatingBubble
    {
        public required TrackComment Comment { get; init; }
        public required Border Element { get; init; }
        public required TextBlock BodyText { get; init; }
        public required StackPanel FooterRow { get; init; }
        public required Button AllBtn { get; init; }
        public double XRatio { get; init; }
        public double Progress { get; set; } // 0 -> 1
        public double LifeSeconds { get; init; }
        public double Phase { get; init; }
        public bool IsLit { get; set; }
    }

    private readonly AppServices _services = AppServices.Instance;
    private readonly DispatcherTimer _syncTimer;
    private readonly global::Windows.UI.ViewManagement.UISettings _ui = new();
    private bool _hostPaused;
    private bool _animate;
    private readonly List<TrackComment> _comments = new();
    private readonly List<FloatingBubble> _activeBubbles = new();
    private static readonly double[] BubbleSpots = { 0.04, 0.36, 0.14, 0.44, 0.08, 0.28 };

    private string? _lastTrackId;
    private int _lastLyricIdx = -1;
    private bool _isSyncingVolume;
    private string _viewMode = "split"; // "split" (封面+歌词) | "pure" (纯词)
    private bool _showLyricTranslation = true;
    private double _lyricFontSize = 23;
    private readonly StageSpectrum _spectrum = new();
    private bool _bubblesEnabled = true;
    private bool _bubblesHovered;
    private double _bubbleSpawnCooldown;
    private int _bubbleNextIdx;
    private int _bubbleMadeCount;

    public event EventHandler? CollapseRequested;

    public NowPlayingImmersivePage()
    {
        InitializeComponent();

        StageProgressBar.ThemePreset = _services.ThemeManager.CurrentPreset;
        StageWaterCanvas.ThemePreset = _services.ThemeManager.CurrentPreset;
        StageWaterCanvas.Backdrop = _services.ThemeManager.Backdrop;
        StageWave.Layer = StageLayer.Wave;
        CoverBackView.Layer = StageLayer.CoverBack;
        CoverFrontView.Layer = StageLayer.CoverFront;
        foreach (var v in new[] { StageWave, CoverBackView, CoverFrontView })
        {
            v.Source = _spectrum;
            v.Palette = _services.ThemeManager.CurrentPalette;
        }
        ApplyVisualStyles();
        ApplyScrimForBackdrop();

        var artShadow = new ThemeShadow();
        AlbumArtBorder.Shadow = artShadow;
        AlbumArtBorder.Translation = new System.Numerics.Vector3(0, 0, 12);

        StageProgressBar.ScrubStarted += (_, sec) => _services.PlaybackStore.BeginScrub(sec);
        StageProgressBar.ScrubChanged += (_, sec) => _services.PlaybackStore.UpdateScrub(sec);
        StageProgressBar.SeekCommitted += async (_, sec) =>
            await _services.PlaybackStore.CommitSeekAsync(TimeSpan.FromSeconds(sec));

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _syncTimer.Tick += (_, _) =>
        {
            SyncTrackAndProgress(force: false);
            if (!_animate) return;
            TickSpectra();
            TickFloatingBubbles(0.016);
        };

        Controls.LyricScroll.KeepCentered(LyricsList, () => _lastLyricIdx);

        Loaded += (_, _) =>
        {
            _ui.AnimationsEnabledChanged += OnMotionPreferenceChanged;
            _services.WaterStageEnabledChanged += OnWaterStageChanged;
            _services.ThemeManager.BackdropChanged += OnBackdropChanged;
            StageWaterCanvas.Backdrop = _services.ThemeManager.Backdrop;
            ApplyScrimForBackdrop();
            SetRenderPaused(_hostPaused);
            SyncTrackAndProgress(force: true);
            SelectViewMode(_viewMode);
        };
        Unloaded += (_, _) =>
        {
            _ui.AnimationsEnabledChanged -= OnMotionPreferenceChanged;
            _services.WaterStageEnabledChanged -= OnWaterStageChanged;
            _services.ThemeManager.BackdropChanged -= OnBackdropChanged;
            _syncTimer.Stop();
            StageWaterCanvas.SetHostPaused(true);
            ClearAllBubbles();
        };
    }

    private void OnMotionPreferenceChanged(global::Windows.UI.ViewManagement.UISettings sender, object args)
        => DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded) return;
            SetRenderPaused(_hostPaused);
            UpdateModeTabsVisual();
        });

    private void OnWaterStageChanged(object? sender, bool enabled)
        => StageWaterCanvas.SetHostPaused(_hostPaused || !_animate || !enabled);

    private void OnBackdropChanged(object? sender, WindowBackdropPreference backdrop)
    {
        StageWaterCanvas.Backdrop = backdrop;
        ApplyScrimForBackdrop();
    }

    private void ApplyScrimForBackdrop()
    {
        var pal = _services.ThemeManager.CurrentPalette;
        var backdrop = _services.ThemeManager.Backdrop;
        if (!pal.IsDark)
        {
            ImmersiveScrim.Visibility = Visibility.Collapsed;
            return;
        }
        ImmersiveScrim.Visibility = Visibility.Visible;
        var alpha = backdrop switch
        {
            WindowBackdropPreference.Acrylic => (byte)16,
            WindowBackdropPreference.Mica => (byte)22,
            _ => (byte)36
        };
        ImmersiveScrim.Background = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
    }

    public void ApplyThemePreset(ThemePreset preset)
    {
        StageWaterCanvas.ThemePreset = preset;
        StageWaterCanvas.Backdrop = _services.ThemeManager.Backdrop;
        StageProgressBar.ThemePreset = preset;
        var pal = _services.ThemeManager.CurrentPalette;
        StageWave.Palette = pal;
        CoverBackView.Palette = pal;
        CoverFrontView.Palette = pal;
        ApplyScrimForBackdrop();
        UpdateModeTabsVisual();
        RestyleActiveBubbles();
    }

    public void SetRenderPaused(bool paused)
    {
        _hostPaused = paused;
        _animate = _ui.AnimationsEnabled;
        StageWaterCanvas.SetHostPaused(paused || !_animate || !_services.WaterStageEnabled);
        if (paused || !IsLoaded)
        {
            _syncTimer.Stop();
            return;
        }
        _syncTimer.Interval = TimeSpan.FromMilliseconds(_animate ? 16 : 100);
        if (!_animate)
        {
            ClearAllBubbles();
            AlbumArtBorder.Rotation = 0;
            AlbumArtBorder.Scale = System.Numerics.Vector3.One;
        }
        _syncTimer.Start();
    }

    public void SelectViewMode(string mode)
    {
        var openComments = string.Equals(mode, "comments", StringComparison.OrdinalIgnoreCase);
        _viewMode = mode == "pure" ? "pure" : "split";
        var isPure = _viewMode == "pure";

        LeftStageHost.Visibility = isPure ? Visibility.Collapsed : Visibility.Visible;
        LeftStageCol.Width = isPure ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        RightStageCol.Width = isPure ? new GridLength(1, GridUnitType.Star) : new GridLength(1.28, GridUnitType.Star);
        RightStageHost.MaxWidth = isPure ? 840 : double.PositiveInfinity;
        RightStageHost.HorizontalAlignment = isPure ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        PureLyricsHeader.Visibility = isPure ? Visibility.Visible : Visibility.Collapsed;

        if (_services.PlaybackStore.CurrentLyrics is { Lines.Count: > 0 } doc)
        {
            ApplyLyricRowsStyle(Math.Max(0, _lastLyricIdx), doc.Lines.Count);
        }
        UpdateModeTabsVisual();

        if (openComments && _services.PlaybackStore.CurrentTrack is { } currentTrack)
        {
            _ = _services.MainWindow?.OpenCommentsDrawerAsync(currentTrack);
        }
    }

    private void UpdateModeTabsVisual()
    {
        var p = _services.ThemeManager.CurrentPalette;
        ModeTabWell.Background = Segmented.WellBrush(p);
        Segmented.StyleSegment(ModeSplitBtn, _viewMode == "split", p, 13);
        Segmented.StyleSegment(ModePureLyricsBtn, _viewMode == "pure", p, 13);

        var enabled = _ui.AnimationsEnabled;
        BubbleToggleIcon.SetActive(enabled && _bubblesEnabled);
        BubbleToggleIcon.Foreground = new SolidColorBrush(enabled && _bubblesEnabled ? p.Stone : p.Ink3);
        var bubbleAction = !enabled ? "系统动画已关闭，点击查看热评" :
            _bubblesEnabled ? "关闭热评气泡" : "开启热评气泡";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(BubbleToggleBtn, bubbleAction);
        ToolTipService.SetToolTip(BubbleToggleBtn, bubbleAction);
    }

    private void SyncTrackAndProgress(bool force)
    {
        var store = _services.PlaybackStore;
        var track = store.CurrentTrack;
        if (track is not null)
        {
            var spec = store.CurrentQuality ?? track.AudioSpecLabel;
            if (AudioSpecBadge.Text != spec) AudioSpecBadge.Text = spec;
        }

        if (track is not null && (force || track.Id != _lastTrackId))
        {
            _lastTrackId = track.Id;
            TitleText.Text = track.Title;
            SubtitleText.Text = $"{track.ArtistName} — {track.AlbumTitle}";
            PureTitleText.Text = track.Title;
            PureSubtitleText.Text = $"{track.ArtistName} — {track.AlbumTitle}";

            AlbumArtImage.Source = BrandAssets.CoverFor(track.CoverUri, track.AlbumTitle ?? track.Title);
            StageWaterCanvas.SetTrackPalette(track.PrimaryColorRgb, track.SecondaryColorRgb);

            _ = LoadCommentsAsync(track.Id);
            _lastLyricIdx = -1;
        }

        FavIcon.SetActive(track?.IsFavorite == true);
        PlayPauseIcon.SetActive(store.IsPlaying);
        ModeIcon.SetPlaybackMode(store.PlaybackMode);
        StageOutputIcon.Kind = MorphIcon.Output(store.ActiveOutputTarget.Kind);

        var elapsed = store.IsSwitchingTrack ? "换歌中" : TrackItem.FormatTime(TimeSpan.FromSeconds(store.DisplayedPositionSeconds));
        var duration = TrackItem.FormatTime(TimeSpan.FromSeconds(store.DurationSeconds));
        ElapsedText.Text = elapsed;
        DurationText.Text = duration;

        ImmersiveOutputLabel.Text = store.ActiveOutputTarget.Kind == OutputTargetKind.LocalDesktop
            ? "本机"
            : store.ActiveOutputTarget.Name;

        var desktopLyricsOn = _services.DesktopLyricsWindow?.IsVisible == true;
        var p = _services.ThemeManager.CurrentPalette;
        var lyricColor = desktopLyricsOn ? p.Stone : p.Ink2;
        if (DesktopLyricsToggleText.Foreground is not SolidColorBrush current || current.Color != lyricColor)
            DesktopLyricsToggleText.Foreground = new SolidColorBrush(lyricColor);

        StageProgressBar.IsWaiting = store.IsSwitchingTrack;
        StageProgressBar.UpdateProgress(
            store.DisplayedPositionSeconds,
            store.BufferedSeconds,
            store.DurationSeconds,
            store.IsPlaying);

        if (!_isSyncingVolume && Math.Abs(StageVolumeSlider.Value - store.Volume * 100.0) > 0.5)
        {
            _isSyncingVolume = true;
            StageVolumeSlider.Value = store.Volume * 100.0;
            _isSyncingVolume = false;
        }

        if (store.CurrentLyrics is { Lines.Count: > 0 } doc)
        {
            if (!ReferenceEquals(LyricsList.ItemsSource, doc.Lines))
            {
                LyricsList.ItemsSource = doc.Lines;
                _lastLyricIdx = -1;
            }
            var targetIdx = store.ActiveLyricLineIndex >= 0 && store.ActiveLyricLineIndex < doc.Lines.Count
                ? store.ActiveLyricLineIndex
                : 0;
            if (targetIdx != _lastLyricIdx)
            {
                _lastLyricIdx = targetIdx;
                Controls.LyricScroll.Center(LyricsList, _lastLyricIdx, animate: _animate);
                ApplyLyricRowsStyle(_lastLyricIdx, doc.Lines.Count);
            }
        }
        else
        {
            var hintText = store.CurrentLyrics?.IsInstrumental == true
                ? "纯音乐，请静心聆听"
                : (store.IsBuffering ? "正在加载歌词..." : "暂无歌词");
            if (LyricsList.ItemsSource is not IReadOnlyList<LyricLine> existing ||
                existing.Count != 1 ||
                existing[0].Text != hintText)
            {
                LyricsList.ItemsSource = new[]
                {
                    new LyricLine(TimeSpan.Zero, TimeSpan.FromMinutes(10), hintText, null, Array.Empty<LyricWord>())
                };
                _lastLyricIdx = -1;
            }
        }
    }

    private void ApplyLyricRowsStyle(int activeIndex, int count)
    {
        var isPure = _viewMode == "pure";
        var baseSize = isPure ? _lyricFontSize + 4 : _lyricFontSize;

        for (var i = 0; i < count; i++)
        {
            if (LyricsList.ContainerFromIndex(i) is not ListViewItem container) continue;
            if (container.ContentTemplateRoot is not StackPanel sp) continue;
            var dist = Math.Abs(i - activeIndex);
            sp.Opacity = dist == 0 ? 1.0 : dist == 1 ? 0.79 : 0.66;
            sp.HorizontalAlignment = isPure ? HorizontalAlignment.Center : HorizontalAlignment.Left;

            if (sp.Children.Count > 0 && sp.Children[0] is TextBlock mainTb)
            {
                mainTb.FontSize = dist == 0 ? baseSize + 5 : baseSize - 1;
                mainTb.FontWeight = dist == 0 ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold;
                mainTb.TextAlignment = isPure ? TextAlignment.Center : TextAlignment.Left;
            }
            if (sp.Children.Count > 1 && sp.Children[1] is TextBlock transTb)
            {
                transTb.Visibility = _showLyricTranslation && !string.IsNullOrWhiteSpace(transTb.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                transTb.FontSize = Math.Max(12, baseSize - 8);
                transTb.TextAlignment = isPure ? TextAlignment.Center : TextAlignment.Left;
            }
        }
    }

    private async Task LoadCommentsAsync(string trackId)
    {
        ClearAllBubbles();
        var page = await _services.ActiveRepository.GetCommentsAsync(trackId, 1);
        _comments.Clear();

        // 对齐 Web Comments.tsx：短热评优先浮起，长热评靠后
        var shorts = page.Items.Where(c => c.Content.Length <= 100);
        var longs = page.Items.Where(c => c.Content.Length > 100);
        _comments.AddRange(shorts);
        _comments.AddRange(longs);

        _bubbleNextIdx = 0;
        _bubbleMadeCount = 0;
        _bubbleSpawnCooldown = 0.25;

        if (_comments.Count > 0)
        {
            CommentsBadgeText.Text = _comments.Count.ToString();
            CommentsBadgeText.Visibility = Visibility.Visible;
        }
        else
        {
            CommentsBadgeText.Visibility = Visibility.Collapsed;
        }
    }

    private static string FormatLikes(int n)
    {
        if (n >= 100_000_000) return $"{n / 100_000_000.0:0.#}亿";
        if (n >= 10_000) return n >= 100_000 ? $"{Math.Round(n / 10_000.0):0}万" : $"{n / 10_000.0:0.#}万";
        return n.ToString("N0");
    }

    private void ClearAllBubbles()
    {
        _activeBubbles.Clear();
        BubblesCanvas.Children.Clear();
    }

    private void TickFloatingBubbles(double dt)
    {
        if (!_bubblesEnabled || _comments.Count == 0 || BubblesCanvas.ActualWidth < 120 || BubblesCanvas.ActualHeight < 120)
        {
            return;
        }

        var hasLit = _activeBubbles.Any(b => b.IsLit);
        var paused = !_services.PlaybackStore.IsPlaying || _bubblesHovered || hasLit;
        if (paused) return;

        _bubbleSpawnCooldown -= dt;
        if (_bubbleSpawnCooldown <= 0 && _activeBubbles.Count < 2)
        {
            SpawnNextBubble();
            _bubbleSpawnCooldown = 3.6;
        }

        var w = BubblesCanvas.ActualWidth;
        var h = BubblesCanvas.ActualHeight;

        for (var i = _activeBubbles.Count - 1; i >= 0; i--)
        {
            var b = _activeBubbles[i];
            b.Progress += dt / b.LifeSeconds;
            if (b.Progress >= 1.0)
            {
                BubblesCanvas.Children.Remove(b.Element);
                _activeBubbles.RemoveAt(i);
                continue;
            }

            // 1:1 Web bub-rise 透明度与缓慢上浮轨迹
            var p = b.Progress;
            double opacity;
            if (p < 0.10) opacity = p / 0.10;
            else if (p < 0.72) opacity = 0.94;
            else opacity = Math.Max(0, 0.94 * (1.0 - (p - 0.72) / 0.28));

            var y = h * (0.94 - p * 0.78);
            var wobble = Math.Sin(p * Math.PI * 3.0 + b.Phase) * 4.0;
            var left = Math.Clamp(w * b.XRatio + wobble, 6, Math.Max(6, w - 280));

            b.Element.Opacity = opacity;
            Canvas.SetLeft(b.Element, left);
            Canvas.SetTop(b.Element, y);
        }
    }

    private void SpawnNextBubble()
    {
        if (_comments.Count == 0) return;
        var comment = _comments[_bubbleNextIdx % _comments.Count];
        _bubbleNextIdx++;
        var made = _bubbleMadeCount++;

        var p = _services.ThemeManager.CurrentPalette;
        var bodyTb = new TextBlock
        {
            Text = comment.Content,
            FontSize = 13.5,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            Foreground = new SolidColorBrush(p.Ink)
        };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        footer.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(comment.AuthorName) ? "网易云用户" : comment.AuthorName,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = new SolidColorBrush(p.Ink2),
            MaxWidth = 150,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (comment.Likes > 0)
        {
            footer.Children.Add(new TextBlock
            {
                Text = $"♥ {FormatLikes(comment.Likes)}",
                FontSize = 11,
                Foreground = new SolidColorBrush(p.Heart)
            });
        }

        var allBtn = new Button
        {
            Content = $"全部热评 {_comments.Count}",
            FontSize = 12,
            Padding = new Thickness(12, 4, 12, 4),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(p.Stone),
            Foreground = new SolidColorBrush(p.Bg),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(bodyTb);
        stack.Children.Add(footer);
        stack.Children.Add(allBtn);

        var card = new Border
        {
            MaxWidth = 276,
            Padding = new Thickness(13, 9, 13, 8),
            CornerRadius = new CornerRadius(18, 18, 18, 6),
            BorderThickness = new Thickness(1),
            Child = stack,
            Opacity = 0
        };

        var vm = new FloatingBubble
        {
            Comment = comment,
            Element = card,
            BodyText = bodyTb,
            FooterRow = footer,
            AllBtn = allBtn,
            XRatio = BubbleSpots[made % BubbleSpots.Length],
            Progress = 0,
            LifeSeconds = Math.Clamp(9.0 + comment.Content.Length / 16.0, 9.5, 14.5),
            Phase = made * 1.3
        };

        StyleBubble(vm);

        card.Tapped += (_, e) =>
        {
            e.Handled = true;
            ToggleBubbleLit(vm);
        };
        allBtn.Click += (_, _) =>
        {
            UnlitAllBubbles();
            OpenCommentsDrawer(comment.Id);
        };

        Canvas.SetLeft(card, BubblesCanvas.ActualWidth * vm.XRatio);
        Canvas.SetTop(card, BubblesCanvas.ActualHeight * 0.94);
        BubblesCanvas.Children.Add(card);
        _activeBubbles.Add(vm);
    }

    private void ToggleBubbleLit(FloatingBubble target)
    {
        var nextLit = !target.IsLit;
        foreach (var b in _activeBubbles)
        {
            b.IsLit = nextLit && ReferenceEquals(b, target);
            b.BodyText.MaxLines = b.IsLit ? 0 : 3;
            b.Element.MaxWidth = b.IsLit ? 340 : 276;
            b.AllBtn.Visibility = b.IsLit ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetZIndex(b.Element, b.IsLit ? 10 : 1);
            StyleBubble(b);
            if (nextLit)
            {
                b.Element.Opacity = b.IsLit ? 1.0 : 0.25;
            }
        }
    }

    private void UnlitAllBubbles()
    {
        foreach (var b in _activeBubbles)
        {
            b.IsLit = false;
            b.BodyText.MaxLines = 3;
            b.Element.MaxWidth = 276;
            b.AllBtn.Visibility = Visibility.Collapsed;
            Canvas.SetZIndex(b.Element, 1);
            StyleBubble(b);
        }
    }

    private void RestyleActiveBubbles()
    {
        foreach (var b in _activeBubbles) StyleBubble(b);
    }

    private void StyleBubble(FloatingBubble b)
    {
        var p = _services.ThemeManager.CurrentPalette;
        if (b.IsLit)
        {
            b.Element.Background = new SolidColorBrush(p.Elevated);
            b.Element.BorderBrush = new SolidColorBrush(p.Stone);
        }
        else
        {
            var bg = p.IsDark
                ? Color.FromArgb(172, 20, 26, 30)
                : Color.FromArgb(196, 255, 255, 255);
            b.Element.Background = new SolidColorBrush(bg);
            b.Element.BorderBrush = new SolidColorBrush(p.Line);
        }
        b.BodyText.Foreground = new SolidColorBrush(p.Ink);
    }

    private void OpenCommentsDrawer(string? highlightCommentId = null)
    {
        var track = _services.PlaybackStore.CurrentTrack;
        if (track is not null && _services.MainWindow is not null)
        {
            _ = _services.MainWindow.OpenCommentsDrawerAsync(track, highlightCommentId);
        }
    }

    private void OnBubblesPointerEntered(object sender, PointerRoutedEventArgs e) => _bubblesHovered = true;
    private void OnBubblesPointerExited(object sender, PointerRoutedEventArgs e) => _bubblesHovered = false;
    private void OnBubblesBackgroundTapped(object sender, TappedRoutedEventArgs e) => UnlitAllBubbles();

    private void OnModeSplitClick(object sender, RoutedEventArgs e) => SelectViewMode("split");
    private void OnModePureLyricsClick(object sender, RoutedEventArgs e) => SelectViewMode("pure");
    private void OnOpenCommentsDrawerClick(object sender, RoutedEventArgs e) => OpenCommentsDrawer();

    private void OnToggleBubblesClick(object sender, RoutedEventArgs e)
    {
        if (!_ui.AnimationsEnabled)
        {
            OpenCommentsDrawer();
            return;
        }
        _bubblesEnabled = !_bubblesEnabled;
        if (!_bubblesEnabled) ClearAllBubbles();
        UpdateModeTabsVisual();
        _services.MainWindow?.ShowToast(_bubblesEnabled ? "水面热评气泡已开启" : "水面热评气泡已关闭");
    }

    private void OnToggleLyricTranslationClick(object sender, RoutedEventArgs e)
    {
        _showLyricTranslation = !_showLyricTranslation;
        if (_services.PlaybackStore.CurrentLyrics is { Lines.Count: > 0 } doc)
        {
            ApplyLyricRowsStyle(Math.Max(0, _lastLyricIdx), doc.Lines.Count);
        }
    }

    private void OnDecreaseLyricFontClick(object sender, RoutedEventArgs e)
    {
        _lyricFontSize = Math.Max(18, _lyricFontSize - 2);
        if (_services.PlaybackStore.CurrentLyrics is { Lines.Count: > 0 } doc)
        {
            ApplyLyricRowsStyle(Math.Max(0, _lastLyricIdx), doc.Lines.Count);
        }
    }

    private void OnIncreaseLyricFontClick(object sender, RoutedEventArgs e)
    {
        _lyricFontSize = Math.Min(32, _lyricFontSize + 2);
        if (_services.PlaybackStore.CurrentLyrics is { Lines.Count: > 0 } doc)
        {
            ApplyLyricRowsStyle(Math.Max(0, _lastLyricIdx), doc.Lines.Count);
        }
    }

    private void OnOpenEqualizerClick(object sender, RoutedEventArgs e) => _services.MainWindow?.OpenEqualizerPanel();
    private void OnOpenQueueDrawerClick(object sender, RoutedEventArgs e) => _services.MainWindow?.ToggleQueueDrawer();

    private static readonly (string Id, string Label)[] CoverStyles =
    {
        ("cover", "封面"), ("vinyl", "唱片"), ("pulse", "律动"), ("ripple", "涟漪"), ("orbit", "星轨"),
    };

    private static readonly (string Id, string Label)[] WaveStyles =
    {
        ("bars", "经典柱状"), ("blocks", "方块电平"), ("mirror", "镜像声波"), ("flow", "流光曲线"), ("dots", "点阵"), ("off", "不显示"),
    };

    private void OnOpenVisualMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top };
        menu.Items.Add(new MenuFlyoutItem { Text = "播放显示", IsEnabled = false });
        foreach (var (id, label) in CoverStyles)
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "cover", IsChecked = _services.StageCoverStyle == id };
            item.Click += (_, _) => { _services.StageCoverStyle = id; ApplyVisualStyles(); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = "音波样式", IsEnabled = false });
        foreach (var (id, label) in WaveStyles)
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "wave", IsChecked = _services.StageWaveStyle == id };
            item.Click += (_, _) => { _services.StageWaveStyle = id; ApplyVisualStyles(); };
            menu.Items.Add(item);
        }
        menu.ShowAt((FrameworkElement)sender);
    }

    /// <summary>按封面显示方式摆封面：封面模式是圆角方形，其余是圆形；唱片模式封面缩成中间的标签。</summary>
    private void ApplyVisualStyles()
    {
        var cover = _services.StageCoverStyle;
        StageWave.WaveStyle = _services.StageWaveStyle;
        CoverBackView.CoverStyle = cover;
        CoverFrontView.CoverStyle = cover;

        var size = cover switch { "vinyl" => 200.0, "cover" => 308.0, _ => 252.0 };
        AlbumArtBorder.Width = size;
        AlbumArtBorder.Height = size;
        AlbumArtBorder.Scale = System.Numerics.Vector3.One;
        AlbumArtBorder.CornerRadius = new CornerRadius(cover == "cover" ? 22 : size / 2);
        AlbumArtBorder.BorderThickness = new Thickness(cover == "vinyl" ? 0 : 1);
        AlbumArtBorder.CenterPoint = new System.Numerics.Vector3((float)size / 2, (float)size / 2, 0);
        CoverBackView.CoverRadius = size / 2;
        CoverFrontView.CoverRadius = size / 2;
        _spectrum.SpinRate = cover switch { "vinyl" => 36, "pulse" => 5, "orbit" => 4, _ => 0 };
        if (cover is "cover" or "ripple")
        {
            AlbumArtBorder.Rotation = 0;
        }
        StageWave.Redraw();
        CoverBackView.Redraw();
        CoverFrontView.Redraw();
    }

    private void TickSpectra()
    {
        var isPlaying = _services.PlaybackStore.IsPlaying;
        bool Read(float[] buf) => _services.AudioEngine.TryCopySpectrum(buf, out _, out _);
        _spectrum.Update(isPlaying, Read, 0.016);

        StageWave.Redraw();
        if (_viewMode == "split")
        {
            var cover = _services.StageCoverStyle;
            if (cover is "vinyl" or "pulse" or "orbit")
            {
                AlbumArtBorder.Rotation = (float)_spectrum.SpinDegrees;
            }
            // 律动、涟漪模式下封面随鼓点轻轻一弹
            var bump = cover is "pulse" or "ripple" ? 1 + _spectrum.Beat * 0.022f : 1f;
            AlbumArtBorder.Scale = new System.Numerics.Vector3(bump, bump, 1);
            CoverBackView.Redraw();
            CoverFrontView.Redraw();
        }
    }

    private void OnCollapseClick(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke(this, EventArgs.Empty);
    private void OnDesktopLyricsClick(object sender, RoutedEventArgs e) => _services.ToggleDesktopLyrics();

    // 动作 1（Web SpeakerChip）：仅切换查看/遥控哪台设备，绝对不推送覆写目标设备当前播放！
    private async void OnOpenLookAtMenuClick(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(new MenuFlyoutItem { Text = "看哪台设备（仅切换视角，不推歌）", IsEnabled = false });
        flyout.Items.Add(new MenuFlyoutSeparator());

        var targets = await _services.ActiveRepository.GetOutputTargetsAsync();
        foreach (var target in targets)
        {
            var t = target;
            var isCurrent = t.Id == _services.PlaybackStore.ActiveOutputTarget.Id;
            var item = new MenuFlyoutItem { Text = isCurrent ? $"✓ {t.Name}" : t.Name };
            item.Click += async (_, _) =>
            {
                await _services.PlaybackStore.SelectOutputTargetAsync(t);
                _services.MainWindow?.ShowToast($"已切换到查看：{t.Name}（未推歌）");
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt(ImmersiveLookAtBtn);
    }

    // 动作 2（Web SwitchOutput）：明确把当前歌曲接力推到目标设备继续播放
    private async void OnOpenHandoffMenuClick(object sender, RoutedEventArgs e)
    {
        var curTrack = _services.PlaybackStore.CurrentTrack;
        if (curTrack is null) return;

        var flyout = new MenuFlyout();
        flyout.Items.Add(new MenuFlyoutItem { Text = $"切换输出：把《{curTrack.Title}》推到…", IsEnabled = false });
        flyout.Items.Add(new MenuFlyoutSeparator());

        var targets = await _services.ActiveRepository.GetOutputTargetsAsync();
        foreach (var target in targets)
        {
            var t = target;
            if (t.Id == _services.PlaybackStore.ActiveOutputTarget.Id) continue;
            var item = new MenuFlyoutItem { Text = $"推到 {t.Name}" };
            item.Click += async (_, _) =>
            {
                var ok = await _services.PlaybackStore.HandoffCurrentToTargetAsync(t);
                _services.MainWindow?.ShowToast(ok ? $"已接力推送至 {t.Name}" : $"推送至 {t.Name} 失败");
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt(ImmersiveHandoffBtn);
    }

    private async void OnLyricOffsetMinusClick(object sender, RoutedEventArgs e)
    {
        await _services.PlaybackStore.AdjustLyricOffsetAsync(-500);
        var ms = _services.PlaybackStore.CurrentLyrics?.OffsetMs ?? 0;
        _services.MainWindow?.ShowToast($"歌词偏移：{ms / 1000.0:+0.0;-0.0;0.0} 秒");
    }

    private async void OnLyricOffsetPlusClick(object sender, RoutedEventArgs e)
    {
        await _services.PlaybackStore.AdjustLyricOffsetAsync(500);
        var ms = _services.PlaybackStore.CurrentLyrics?.OffsetMs ?? 0;
        _services.MainWindow?.ShowToast($"歌词偏移：{ms / 1000.0:+0.0;-0.0;0.0} 秒");
    }

    private async void OnPlayPauseClick(object sender, RoutedEventArgs e) => await _services.PlaybackStore.TogglePlayPauseAsync();
    private async void OnPrevClick(object sender, RoutedEventArgs e) => await _services.PlaybackStore.PreviousAsync();
    private async void OnNextClick(object sender, RoutedEventArgs e) => await _services.PlaybackStore.NextAsync();
    private async void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (_services.MainWindow is { } main) await main.ToggleFavoriteWithToastAsync();
        else await _services.PlaybackStore.ToggleCurrentFavoriteAsync();
    }

    private void OnCycleModeClick(object sender, RoutedEventArgs e)
    {
        _services.PlaybackStore.CyclePlaybackMode();
        ModeIcon.SetPlaybackMode(_services.PlaybackStore.PlaybackMode);
        var modeTip = _services.PlaybackStore.PlaybackMode switch
        {
            PlaybackMode.Sequential => "顺序播放（播完停止）",
            PlaybackMode.RepeatAll => "列表循环",
            PlaybackMode.Shuffle => "随机播放",
            PlaybackMode.RepeatOne => "单曲循环",
            _ => "列表循环"
        };
        _services.MainWindow?.ShowToast($"播放模式：{modeTip}");
    }

    private void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        // XAML 里的初始值会在加载前触发一次 ValueChanged，不能当成用户拖动，否则一打开就把音量改成 80
        if (_isSyncingVolume || sender is not FrameworkElement { IsLoaded: true }) return;
        _services.PlaybackStore.SetVolume((float)(e.NewValue / 100.0));
    }

    private async void OnLyricLineClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LyricLine line)
        {
            await _services.PlaybackStore.CommitSeekAsync(line.StartTime);
        }
    }

    private async void OnImmersiveAddToPlaylistClick(object sender, RoutedEventArgs e)
    {
        var track = _services.PlaybackStore.CurrentTrack;
        if (track is null || _services.MainWindow is null) return;
        await _services.MainWindow.OpenAddToPlaylistSheetAsync(track);
    }

    private async void OnAcquireClick(object sender, RoutedEventArgs e)
    {
        var track = _services.PlaybackStore.CurrentTrack;
        if (track is null) return;
        if (!track.IsOnlineSource)
        {
            _services.MainWindow?.ShowToast($"《{track.Title}》已在本地曲库中，无需重复转存。");
            return;
        }
        var res = await _services.ApiClient.AcquireTrackToLibraryAsync(track.Title, track.ArtistName, track.Id);
        _services.MainWindow?.ShowToast(res.Ok ? $"已提交转存：《{track.Title}》" : $"转存失败：{res.Message}");
    }
}
