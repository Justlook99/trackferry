#pragma warning disable CS8305 // Win2D CanvasAnimatedControl 评估 API 标记
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TrackFerry.Desktop.Design;
using TrackFerry.Desktop.Services;
using Windows.Foundation;
using Windows.UI;

namespace TrackFerry.Desktop.Controls;

/// <summary>
/// Win2D + HLSL 水面光影渲染舞台。
/// - 优先尝试加载预编译的 `Shaders/WaterStage.cso` 通过 `PixelShaderEffect` 渲染；
/// - 若尚未离线编译 `.cso`，则使用 Win2D Direct2D GPU 管线实时渲染同等大气梯度、封面双色流光、
///   明月/珍珠白日轮、水平线折射波浪、月光柱与 6 路交互点击波纹；
/// - 窗口最小化、隐藏或控件不可见时自动将 `CanvasAnimatedControl.Paused = true`，实现零耗电后台休眠。
/// </summary>
public sealed class WaterStageCanvas : UserControl
{
    private const int MaxRipples = 6;

    private readonly CanvasAnimatedControl _canvas;
    private readonly RipplePulse[] _ripples = new RipplePulse[MaxRipples];
    private int _rippleCursor;

    private ThemePreset _themePreset = ThemePreset.Night;
    private WindowBackdropPreference _backdrop = WindowMaterial.Default;
    private Color _primaryColor = Color.FromArgb(255, 26, 78, 94);
    private Color _secondaryColor = Color.FromArgb(255, 244, 201, 93);
    private Color _currentPrimary = Color.FromArgb(255, 26, 78, 94);
    private Color _currentSecondary = Color.FromArgb(255, 244, 201, 93);
    private float _elapsedSeconds;
    private float _energyLevel = 0.35f;
    private bool _isExternallyPaused;
    private byte[]? _compiledShaderBytes;

    public WaterStageCanvas()
    {
        _canvas = new CanvasAnimatedControl
        {
            TargetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0),
            IsFixedTimeStep = false,
            ClearColor = Colors.Transparent,
        };

        _canvas.CreateResources += OnCreateResources;
        _canvas.Update += OnUpdate;
        _canvas.Draw += OnDraw;

        Content = _canvas;

