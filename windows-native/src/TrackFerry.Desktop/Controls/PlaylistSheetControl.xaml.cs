using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TrackFerry.CoreBridge.Models;
using TrackFerry.Desktop.Services;
using Windows.System;

namespace TrackFerry.Desktop.Controls;

public sealed partial class PlaylistSheetControl : UserControl
{
    private sealed record DestSource(string Id, string Name, string Hint, int MaxLen);

    private static readonly DestSource[] DestSources =
    {
        new("local", "TrackFerry 本地", "存在这台 NAS 上，曲库的歌、在线的歌都能放；榜单存成歌单也用它。", 40),
        new("feiniu", "飞牛音乐", "保存到飞牛音乐服务器歌单（歌单名最多 32 字）。", 32),
        new("navidrome", "Navidrome", "保存到 Navidrome 曲库歌单。", 40),
        new("jellyfin", "Jellyfin", "保存到 Jellyfin 曲库歌单。", 40),
        new("emby", "Emby", "保存到 Emby 曲库歌单。", 40),
    };

    private readonly AppServices _services = AppServices.Instance;
    private readonly List<(PlaylistItem Playlist, string SourceId, string SourceName)> _allPlaylists = new();
    private TrackItem? _pendingTrack;
    private bool _createOnlyMode;
    private string _filterSource = "all";
    private string _newListDestId = "local";

    public bool IsOpen => Visibility == Visibility.Visible;
    public event EventHandler? PlaylistsMutated;

    public PlaylistSheetControl()
    {
        InitializeComponent();
        var shadow = new ThemeShadow();
        SheetCard.Shadow = shadow;
        SheetCard.Translation = new Vector3(0, 0, 16);
    }

    public async Task OpenAddToAsync(TrackItem track)
    {
        _pendingTrack = track;
        _createOnlyMode = false;
        _filterSource = "all";
        _newListDestId = "local";

        SheetTitleText.Text = $"把《{track.Title}》加入";
        OnlineNoteText.Visibility = IsOnlineTrack(track) ? Visibility.Visible : Visibility.Collapsed;

        await ReloadPlaylistsAsync();
        ShowPickView();
        Visibility = Visibility.Visible;
    }

    public void OpenNewPlaylist(string initialDestId = "local")
    {
        _pendingTrack = null;
        _createOnlyMode = true;
        _newListDestId = DestSources.Any(d => d.Id == initialDestId) ? initialDestId : "local";

        SheetTitleText.Text = "新建歌单";
        ShowNewListForm();
        Visibility = Visibility.Visible;
    }

    public void Close() => Visibility = Visibility.Collapsed;

    public void RefreshTheme()
    {
        if (!IsOpen) return;
        if (NewListForm.Visibility == Visibility.Visible) RenderNewListDestChips();
        else
        {
            RenderSourceFilterChips();
            RenderPickList();
        }
    }

    private static bool IsOnlineTrack(TrackItem track) => track.IsOnlineSource;

    private HashSet<string> _enabledDestIds = new(StringComparer.OrdinalIgnoreCase) { "local" };

