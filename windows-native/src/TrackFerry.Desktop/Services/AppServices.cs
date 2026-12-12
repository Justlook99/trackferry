using System.Text.Json;
using TrackFerry.CoreBridge.Audio;
using TrackFerry.CoreBridge.Data;
using TrackFerry.CoreBridge.Models;
using TrackFerry.CoreBridge.Native;
using TrackFerry.CoreBridge.State;
using TrackFerry.Desktop.SystemIntegration;
using TrackFerry.Desktop.Windows;

namespace TrackFerry.Desktop.Services;

/// <summary>
/// 应用级服务容器：统一装配单一状态源、同源仓储、双鉴权客户端、音频引擎、频谱读取器、主题管理与持久化偏好。
/// </summary>
public sealed class AppServices : IDisposable
{
    private sealed class LocalPrefsDto
    {
        public bool MinimizeToTrayOnClose { get; set; } = true;
        /// <summary>关闭主窗口时：ask 每次询问、tray 收到托盘、exit 退出。为空是旧版配置，按每次询问处理。</summary>
        public string? CloseAction { get; set; }
        public bool TrayHintShown { get; set; }
        public bool GlobalHotkeysEnabled { get; set; } = true;
        public bool WaterStageEnabled { get; set; } = true;
        // 以下四项是旧版 5 段配置，只在 Eq 为空时用来迁移
        public bool EqEnabled { get; set; } = true;
        public string? EqPresetId { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public float[]? EqGains { get; set; }
        public float EqStereoWidth { get; set; } = 1.0f;
        /// <summary>10 段起的整套音效设置；为空说明是旧版 5 段配置，读取时按预设名迁移。</summary>
        public EqSettings? Eq { get; set; }
        public string LyricsColorPresetId { get; set; } = "tidal";
        public float LyricsFontSize { get; set; } = 30f;
        public bool LyricsSingleLine { get; set; } = false;
        public bool LyricsShowTranslation { get; set; } = true;
        public bool LyricsEnableOutline { get; set; } = true;
        /// <summary>播放页封面显示：cover / vinyl / pulse / ripple / orbit。</summary>
        public string? StageCoverStyle { get; set; }
        /// <summary>播放页底部音波：bars / blocks / mirror / flow / dots / off。</summary>
        public string? StageWaveStyle { get; set; }
    }

    private sealed class SavedConnectionDto
    {
        public string? ServerId { get; set; }
        public string? LanUrl { get; set; }
        public string? WanUrl { get; set; }
        public string? DeviceToken { get; set; }
        public string? WanQuality { get; set; }
    }

    private static readonly string PrefsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TrackFerry",
        "prefs.json");

