using TrackFerry.CoreBridge.Data;
using TrackFerry.CoreBridge.Models;

namespace TrackFerry.CoreBridge.State;

/// <summary>
/// 正在放的歌的真实音质，和网页、安卓一样向服务端 /api/tech 读。
/// 在线歌开播前不知道格式，服务端取到音频后才有，所以没读准时每 3 秒再读一次，最多 6 次。
/// </summary>
public sealed partial class PlaybackStore
{
    private long _qualityRequest;
    private string? _qualityTrackId;

    /// <summary>当前这首的音质简写（如 FLAC 24/96、MP3 320k）；没读到时为 null，界面用曲目自带的。</summary>
    public string? CurrentQuality { get; private set; }

    public event EventHandler<string?>? CurrentQualityChanged;

    /// <summary>界面显示的音质：读到真实音质用它，否则用曲目自带的。</summary>
    public string QualityFor(TrackItem track) =>
        CurrentQuality is { Length: > 0 } q && CurrentTrack?.Id == track.Id ? q : track.QualityBadge;

    private void RefreshQuality(TrackItem? track)
    {
        // 同一首歌重复通知（换页、换输出）不重读
        if (track?.Id == _qualityTrackId && track is not null) return;
        _qualityTrackId = track?.Id;
        var request = Interlocked.Increment(ref _qualityRequest);
        SetQuality(null);
        var api = _apiClient;
        if (track is null || api is null || track.IsMissing) return;
        _ = FetchQualityAsync(api, track, request);
    }

    private async Task FetchQualityAsync(ITrackFerryApiClient api, TrackItem track, long request)
    {
        var online = !long.TryParse(track.Id, out _);
        for (var tries = 0; tries < 6 && request == Interlocked.Read(ref _qualityRequest); tries++)
        {
            SongTech? tech;
            try { tech = await api.GetSongTechAsync(track.Id).ConfigureAwait(false); }
            catch { tech = null; }
            if (tech is null) return;
            if (request != Interlocked.Read(ref _qualityRequest)) return;
            var label = tech.ShortLabel;
            if (label.Length > 0) RunOnUi(() => { if (request == Interlocked.Read(ref _qualityRequest)) SetQuality(label); });
            if (tech.Known || !online) return;
            await Task.Delay(3000).ConfigureAwait(false);
        }
    }

    private void SetQuality(string? label)
    {
        if (CurrentQuality == label) return;
        CurrentQuality = label;
        CurrentQualityChanged?.Invoke(this, label);
    }
}
