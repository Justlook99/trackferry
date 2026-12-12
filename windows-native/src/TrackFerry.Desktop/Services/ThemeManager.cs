using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TrackFerry.Desktop.Design;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace TrackFerry.Desktop.Services;

public enum ThemeModePreference
{
    System,
    Light,
    Dark
}

public enum WindowBackdropPreference
{
    Acrylic,
    Mica,
    Solid
}

/// <summary>
/// 四套主题运行时管理器（晨雾青 / 暖宣纸 / 夜渡深青 / 玄墨纯黑）。
/// - 默认跟随 Windows 系统深浅色（System）
/// - 自动记忆用户的外观模式与日/夜间偏好到本地 theme.json
/// - 原地更新 MergedDictionaries 与根字典画刷颜色，避免重建资源引发卡顿或死锁
/// </summary>
public sealed class ThemeManager
{
    private sealed class ThemePrefsDto
    {
        public string Mode { get; set; } = "System";
        public string LightPreset { get; set; } = "Mist";
        public string DarkPreset { get; set; } = "Night";
        public string Backdrop { get; set; } = "Acrylic";
    }

    private static readonly string PrefsFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TrackFerry",
        "theme.json");

    public ThemeModePreference Mode { get; private set; } = ThemeModePreference.System;
    public WindowBackdropPreference Backdrop { get; private set; } = WindowBackdropPreference.Acrylic;
    public ThemePreset LightPreset { get; private set; } = ThemePreset.Mist;
    public ThemePreset DarkPreset { get; private set; } = ThemePreset.Night;
    public ThemePreset CurrentPreset { get; private set; } = ThemePreset.Mist;
    public TrackFerryPalette CurrentPalette => DesignTokens.ForPreset(CurrentPreset);

    public event EventHandler<ThemePreset>? ThemeChanged;
    public event EventHandler<WindowBackdropPreference>? BackdropChanged;

    public ThemeManager()
    {
        LoadPreferences();
        CurrentPreset = ResolvePreset();
    }

    public static bool IsWindowsSystemDark()
    {
        try
        {
            var ui = new UISettings();
            var bg = ui.GetColorValue(UIColorType.Background);
            var lum = 0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B;
            return lum < 128;
        }
        catch
        {
            return false;
        }
    }

    public ThemePreset ResolvePreset()
    {
        var dark = Mode switch
        {
            ThemeModePreference.Dark => true,
            ThemeModePreference.Light => false,
            _ => IsWindowsSystemDark()
        };
        return dark ? DarkPreset : LightPreset;
    }

    public void SetBackdrop(WindowBackdropPreference backdrop)
    {
        Backdrop = backdrop;
        SavePreferences();
        UpdateAppResources(CurrentPalette);
        BackdropChanged?.Invoke(this, backdrop);
    }

    public static Microsoft.UI.Xaml.Media.SystemBackdrop? CreateSystemBackdrop(WindowBackdropPreference pref)
    {
        return pref switch
        {
            WindowBackdropPreference.Acrylic => new DesktopAcrylicBackdrop(),
            WindowBackdropPreference.Mica => new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt },
            _ => null
        };
    }

    public Color GetShellSurfaceColor()
    {
        var p = CurrentPalette;
        return Backdrop switch
        {
            // DesktopAcrylicBackdrop / MicaBackdrop 已自带系统级模糊与着墨，RootShell 只需极轻薄的 10% 色调雾膜即可透出清晰壁纸磨砂
            WindowBackdropPreference.Acrylic => Color.FromArgb(p.IsDark ? (byte)28 : (byte)24, p.Bg.R, p.Bg.G, p.Bg.B),
            WindowBackdropPreference.Mica => Color.FromArgb(p.IsDark ? (byte)36 : (byte)32, p.Bg.R, p.Bg.G, p.Bg.B),
            _ => p.Bg
        };
    }

    public Color GetCardGlassColor(byte solidFallback = 255)
    {
        var p = CurrentPalette;
        return Backdrop switch
        {
            WindowBackdropPreference.Acrylic => Color.FromArgb(p.IsDark ? (byte)138 : (byte)158, p.Elevated.R, p.Elevated.G, p.Elevated.B),
            WindowBackdropPreference.Mica => Color.FromArgb(p.IsDark ? (byte)172 : (byte)188, p.Elevated.R, p.Elevated.G, p.Elevated.B),
            _ => Color.FromArgb(solidFallback, p.Elevated.R, p.Elevated.G, p.Elevated.B)
        };
    }

    public void SetMode(ThemeModePreference mode, FrameworkElement? rootElement = null, AppWindow? appWindow = null)
    {
        Mode = mode;
        SavePreferences();
        ApplyPreset(ResolvePreset(), rootElement, appWindow, persistPreset: false);
    }

    public void PickPreset(ThemePreset preset, FrameworkElement? rootElement = null, AppWindow? appWindow = null)
    {
        var isDark = DesignTokens.ForPreset(preset).IsDark;
        if (isDark) DarkPreset = preset;
        else LightPreset = preset;

        // 1:1 Web ThemeButton.tsx：点选与当前明暗不同的预设时直接切过去预览，所见即所得
        var currentlyDark = DesignTokens.ForPreset(ResolvePreset()).IsDark;
        if (currentlyDark != isDark)
        {
            Mode = isDark ? ThemeModePreference.Dark : ThemeModePreference.Light;
        }

        SavePreferences();
        ApplyPreset(preset, rootElement, appWindow, persistPreset: false);
    }

    private bool _isApplyingPreset;

    public void ApplyPreset(ThemePreset preset, FrameworkElement? rootElement = null, AppWindow? appWindow = null, bool persistPreset = true)
    {
        if (_isApplyingPreset) return;
        _isApplyingPreset = true;
        try
        {
            CurrentPreset = preset;
            var p = DesignTokens.ForPreset(preset);

            if (persistPreset)
            {
                if (p.IsDark) DarkPreset = preset;
                else LightPreset = preset;
                SavePreferences();
            }

            UpdateAppResources(p);

            if (rootElement is not null)
            {
                var targetTheme = p.IsDark ? ElementTheme.Dark : ElementTheme.Light;
                if (rootElement.RequestedTheme != targetTheme)
                {
                    rootElement.RequestedTheme = targetTheme;
                }
            }

            if (appWindow is not null)
            {
                ApplyTitleBarButtonColors(appWindow, p);
            }

            ThemeChanged?.Invoke(this, preset);
        }
        finally
        {
            _isApplyingPreset = false;
        }
    }

    public ThemePreset CycleNext(FrameworkElement? rootElement = null, AppWindow? appWindow = null)
    {
        var next = CurrentPreset switch
        {
            ThemePreset.Mist => ThemePreset.Paper,
            ThemePreset.Paper => ThemePreset.Night,
            ThemePreset.Night => ThemePreset.Obsidian,
            _ => ThemePreset.Mist,
        };
        PickPreset(next, rootElement, appWindow);
        return next;
    }

    private void LoadPreferences()
    {
        try
        {
            if (!File.Exists(PrefsFilePath)) return;
            var json = File.ReadAllText(PrefsFilePath);
            var dto = JsonSerializer.Deserialize<ThemePrefsDto>(json);
            if (dto is null) return;
            if (Enum.TryParse<ThemeModePreference>(dto.Mode, true, out var m)) Mode = m;
            if (Enum.TryParse<WindowBackdropPreference>(dto.Backdrop, true, out var bd)) Backdrop = bd;
            if (Enum.TryParse<ThemePreset>(dto.LightPreset, true, out var lp) && !DesignTokens.ForPreset(lp).IsDark) LightPreset = lp;
            if (Enum.TryParse<ThemePreset>(dto.DarkPreset, true, out var dp) && DesignTokens.ForPreset(dp).IsDark) DarkPreset = dp;
        }
        catch
        {
            // 忽略损坏配置，回退默认跟随系统
        }
    }

    private void SavePreferences()
    {
        try
        {
            var dir = Path.GetDirectoryName(PrefsFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var dto = new ThemePrefsDto
            {
                Mode = Mode.ToString(),
                LightPreset = LightPreset.ToString(),
                DarkPreset = DarkPreset.ToString(),
                Backdrop = Backdrop.ToString()
            };
            File.WriteAllText(PrefsFilePath, JsonSerializer.Serialize(dto));
        }
        catch
        {
            // 忽略写入异常
        }
    }

    public static void ApplyTitleBarButtonColors(AppWindow appWindow, TrackFerryPalette p)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        var titleBar = appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = p.Ink;
        titleBar.ButtonInactiveForegroundColor = p.Ink3;
        titleBar.ButtonHoverBackgroundColor = Color.FromArgb(24, p.Ink.R, p.Ink.G, p.Ink.B);
        titleBar.ButtonHoverForegroundColor = p.Ink;
        titleBar.ButtonPressedBackgroundColor = Color.FromArgb(42, p.Ink.R, p.Ink.G, p.Ink.B);
        titleBar.ButtonPressedForegroundColor = p.Stone;
    }

    private void UpdateAppResources(TrackFerryPalette p)
    {
        if (Application.Current?.Resources is not ResourceDictionary root) return;

        foreach (var merged in root.MergedDictionaries)
        {
            if (merged.ThemeDictionaries is null) continue;
            var dictKey = p.IsDark ? "Dark" : "Light";
            if (merged.ThemeDictionaries.TryGetValue(dictKey, out var obj) && obj is ResourceDictionary td)
            {
                ApplyPaletteToDictionary(td, p, Backdrop);
            }
        }

        ApplyPaletteToDictionary(root, p, Backdrop);
        ApplyWinUiControlAccents(root, p);
    }

    private static void ApplyWinUiControlAccents(ResourceDictionary res, TrackFerryPalette p)
    {
        var accent = p.Stone;
        var accentHover = Color.FromArgb(220, accent.R, accent.G, accent.B);
        var accentPressed = Color.FromArgb(180, accent.R, accent.G, accent.B);
        var trackBg = Color.FromArgb(46, p.Ink.R, p.Ink.G, p.Ink.B);

        SetOrCreateBrush(res, "AccentFillColorDefaultBrush", accent);
        SetOrCreateBrush(res, "AccentFillColorSecondaryBrush", accentHover);
        SetOrCreateBrush(res, "AccentFillColorTertiaryBrush", accentPressed);
        SetOrCreateBrush(res, "SliderTrackValueFill", accent);
        SetOrCreateBrush(res, "SliderTrackValueFillPointerOver", accentHover);
        SetOrCreateBrush(res, "SliderTrackValueFillPressed", accentPressed);
        SetOrCreateBrush(res, "SliderTrackFill", trackBg);
        SetOrCreateBrush(res, "SliderTrackFillPointerOver", trackBg);
        SetOrCreateBrush(res, "SliderThumbBackground", accent);
        SetOrCreateBrush(res, "SliderThumbBackgroundPointerOver", accentHover);
        SetOrCreateBrush(res, "SliderThumbBackgroundPressed", accentPressed);
        SetOrCreateBrush(res, "ToggleButtonBackgroundChecked", accent);
        SetOrCreateBrush(res, "ToggleButtonBackgroundCheckedPointerOver", accentHover);
        SetOrCreateBrush(res, "ToggleButtonBackgroundCheckedPressed", accentPressed);
        SetOrCreateBrush(res, "ToggleButtonForegroundChecked", p.Bg);
        SetOrCreateBrush(res, "ToggleButtonForegroundCheckedPointerOver", p.Bg);
        SetOrCreateBrush(res, "ToggleSwitchFillOn", accent);
        SetOrCreateBrush(res, "ToggleSwitchFillOnPointerOver", accentHover);
        SetOrCreateBrush(res, "ToggleSwitchFillOnPressed", accentPressed);
    }

    private static void SetOrCreateBrush(ResourceDictionary res, string key, Color color)
    {
        if (res.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            res[key] = new SolidColorBrush(color);
        }
    }

    private static void ApplyPaletteToDictionary(ResourceDictionary res, TrackFerryPalette p, WindowBackdropPreference backdrop)
    {
        var elevatedColor = backdrop switch
        {
            WindowBackdropPreference.Acrylic => Color.FromArgb(p.IsDark ? (byte)146 : (byte)166, p.Elevated.R, p.Elevated.G, p.Elevated.B),
            WindowBackdropPreference.Mica => Color.FromArgb(p.IsDark ? (byte)184 : (byte)198, p.Elevated.R, p.Elevated.G, p.Elevated.B),
            _ => p.Elevated
        };
        var panelColor = backdrop switch
        {
            WindowBackdropPreference.Acrylic => Color.FromArgb(p.IsDark ? (byte)132 : (byte)152, p.Panel.R, p.Panel.G, p.Panel.B),
            WindowBackdropPreference.Mica => Color.FromArgb(p.IsDark ? (byte)172 : (byte)188, p.Panel.R, p.Panel.G, p.Panel.B),
            _ => p.Panel
        };

        SetBrush(res, "TfBgBrush", p.Bg);
        SetBrush(res, "TfWaterTopBrush", p.WaterTop);
        SetBrush(res, "TfInkBrush", p.Ink);
        SetBrush(res, "TfInk2Brush", p.Ink2);
        SetBrush(res, "TfInk3Brush", p.Ink3);
        SetBrush(res, "TfStoneBrush", p.Stone);
        SetBrush(res, "TfStoneHiBrush", p.StoneHi);
        SetBrush(res, "TfOkBrush", p.Ok);
        SetBrush(res, "TfBadBrush", p.Bad);
        SetBrush(res, "TfHeartBrush", p.Heart);
        SetBrush(res, "TfTealBrush", p.Teal);
        SetBrush(res, "TfLineBrush", p.Line);
        SetBrush(res, "TfPanelBrush", panelColor);
        SetBrush(res, "TfElevatedBrush", elevatedColor);
        SetBrush(res, "TfSheetSolidBrush", p.SheetSolid);
        SetBrush(res, "TfGlassFillBrush", p.GlassFill);
        ApplyControlBrushes(res, p);
    }

    // 系统控件（按钮、滑块、开关、强调色）跟着配色走：墨色做底和轨道，石黄做强调
    private static void ApplyControlBrushes(ResourceDictionary res, TrackFerryPalette p)
    {
        static Color A(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        var onStone = p.IsDark ? p.Bg : Color.FromArgb(255, 255, 255, 255);
        SetBrush(res, "TfFillBrush", A(p.Ink, p.IsDark ? (byte)0x14 : (byte)0x0F));
        SetBrush(res, "TfHoverBrush", A(p.Ink, p.IsDark ? (byte)0x17 : (byte)0x10));
        SetBrush(res, "TfOnStoneBrush", onStone);
        foreach (var k in new[] { "AccentFillColorDefaultBrush", "AccentTextFillColorPrimaryBrush", "ToggleSwitchFillOn" }) SetBrush(res, k, p.Stone);
        SetBrush(res, "AccentFillColorSecondaryBrush", A(p.Stone, 0xE6));
        SetBrush(res, "AccentFillColorTertiaryBrush", A(p.Stone, 0xCC));
        foreach (var k in new[] { "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush", "ToggleSwitchFillOnPointerOver", "ToggleSwitchFillOnPressed" }) SetBrush(res, k, p.StoneHi);
        foreach (var k in new[] { "TextOnAccentFillColorPrimaryBrush", "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed" }) SetBrush(res, k, onStone);
        SetBrush(res, "TextOnAccentFillColorSecondaryBrush", A(onStone, 0xB3));
        SetBrush(res, "SliderTrackFill", A(p.Ink, 0x29));
        SetBrush(res, "SliderTrackFillPointerOver", A(p.Ink, 0x33));
        SetBrush(res, "SliderTrackFillPressed", A(p.Ink, 0x33));
        foreach (var k in new[] { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed", "SliderOuterThumbBackground", "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed", "ToggleSwitchKnobFillOffPointerOver" }) SetBrush(res, k, p.Ink);
        SetBrush(res, "ToggleSwitchFillOff", A(p.Ink, 0x14));
        SetBrush(res, "ToggleSwitchFillOffPointerOver", A(p.Ink, 0x1F));
        SetBrush(res, "ToggleSwitchStrokeOff", A(p.Ink, 0x59));
        SetBrush(res, "ToggleSwitchStrokeOffPointerOver", A(p.Ink, 0x80));
        SetBrush(res, "ToggleSwitchKnobFillOff", p.Ink2);
        // 自绘滑块（Design/Controls.xaml 的 TfSliderStyle）
        SetBrush(res, "TfSliderTrackBrush", A(p.Ink, p.IsDark ? (byte)0x24 : (byte)0x1C));
        SetBrush(res, "TfSliderValueBrush", p.Stone);
        SetBrush(res, "TfSliderThumbBrush", p.IsDark ? p.Ink : Color.FromArgb(255, 255, 255, 255));
        SetBrush(res, "TfSliderThumbStrokeBrush", p.IsDark ? Color.FromArgb(0x40, 0, 0, 0) : A(p.Ink, 0x2E));
        SetBrush(res, "TfSliderShadowBrush", Color.FromArgb(p.IsDark ? (byte)0x59 : (byte)0x1F, 0, 0, 0));
    }

    private static void SetBrush(ResourceDictionary res, string key, Color color)
    {
        if (res.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }
}