        PointerPressed += OnStagePointerPressed;
        Loaded += (_, _) => UpdatePauseState();
        Unloaded += OnStageUnloaded;
    }

    public ThemePreset ThemePreset
    {
        get => _themePreset;
        set
        {
            _themePreset = value;
            UpdateClearColor();
        }
    }

    public WindowBackdropPreference Backdrop
    {
        get => _backdrop;
        set
        {
            _backdrop = value;
            UpdateClearColor();
        }
    }

    private void UpdateClearColor()
    {
        _canvas.ClearColor = _backdrop == WindowBackdropPreference.Solid
            ? DesignTokens.ForPreset(_themePreset).Bg
            : Colors.Transparent;
    }

    /// <summary>
    /// 设置当前曲目封面提取的主次色，渲染循环内做平滑插值过渡。
    /// </summary>
    public void SetTrackPalette(uint primaryRgb, uint secondaryRgb)
    {
        _primaryColor = FromRgb(primaryRgb);
        _secondaryColor = FromRgb(secondaryRgb);
    }

    /// <summary>
    /// 注入音频能量系数（0..1），让水面光晕与波峰微光随节拍呼吸。
    /// </summary>
    public void SetAudioEnergy(float energy)
    {
        _energyLevel = Math.Clamp(energy, 0.1f, 1.0f);
    }

    /// <summary>
    /// 由宿主窗口在最小化/恢复时调用，最小化后彻底停帧零耗电。
    /// </summary>
    public void SetHostPaused(bool paused)
    {
        _isExternallyPaused = paused;
        UpdatePauseState();
    }

    /// <summary>
    /// 在指定坐标激起一道扩散水波纹。
    /// </summary>
    public void TriggerRipple(float x, float y, float intensity = 1.0f)
    {
        _ripples[_rippleCursor] = new RipplePulse(x, y, _elapsedSeconds, Math.Clamp(intensity, 0.2f, 1.2f));
        _rippleCursor = (_rippleCursor + 1) % MaxRipples;
    }

    private void UpdatePauseState()
    {
        _canvas.Paused = _isExternallyPaused || Visibility != Visibility.Visible || !IsLoaded;
    }

    private void OnStagePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas).Position;
        TriggerRipple((float)pt.X, (float)pt.Y, 1.0f);
    }

    private void OnCreateResources(CanvasAnimatedControl sender, CanvasCreateResourcesEventArgs args)
    {
        try
        {
            var csoPath = Path.Combine(AppContext.BaseDirectory, "Shaders", "WaterStage.cso");
            if (File.Exists(csoPath))
            {
                _compiledShaderBytes = File.ReadAllBytes(csoPath);
            }
        }
        catch
        {
            _compiledShaderBytes = null;
        }
    }

    private void OnUpdate(ICanvasAnimatedControl sender, CanvasAnimatedUpdateEventArgs args)
    {
        var dt = (float)Math.Clamp(args.Timing.ElapsedTime.TotalSeconds, 0.001, 0.05);
        _elapsedSeconds += dt;

        // 平滑插值曲目封面主次色
        var lerpT = 1f - MathF.Exp(-dt * 2.4f);
        _currentPrimary = LerpColor(_currentPrimary, _primaryColor, lerpT);
        _currentSecondary = LerpColor(_currentSecondary, _secondaryColor, lerpT);
    }

    private void OnDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        var width = (float)sender.Size.Width;
        var height = (float)sender.Size.Height;
        if (width < 2f || height < 2f) return;

        var palette = DesignTokens.ForPreset(_themePreset);
        var isLight = !palette.IsDark;
        var waterlineY = height * 0.56f;
        var t = _elapsedSeconds;

        // 1. 纯净实色模式下若存在已编译 HLSL 字节码，挂载 PixelShaderEffect 直接执行 GPU 着色器；
        //    透明磨砂 / 云母模式下走带 Alpha 通道的 Win2D 管线，使桌面磨砂壁纸透过夜空与水面清晰显现
        if (_backdrop == WindowBackdropPreference.Solid && _compiledShaderBytes is { Length: > 0 })
        {
            try
            {
                using var effect = new PixelShaderEffect(_compiledShaderBytes);
                effect.Properties["uRes"] = new Vector2(width, height);
                effect.Properties["uT"] = t;
                effect.Properties["uH"] = waterlineY;
                effect.Properties["uLight"] = isLight ? 1.0f : 0.0f;
                effect.Properties["uSkyMix"] = isLight ? 0.28f : 0.58f;
                effect.Properties["uStoneOn"] = 1.0f;
                effect.Properties["uObj"] = 0.65f + _energyLevel * 0.35f;
                ds.DrawImage(effect);
                return;
            }
            catch
            {
                // 常量表不匹配或旧显卡不支持时优雅降级至 Win2D 矢量/渐变管线
                _compiledShaderBytes = null;
            }
        }

        // 2. Win2D Direct2D 实时硬件加速水面管线（精确对齐 WaterStage.hlsl 视觉层次）
        DrawSkyAtmosphere(ds, width, waterlineY, palette, isLight, t);
        DrawCelestialBody(ds, width, waterlineY, palette, isLight, t);
        DrawWaterSurface(ds, width, height, waterlineY, palette, isLight, t);
        DrawInteractiveRipples(ds, waterlineY, palette, isLight, t);
    }

    private void DrawSkyAtmosphere(
        CanvasDrawingSession ds,
        float width,
        float waterlineY,
        TrackFerryPalette palette,
        bool isLight,
        float t)
    {
        var skyTopBase = Blend(palette.Bg, _currentPrimary, isLight ? 0.14f : 0.38f);
        var skyHorizonBase = Blend(palette.WaterTop, _currentSecondary, isLight ? 0.12f : 0.24f);

        var (topAlpha, horizonAlphaSky) = _backdrop switch
        {
            WindowBackdropPreference.Acrylic => (isLight ? (byte)54 : (byte)68, isLight ? (byte)96 : (byte)116),
            WindowBackdropPreference.Mica => (isLight ? (byte)98 : (byte)118, isLight ? (byte)142 : (byte)158),
            _ => ((byte)255, (byte)255)
        };

        var skyTop = Color.FromArgb(topAlpha, skyTopBase.R, skyTopBase.G, skyTopBase.B);
        var skyHorizon = Color.FromArgb(horizonAlphaSky, skyHorizonBase.R, skyHorizonBase.G, skyHorizonBase.B);

        using var skyBrush = new CanvasLinearGradientBrush(ds, skyTop, skyHorizon)
        {
            StartPoint = new Vector2(0, 0),
            EndPoint = new Vector2(0, waterlineY),
        };
        ds.FillRectangle(0, 0, width, waterlineY + 2f, skyBrush);

        // 流体氛围光斑（随时间缓慢漂移，呼应 shader.ts air() 函数）
        var glowX = width * (0.36f + 0.08f * MathF.Sin(t * 0.22f));
        var glowY = waterlineY * (0.58f + 0.06f * MathF.Cos(t * 0.18f));
        var glowRadius = MathF.Max(width, waterlineY) * 0.65f;
        var glowAlpha = (byte)(isLight ? 44 : 88 + (int)(_energyLevel * 36));
        using var glowBrush = new CanvasRadialGradientBrush(
            ds,
            Color.FromArgb(glowAlpha, _currentPrimary.R, _currentPrimary.G, _currentPrimary.B),
            Color.FromArgb(0, _currentPrimary.R, _currentPrimary.G, _currentPrimary.B))
        {
            Center = new Vector2(glowX, glowY),
            RadiusX = glowRadius,
            RadiusY = glowRadius * 0.72f,
        };
        ds.FillRectangle(0, 0, width, waterlineY + 2f, glowBrush);

        // 海平线辉光带
        var horizonAlpha = (byte)(isLight ? 130 : 72);
        using var horizonBrush = new CanvasLinearGradientBrush(
            ds,
            Color.FromArgb(0, palette.Stone.R, palette.Stone.G, palette.Stone.B),
            Color.FromArgb(horizonAlpha, palette.StoneHi.R, palette.StoneHi.G, palette.StoneHi.B))
        {
            StartPoint = new Vector2(0, waterlineY - 48f),
            EndPoint = new Vector2(0, waterlineY),
        };
        ds.FillRectangle(0, waterlineY - 48f, width, 48f, horizonBrush);
    }

    private void DrawCelestialBody(
        CanvasDrawingSession ds,
        float width,
        float waterlineY,
        TrackFerryPalette palette,
        bool isLight,
        float t)
    {
        var cx = width * 0.76f;
        var cy = waterlineY * 0.34f + MathF.Sin(t * 0.45f) * 3f;

        var haloColor = isLight
            ? Color.FromArgb(120, 255, 240, 200)
            : Color.FromArgb(145, 245, 189, 77);
        var coreColor = isLight
            ? Color.FromArgb(245, 255, 253, 245)
            : Color.FromArgb(255, 255, 224, 146);

        using var haloBrush = new CanvasRadialGradientBrush(
            ds,
            haloColor,
            Color.FromArgb(0, haloColor.R, haloColor.G, haloColor.B))
        {
            Center = new Vector2(cx, cy),
            RadiusX = 92f,
            RadiusY = 92f,
        };
        ds.FillCircle(cx, cy, 92f, haloBrush);
        ds.FillEllipse(cx, cy, 11f, 9.5f, coreColor);
    }

    private void DrawWaterSurface(
        CanvasDrawingSession ds,
        float width,
        float height,
        float waterlineY,
        TrackFerryPalette palette,
        bool isLight,
        float t)
    {
        var waterHeight = MathF.Max(1f, height - waterlineY);
        var topWaterBase = Blend(palette.WaterTop, _currentPrimary, isLight ? 0.16f : 0.34f);
        var botWaterBase = palette.WaterBot;

        var (waterTopAlpha, waterBotAlpha) = _backdrop switch
        {
            WindowBackdropPreference.Acrylic => (isLight ? (byte)106 : (byte)128, isLight ? (byte)138 : (byte)162),
            WindowBackdropPreference.Mica => (isLight ? (byte)150 : (byte)168, isLight ? (byte)182 : (byte)196),
            _ => ((byte)255, (byte)255)
        };

        var topWater = Color.FromArgb(waterTopAlpha, topWaterBase.R, topWaterBase.G, topWaterBase.B);
        var botWater = Color.FromArgb(waterBotAlpha, botWaterBase.R, botWaterBase.G, botWaterBase.B);

        using var waterBrush = new CanvasLinearGradientBrush(ds, topWater, botWater)
        {
            StartPoint = new Vector2(0, waterlineY),
            EndPoint = new Vector2(0, height),
        };
        ds.FillRectangle(0, waterlineY, width, waterHeight, waterBrush);

        // 透视波浪细纹与月光/日轮光柱倒影
        var stoneX = width * 0.76f;
        var beamColor = isLight
            ? Color.FromArgb(255, 255, 248, 228)
            : Color.FromArgb(255, 245, 194, 88);

        const int slices = 28;
        for (var i = 0; i < slices; i++)
        {
            var dn = (i + 0.5f) / slices;
            var y = waterlineY + MathF.Pow(dn, 1.35f) * waterHeight;
            var waveShift = MathF.Sin(t * (1.2f + dn * 1.4f) + i * 0.9f) * (6f + dn * 22f);

            // 月光柱倒影横条
            var beamWidth = (18f + dn * 72f) * (0.85f + 0.15f * MathF.Sin(t * 2.1f + i));
            var beamAlpha = (byte)Math.Clamp((1f - dn * 0.85f) * (isLight ? 110f : 155f), 8f, 180f);
            ds.FillRoundedRectangle(
                new Rect(stoneX + waveShift - beamWidth * 0.5f, y, beamWidth, 1.8f + dn * 2.6f),
                2f, 2f,
                Color.FromArgb(beamAlpha, beamColor.R, beamColor.G, beamColor.B));

            // 宽幅水波峰微光
            var crestAlpha = (byte)Math.Clamp((1f - dn) * (isLight ? 42f : 34f), 4f, 60f);
            var crestX = (width * 0.5f) + MathF.Sin(t * 0.7f + i * 1.3f) * width * 0.32f;
            var crestW = 60f + dn * 180f;
            ds.DrawLine(
                crestX - crestW * 0.5f, y,
                crestX + crestW * 0.5f, y,
                Color.FromArgb(crestAlpha, palette.Ink.R, palette.Ink.G, palette.Ink.B),
                1.0f + dn * 1.2f);
        }

        // 水线高光线
        var lineAlpha = (byte)(isLight ? 170 : 105);
        ds.DrawLine(
            0, waterlineY, width, waterlineY,
            Color.FromArgb(lineAlpha, palette.StoneHi.R, palette.StoneHi.G, palette.StoneHi.B),
            1.2f);
    }

    private void DrawInteractiveRipples(
        CanvasDrawingSession ds,
        float waterlineY,
        TrackFerryPalette palette,
        bool isLight,
        float t)
    {
        for (var i = 0; i < MaxRipples; i++)
        {
            var rip = _ripples[i];
            if (rip.Intensity <= 0.01f) continue;

            var age = t - rip.StartTime;
            if (age <= 0f || age > 4.2f) continue;

            var radiusX = age * 135f;
            var radiusY = radiusX * 0.34f; // 水面透视压扁比例
            var fade = MathF.Exp(-age * 0.85f) * rip.Intensity;
            var alpha = (byte)Math.Clamp(fade * (isLight ? 130f : 165f), 0f, 200f);
            var y = MathF.Max(rip.Y, waterlineY + 8f);

            var color = Color.FromArgb(alpha, palette.StoneHi.R, palette.StoneHi.G, palette.StoneHi.B);
            ds.DrawEllipse(rip.X, y, radiusX, radiusY, color, 1.5f);
            if (radiusX > 24f)
            {
                ds.DrawEllipse(
                    rip.X, y, radiusX * 0.65f, radiusY * 0.65f,
                    Color.FromArgb((byte)(alpha * 0.55f), color.R, color.G, color.B), 1.0f);
            }
        }
    }

    private void OnStageUnloaded(object sender, RoutedEventArgs e)
    {
        _canvas.Paused = true;
        _canvas.RemoveFromVisualTree();
    }

    private static Color FromRgb(uint rgb) =>
        Color.FromArgb(255, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private static Color LerpColor(Color a, Color b, float t) =>
        Color.FromArgb(
            255,
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));

    private static Color Blend(Color baseCol, Color accent, float weight) => LerpColor(baseCol, accent, weight);

    private readonly record struct RipplePulse(float X, float Y, float StartTime, float Intensity);
}
