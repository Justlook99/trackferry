using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TrackFerry.CoreBridge.Models;
using TrackFerry.Desktop.Services;

namespace TrackFerry.Desktop.Pages;

public sealed partial class ConsoleHubPage : Page
{
    private readonly AppServices _services = AppServices.Instance;

    public ConsoleHubPage()
    {
        InitializeComponent();
        XiaomiIconImg.Source = BrandAssets.SourceIcon("xiaomi");
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var tab = e.Parameter as string;
        if (string.IsNullOrWhiteSpace(tab) || tab == "more")
        {
            ShowMoreIndex();
        }
        else
        {
            SelectTab(tab);
        }
    }

    private async Task RefreshSummariesAsync()
    {
        var speakers = await _services.ApiClient.GetSpeakersAsync();
        var online = speakers.Count(s => string.Equals(s.Presence, "online", StringComparison.OrdinalIgnoreCase));
        SpeakersStateBadge.Text = speakers.Count == 0 ? "未同步" : $"{online}/{speakers.Count} 在线";
        SpeakersAlertDot.Visibility = online == 0 ? Visibility.Visible : Visibility.Collapsed;

        var flows = await _services.ApiClient.GetRecentFlowsAsync();
        if (flows.Count > 0)
        {
            var latest = flows[0];
            var source = latest.MatchedSource == "library" ? "曲库" : SourceNames.Of(latest.MatchedSource);
            FlowSummaryText.Text = $"上次点歌「{latest.SpokenText}」 · {source} · {latest.TotalMs} ms";
        }

        ConnectionSummaryText.Text = _services.ApiClient.IsSandbox
            ? "还没连接服务器"
            : $"已连接 {_services.ApiClient.BaseUrl}";
    }

    public void ShowMoreIndex()
    {
        MoreIndexView.Visibility = Visibility.Visible;
        SubPageHost.Visibility = Visibility.Collapsed;
        _ = RefreshSummariesAsync();
    }

    public void SelectTab(string tab)
    {
        var (title, pageType) = tab switch
        {
            "speakers" => ("音箱", typeof(SpeakersPage)),
            "tv" => ("电视和投放", typeof(TvCastPage)),
            "flow" => ("流转", typeof(FlowPage)),
            "say" => ("怎么说", typeof(SayPage)),
            "downloads" => ("离线下载与缓存", typeof(DownloadsPage)),
            "connection" => ("连接服务器", typeof(ConnectionPage)),
            "partners" => ("同路人", typeof(PartnersPage)),
            "diagnostics" => ("诊断日志", typeof(DiagnosticsPage)),
            _ => ("设置", typeof(SettingsPage))
        };

        TrackFerry.CoreBridge.Diagnostics.DiagLog.I("页面", $"更多 / {title}");
        SubPageTitleText.Text = title;
        MoreIndexView.Visibility = Visibility.Collapsed;
        SubPageHost.Visibility = Visibility.Visible;
        HubFrame.Navigate(pageType);
    }

    private void OnMoreItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase btn && btn.Tag is string tab)
        {
            SelectTab(tab);
        }
    }

    private void OnBackToMoreClick(object sender, RoutedEventArgs e) => ShowMoreIndex();
}
