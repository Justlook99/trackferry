package com.trackferry.nativeapp

import android.app.Application
import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.Network
import coil.ImageLoader
import coil.ImageLoaderFactory
import com.trackferry.nativeapp.data.AppPreferences
import com.trackferry.nativeapp.data.AudioCacheManager
import com.trackferry.nativeapp.data.NetworkRepository
import com.trackferry.nativeapp.data.SandboxAudioGenerator
import com.trackferry.nativeapp.data.SandboxRepository
import com.trackferry.nativeapp.data.SwitchingRepository
import com.trackferry.nativeapp.data.TrackFerryRepository
import com.trackferry.nativeapp.design.DeviceTierDetector
import com.trackferry.nativeapp.design.TfHaptics
import com.trackferry.nativeapp.design.ThemePreset
import com.trackferry.nativeapp.model.PerformanceTier
import com.trackferry.nativeapp.model.RouteKind
import com.trackferry.nativeapp.model.RouteStatus
import com.trackferry.nativeapp.model.ServerConfig
import com.trackferry.nativeapp.network.ClientApiService
import com.trackferry.nativeapp.network.RouteSelector
import com.trackferry.nativeapp.network.ServerDiscovery
import com.trackferry.nativeapp.network.ServerGate
import com.trackferry.nativeapp.player.AudioDspController
import com.trackferry.nativeapp.player.PlaybackController
import com.trackferry.nativeapp.player.PlaybackStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import java.util.concurrent.TimeUnit

/**
 * 应用单例容器：
 * - 0ms 同步初始化配置与曲库镜像；
 * - 通过 `SwitchingRepository` 在免登录测试模式与真实 TrackFerry 服务端之间热切换；
 * - 自动持久化主题、服务器配置、歌词偏移、译文开关与 EQ 预设。
 */
class TrackFerryApp : Application(), ImageLoaderFactory {
    private val appScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    lateinit var preferences: AppPreferences
        private set
    lateinit var haptics: TfHaptics
        private set
    lateinit var apiService: ClientApiService
        private set
    lateinit var routeSelector: RouteSelector
        private set
    lateinit var serverDiscovery: ServerDiscovery
        private set
    lateinit var sandboxRepository: SandboxRepository
        private set
    lateinit var networkRepository: NetworkRepository
        private set
    internal lateinit var nativeUpdates: com.trackferry.nativeapp.network.NativeUpdates
        private set
    lateinit var switchingRepository: SwitchingRepository
        private set
    lateinit var repository: TrackFerryRepository
        private set
    lateinit var audioGenerator: SandboxAudioGenerator
        private set
    lateinit var audioCacheManager: AudioCacheManager
        private set
    lateinit var audioDsp: AudioDspController
        private set
    lateinit var playbackStore: PlaybackStore
        private set
    lateinit var playbackController: PlaybackController
        private set

    private val _themePreset = MutableStateFlow(ThemePreset.Night)
    val themePreset: StateFlow<ThemePreset> = _themePreset.asStateFlow()

    private val _themeMode = MutableStateFlow("system")
    val themeMode: StateFlow<String> = _themeMode.asStateFlow()

    private val _lightPreset = MutableStateFlow(ThemePreset.Mist)
    val lightPreset: StateFlow<ThemePreset> = _lightPreset.asStateFlow()

    private val _darkPreset = MutableStateFlow(ThemePreset.Night)
    val darkPreset: StateFlow<ThemePreset> = _darkPreset.asStateFlow()

    private val _performanceTier = MutableStateFlow(PerformanceTier.High)
    val performanceTier: StateFlow<PerformanceTier> = _performanceTier.asStateFlow()

    private val _serverConfig = MutableStateFlow(ServerConfig())
    val serverConfig: StateFlow<ServerConfig> = _serverConfig.asStateFlow()

    private val _currentMe = MutableStateFlow(com.trackferry.nativeapp.model.ClientMeInfo.Unconfirmed)
    val currentMe: StateFlow<com.trackferry.nativeapp.model.ClientMeInfo> = _currentMe.asStateFlow()

