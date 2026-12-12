package com.trackferry.nativeapp

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.ui.Alignment
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.assertIsDisplayed
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.trackferry.nativeapp.data.SandboxRepository
import com.trackferry.nativeapp.design.DesignTokens
import com.trackferry.nativeapp.design.LocalGlassBlurEnabled
import com.trackferry.nativeapp.design.SpecFont
import com.trackferry.nativeapp.design.SpecLineHeight
import com.trackferry.nativeapp.design.SpecPadLeft
import com.trackferry.nativeapp.design.SpecPadRight
import com.trackferry.nativeapp.design.SpecRadius
import com.trackferry.nativeapp.design.ThemePreset
import com.trackferry.nativeapp.design.TrackFerryTheme
import com.trackferry.nativeapp.model.OutputKind
import com.trackferry.nativeapp.model.OutputTarget
import com.trackferry.nativeapp.model.PerformanceTier
import com.trackferry.nativeapp.model.PlaybackSnapshot
import com.trackferry.nativeapp.model.SandboxSimulationState
import com.trackferry.nativeapp.ui.FloatingLiquidDock
import com.trackferry.nativeapp.ui.FamilyDialog
import com.trackferry.nativeapp.ui.HomeScreen
import com.trackferry.nativeapp.ui.LibraryScreen
import com.trackferry.nativeapp.ui.MoreHomeContent
import com.trackferry.nativeapp.ui.RootTab
import com.trackferry.nativeapp.ui.SearchScreen
import com.trackferry.nativeapp.ui.UpdateDialog
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.annotation.Config
import java.io.File
import kotlin.math.abs

/**
 * 机器布局比对测试：严格读取仓库根目录 `design/parity/spec.json`（412×915 视口实测基准），
 * 在 JVM Robolectric 环境下逐元素断言位置、宽高、圆角、字号、字重、行高与内边距。
 */
@RunWith(AndroidJUnit4::class)
@Config(qualifiers = "w412dp-h915dp-xhdpi", sdk = [35])
class SpecParityTest {
    @get:Rule
    val rule = createComposeRule()

    private val spec: JSONObject by lazy {
        val candidates = listOf(
            File("../../design/parity/spec.json"),
            File("../design/parity/spec.json"),
            File("design/parity/spec.json"),
        )
        val file = candidates.firstOrNull { it.exists() }
            ?: error("找不到 design/parity/spec.json（cwd=${File(".").absolutePath}）")
        JSONObject(file.readText())
    }

    // 与 design/parity/parity.mjs 的 TOL 一致
    private val tol = mapOf(
        "x" to 1f,
        "y" to 1f,
        "w" to 1f,
        "h" to 1f,
        "radius" to 0.5f,
        "fontSize" to 0.5f,
        "fontWeight" to 20f,
        "lineHeight" to 1f,
        "padLeft" to 1f,
        "padRight" to 1f,
    )

    @Test
    fun familyPanelUsesSharedSpacingAndRadius() {
        rule.setContent {
            TrackFerryTheme(preset = ThemePreset.Night) {
                FamilyDialog({}) { androidx.compose.material3.Text("家庭成员") }
            }
        }
        val panel = rule.onNodeWithTag("family.manager", useUnmergedTree = true).assertIsDisplayed()
        val attributes = panel.fetchSemanticsNode().config
        assertTrue(attributes.getOrNull(SpecRadius) == DesignTokens.Layout.nowBarRadiusDp.value)
        assertTrue(attributes.getOrNull(SpecPadLeft) == DesignTokens.Layout.gutterDp.value)
        assertTrue(attributes.getOrNull(SpecPadRight) == DesignTokens.Layout.gutterDp.value)
    }

    @Test
    fun updateDialogUsesTheSharedPanelRadius() {
        rule.setContent {
            TrackFerryTheme(preset = ThemePreset.Night) {
                UpdateDialog("更新这台设备", {}) {}
            }
        }
        val panel = rule.onNodeWithTag("appUpdate.dialog", useUnmergedTree = true)
        panel.assertIsDisplayed()
        val radius = panel.fetchSemanticsNode().config.getOrNull(SpecRadius)
        assertTrue("更新面板应沿用弹窗圆角", radius == DesignTokens.Layout.nowBarRadiusDp.value)
    }

    @Test
    fun homePageMatchesSpec() {
        val output = OutputTarget(
            id = "local",
            name = "本机",
            kind = OutputKind.Local,
            subtitle = "",
            isOnline = true,
        )
        check("home") {
            TrackFerryTheme(preset = ThemePreset.Night) {
                CompositionLocalProvider(
                    LocalGlassBlurEnabled provides false,
                ) {
                    Box(modifier = Modifier.fillMaxSize()) {
                        HomeScreen(
                            playback = PlaybackSnapshot(),
                            lyrics = emptyList(),
                            comments = emptyList(),
                            spectrum = FloatArray(32),
                            activeOutput = output,
                            simulation = SandboxSimulationState(),
                            performanceTier = PerformanceTier.High,
                            onToggleFavorite = {},
                            onOpenAddToPlaylist = {},
                            onOpenQualitySheet = {},
                            onAdjustLyricOffset = {},
                            onResetLyricOffset = {},
                            onOpenQueueSheet = {},
                            onOpenEqSheet = {},
                            onOpenOutputSheet = {},
                            onOpenCommentsSheet = {},
                            onToggleCommentBubbles = {},
                            onOpenHistorySheet = {},
                            onCyclePlayMode = {},
                            onPrev = {},
                            onTogglePlayPause = {},
                            onNext = {},
                            onBeginScrub = {},
                            onUpdateScrub = {},
                            onCommitScrub = {},
                            onSeekToLyric = {},
                        )
                        Box(
                            modifier = Modifier
                                .align(Alignment.BottomCenter)
                                .padding(
                                    start = DesignTokens.Layout.dockHorizontalMarginDp,
                                    end = DesignTokens.Layout.dockHorizontalMarginDp,
                                    bottom = DesignTokens.Layout.dockBottomMarginDp,
                                ),
                        ) {
                            FloatingLiquidDock(
                                activeTab = RootTab.Home,
                                onHoverHaptic = {},
                                onSelectTab = {},
                            )
                        }
                    }
                }
            }
        }
    }

