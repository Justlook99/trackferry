using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using TrackFerry.CoreBridge.Data;
using TrackFerry.CoreBridge.Models;
using TrackFerry.CoreBridge.State;
using TrackFerry.Desktop.Design;
using TrackFerry.Desktop.Services;
using global::Windows.UI;

namespace TrackFerry.Desktop.Pages;

public sealed partial class DiscoverHomePage : Page
{
    private readonly AppServices _services = AppServices.Instance;
    private IReadOnlyList<TrackItem> _allTracks = Array.Empty<TrackItem>();
    private List<TrackItem> _quickPicks = new();
    private const int PicksShown = 6;
    private const int PicksQueueSize = 12;
    private IReadOnlyList<AlbumItem> _albums = Array.Empty<AlbumItem>();
    private IReadOnlyList<PlaylistItem> _playlists = Array.Empty<PlaylistItem>();
    private int _trackCount;
    private int _albumCount;

    // 主按钮自己的悬停色：页面级的悬停底色是半透明墨色，盖在实心按钮上会把它「洗白」
    private readonly SolidColorBrush _playHover = new();
    private readonly SolidColorBrush _playPress = new();
    private readonly SolidColorBrush _playInk = new();
    private Storyboard? _heroBars;

    public DiscoverHomePage()
    {
        InitializeComponent();
        HeroPlayButton.Resources["ButtonBackgroundPointerOver"] = _playHover;
        HeroPlayButton.Resources["ButtonBackgroundPressed"] = _playPress;
        HeroPlayButton.Resources["ButtonForegroundPointerOver"] = _playInk;
        HeroPlayButton.Resources["ButtonForegroundPressed"] = _playInk;
        ApplyPaletteBrushes();
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) =>
        {
            _heroBars?.Stop();
            _services.PlaybackStore.PropertyChanged -= OnPlaybackChanged;
            _services.ThemeManager.ThemeChanged -= OnThemeChanged;
            _services.CoreRepository.LibraryChanged -= OnLibraryChanged;
        };
    }

    private static Color A(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);
    private static SolidColorBrush B(Color c) => new(c);

    /// <summary>页面里所有「从色板派生」的颜色：悬停底色、主卡磨砂、各种小底色。换主题时重跑一遍。</summary>
    private void ApplyPaletteBrushes()
    {
        var p = _services.ThemeManager.CurrentPalette;
        void Set(string key, Color c)
        {
            if (Resources.TryGetValue(key, out var v) && v is SolidColorBrush b) b.Color = c;
        }
        Set("ButtonBackgroundPointerOver", A(p.Ink, 0x14));
        Set("ButtonBackgroundPressed", A(p.Ink, 0x22));
        Set("ButtonForegroundPointerOver", p.Ink);
        Set("ButtonForegroundPressed", p.Ink2);
        _playHover.Color = p.StoneHi;
        _playPress.Color = p.Stone;
        _playInk.Color = p.Bg;

        // 封面放大垫底 + 很薄的亚克力：只模糊、几乎不加灰，让封面自己的颜色铺满整张卡；
        // 再从左往右压一层底色渐变，封面那侧保持鲜艳，文字那侧够清楚
        HeroFrost.Background = new AcrylicBrush
        {
            TintColor = p.Bg,
            TintOpacity = p.IsDark ? 0.18 : 0.12,
            TintLuminosityOpacity = p.IsDark ? 0.32 : 0.38,
            FallbackColor = p.Elevated,
        };
        HeroScrim.Background = new LinearGradientBrush
        {
            StartPoint = new global::Windows.Foundation.Point(0, 0.5),
            EndPoint = new global::Windows.Foundation.Point(1, 0.5),
            GradientStops =
            {
                new GradientStop { Color = A(p.Bg, p.IsDark ? (byte)0x10 : (byte)0x08), Offset = 0 },
                new GradientStop { Color = A(p.Bg, p.IsDark ? (byte)0x70 : (byte)0x8C), Offset = 0.5 },
                new GradientStop { Color = A(p.Bg, p.IsDark ? (byte)0xA6 : (byte)0xBF), Offset = 1 },
            },
        };
        HeroRim.BorderBrush = B(A(p.Ink, p.IsDark ? (byte)0x1A : (byte)0x14));
        var glass = B(A(p.Ink, p.IsDark ? (byte)0x1E : (byte)0x12));
        HeroStageButton.Background = glass;
        HeroCommentsButton.Background = glass;
        HeroSpecChip.Background = B(A(p.Ink, 0x12));
        PlayPicksButton.Background = B(A(p.Stone, 0x1C));
        DevicesSummaryChip.Background = B(A(p.Ok, 0x22));
    }

    /// <summary>后台同步拿到新曲目或歌单：原地重画三条货架，不盖加载层。</summary>
    private void OnLibraryChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await LoadLibraryTilesAsync();
                _playlists = await _services.ActiveRepository.GetPlaylistsAsync();
                UpdateLibraryPulse();
                SyncHeroCard();
                RenderQuickPicks(reshuffle: false);
                RenderAlbumsRail();
                RenderPlaylistsRail();
            }
            catch { }
        });
    }

    private void OnThemeChanged(object? sender, ThemePreset preset)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            ApplyPaletteBrushes();
            UpdateLibraryPulse();
            SyncHeroCard();
            await RenderHomeDevicesAsync();
            RenderQuickPicks(reshuffle: false);
            RenderAlbumsRail();
            RenderPlaylistsRail();
        });
    }

    private async Task LoadAsync()
    {
        var now = DateTime.Now;
        var days = new[] { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
        DateTagText.Text = $"{now.Month} 月 {now.Day} 日 · {days[(int)now.DayOfWeek]}";

        using (_services.MainWindow?.BeginLoading("正在读取曲库…", _services.MainWindow?.FirstSyncHint()))
        {
            await LoadLibraryTilesAsync();
        }

        UpdateLibraryPulse();

        _services.PlaybackStore.PropertyChanged -= OnPlaybackChanged;
        _services.PlaybackStore.PropertyChanged += OnPlaybackChanged;
        _services.ThemeManager.ThemeChanged -= OnThemeChanged;
        _services.ThemeManager.ThemeChanged += OnThemeChanged;
        _services.CoreRepository.LibraryChanged -= OnLibraryChanged;
        _services.CoreRepository.LibraryChanged += OnLibraryChanged;

        ApplyPaletteBrushes();
        SyncHeroCard();
        RenderQuickPicks();
        RenderAlbumsRail();
        _playlists = await _services.ActiveRepository.GetPlaylistsAsync();
        UpdateLibraryPulse();
        RenderPlaylistsRail();
        await RenderHomeDevicesAsync();
    }

    private async Task LoadLibraryTilesAsync()
    {
        if (_services.ActiveRepository is CoreMusicRepository core)
        {
            var preview = await core.GetLibraryPreviewAsync();
            (_allTracks, _trackCount, _albums, _albumCount) = (preview.Tracks, preview.TrackCount, preview.Albums, preview.AlbumCount);
        }
        else
        {
            _allTracks = await _services.ActiveRepository.GetLibraryTracksAsync();
            _albums = await _services.ActiveRepository.GetAlbumsAsync();
            (_trackCount, _albumCount) = (_allTracks.Count, _albums.Count);
        }
    }

    /// <summary>刊头右侧的三组大数字：曲目 / 唱片 / 歌单，中间细线隔开。</summary>
    private void UpdateLibraryPulse()
    {
        var p = _services.ThemeManager.CurrentPalette;
        LibraryPulsePanel.Children.Clear();
        (int n, string label)[] stats = { (_trackCount, "首曲目"), (_albumCount, "张唱片"), (_playlists.Count, "个歌单") };
        for (var i = 0; i < stats.Length; i++)
        {
            if (i > 0)
            {
                LibraryPulsePanel.Children.Add(new Rectangle { Width = 1, Height = 30, Fill = B(p.Line), VerticalAlignment = VerticalAlignment.Center });
            }
            var col = new StackPanel { Spacing = 0 };
            col.Children.Add(new TextBlock
            {
                Text = stats[i].n.ToString("N0"),
                FontSize = 22,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                CharacterSpacing = -10,
                Foreground = B(p.Ink),
            });
            col.Children.Add(new TextBlock { Text = stats[i].label, FontSize = 11.5, Foreground = B(p.Ink3) });
            LibraryPulsePanel.Children.Add(col);
        }
        QuickPickNote.Text = _trackCount > 0 ? $"从 {_trackCount:N0} 首里随手抽的" : "";
    }

    private void OnPlaybackChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaybackStore.CurrentTrack) or nameof(PlaybackStore.IsPlaying) or nameof(PlaybackStore.ActiveOutputTarget))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                SyncHeroCard();
                if (e.PropertyName == nameof(PlaybackStore.CurrentTrack)) RenderQuickPicks(reshuffle: false);
            });
        }
    }

    /// <summary>歌手、专辑缺哪个就省哪个，不留孤零零的「 · 」。</summary>
    private static string Byline(params string?[] parts) =>
        string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));

    private void SyncHeroCard()
    {
        var store = _services.PlaybackStore;
        var track = store.CurrentTrack ?? _allTracks.FirstOrDefault();
        if (track is null) return;

        var cover = BrandAssets.CoverFor(track.CoverUri, track.AlbumTitle ?? track.Title);
        HeroCoverImage.Source = cover;
        HeroBackdrop.Background = new ImageBrush
        {
            ImageSource = cover,
            Stretch = Stretch.UniformToFill,
            RelativeTransform = new ScaleTransform { CenterX = 0.5, CenterY = 0.5, ScaleX = 1.5, ScaleY = 1.5 },
        };
        HeroTrackTitle.Text = track.Title;
        var byline = Byline(track.ArtistName, track.AlbumTitle);
        HeroTrackMeta.Text = byline;
        HeroTrackMeta.Visibility = byline.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var spec = track.AudioSpecLabel;
        HeroSpecText.Text = spec;
        HeroSpecChip.Visibility = string.IsNullOrWhiteSpace(spec) ? Visibility.Collapsed : Visibility.Visible;
        HeroStateLabel.Text = store.IsPlaying
            ? $"正在播放 · {store.ActiveOutputTarget.Name}"
            : $"准备就绪 · {store.ActiveOutputTarget.Name}";
        HeroPlayIcon.Glyph = store.IsPlaying ? "" : "";
        HeroPlayText.Text = store.IsPlaying ? "暂停" : "继续播放";

        var p = _services.ThemeManager.CurrentPalette;
        _heroBars?.Stop();
        _heroBars = LiveBars(HeroLiveBars, p.Stone, store.IsPlaying);
    }

    /// <summary>三根会跳的小音柱：在放时跟着节奏起伏，停下来就矮矮地趴着。</summary>
    private static Storyboard? LiveBars(Grid host, Color color, bool playing)
    {
        host.Children.Clear();
        host.ColumnSpacing = 2;
        host.ColumnDefinitions.Clear();
        var board = playing ? new Storyboard() : null;
        double[] periods = { 0.46, 0.62, 0.38 };
        double[] rest = { 0.45, 0.8, 0.6 };
        for (var i = 0; i < 3; i++)
        {
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var scale = new ScaleTransform { ScaleY = playing ? 0.3 : rest[i] * 0.5 };
            var bar = new Rectangle
            {
                Fill = new SolidColorBrush(color),
                RadiusX = 1.2,
                RadiusY = 1.2,
                RenderTransformOrigin = new global::Windows.Foundation.Point(0.5, 1),
                RenderTransform = scale,
            };
            Grid.SetColumn(bar, i);
            host.Children.Add(bar);
            if (board is null) continue;
            var anim = new DoubleAnimation
            {
                From = 0.25,
                To = 1,
                Duration = TimeSpan.FromSeconds(periods[i]),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(i * 90),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(anim, scale);
            Storyboard.SetTargetProperty(anim, "ScaleY");
            board.Children.Add(anim);
        }
        board?.Begin();
        return board;
    }

    private Button PillButton(string text, Color ink, Color? fill, bool bold)
    {
        return new Button
        {
            Content = text,
            FontSize = 12,
            Padding = new Thickness(11, 5, 11, 5),
            CornerRadius = new CornerRadius(9),
            Background = fill is { } f ? B(f) : B(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = B(ink),
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        };
    }

    private async Task RenderHomeDevicesAsync()
    {
        var p = _services.ThemeManager.CurrentPalette;
        var speakers = await _services.ApiClient.GetSpeakersAsync();
        var targets = await _services.ActiveRepository.GetOutputTargetsAsync();
        var onlineCount = speakers.Count(s => s.Presence == "online");
        DevicesSummaryText.Text = speakers.Count == 0 ? "暂无音箱" : $"{onlineCount}/{speakers.Count} 在线";
        DevicesSummaryDot.Fill = B(onlineCount > 0 ? p.Ok : p.Ink3);
        DevicesSummaryChip.Background = B(A(onlineCount > 0 ? p.Ok : p.Ink, 0x1E));

        HomeDevicesStack.Children.Clear();
        if (speakers.Count == 0)
        {
            HomeDevicesStack.Children.Add(new TextBlock
            {
                Text = "还没有接入音箱。去「音箱管理」登录小米账号，家里的小爱就会出现在这里。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                LineHeight = 20,
                Margin = new Thickness(0, 10, 0, 0),
                Foreground = B(p.Ink3),
            });
            return;
        }

        foreach (var spk in speakers.Take(3))
        {
            var s = spk;
            var target = targets.FirstOrDefault(t => t.Id == s.DeviceId)
                ?? targets.FirstOrDefault(t => string.Equals(t.Name, s.Name, StringComparison.OrdinalIgnoreCase))
                ?? new OutputTarget(s.DeviceId, s.Name, OutputTargetKind.XiaoAiSpeaker, s.Model, s.Presence == "online", true, s.CurrentTrackTitle);
            var isOnline = s.Presence == "online";
            var playing = isOnline && s.IsPlaying && !string.IsNullOrWhiteSpace(s.CurrentTrackTitle);

            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(8, 9, 8, 9), MinHeight = 58 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tile = new Grid { Width = 40, Height = 40 };
            // 没在放歌时显示一只中性的音箱图标，不用小米品牌图（看着像跳到了小米的应用）
            tile.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(11),
                Opacity = isOnline ? 1 : 0.45,
                Background = B(Color.FromArgb(p.IsDark ? (byte)0x1F : (byte)0x14, p.Ink.R, p.Ink.G, p.Ink.B)),
                Child = string.IsNullOrWhiteSpace(s.CurrentTrackTitle)
                    ? new FontIcon { Glyph = "\uE7F5", FontSize = 18, Foreground = B(p.Ink2) }
                    : new Image { Source = BrandAssets.CoverFor(null, s.CurrentTrackTitle), Stretch = Stretch.UniformToFill },
            });
            // 右下角的在线圆点，描一圈面板底色，像贴在头像上
            tile.Children.Add(new Ellipse
            {
                Width = 11,
                Height = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -2, -2),
                Fill = B(isOnline ? p.Ok : p.Ink3),
                Stroke = B(p.Elevated),
                StrokeThickness = 2,
            });
            row.Children.Add(tile);

            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
            meta.Children.Add(new TextBlock
            {
                Text = s.Name,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = B(p.Ink),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (playing)
            {
                var bars = new Grid { Width = 10, Height = 9, VerticalAlignment = VerticalAlignment.Center };
                LiveBars(bars, p.Stone, true);
                status.Children.Add(bars);
            }
            status.Children.Add(new TextBlock
            {
                Text = !string.IsNullOrWhiteSpace(s.CurrentTrackTitle)
                    ? $"{(s.IsPlaying ? "在放" : "暂停")} · {s.CurrentTrackTitle}"
                    : (isOnline ? $"空闲 · 音量 {s.Volume}%" : "离线"),
                FontSize = 12,
                Foreground = B(playing ? p.Ink2 : p.Ink3),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            meta.Children.Add(status);
            Grid.SetColumn(meta, 1);
            row.Children.Add(meta);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            var viewBtn = PillButton("查看", p.Ink2, null, false);
            async Task ViewDeviceAsync()
            {
                await _services.PlaybackStore.SelectOutputTargetAsync(target);
                _services.MainWindow?.ShowToast($"已切换到查看：{target.Name}（未推歌）");
            }
            viewBtn.Click += async (_, _) => await ViewDeviceAsync();
            btns.Children.Add(viewBtn);

            var pushBtn = PillButton("推歌", p.Stone, A(p.Stone, 0x1C), true);
            pushBtn.IsEnabled = isOnline;
            pushBtn.Click += async (_, _) =>
            {
                var cur = _services.PlaybackStore.CurrentTrack ?? _allTracks.FirstOrDefault();
                if (cur is not null)
                {
                    var ok = await _services.PlaybackStore.PushQueueToTargetAsync(target, new[] { cur }, 0);
                    _services.MainWindow?.ShowToast(ok ? $"已把《{cur.Title}》推至 {target.Name}" : $"推送至 {target.Name} 失败");
                    await RenderHomeDevicesAsync();
                }
            };
            btns.Children.Add(pushBtn);
            Grid.SetColumn(btns, 2);
            row.Children.Add(btns);

            var shell = new Border { CornerRadius = new CornerRadius(14), Background = B(Microsoft.UI.Colors.Transparent), Child = row };
            shell.PointerEntered += (_, _) => shell.Background = B(A(p.Ink, 0x0E));
            shell.PointerExited += (_, _) => shell.Background = B(Microsoft.UI.Colors.Transparent);
            shell.Tapped += async (_, args) =>
            {
                for (var node = args.OriginalSource as DependencyObject; node is not null && node != shell;
                     node = VisualTreeHelper.GetParent(node))
                {
                    if (node is Button) return;
                }
                await ViewDeviceAsync();
            };
            HomeDevicesStack.Children.Add(shell);
        }
    }

    private int _picksRequest;
    private bool _picksPending;
    private bool _picksDrawn;

    /// <summary>
    /// 从整个曲库抽 6 首：先问服务端（和网页、安卓同一套抽法），连不上才从本机已同步的歌里抽。
    /// 本机预览只有最新收录的几十首，只在离线时兜底。新的一批到之前旧的一批留着，不闪空。
    /// </summary>
    private async Task DrawQuickPicksAsync()
    {
        var request = ++_picksRequest;
        IReadOnlyList<TrackItem>? drawn = null;
        if (_services.ActiveRepository is CoreMusicRepository core)
        {
            try { var shelf = await core.GetLibraryShelfAsync(); drawn = shelf?.Picks; OnShelfDrawn(shelf); }
            catch (Exception ex) when (ex is not OperationCanceledException) { TrackFerry.CoreBridge.Diagnostics.DiagLog.W("首页", $"随手翻到的取不到：{ex.Message}"); }
        }
        if (request != _picksRequest) return;
        _picksPending = false;
        _picksDrawn = true;
        // 显示 6 首，播放时整组（服务端给的 12 首）都进队列，和网页一致
        _quickPicks = drawn is { Count: > 0 }
            ? drawn.ToList()
            : _allTracks.OrderBy(_ => Random.Shared.Next()).Take(PicksQueueSize).ToList();
        RenderQuickPicks(reshuffle: false);
    }

    private void RenderQuickPicks(bool reshuffle = true)
    {
        var p = _services.ThemeManager.CurrentPalette;
        if (reshuffle || (_quickPicks.Count == 0 && !_picksDrawn))
        {
            if (!_picksPending || reshuffle)
            {
                _picksPending = true;
                _ = DrawQuickPicksAsync();
            }
            if (_quickPicks.Count == 0) return;
        }
        QuickPickLeftCol.Children.Clear();
        QuickPickRightCol.Children.Clear();

        if (reshuffle)
        {
            // 新的一批还在路上：先照旧显示这一批
        }
        else
        {
            // 仅刷新收藏状态，不打乱当前这批
            var map = _allTracks.ToDictionary(x => x.Id);
            _quickPicks = _quickPicks.Select(x => map.TryGetValue(x.Id, out var latest) ? latest : x).ToList();
        }

        var current = _services.PlaybackStore.CurrentTrack?.Id;
        for (var i = 0; i < Math.Min(PicksShown, _quickPicks.Count); i++)
        {
            var t = _quickPicks[i];
            var idx = i;
            var isCurrent = t.Id == current;

            var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(10, 8, 8, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 序号：悬停时换成播放三角
            var number = new TextBlock
            {
                Text = (i + 1).ToString(),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = B(isCurrent ? p.Stone : p.Ink3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var playGlyph = new FontIcon
            {
                Glyph = "",
                FontSize = 12,
                Foreground = B(p.Stone),
                Opacity = 0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var lead = new Grid();
            lead.Children.Add(number);
            lead.Children.Add(playGlyph);
            grid.Children.Add(lead);

            var cover = new Border
            {
                Width = 48,
                Height = 48,
                CornerRadius = new CornerRadius(10),
                Child = new Image { Source = BrandAssets.CoverFor(t.CoverUri, t.AlbumTitle ?? t.Title, idx), Stretch = Stretch.UniformToFill },
            };
            Grid.SetColumn(cover, 1);
            grid.Children.Add(cover);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
            info.Children.Add(new TextBlock
            {
                Text = t.Title,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = B(isCurrent ? p.Stone : p.Ink),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var byline = Byline(t.ArtistName, t.AlbumTitle);
            if (byline.Length > 0)
            {
                info.Children.Add(new TextBlock { Text = byline, FontSize = 12, Foreground = B(p.Ink3), TextTrimming = TextTrimming.CharacterEllipsis });
            }
            Grid.SetColumn(info, 2);
            grid.Children.Add(info);

            var dur = new TextBlock
            {
                Text = TrackItem.FormatTime(t.Duration),
                FontSize = 12,
                FontFamily = (FontFamily)Application.Current.Resources["TfMonoFont"],
                Foreground = B(p.Ink3),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(dur, 3);
            grid.Children.Add(dur);

            var favBtn = new Button
            {
                Background = B(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6),
                CornerRadius = new CornerRadius(9),
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = t.IsFavorite ? 1 : 0, // 没收藏的心只在悬停时出现，平时不添噪点
                Content = new FontIcon
                {
                    Glyph = t.IsFavorite ? "" : "",
                    FontSize = 13,
                    Foreground = B(t.IsFavorite ? p.Heart : p.Ink2),
                },
            };
            ToolTipService.SetToolTip(favBtn, t.IsFavorite ? "取消收藏" : "收藏");
            favBtn.Click += async (_, _) =>
            {
                await _services.ActiveRepository.ToggleFavoriteAsync(t.Id);
                await LoadLibraryTilesAsync();
                RenderQuickPicks(reshuffle: false);
            };
            Grid.SetColumn(favBtn, 4);
            grid.Children.Add(favBtn);

            var row = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = B(isCurrent ? A(p.Stone, 0x14) : Microsoft.UI.Colors.Transparent),
                Child = grid,
            };
            var rest = row.Background;
            row.PointerEntered += (_, _) =>
            {
                row.Background = B(A(p.Ink, 0x10));
                number.Opacity = 0;
                playGlyph.Opacity = 1;
                favBtn.Opacity = 1;
            };
            row.PointerExited += (_, _) =>
            {
                row.Background = rest;
                number.Opacity = 1;
                playGlyph.Opacity = 0;
                favBtn.Opacity = t.IsFavorite ? 1 : 0;
            };
            row.Tapped += async (_, args) =>
            {
                for (var node = args.OriginalSource as DependencyObject; node is not null && node != row;
                     node = VisualTreeHelper.GetParent(node))
                {
                    if (node is Button) return;
                }
                await _services.PlaybackStore.PlayQueueAsync(_quickPicks, idx);
            };

            if (i < 3) QuickPickLeftCol.Children.Add(row);
            else QuickPickRightCol.Children.Add(row);
        }
    }

    private void OnShuffleQuickPicksClick(object sender, RoutedEventArgs e)
    {
        var spin = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = TimeSpan.FromMilliseconds(520),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(spin, ShuffleSpin);
        Storyboard.SetTargetProperty(spin, "Angle");
        var board = new Storyboard();
        board.Children.Add(spin);
        board.Begin();
        RenderQuickPicks(reshuffle: true);
    }

    private void OnOpenStageTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => _services.MainWindow?.OpenImmersiveOverlay("split");

    /// <summary>唱片和歌单共用的封面卡：无框、带投影，悬停时整张浮起。</summary>
    private FrameworkElement CoverTile(ImageSource? source, string title, string subtitle, Action open)
    {
        var p = _services.ThemeManager.CurrentPalette;
        var art = new Border
        {
            Width = 176,
            Height = 176,
            CornerRadius = new CornerRadius(16),
            Background = B(A(p.Ink, 0x0C)),
            Shadow = (ThemeShadow)Resources["SharedShadow"],
            Child = new Image { Source = source, Stretch = Stretch.UniformToFill },
        };
        var stack = new StackPanel { Width = 176, Spacing = 4 };
        stack.Children.Add(art);
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Margin = new Thickness(2, 8, 2, 0),
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = B(p.Ink),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = subtitle,
                Margin = new Thickness(2, 0, 2, 0),
                FontSize = 12.5,
                Foreground = B(p.Ink3),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        art.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(240) };
        art.Translation = new Vector3(0, 0, 10);
        var hit = new Grid { Background = B(Microsoft.UI.Colors.Transparent), Children = { stack } };
        hit.PointerEntered += (_, _) => art.Translation = new Vector3(0, -6, 30);
        hit.PointerExited += (_, _) => art.Translation = new Vector3(0, 0, 10);
        hit.Tapped += (_, _) => open();
        return hit;
    }

    /// <summary>服务端从全部有封面的专辑里抽的一批；拿到之前（或离线）用本机最新的那批。</summary>
    private IReadOnlyList<AlbumItem> _wallAlbums = Array.Empty<AlbumItem>();

    private void OnShelfDrawn((IReadOnlyList<TrackItem> Picks, IReadOnlyList<AlbumItem> Wall)? shelf)
    {
        if (shelf is not { Wall.Count: > 0 } got) return;
        _wallAlbums = got.Wall.Take(16).ToList();
        RenderAlbumsRail();
    }

    private void RenderAlbumsRail()
    {
        AlbumsRail.Children.Clear();
        var albums = _wallAlbums.Count > 0 ? _wallAlbums : _albums;
        for (var i = 0; i < albums.Count; i++)
        {
            var album = albums[i];
            AlbumsRail.Children.Add(CoverTile(
                BrandAssets.CoverFor(album.CoverUri, album.Title, i),
                album.Title,
                album.ArtistName,
                () => Frame.Navigate(typeof(AlbumDetailPage), album)));
        }
    }

    private void RenderPlaylistsRail()
    {
        PlaylistsRail.Children.Clear();
        for (var i = 0; i < _playlists.Count; i++)
        {
            var pl = _playlists[i];
            PlaylistsRail.Children.Add(CoverTile(
                BrandAssets.CoverFor(pl.CoverUri, pl.Name, i),
                pl.Name,
                $"{pl.TrackIds.Count} 首",
                () => Frame.Navigate(typeof(PlaylistDetailPage), pl)));
        }
    }

    private void OnAlbumsRailStep(object sender, RoutedEventArgs e) => RailScroll.Step(AlbumsScroll, sender);
    private void OnPlaylistsRailStep(object sender, RoutedEventArgs e) => RailScroll.Step(PlaylistsScroll, sender);

    private async void OnPlayPicksDirectClick(object sender, RoutedEventArgs e)
    {
        if (_quickPicks.Count == 0) RenderQuickPicks(reshuffle: true);
        if (_quickPicks.Count > 0)
        {
            await _services.PlaybackStore.PlayQueueAsync(_quickPicks, 0);
            _services.MainWindow?.ShowToast($"正在播放随手翻到的 {_quickPicks.Count} 首");
        }
    }

    private void OnQuickFavoritesClick(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(LibraryPage), "favorites");
    private void OnQuickChartsClick(object sender, RoutedEventArgs e) => _services.MainWindow?.NavigateToSection("charts");
    private void OnQuickWallClick(object sender, RoutedEventArgs e) => _services.MainWindow?.NavigateToSection("library");
    private void OnQuickFlowClick(object sender, RoutedEventArgs e) => _services.MainWindow?.NavigateToSection("flow");
    private void OnQuickSayClick(object sender, RoutedEventArgs e) => _services.MainWindow?.NavigateToSection("say");
    private void OnQuickEqClick(object sender, RoutedEventArgs e) => _services.MainWindow?.OpenEqualizerPanel();

    private async void OnHeroPlayToggleClick(object sender, RoutedEventArgs e)
    {
        if (_services.PlaybackStore.CurrentTrack is null && _allTracks.Count > 0)
        {
            await _services.PlaybackStore.PlayQueueAsync(_allTracks, 0);
            return;
        }
        await _services.PlaybackStore.TogglePlayPauseAsync();
    }

    private void OnOpenStageClick(object sender, RoutedEventArgs e) => _services.MainWindow?.OpenImmersiveOverlay("split");

    private async void OnOpenHeroCommentsClick(object sender, RoutedEventArgs e)
    {
        var track = _services.PlaybackStore.CurrentTrack ?? _allTracks.FirstOrDefault();
        if (track is not null && _services.MainWindow is not null)
        {
            await _services.MainWindow.OpenCommentsDrawerAsync(track);
        }
    }

    private void OnOpenSpeakersClick(object sender, RoutedEventArgs e) => _services.MainWindow?.NavigateToSection("speakers");
    private void OnViewAllTracksClick(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(LibraryPage), "tracks");
    private void OnViewAllAlbumsClick(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(LibraryPage), "albums");
    private void OnViewAllPlaylistsClick(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(LibraryPage), "playlists");
}