    fun refreshCurrentMe() {
        val cfg = _serverConfig.value
        if (cfg.isSandboxMode || cfg.deviceToken.isBlank()) {
            _currentMe.value = if (cfg.isSandboxMode) com.trackferry.nativeapp.model.ClientMeInfo()
                else com.trackferry.nativeapp.model.ClientMeInfo.Unconfirmed
            return
        }
        val base = activeBaseUrl().ifBlank { cfg.lanUrl.ifBlank { cfg.wanUrl } }
        if (base.isBlank()) return
        appScope.launch {
            val result = apiService.fetchMe(base, cfg.deviceToken)
            synchronized(this@TrackFerryApp) {
                val current = _serverConfig.value
                if (current.deviceToken == cfg.deviceToken && current.serverId == cfg.serverId && !current.isSandboxMode) {
                    _currentMe.value = result.getOrDefault(com.trackferry.nativeapp.model.ClientMeInfo.Unconfirmed)
                }
            }
        }
    }

    private val _routeStatus = MutableStateFlow(RouteStatus())
    val routeStatus: StateFlow<RouteStatus> = _routeStatus.asStateFlow()

    /** 登录页顶部的说明，例如设备被移除后被退回登录页的原因。 */
    private val _signInNotice = MutableStateFlow<String?>(null)
    val signInNotice: StateFlow<String?> = _signInNotice.asStateFlow()

    private var routeJob: Job? = null

    @Volatile
    private var foreground = false

    /** 封面和接口共用一个客户端，令牌与明文限制才管得到图片请求。 */
    override fun newImageLoader(): ImageLoader =
        ImageLoader.Builder(this).okHttpClient { apiService.okHttpClient() }.build()