    private static readonly string ConnectionPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TrackFerry",
        "connection.json");

    public static AppServices Instance { get; } = new();

    public NetworkRouteManager RouteManager { get; }
    public SandboxMusicRepository SandboxRepository { get; }
    public CoreMusicRepository CoreRepository { get; }
    public IMusicRepository ActiveRepository { get; private set; }
    public SandboxTrackFerryApiClient SandboxApiClient { get; }
    public HttpTrackFerryApiClient? LiveApiClient { get; private set; }
    public ITrackFerryApiClient ApiClient { get; private set; }
    public IAudioEngine AudioEngine { get; }
    public WindowsMediaAudioEngine MediaAudioEngine { get; }
    public AudioSpectrumReader SpectrumReader { get; }
    public PlaybackStore PlaybackStore { get; }
    public ThemeManager ThemeManager { get; }
    internal NativeAppUpdater NativeUpdates { get; } = new();

    public SmtcController? Smtc { get; private set; }
    public GlobalHotkeyManager? Hotkeys { get; private set; }
    public TrayIconManager? TrayIcon { get; private set; }

    public MainWindow? MainWindow { get; private set; }
    public MiniPlayerWindow? MiniPlayerWindow { get; private set; }
    public DetachedQueueWindow? DetachedQueueWindow { get; private set; }
    public DesktopLyricsWindow? DesktopLyricsWindow { get; private set; }

    public bool IsSandboxMode => ReferenceEquals(ActiveRepository, SandboxRepository) || ActiveRepository.IsSandboxMode;
    public ClientMeInfo CurrentMe { get; private set; } = ClientMeInfo.Unconfirmed;
    public bool CanSettings => IsSandboxMode || CurrentMe.Can.Settings;
    public bool CanManageAnyAlarm => IsSandboxMode || CurrentMe.Can.CanManageAnyAlarm;
    public bool CanManageSpeakerAlarm(string deviceId) => IsSandboxMode || CurrentMe.Can.CanManageSpeakerAlarm(deviceId);

    private bool _minimizeToTrayOnClose = true;
    private string _closeAction = "ask";
    private bool _trayHintShown;
    private bool _globalHotkeysEnabled = true;

    private string _stageCoverStyle = "cover";
    private string _stageWaveStyle = "flow";

    /// <summary>播放页封面显示方式。</summary>
    public string StageCoverStyle
    {
        get => _stageCoverStyle;
        set { if (_stageCoverStyle == value) return; _stageCoverStyle = value; SaveLocalPrefs(); }
    }

    /// <summary>播放页底部音波样式。</summary>
    public string StageWaveStyle
    {
        get => _stageWaveStyle;
        set { if (_stageWaveStyle == value) return; _stageWaveStyle = value; SaveLocalPrefs(); }
    }

    /// <summary>关闭主窗口时怎么做：ask / tray / exit。</summary>
    public string CloseAction
    {
        get => _closeAction;
        set
        {
            var v = value is "tray" or "exit" ? value : "ask";
            if (_closeAction == v) return;
            _closeAction = v;
            _minimizeToTrayOnClose = v != "exit";
            SaveLocalPrefs();
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set => CloseAction = value ? "tray" : "exit";
    }

    /// <summary>是否已经告诉过用户「关掉后还在托盘里」；只提示一次。</summary>
    public bool ConsumeTrayHint()
    {
        if (_trayHintShown) return false;
        _trayHintShown = true;
        SaveLocalPrefs();
        return true;
    }

    /// <summary>全局快捷键（在别的程序里也能用的 Ctrl+Alt 组合）。</summary>
    public bool GlobalHotkeysEnabled
    {
        get => _globalHotkeysEnabled;
        set
        {
            if (_globalHotkeysEnabled == value) return;
            _globalHotkeysEnabled = value;
            Hotkeys?.SetEnabled(value);
            SaveLocalPrefs();
        }
    }

    private bool _waterStageEnabled = true;
    public bool WaterStageEnabled
    {
        get => _waterStageEnabled;
        set
        {
            if (_waterStageEnabled == value) return;
            _waterStageEnabled = value;
            SaveLocalPrefs();
        }
    }

    public event EventHandler? RepositoryModeChanged;
    public event EventHandler<bool>? WaterStageEnabledChanged;
    public event EventHandler? EqualizerChanged;
    public event EventHandler<string>? TokenRevoked;

    private CancellationTokenSource? _reconnectLoopCts;
    private int _handlingTokenRevoked;

    public enum StartupResolution
    {
        Connected,
        OfflineReconnectScheduled,
        NeedsConnection,
        Sandbox
    }

    /// <summary>当前整套音效设置（不可变，改动走 UpdateEqualizer）。</summary>
    public EqSettings Eq { get; private set; } = EqSettings.Flat;

    public string LyricsColorPresetId { get; private set; } = "tidal";
    public float LyricsFontSize { get; private set; } = 30f;
    public bool LyricsSingleLine { get; private set; }
    public bool LyricsShowTranslation { get; private set; } = true;
    public bool LyricsEnableOutline { get; private set; } = true;

    public void SaveDesktopLyricsPrefs(string colorPresetId, float fontSize, bool singleLine, bool showTranslation, bool enableOutline)
    {
        LyricsColorPresetId = string.IsNullOrWhiteSpace(colorPresetId) ? "tidal" : colorPresetId;
        LyricsFontSize = Math.Clamp(fontSize, 22f, 46f);
        LyricsSingleLine = singleLine;
        LyricsShowTranslation = showTranslation;
        LyricsEnableOutline = enableOutline;
        SaveLocalPrefs();
    }

    public void UpdateEqualizer(EqSettings settings)
    {
        Eq = settings.Sanitized();
        AudioEngine.ApplyDsp(Eq);
        // 「原声对比」只是临时听一下，不写进配置
        if (!settings.Bypassed) SaveLocalPrefs();
        EqualizerChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<bool> PlayPreviewAudioBytesAsync(byte[] audioBytes, string? contentType = null) =>
        MediaAudioEngine.PlayOneShotBytesAsync(audioBytes, contentType);

    public void SetWaterStageEnabled(bool enabled)
    {
        if (_waterStageEnabled == enabled) return;
        _waterStageEnabled = enabled;
        SaveLocalPrefs();
        WaterStageEnabledChanged?.Invoke(this, enabled);
    }

    private AppServices()
    {
        LoadLocalPrefs();
        RouteManager = new NetworkRouteManager();
        SandboxRepository = new SandboxMusicRepository();
        SandboxApiClient = new SandboxTrackFerryApiClient();
        ApiClient = SandboxApiClient;

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TrackFerry");
        Directory.CreateDirectory(dataDir);

        CoreRepository = new CoreMusicRepository(dataDir, Environment.MachineName, RouteManager, SandboxRepository);
        CoreRepository.TokenRevoked += (_, reason) => HandleTokenRevoked(reason);

        // 启动默认以真实仓储起步，不静默切进演示假数据；演示模式仅由用户主动触发
        ActiveRepository = CoreRepository;

        MediaAudioEngine = new WindowsMediaAudioEngine(DownloadAuthenticatedAudioToFileAsync, () => CoreRepository.StreamCacheNamespace);
        AudioEngine = new NativeAudioEngine(
            MediaAudioEngine,
            MediaAudioEngine.PrepareLocalPlayableFileAsync,
            (track, uri) =>
            {
                var cache = MediaAudioEngine.GetRangeCachePaths(track, uri);
                return (cache.CachedPath, cache.CachePath, CoreRepository.GetStreamBearer(uri));
            });
        AudioEngine.ApplyDsp(Eq);
        SpectrumReader = new AudioSpectrumReader(AudioEngine);
        PlaybackStore = new PlaybackStore(AudioEngine, ActiveRepository, RouteManager, ApiClient);
        ThemeManager = new ThemeManager();
    }

    public void AttachMainWindow(MainWindow mainWindow, IntPtr hwnd)
    {
        MainWindow = mainWindow;
        var dq = mainWindow.DispatcherQueue;
        PlaybackStore.SetUiDispatcher(action =>
        {
            if (dq.HasThreadAccess) action();
            else dq.TryEnqueue(() => action());
        });
        Smtc ??= new SmtcController(PlaybackStore);
        DesktopLyricsWindow ??= new DesktopLyricsWindow(PlaybackStore, ThemeManager, this);
        Hotkeys ??= new GlobalHotkeyManager(hwnd, PlaybackStore, ToggleDesktopLyrics, ToggleDesktopLyricsLock);
        Hotkeys.SetEnabled(_globalHotkeysEnabled);
        TrayIcon ??= new TrayIconManager(
            hwnd,
            PlaybackStore,
            ShowMainWindow,
            ToggleMiniPlayer,
            ToggleDesktopLyrics,
            ToggleDesktopLyricsLock,
            ExitApplication,
            () =>
            {
                ShowMainWindow();
                mainWindow.OpenSettings();
            });
        PlaybackStore.CurrentTrackChanged += (_, t) =>
            TrayIcon?.UpdateTooltip(t is null ? "TrackFerry" : $"{t.Title} - {t.ArtistName}");
    }

    public async Task EnterSandboxModeAsync()
    {
        StopReconnectLoop();
        LiveApiClient?.StopLiveStream();
        CoreRepository.AttachApiClient(null);
        ApiClient = SandboxApiClient;
        ActiveRepository = SandboxRepository;
        CurrentMe = ClientMeInfo.DefaultAdmin;
        RouteManager.EnterSandboxOfflineMode();
        PlaybackStore.SwitchRepository(ActiveRepository, RouteManager, ApiClient);

        var tracks = await SandboxRepository.GetLibraryTracksAsync();
        if (PlaybackStore.CurrentTrack is null && tracks.Count > 0)
        {
            // 启动仅载入队列、封面与歌词保持暂停就绪，绝不未经用户点击自动发声
            await PlaybackStore.PrepareQueueAsync(tracks, 0);
        }
        RepositoryModeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 连接真实服务器：统一以客户端设备令牌（Bearer Token）同时驱动 /api/client/v1/* 与 /api/* 管理接口，
    /// 彻底修复重启后管理功能失效，不再执行多余的第二次 /api/login。
    /// </summary>
    public async Task<(NetworkRouteKind Route, string Message, bool SetupRequired)> ConnectServerAsync(ServerEndpointConfig config, string? adminPassword = null, string? username = null)
    {
        StopReconnectLoop();
        CoreRepository.ConfigureServer(config);
        var route = await RouteManager.EvaluateRouteAsync(forceWan: false);
        var targetUrl = RouteManager.ActiveBaseUrl;

        if (string.IsNullOrWhiteSpace(targetUrl))
        {
            return (route, "局域网与公网地址均不可达，请检查服务器是否启动。", false);
        }

        var effectiveToken = config.DeviceToken;
        var effectiveServerId = config.ServerId;

        if (!string.IsNullOrWhiteSpace(adminPassword))
        {
            // 用用户名/密码换取客户端专属设备令牌（POST /api/client/v1/auth），后续所有 /api/* 均复用该设备令牌
            var authRes = await CoreRepository.AuthWithPasswordAsync(targetUrl, adminPassword, Environment.MachineName, username: username);
            if (!authRes.Ok || string.IsNullOrWhiteSpace(authRes.Token))
            {
                return (NetworkRouteKind.Disconnected,
                    authRes.SetupRequired ? "服务器尚未设置管理密码，请先输入启动码完成初始化。" : $"认证失败：{authRes.Error}",
                    authRes.SetupRequired);
            }
            effectiveToken = authRes.Token;
            if (!string.IsNullOrWhiteSpace(authRes.ServerId))
            {
                effectiveServerId = authRes.ServerId;
            }
        }

        var finalCfg = config with
        {
            ServerId = effectiveServerId,
            DeviceToken = effectiveToken
        };

        NativeUpdates.Attach(null);
        LiveApiClient?.Dispose();
        LiveApiClient = new HttpTrackFerryApiClient(targetUrl, bearerToken: effectiveToken, fallback: SandboxApiClient);
        LiveApiClient.TokenRevoked += (_, reason) => HandleTokenRevoked(reason);

        Interlocked.Exchange(ref _handlingTokenRevoked, 0);
        CoreRepository.ConfigureServer(finalCfg);
        CoreRepository.AttachApiClient(LiveApiClient);
        SaveServerConfig(finalCfg);

        ActiveRepository = CoreRepository;
        ApiClient = LiveApiClient;
        CurrentMe = ClientMeInfo.Unconfirmed;
        var connectedClient = LiveApiClient;
        var permissions = await connectedClient.GetClientMeAsync();
        if (!ReferenceEquals(connectedClient, ApiClient) || Volatile.Read(ref _handlingTokenRevoked) != 0)
            return (NetworkRouteKind.Disconnected, "账号已变化，请重新连接", false);
        CurrentMe = permissions;
        NativeUpdates.Attach(LiveApiClient);
        PlaybackStore.SwitchRepository(ActiveRepository, RouteManager, ApiClient);
        _ = LiveApiClient.StartLiveStreamAsync();
        CoreRepository.RefreshInBackground();

        RepositoryModeChanged?.Invoke(this, EventArgs.Empty);

        var routeText = route == NetworkRouteKind.LanDirect ? "局域网直连（原音无损）" : "公网 HTTPS";
        var authHint = !string.IsNullOrWhiteSpace(effectiveToken)
            ? "已完成设备令牌鉴权（曲库与管理功能同步生效）"
            : "已连接但未提供令牌";
        return (route, $"已通过{routeText}连接，{authHint}。", false);
    }

    /// <summary>
    /// 服务器首次初始化：提交启动码设置管理密码并立即换取设备令牌完成连接。
    /// </summary>
    public async Task<(NetworkRouteKind Route, string Message)> SetupAndConnectServerAsync(
        ServerEndpointConfig config,
        string setupCode,
        string adminPassword)
    {
        CoreRepository.ConfigureServer(config);
        var route = await RouteManager.EvaluateRouteAsync(forceWan: false);
        var targetUrl = RouteManager.ActiveBaseUrl;
        if (string.IsNullOrWhiteSpace(targetUrl))
        {
            return (route, "局域网与公网地址均不可达，请检查服务器是否启动。");
        }

        var setupRes = await CoreRepository.SetupAdminPasswordAsync(targetUrl, setupCode, adminPassword);
        if (!setupRes.Ok)
        {
            return (NetworkRouteKind.Disconnected, setupRes.Error);
        }

        var (connRoute, msg, _) = await ConnectServerAsync(config, adminPassword);
        return (connRoute, msg);
    }

    /// <summary>
    /// 供纯 6 位码配对或重启回连后，在设置页按需补充管理员 Cookie 会话。
    /// </summary>
    public async Task<ApiActionResult> LoginAdminSessionAsync(string adminPassword, CancellationToken ct = default)
    {
        if (LiveApiClient is null)
        {
            return new ApiActionResult(false, "当前处于本地沙盒模式，请先连接服务器。");
        }
        var res = await LiveApiClient.LoginAsync(adminPassword, ct);
        if (res.Ok)
        {
            RepositoryModeChanged?.Invoke(this, EventArgs.Empty);
        }
        return res;
    }

    public ServerEndpointConfig? LoadSavedServerConfig()
    {
        try
        {
            if (!File.Exists(ConnectionPath)) return null;
            var dto = JsonSerializer.Deserialize<SavedConnectionDto>(File.ReadAllText(ConnectionPath));
            if (dto is null || (string.IsNullOrWhiteSpace(dto.LanUrl) && string.IsNullOrWhiteSpace(dto.WanUrl)))
            {
                return null;
            }
            var q = Enum.TryParse<AudioQuality>(dto.WanQuality, true, out var parsedQ)
                ? parsedQ
                : AudioQuality.Standard192;
            return new ServerEndpointConfig(
                ServerId: dto.ServerId ?? string.Empty,
                InstanceName: "TrackFerry",
                LanUrl: dto.LanUrl ?? string.Empty,
                WanUrl: dto.WanUrl ?? string.Empty,
                DeviceToken: dto.DeviceToken,
                WanQuality: q);
        }
        catch
        {
            return null;
        }
    }

    public void SaveServerConfig(ServerEndpointConfig config)
    {
        try
        {
            var dir = Path.GetDirectoryName(ConnectionPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(ConnectionPath, JsonSerializer.Serialize(new SavedConnectionDto
            {
                ServerId = config.ServerId,
                LanUrl = config.LanUrl,
                WanUrl = config.WanUrl,
                DeviceToken = config.DeviceToken,
                WanQuality = config.WanQuality.ToString()
            }));
        }
        catch { }
    }

    public void ClearSavedServerConfig()
    {
        try { if (File.Exists(ConnectionPath)) File.Delete(ConnectionPath); } catch { }
    }

    /// <summary>
    /// 启动初始化流程：
    /// - 显式指定演示参数时进沙盒；
    /// - 未配置过服务器或无有效令牌时，进入连接页，绝不偷偷进假数据；
    /// - 已配置过但暂时连不上时，保持真实数据的离线状态并启动后台定时重连。
    /// </summary>
    public async Task<StartupResolution> InitOnLaunchAsync(bool forceSandbox = false)
    {
        if (forceSandbox)
        {
            await EnterSandboxModeAsync();
            return StartupResolution.Sandbox;
        }

        var saved = LoadSavedServerConfig();
        if (saved is null || string.IsNullOrWhiteSpace(saved.DeviceToken))
        {
            ActiveRepository = CoreRepository;
            RepositoryModeChanged?.Invoke(this, EventArgs.Empty);
            return StartupResolution.NeedsConnection;
        }

        CoreRepository.ConfigureServer(saved);
        ActiveRepository = CoreRepository;

        var connected = await TryAutoReconnectAsync();
        if (connected)
        {
            return StartupResolution.Connected;
        }

        // 暂时连不上：保持真实数据的离线状态，绝不回落沙盒假数据，并定时尝试重连
        PlaybackStore.SwitchRepository(CoreRepository, RouteManager, ApiClient);
        RepositoryModeChanged?.Invoke(this, EventArgs.Empty);
        StartReconnectLoop();
        return StartupResolution.OfflineReconnectScheduled;
    }

    /// <summary>
    /// 尝试自动回连上次保存的服务器（使用保存的设备令牌）。
    /// </summary>
    public async Task<bool> TryAutoReconnectAsync()
    {
        var saved = LoadSavedServerConfig();
        if (saved is null || string.IsNullOrWhiteSpace(saved.DeviceToken)) return false;
        try
        {
            var (route, _, _) = await ConnectServerAsync(saved, adminPassword: null);
            return route is NetworkRouteKind.LanDirect or NetworkRouteKind.WanHttps;
        }
        catch
        {
            return false;
        }
    }

    private void StartReconnectLoop()
    {
        StopReconnectLoop();
        _reconnectLoopCts = new CancellationTokenSource();
        var ct = _reconnectLoopCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(12), ct).ConfigureAwait(false); }
                catch { break; }
                if (ct.IsCancellationRequested) break;
                var ok = await TryAutoReconnectAsync().ConfigureAwait(false);
                if (ok)
                {
                    MainWindow?.DispatcherQueue.TryEnqueue(() =>
                    {
                        MainWindow?.ShowToast("已重新连接到 TrackFerry 服务器");
                    });
                    break;
                }
            }
        }, ct);
    }

    private void StopReconnectLoop()
    {
        _reconnectLoopCts?.Cancel();
        _reconnectLoopCts?.Dispose();
        _reconnectLoopCts = null;
    }

    internal void HandleTokenRevoked(string reason)
    {
        if (Interlocked.Exchange(ref _handlingTokenRevoked, 1) != 0) return;
        CurrentMe = ClientMeInfo.Unconfirmed;

        StopReconnectLoop();
        LiveApiClient?.StopLiveStream();
        NativeUpdates.Attach(null);

        // 清除失效令牌但完整保留已填的局域网/公网地址，方便用户直接重登
        var saved = LoadSavedServerConfig();
        if (saved is not null)
        {
            var stripped = saved with { DeviceToken = null };
            SaveServerConfig(stripped);
            CoreRepository.ConfigureServer(stripped);
        }

        TokenRevoked?.Invoke(this, reason);
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            MainWindow?.ShowToast(reason);
            MainWindow?.ShowLoginGate();
        });
    }

    public async Task<byte[]?> FetchAuthenticatedImageBytesAsync(string url, CancellationToken ct = default)
    {
        if (url.Contains("/api/client/v1/", StringComparison.OrdinalIgnoreCase))
        {
            return await CoreRepository.FetchAuthenticatedBytesAsync(url, ct);
        }
        if (LiveApiClient is not null)
        {
            return await LiveApiClient.DownloadBytesAsync(url, ct);
        }
        return await CoreRepository.FetchAuthenticatedBytesAsync(url, ct);
    }

    public async Task<string?> DownloadAuthenticatedAudioToFileAsync(
        string url,
        string destinationWithoutExt,
        string? fallbackExt,
        CancellationToken ct = default)
    {
        // 所有音频流（含 /api/client/v1/stream 和外部直链）均通过 CoreRepository 的 InfiniteTimeSpan 流式下载器落盘，
        // 彻底避免 15s 超时与大文件全量读入内存。
        return await CoreRepository.DownloadAuthenticatedAudioToFileAsync(url, destinationWithoutExt, fallbackExt, ct).ConfigureAwait(false);
    }

    private void LoadLocalPrefs()
    {
        try
        {
            if (!File.Exists(PrefsPath)) return;
            var dto = JsonSerializer.Deserialize<LocalPrefsDto>(File.ReadAllText(PrefsPath));
            if (dto is null) return;
            _minimizeToTrayOnClose = dto.MinimizeToTrayOnClose;
            _closeAction = dto.CloseAction is "tray" or "exit" ? dto.CloseAction : "ask";
            _trayHintShown = dto.TrayHintShown;
            _globalHotkeysEnabled = dto.GlobalHotkeysEnabled;
            _waterStageEnabled = dto.WaterStageEnabled;
            Eq = dto.Eq is { } saved
                ? (saved with { Bypassed = false }).Sanitized()
                // 旧版 5 段配置：频点对不上，预设名还在就换成新版同名预设，手调的回到原声
                : EqSettings.Flat.WithPreset(EqPresets.FindById(dto.EqPresetId ?? "") ?? EqPresets.BuiltIn[0]) with { Enabled = dto.EqEnabled };
            LyricsColorPresetId = string.IsNullOrWhiteSpace(dto.LyricsColorPresetId) ? "tidal" : dto.LyricsColorPresetId;
            LyricsFontSize = dto.LyricsFontSize >= 22f && dto.LyricsFontSize <= 46f ? dto.LyricsFontSize : 30f;
            LyricsSingleLine = dto.LyricsSingleLine;
            LyricsShowTranslation = dto.LyricsShowTranslation;
            LyricsEnableOutline = dto.LyricsEnableOutline;
            _stageCoverStyle = dto.StageCoverStyle is "vinyl" or "pulse" or "ripple" or "orbit" ? dto.StageCoverStyle : "cover";
            _stageWaveStyle = dto.StageWaveStyle is "bars" or "blocks" or "mirror" or "dots" or "off" ? dto.StageWaveStyle : "flow";
        }
        catch { }
    }

    private void SaveLocalPrefs()
    {
        try
        {
            var dir = Path.GetDirectoryName(PrefsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(PrefsPath, JsonSerializer.Serialize(new LocalPrefsDto
            {
                MinimizeToTrayOnClose = _minimizeToTrayOnClose,
                CloseAction = _closeAction,
                TrayHintShown = _trayHintShown,
                GlobalHotkeysEnabled = _globalHotkeysEnabled,
                WaterStageEnabled = _waterStageEnabled,
                Eq = Eq with { Bypassed = false },
                LyricsColorPresetId = LyricsColorPresetId,
                LyricsFontSize = LyricsFontSize,
                LyricsSingleLine = LyricsSingleLine,
                LyricsShowTranslation = LyricsShowTranslation,
                LyricsEnableOutline = LyricsEnableOutline,
                StageCoverStyle = _stageCoverStyle,
                StageWaveStyle = _stageWaveStyle
            }));
        }
        catch { }
    }

    public void ShowMainWindow()
    {
        if (MainWindow is null) return;
        TrayIcon?.RestoreFromTray();
        MainWindow.Activate();
    }

    public void ToggleMiniPlayer()
    {
        if (MiniPlayerWindow is null)
        {
            MiniPlayerWindow = new MiniPlayerWindow();
            MiniPlayerWindow.Closed += (_, _) => MiniPlayerWindow = null;
            MiniPlayerWindow.Activate();
        }
        else
        {
            MiniPlayerWindow.Close();
            MiniPlayerWindow = null;
            ShowMainWindow();
        }
    }

    public void OpenDetachedQueueWindow()
    {
        if (DetachedQueueWindow is null)
        {
            DetachedQueueWindow = new DetachedQueueWindow();
            DetachedQueueWindow.Closed += (_, _) => DetachedQueueWindow = null;
        }
        DetachedQueueWindow.Activate();
    }

    public void ToggleDesktopLyrics()
    {
        if (DesktopLyricsWindow is null) return;
        if (DesktopLyricsWindow.IsVisible && DesktopLyricsWindow.IsLocked)
        {
            DesktopLyricsWindow.SetLocked(false);
            SyncTrayLyricsState();
            MainWindow?.ShowToast("桌面歌词已解锁，可拖动与换色");
            return;
        }
        DesktopLyricsWindow.ToggleVisible();
        if (DesktopLyricsWindow.IsVisible && DesktopLyricsWindow.IsLocked)
        {
            DesktopLyricsWindow.SetLocked(false);
        }
        SyncTrayLyricsState();
    }

    public void ToggleDesktopLyricsLock()
    {
        if (DesktopLyricsWindow is null) return;
        if (!DesktopLyricsWindow.IsVisible)
        {
            DesktopLyricsWindow.SetVisible(true);
            DesktopLyricsWindow.SetLocked(false);
            SyncTrayLyricsState();
            return;
        }
        var nextLock = !DesktopLyricsWindow.IsLocked;
        DesktopLyricsWindow.SetLocked(nextLock);
        SyncTrayLyricsState();
        MainWindow?.ShowToast(nextLock
            ? "桌面歌词已锁定穿透（鼠标移到歌词顶部居中或按 Ctrl+Alt+Shift+L 可一键解锁）"
            : "桌面歌词已解锁");
    }

    public void SyncTrayLyricsState()
    {
        if (TrayIcon is null || DesktopLyricsWindow is null) return;
        TrayIcon.IsDesktopLyricsVisible = DesktopLyricsWindow.IsVisible;
        TrayIcon.IsDesktopLyricsLocked = DesktopLyricsWindow.IsLocked;
    }

    public bool IsExiting { get; private set; }

    public void ExitApplication()
    {
        if (IsExiting) return;
        IsExiting = true;
        _minimizeToTrayOnClose = false;
        Dispose();
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    public void Dispose()
    {
        StopReconnectLoop();
        DesktopLyricsWindow?.Dispose();
        MiniPlayerWindow?.Close();
        DetachedQueueWindow?.Close();
        TrayIcon?.Dispose();
        Hotkeys?.Dispose();
        Smtc?.Dispose();
        PlaybackStore.Dispose();
        AudioEngine.Dispose();
        CoreRepository.Dispose();
        NativeUpdates.Dispose();
        LiveApiClient?.Dispose();
    }
}
