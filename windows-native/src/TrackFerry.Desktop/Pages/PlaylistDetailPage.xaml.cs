using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TrackFerry.CoreBridge.Models;
using TrackFerry.CoreBridge.Data;
using TrackFerry.Desktop.Services;

namespace TrackFerry.Desktop.Pages;

public sealed partial class PlaylistDetailPage : Page
{
    private readonly AppServices _services = AppServices.Instance;
    private PlaylistItem? _playlist;
    private IReadOnlyList<TrackItem> _tracks = Array.Empty<TrackItem>();

    public PlaylistDetailPage()
    {
        InitializeComponent();
        if (!_services.CanUseHomeControl) PushPlaylistBtn.Visibility = Visibility.Collapsed;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var playlistId = e.Parameter switch
        {
            PlaylistItem p => p.Id,
            string s when !string.IsNullOrWhiteSpace(s) => s,
            _ => "tf-pl-01"
        };
        using (_services.MainWindow?.BeginLoading("正在读取歌单…"))
        {
            _playlist = e.Parameter as PlaylistItem ?? await _services.ActiveRepository.GetPlaylistAsync(playlistId);
            try
            {
                if (_services.ActiveRepository is CoreMusicRepository repository)
                {
                    var detail = await repository.GetPlaylistDetailAsync(playlistId);
                    _tracks = detail.Tracks;
                    if (_playlist is not null && detail.Index >= 0)
                        _playlist = _playlist with { LastPlayedTrackId = _tracks[detail.Index].Id,
                            LastPlayedPosition = detail.Position, LastPlayedIndex = detail.Index };
                }
                else _tracks = await _services.ActiveRepository.GetPlaylistTracksAsync(playlistId);
            }
            catch (InvalidOperationException error)
            {
                _services.MainWindow?.ShowToast(error.Message);
                return;
            }
        }

        if (_playlist is not null)
        {
            var mgrSuffix = !string.IsNullOrWhiteSpace(_playlist.ManagersLabel)
                ? $" · 由 {_playlist.ManagersLabel} 管理"
                : string.Empty;
            PlaylistMetaTag.Text = $"精选歌单 · {_tracks.Count} 首{mgrSuffix}";
            PlaylistTitleText.Text = _playlist.Name;
            PlaylistDescText.Text = _playlist.Description;
            PlaylistCoverImage.Source = BrandAssets.PlaylistCover(_playlist.CoverUri);

            if (!string.IsNullOrEmpty(_playlist.LastPlayedTrackId))
            {
                var lastTrack = _tracks.FirstOrDefault(t => t.Id == _playlist.LastPlayedTrackId);
                if (lastTrack is not null)
                {
                    ResumeBannerText.Text = $"跨端进度记忆 · 上次听到《{lastTrack.Title}》({TrackItem.FormatTime(_playlist.LastPlayedPosition)})";
                    ResumeBanner.Visibility = Visibility.Visible;
                }
            }
        }

        PlaylistTrackTable.BindTracks(_tracks, _playlist?.Id);
    }

    private async void OnPlayFromStartClick(object sender, RoutedEventArgs e)
    {
        if (_tracks.Count > 0) await _services.PlaybackStore.PlayQueueAsync(_tracks, 0, _playlist?.Id);
    }

    private async void OnPushPlaylistClick(object sender, RoutedEventArgs e)
    {
        var targets = await _services.ActiveRepository.GetOutputTargetsAsync();
        var flyout = new MenuFlyout();
        foreach (var target in targets.Where(t => t.Kind != OutputTargetKind.LocalDesktop))
        {
            var t = target;
            var item = new MenuFlyoutItem { Text = $"推送歌单到 {t.Name}" };
            item.Click += async (_, _) =>
            {
                if (_tracks.Count > 0)
                {
                    var ok = await _services.PlaybackStore.PushQueueToTargetAsync(t, _tracks, 0, _playlist?.Name, _playlist?.Id);
                    _services.MainWindow?.ShowToast(ok ? $"已将整张歌单「{_playlist?.Name}」（{_tracks.Count} 首）推送至 {t.Name}" : $"推送至 {t.Name} 失败");
                }
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt(PushPlaylistBtn);
    }

    private async void OnResumeProgressClick(object sender, RoutedEventArgs e)
    {
        if (_playlist is null || _tracks.Count == 0) return;
        var idx = _playlist.LastPlayedIndex;
        if (idx < 0 || idx >= _tracks.Count)
            idx = Math.Max(0, _tracks.ToList().FindIndex(track => track.Id == _playlist.LastPlayedTrackId));
        await _services.PlaybackStore.PlayQueueAsync(_tracks, idx, _playlist.Id, _playlist.LastPlayedPosition);
    }

    private async void OnDownloadAllClick(object sender, RoutedEventArgs e)
    {
        var result = await _services.ActiveRepository.DownloadSelectionAsync(_tracks);
        _services.MainWindow?.ShowToast(result);
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }
}