    override fun onCreate() {
        super.onCreate()
        com.trackferry.nativeapp.core.DiagLog.init(this)
        preferences = AppPreferences(this)
        haptics = TfHaptics(this)
        apiService = ClientApiService(
            OkHttpClient.Builder()
                .connectTimeout(5, TimeUnit.SECONDS)
                .readTimeout(15, TimeUnit.SECONDS)
                .addInterceptor(com.trackferry.nativeapp.network.DiagNetInterceptor)
                .addInterceptor(
                    ServerGate(
                        config = { _serverConfig.value },
                        activeBaseUrl = { _routeStatus.value.activeUrl.takeIf { it.startsWith("http") }.orEmpty() },
                        onTokenRejected = ::onTokenRejected,
                    ),
                )
                .build(),
        )
        routeSelector = RouteSelector(apiService)
        serverDiscovery = ServerDiscovery(this)

        _themePreset.value = preferences.loadThemePreset()
        _themeMode.value = preferences.loadThemeMode()
        _lightPreset.value = preferences.loadLightPreset()
        _darkPreset.value = preferences.loadDarkPreset()
        _performanceTier.value = preferences.loadPerformanceTier(DeviceTierDetector.detect(this))
        val savedConfig = preferences.loadServerConfig()
        val migrated = preferences.migrateLegacyServer(savedConfig)
        _serverConfig.value = migrated ?: savedConfig
        if (_serverConfig.value.isSandboxMode) _currentMe.value = com.trackferry.nativeapp.model.ClientMeInfo()
        if (migrated != null) _signInNotice.value = "已经换成新版 App，请重新登录一次"
        _routeStatus.value = idleRoute(_serverConfig.value)

        sandboxRepository = SandboxRepository()
        networkRepository = NetworkRepository(
            context = this,
            apiService = apiService,
            routeSelector = routeSelector,
            serverConfigProvider = { _serverConfig.value },
            routeStatusProvider = { _routeStatus.value },
            onUpdateServerConfig = { updateServerConfig(it) },
            scope = appScope,
            isOnWifiProvider = { isOnWifi() },
            audioCacheManagerProvider = { if (::audioCacheManager.isInitialized) audioCacheManager else null },
        )
        nativeUpdates = com.trackferry.nativeapp.network.NativeUpdates(this, CoroutineScope(appScope.coroutineContext + Dispatchers.Main.immediate))
        networkRepository.liveClient.onUpdate = nativeUpdates::receiveStatus
        switchingRepository = SwitchingRepository(
            sandbox = sandboxRepository,
            network = networkRepository,
            serverConfig = _serverConfig,
        )
        repository = switchingRepository

        audioGenerator = SandboxAudioGenerator(cacheDir)
        audioCacheManager = AudioCacheManager.createAndroid(
            context = this,
            okHttpClient = apiService.okHttpClient(),
            initialLimitMb = _serverConfig.value.cacheLimitMb,
        )
        audioDsp = AudioDspController().apply {
            restoreState(
                enabled = preferences.loadEqEnabled(),
                presetId = preferences.loadEqPresetId(),
                bandGains = preferences.loadEqBandGains(),
                preampDb = preferences.loadEqPreampDb(),
                autoPreamp = preferences.loadEqAutoPreamp(),
                bassBoost = preferences.loadEqBassBoost(),
                stereoWidth = preferences.loadEqStereoWidth(),
                balance = preferences.loadEqBalance(),
            )
        }

        runCatching {
            val am = getSystemService(android.media.AudioManager::class.java)
            am.registerAudioDeviceCallback(object : android.media.AudioDeviceCallback() {
                private var primed = false
                override fun onAudioDevicesAdded(added: Array<out android.media.AudioDeviceInfo>?) {
                    // 注册时系统会把现有设备回调一遍，这次不算变化
                    if (!primed) { primed = true; return }
                    com.trackferry.nativeapp.core.DiagLog.i("输出", "接入设备类型 " + added.orEmpty().filter { it.isSink }.joinToString { it.type.toString() })
                }
                override fun onAudioDevicesRemoved(removed: Array<out android.media.AudioDeviceInfo>?) {
                    com.trackferry.nativeapp.core.DiagLog.i("输出", "移除设备类型 " + removed.orEmpty().filter { it.isSink }.joinToString { it.type.toString() })
                }
            }, android.os.Handler(android.os.Looper.getMainLooper()))
        }

        // 仅沙盒演示模式注入演示曲库；正式模式严格使用真实曲库镜像，不拿假歌污染正式播放队列
        val initialTracks = if (_serverConfig.value.isSandboxMode) {
            repository.library.value.tracks.ifEmpty { sandboxRepository.library.value.tracks }
        } else {
            repository.library.value.tracks
        }
        playbackStore = PlaybackStore(
            initialQueue = initialTracks,
            initialLyricOffsetMs = preferences.loadLyricOffsetMs(),
            initialShowTranslation = preferences.loadShowTranslation(),
        )
        networkRepository.onFavoriteConfirmed = playbackStore::setFavorite
        networkRepository.onWriteError = playbackStore::setErrorMessage
        playbackController = PlaybackController(
            context = this,
            store = playbackStore,
            dsp = audioDsp,
            repository = repository,
            audioGenerator = audioGenerator,
            audioCacheManager = audioCacheManager,
            okHttpClient = apiService.okHttpClient(),
            tokenProvider = { _serverConfig.value.deviceToken },
        )

        // 自动持久化歌词偏移与译文开关变更
        appScope.launch {
            playbackStore.state
                .map { it.lyricOffsetMs }
                .distinctUntilChanged()
                .collect { preferences.saveLyricOffsetMs(it) }
        }
        appScope.launch {
            playbackStore.state
                .map { it.showTranslation }
                .distinctUntilChanged()
                .collect { preferences.saveShowTranslation(it) }
        }
        appScope.launch {
            audioDsp.eqState
                .map { s ->
                    listOf(
                        s.enabled,
                        s.presetId,
                        s.bands.map { it.gainDb },
                        s.preampDb,
                        s.autoPreamp,
                        s.bassBoost,
                        s.stereoWidth,
                        s.balance,
                    )
                }
                .distinctUntilChanged()
                .collect {
                    val s = audioDsp.eqState.value
                    preferences.saveEqProfile(
                        enabled = s.enabled,
                        presetId = s.presetId,
                        bandGains = s.bands.map { it.gainDb },
                        preampDb = s.preampDb,
                        autoPreamp = s.autoPreamp,
                        bassBoost = s.bassBoost,
                        stereoWidth = s.stereoWidth,
                        balance = s.balance,
                    )
                }
        }

        watchNetwork()
        checkRoute(syncAfter = true)
    }