    private async Task ReloadPlaylistsAsync()
    {
        var list = await _services.ActiveRepository.GetPlaylistsAsync();
        _allPlaylists.Clear();
        _enabledDestIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "local" };
        foreach (var pl in list)
        {
            if (pl.IsReadOnly) continue;
            var srcId = ResolvePlaylistSourceId(pl);
            var srcName = DestSources.FirstOrDefault(d => d.Id == srcId)?.Name ?? srcId;
            _allPlaylists.Add((pl, srcId, srcName));
            _enabledDestIds.Add(srcId);
        }
        // 同时按真实服务端已启用曲库动态补充可选建单目标（过滤未启用的曲库）
        if (!_services.IsSandboxMode)
        {
            try
            {
                var snap = await _services.ApiClient.GetServerSettingsAsync();
                if (snap.FeiniuEnabled) _enabledDestIds.Add("feiniu");
                if (snap.MediaServers is not null)
                {
                    foreach (var ms in snap.MediaServers.Where(m => m.Linked && m.Ready))
                    {
                        _enabledDestIds.Add(ms.Kind.ToLowerInvariant());
                    }
                }
            }
            catch { }
        }
        else
        {
            _enabledDestIds.Add("feiniu");
            _enabledDestIds.Add("navidrome");
        }
        if (!_enabledDestIds.Contains(_newListDestId))
        {
            _newListDestId = "local";
        }
    }

    private static string ResolvePlaylistSourceId(PlaylistItem pl)
    {
        if (!string.IsNullOrWhiteSpace(pl.SourceKind) && pl.SourceKind != "server")
        {
            return pl.SourceKind.ToLowerInvariant();
        }
        var tilde = pl.Id.IndexOf('~');
        if (tilde > 0) return pl.Id[..tilde].ToLowerInvariant();
        var colon = pl.Id.IndexOf(':');
        if (colon > 0) return pl.Id[..colon].ToLowerInvariant();
        return "local";
    }

    private void ShowPickView()
    {
        PickerHeaderStack.Visibility = Visibility.Visible;
        PickListScroll.Visibility = Visibility.Visible;
        NewListForm.Visibility = Visibility.Collapsed;
        RenderSourceFilterChips();
        RenderPickList();
    }

    private void ShowNewListForm()
    {
        PickerHeaderStack.Visibility = Visibility.Collapsed;
        PickListScroll.Visibility = Visibility.Collapsed;
        NewListForm.Visibility = Visibility.Visible;
        NewListNameBox.Text = string.Empty;
        NewListErrorText.Visibility = Visibility.Collapsed;
        CreateListSubmitBtn.Content = _pendingTrack is not null ? "创建并加入" : "创建歌单";
        RenderNewListDestChips();
        NewListNameBox.Focus(FocusState.Programmatic);
    }

    private void RenderSourceFilterChips()
    {
        var p = _services.ThemeManager.CurrentPalette;
        SourceFilterBar.Children.Clear();

        var items = new List<(string Id, string Name)> { ("all", "全部歌单") };
        foreach (var d in DestSources)
        {
            if (d.Id == "local" || _allPlaylists.Any(x => x.SourceId == d.Id))
            {
                items.Add((d.Id, d.Name));
            }
        }

        foreach (var item in items)
        {
            var target = item;
            var active = _filterSource == target.Id;
            var btn = new Button
            {
                Content = target.Name,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 4, 11, 4),
                FontSize = 12,
                Background = new SolidColorBrush(active ? p.Stone : p.Bg),
                Foreground = new SolidColorBrush(active ? p.Bg : p.Ink2),
                BorderBrush = new SolidColorBrush(active ? p.Stone : p.Line),
                BorderThickness = new Thickness(1)
            };
            btn.Click += (_, _) =>
            {
                _filterSource = target.Id;
                RenderSourceFilterChips();
                RenderPickList();
            };
            SourceFilterBar.Children.Add(btn);
        }
    }

    private void RenderPickList()
    {
        var p = _services.ThemeManager.CurrentPalette;
        PickListStack.Children.Clear();

        // 首项：1:1 Web .pick-new「新建歌单 · 建好就把这首放进去」
        var newRow = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 10, 12, 10) };
        newRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        newRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var addIcon = new MorphIcon { Kind = IconKind.Add, Size = 15, Foreground = new SolidColorBrush(p.Bg) };
        newRow.Children.Add(new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(p.Stone),
            Child = addIcon
        });
        var newMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        newMeta.Children.Add(new TextBlock { Text = "新建歌单", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(p.Ink) });
        newMeta.Children.Add(new TextBlock { Text = "建好就把这首放进去", FontSize = 11.5, Foreground = new SolidColorBrush(p.Ink3) });
        Grid.SetColumn(newMeta, 1);
        newRow.Children.Add(newMeta);

        var newCard = new Border
        {
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(p.Bg),
            BorderBrush = new SolidColorBrush(p.Line),
            BorderThickness = new Thickness(1),
            Child = newRow
        };
        newCard.PointerEntered += (_, _) => { addIcon.SetActive(true); newCard.BorderBrush = new SolidColorBrush(p.Stone); };
        newCard.PointerExited += (_, _) => { addIcon.SetActive(false); newCard.BorderBrush = new SolidColorBrush(p.Line); };
        newCard.Tapped += (_, _) =>
        {
            _newListDestId = _filterSource == "all" ? "local" : _filterSource;
            ShowNewListForm();
        };
        PickListStack.Children.Add(newCard);

        // 过滤后的现有歌单
        var filtered = _filterSource == "all"
            ? _allPlaylists
            : _allPlaylists.Where(x => x.SourceId == _filterSource).ToList();

        if (filtered.Count == 0)
        {
            PickListStack.Children.Add(new TextBlock
            {
                Text = "这个曲库还没有歌单。",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(p.Ink3),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 18, 0, 6)
            });
            return;
        }

        for (var i = 0; i < filtered.Count; i++)
        {
            var entry = filtered[i];
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 9, 12, 9) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(9),
                BorderBrush = new SolidColorBrush(p.Line),
                BorderThickness = new Thickness(1),
                Child = new Image { Source = BrandAssets.CoverFor(entry.Playlist.CoverUri, entry.Playlist.Name, i), Stretch = Stretch.UniformToFill }
            });

            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            meta.Children.Add(new TextBlock { Text = entry.Playlist.Name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(p.Ink), TextTrimming = TextTrimming.CharacterEllipsis });
            meta.Children.Add(new TextBlock { Text = $"{entry.SourceName} · {entry.Playlist.DisplayTrackCount} 首", FontSize = 11.5, Foreground = new SolidColorBrush(p.Ink3) });
            Grid.SetColumn(meta, 1);
            row.Children.Add(meta);

            var card = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(p.Bg),
                BorderBrush = new SolidColorBrush(p.Line),
                BorderThickness = new Thickness(1),
                Child = row
            };
            card.PointerEntered += (_, _) => card.BorderBrush = new SolidColorBrush(p.Stone);
            card.PointerExited += (_, _) => card.BorderBrush = new SolidColorBrush(p.Line);
            card.Tapped += async (_, _) => await CommitAddToPlaylistAsync(entry.Playlist, entry.SourceId);
            PickListStack.Children.Add(card);
        }
    }

    private void RenderNewListDestChips()
    {
        var p = _services.ThemeManager.CurrentPalette;
        NewListDestBar.Children.Clear();

        var visibleDests = DestSources.Where(d => _enabledDestIds.Contains(d.Id)).ToList();
        if (visibleDests.Count == 0) visibleDests.Add(DestSources[0]);
        if (!visibleDests.Any(d => d.Id == _newListDestId)) _newListDestId = visibleDests[0].Id;

        foreach (var dest in visibleDests)
        {
            var target = dest;
            var active = _newListDestId == target.Id;
            var btn = new Button
            {
                Content = target.Name,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12,
                Background = new SolidColorBrush(active ? p.Stone : p.Bg),
                Foreground = new SolidColorBrush(active ? p.Bg : p.Ink2),
                BorderBrush = new SolidColorBrush(active ? p.Stone : p.Line),
                BorderThickness = new Thickness(1)
            };
            btn.Click += (_, _) =>
            {
                _newListDestId = target.Id;
                NewListNameBox.MaxLength = target.MaxLen;
                NewListDestHint.Text = target.Hint;
                RenderNewListDestChips();
            };
            NewListDestBar.Children.Add(btn);
        }

        var current = DestSources.First(d => d.Id == _newListDestId);
        NewListNameBox.MaxLength = current.MaxLen;
        NewListDestHint.Text = current.Hint;
    }

    private async Task CommitAddToPlaylistAsync(PlaylistItem playlist, string destSourceId)
    {
        var track = _pendingTrack;
        if (track is null) return;

        Close();
        if (IsOnlineTrack(track) && destSourceId != "local")
        {
            _services.MainWindow?.ShowToast($"正在提交转存《{track.Title}》，入库后将自动写入「{playlist.Name}」…");
            var res = await _services.ApiClient.AcquireTrackForPlaylistsAsync(track, new[] { playlist.Id });
            _services.MainWindow?.ShowToast(res.Message);
        }
        else
        {
            var res = await _services.ApiClient.AddTrackToServerPlaylistsAsync(new[] { playlist.Id }, track);
            if (_services.IsSandboxMode)
            {
                await _services.ActiveRepository.AddTrackToPlaylistAsync(playlist.Id, track.Id);
            }
            _services.MainWindow?.ShowToast(res.Message);
        }
        PlaylistsMutated?.Invoke(this, EventArgs.Empty);
    }

    private async void OnConfirmCreateListClick(object sender, RoutedEventArgs e)
    {
        var name = NewListNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            NewListErrorText.Text = "请输入歌单名称。";
            NewListErrorText.Visibility = Visibility.Visible;
            return;
        }

        var dest = DestSources.First(d => d.Id == _newListDestId);
        PlaylistItem? created;
        if (_services.IsSandboxMode)
        {
            created = await _services.ActiveRepository.CreatePlaylistAsync(name, $"保存于 {dest.Name}");
        }
        else
        {
            var (ok, srvPl, msg) = await _services.ApiClient.CreateServerPlaylistAsync(name, dest.Id);
            if (!ok || srvPl is null)
            {
                NewListErrorText.Text = msg;
                NewListErrorText.Visibility = Visibility.Visible;
                return;
            }
            created = srvPl;
        }
        PlaylistsMutated?.Invoke(this, EventArgs.Empty);

        if (_pendingTrack is not null)
        {
            await CommitAddToPlaylistAsync(created, dest.Id);
        }
        else
        {
            Close();
            _services.MainWindow?.ShowToast($"已新建{dest.Name}歌单「{created.Name}」");
        }
    }

    private void OnCancelNewListClick(object sender, RoutedEventArgs e)
    {
        if (_createOnlyMode) Close();
        else ShowPickView();
    }

    private void OnNewListNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            OnConfirmCreateListClick(sender, new RoutedEventArgs());
        }
    }

    private void OnBackdropTapped(object sender, TappedRoutedEventArgs e) => Close();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
