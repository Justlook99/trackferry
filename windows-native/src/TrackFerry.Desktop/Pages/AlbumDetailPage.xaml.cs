using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TrackFerry.CoreBridge.Models;
using TrackFerry.Desktop.Services;

namespace TrackFerry.Desktop.Pages;

public sealed partial class AlbumDetailPage : Page
{
    private readonly AppServices _services = AppServices.Instance;
    private AlbumItem? _album;
    private IReadOnlyList<TrackItem> _tracks = Array.Empty<TrackItem>();

    public AlbumDetailPage()
    {
        InitializeComponent();
        if (!_services.CanUseHomeControl) PushAlbumBtn.Visibility = Visibility.Collapsed;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var albumId = e.Parameter switch
        {
            AlbumItem a => a.Id,
            string s when !string.IsNullOrWhiteSpace(s) => s,
            _ => "tf-alb-01"
        };
        using (_services.MainWindow?.BeginLoading("正在读取专辑…"))
        {
            _album = e.Parameter as AlbumItem ?? await _services.ActiveRepository.GetAlbumAsync(albumId);
            _tracks = await _services.ActiveRepository.GetAlbumTracksAsync(albumId);
        }

        if (_album is not null)
        {
            AlbumMetaTag.Text = $"{_album.Genre} · {_album.Year} · {_tracks.Count} 首";
            AlbumTitleText.Text = _album.Title;
            AlbumArtistText.Text = _album.ArtistName;
            AlbumDescText.Text = _album.Description;
            AlbumCoverImage.Source = BrandAssets.CoverFor(_album.CoverUri, _album.Title);
        }

        AlbumTrackTable.BindTracks(_tracks);
    }

    private async void OnPlayAlbumClick(object sender, RoutedEventArgs e)
    {
        if (_tracks.Count > 0) await _services.PlaybackStore.PlayQueueAsync(_tracks, 0);
    }

    private async void OnPushAlbumClick(object sender, RoutedEventArgs e)
    {
        var targets = await _services.ActiveRepository.GetOutputTargetsAsync();
        var flyout = new MenuFlyout();
        foreach (var target in targets.Where(t => t.Kind != OutputTargetKind.LocalDesktop))
        {
            var t = target;
            var item = new MenuFlyoutItem { Text = $"推送整张到 {t.Name}" };
            item.Click += async (_, _) =>
            {
                if (_tracks.Count > 0)
                {
                    var ok = await _services.PlaybackStore.PushQueueToTargetAsync(t, _tracks, 0, _album?.Title);
                    _services.MainWindow?.ShowToast(ok ? $"已将整张专辑《{_album?.Title}》（{_tracks.Count} 首）推送至 {t.Name}" : $"推送至 {t.Name} 失败");
                }
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt(PushAlbumBtn);
    }

    private async void OnDownloadAlbumClick(object sender, RoutedEventArgs e)
    {
        var result = await _services.ActiveRepository.DownloadSelectionAsync(_tracks);
        _services.MainWindow?.ShowToast(result);
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }
}