    private fun idleRoute(config: ServerConfig) = if (config.isSandboxMode) {
        RouteStatus(kind = RouteKind.Sandbox, activeUrl = "sandbox://local")
    } else {
        RouteStatus(kind = RouteKind.Offline, serverId = config.serverId)
    }

    private fun signedIn(): Boolean = _serverConfig.value.let { !it.isSandboxMode && it.deviceToken.isNotBlank() }

    /** 换 Wi-Fi、切到移动网络、断网恢复时重新选路，不用等用户手动测速。 */
    private fun watchNetwork() {
        runCatching {
            val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return
            cm.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) = checkRoute(delayMs = NETWORK_SETTLE_MS)
                override fun onLost(network: Network) = checkRoute(delayMs = NETWORK_SETTLE_MS)
            })
        }
    }

    fun setForeground(value: Boolean) {
        foreground = value
        if (value) checkRoute()
    }

    /** 重新选路。之前离线、现在连上了就补一次同步；在前台仍连不上时隔一会儿再试。 */
    @Synchronized
    private fun checkRoute(delayMs: Long = 0L, syncAfter: Boolean = false) {
        if (!signedIn()) return
        routeJob?.cancel()
        routeJob = appScope.launch {
            delay(delayMs)
            while (signedIn()) {
                val wasOffline = _routeStatus.value.kind == RouteKind.Offline
                probeRoute()
                if (_routeStatus.value.kind != RouteKind.Offline) {
                    refreshCurrentMe()
                    // 同步不跟着选路任务一起取消，否则网络一抖动曲库就同步不完
                    if (wasOffline || syncAfter) appScope.launch { networkRepository.syncLibrary() }
                    return@launch
                }
                if (!foreground) return@launch
                delay(RETRY_MS)
            }
        }
    }

    private fun onTokenRejected(token: String) {
        // 多个请求会同时收到拒绝，只处理第一个；期间已经重新登录的也不能误退
        synchronized(this) {
            val cfg = _serverConfig.value
            if (cfg.isSandboxMode || cfg.deviceToken != token) return
            _signInNotice.value = "这台设备已被移除，请重新登录"
            updateServerConfig(cfg.copy(deviceToken = "", deviceId = ""))
        }
    }

    /** 退出登录：通知服务端作废令牌（连不上也照样退），地址留着，下次只填密码。 */
    fun signOut() {
        val cfg = _serverConfig.value
        val base = activeBaseUrl()
        _signInNotice.value = null
        updateServerConfig(cfg.copy(deviceToken = "", deviceId = "", isSandboxMode = false))
        if (cfg.deviceToken.isNotBlank() && base.isNotBlank()) appScope.launch { apiService.logout(base, cfg.deviceToken) }
    }

    /** 实时检测当前是否处于 Wi-Fi / 有线局域网（供 RouteSelector 决定是否探测局域网地址）。 */
    fun isOnWifi(): Boolean {
        return runCatching {
            val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return false
            val active = cm.activeNetwork ?: return false
            val caps = cm.getNetworkCapabilities(active) ?: return false
            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
                caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)
        }.getOrDefault(false)
    }

    /** 获取当前生效的基地址：优先使用 RouteSelector 选出的可达地址，否则按当前网络类型选择。 */
    fun activeBaseUrl(): String {
        val cfg = _serverConfig.value
        if (cfg.isSandboxMode) return ""
        val route = _routeStatus.value
        if ((route.kind == RouteKind.Lan || route.kind == RouteKind.Wan) && route.activeUrl.startsWith("http")) {
            return route.activeUrl.trimEnd('/')
        }
        val preferred = if (isOnWifi()) {
            cfg.lanUrl.ifBlank { cfg.wanUrl }
        } else {
            cfg.wanUrl.ifBlank { cfg.lanUrl }
        }
        return preferred.trim().trimEnd('/')
    }

    fun setThemePreset(preset: ThemePreset, keepSystemModeIfMatched: Boolean = false, systemDark: Boolean = false) {
        _themePreset.value = preset
        preferences.saveThemePreset(preset)
        if (preset.isDark) {
            _darkPreset.value = preset
            preferences.saveDarkPreset(preset)
        } else {
            _lightPreset.value = preset
            preferences.saveLightPreset(preset)
        }
        val staysSystem = keepSystemModeIfMatched && _themeMode.value == "system" && (preset.isDark == systemDark)
        if (!staysSystem) {
            val nextMode = if (preset.isDark) "dark" else "light"
            _themeMode.value = nextMode
            preferences.saveThemeMode(nextMode)
        }
    }

    fun setThemeMode(mode: String, systemDark: Boolean = false) {
        val clean = if (mode in setOf("system", "light", "dark")) mode else "system"
        _themeMode.value = clean
        preferences.saveThemeMode(clean)
        val resolved = resolveThemePreset(systemDark)
        _themePreset.value = resolved
        preferences.saveThemePreset(resolved)
    }

    fun resolveThemePreset(systemDark: Boolean): ThemePreset = when (_themeMode.value) {
        "light" -> _lightPreset.value
        "dark" -> _darkPreset.value
        else -> if (systemDark) _darkPreset.value else _lightPreset.value
    }

    fun setPerformanceTier(tier: PerformanceTier) {
        _performanceTier.value = tier
        preferences.savePerformanceTier(tier)
    }

    @Synchronized
    fun updateServerConfig(config: ServerConfig) {
        val prev = _serverConfig.value
        val modeChanged = prev.isSandboxMode != config.isSandboxMode
        // 只改地址不算换服务端：选路时会核对 server_id，对不上的地址不会用
        val accountChanged = prev.serverId != config.serverId || prev.deviceToken != config.deviceToken
        val addressChanged = prev.lanUrl != config.lanUrl || prev.wanUrl != config.wanUrl
        if (accountChanged || modeChanged) _currentMe.value = com.trackferry.nativeapp.model.ClientMeInfo.Unconfirmed
        _serverConfig.value = config
        preferences.saveServerConfig(config)
        preferences.saveWifiOnlyLossless(config.wifiOnlyLosslessDownload)
        audioCacheManager.setLimitMb(config.cacheLimitMb)
        if (config.deviceToken.isNotBlank() && prev.deviceToken != config.deviceToken) _signInNotice.value = null

        if (accountChanged) networkRepository.clearLocalMirrorAndCaches()
        if (accountChanged) nativeUpdates.resetConnection()
        refreshCurrentMe()
        if (prev.serverId.isNotBlank() && config.serverId.isNotBlank() && prev.serverId != config.serverId) {
            audioCacheManager.clearAll()
        }
        if (modeChanged || accountChanged) {
            playbackController.stopAndClear()
            if (config.isSandboxMode) playbackStore.setQueue(sandboxRepository.library.value.tracks, autoPlay = false)
        }
        if (modeChanged || accountChanged || addressChanged) {
            _routeStatus.value = idleRoute(config)
            checkRoute(syncAfter = modeChanged || accountChanged)
        }
    }

    suspend fun probeRoute(isOnWifi: Boolean = isOnWifi()) {
        val before = _serverConfig.value
        val previousKind = _routeStatus.value.kind
        val (status, quality) = routeSelector.selectRoute(before, isOnWifi)
        val now = _serverConfig.value
        // 探测途中换了服务端或退出了登录，这次的结果作废
        if (now.serverId != before.serverId || now.lanUrl != before.lanUrl || now.wanUrl != before.wanUrl || now.isSandboxMode != before.isSandboxMode) return
        _routeStatus.value = status
        if (status.kind == RouteKind.Lan || status.kind == RouteKind.Wan) {
            nativeUpdates.checkProtocol(status.minClientProtocol)
            nativeUpdates.refresh()
        }
        // 链路没变就不动音质，否则每次回到前台都会打断正在放的歌；离线时更没有必要降档
        if (status.kind != previousKind && status.kind != RouteKind.Offline) playbackStore.setQualityTier(quality)
    }

    private companion object {
        const val NETWORK_SETTLE_MS = 800L
        const val RETRY_MS = 15_000L
    }
}