    @Test
    fun morePageMatchesSpec() {
        // more.row 在 targets.json 中 selector 命中了 button.theme-pill，与 more.themePill 重合，此处跳过该重复项
        check("more", skipIds = setOf("more.row")) {
            TrackFerryTheme(preset = ThemePreset.Night) {
                CompositionLocalProvider(
                    LocalGlassBlurEnabled provides false,
                ) {
                    Box(modifier = Modifier.fillMaxSize()) {
                        MoreHomeContent(
                            themePreset = ThemePreset.Night,
                            onOpenThemeSheet = {},
                            onOpenSubPage = {},
                        )
                    }
                }
            }
        }
    }

    @Test
    fun searchPageMatchesSpec() {
        val repo = SandboxRepository()
        val library = repo.library.value
        val output = OutputTarget(
            id = "local",
            name = "本机",
            kind = OutputKind.Local,
            subtitle = "",
            isOnline = true,
        )
        check("search") {
            TrackFerryTheme(preset = ThemePreset.Night) {
                CompositionLocalProvider(
                    LocalGlassBlurEnabled provides false,
                ) {
                    Box(modifier = Modifier.fillMaxSize()) {
                        SearchScreen(
                            library = library,
                            currentTrackId = null,
                            activeOutput = output,
                            onlineSearchProvider = { emptyList() },
                            onOpenOutputSheet = {},
                            onPlayTrack = {},
                            onEnqueueNext = {},
                        )
                    }
                }
            }
        }
    }

    @Test
    fun libraryPageMatchesSpec() {
        val repo = SandboxRepository()
        val raw = repo.library.value
        val library = raw.copy(
            tracks = raw.tracks.map { it.copy(isFavorite = false) },
        )
        val output = OutputTarget(
            id = "local",
            name = "本机",
            kind = OutputKind.Local,
            subtitle = "",
            isOnline = true,
        )
        check("library") {
            TrackFerryTheme(preset = ThemePreset.Night) {
                CompositionLocalProvider(
                    LocalGlassBlurEnabled provides false,
                ) {
                    Box(modifier = Modifier.fillMaxSize()) {
                        LibraryScreen(
                            library = library,
                            currentTrackId = null,
                            activeOutput = output,
                            onOpenOutputSheet = {},
                            onOpenSearch = {},
                            onPlayTrack = {},
                            onPlayQueue = { _, _ -> },
                            onToggleFavorite = {},
                            onToggleDownload = {},
                        )
                    }
                }
            }
        }
    }

    private fun check(
        page: String,
        skipIds: Set<String> = emptySet(),
        content: @Composable () -> Unit,
    ) {
        rule.setContent { content() }
        val wrong = mutableListOf<String>()
        val els = spec.getJSONObject("elements")
        val keys = els.keys()
        while (keys.hasNext()) {
            val id = keys.next()
            if (id in skipIds) continue
            val want = els.getJSONObject(id)
            if (want.getString("page") != page) continue
            val node = runCatching {
                rule.onNodeWithTag(id, useUnmergedTree = true).fetchSemanticsNode()
            }.getOrElse {
                wrong += "$id：原生端没有这个 testTag"
                continue
            }
            val bounds = with(rule.density) {
                val r = node.boundsInRoot
                mapOf(
                    "x" to r.left.toDp().value,
                    "y" to r.top.toDp().value,
                    "w" to r.width.toDp().value,
                    "h" to r.height.toDp().value,
                )
            }
            val got = bounds + listOfNotNull(
                node.config.getOrNull(SpecRadius)?.let { "radius" to it },
                node.config.getOrNull(SpecFont)?.let { "fontSize" to it.first },
                node.config.getOrNull(SpecFont)?.let { "fontWeight" to it.second.toFloat() },
                node.config.getOrNull(SpecLineHeight)?.let { "lineHeight" to it },
                node.config.getOrNull(SpecPadLeft)?.let { "padLeft" to it },
                node.config.getOrNull(SpecPadRight)?.let { "padRight" to it },
            )
            val attrKeys = want.keys()
            while (attrKeys.hasNext()) {
                val k = attrKeys.next()
                if (k == "page" || want.isNull(k)) continue
                val v = got[k]
                if (v == null) {
                    wrong += "$id.$k：原生端没带出这个值"
                    continue
                }
                val w = want.getDouble(k).toFloat()
                val allow = tol[k] ?: 0f
                if (abs(v - w) > allow) {
                    wrong += "$id.$k：网页 $w，原生 $v（差 ${"%.1f".format(v - w)}，容差 ±$allow）"
                }
            }
        }
        assertTrue(
            "[$page] 和网页 spec.json 对不上（${wrong.size} 处）：\n" + wrong.joinToString("\n"),
            wrong.isEmpty(),
        )
    }
}
