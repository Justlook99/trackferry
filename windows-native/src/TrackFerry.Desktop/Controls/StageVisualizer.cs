using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TrackFerry.Desktop.Design;
using Windows.Foundation;
using Windows.UI;

namespace TrackFerry.Desktop.Controls;

/// <summary>
/// 播放页共用的一份频谱：平滑、峰值回落、低频鼓点、唱片转速和唱臂位置都在这里算，
/// 底部音波和封面四周的效果读同一份，节奏才对得上。
/// </summary>
internal sealed class StageSpectrum
{
    public const int Count = 64;
    public readonly float[] Bands = new float[Count];
    public readonly float[] Peaks = new float[Count];
    private readonly float[] _peakVel = new float[Count];
    private readonly float[] _raw = new float[72];
    private float _bassAvg = 0.2f;
    private double _sinceBeat;
    private double _spinSpeed;

    public bool Playing { get; private set; }
    public double Time { get; private set; }
    /// <summary>低频平均，0..1。</summary>
    public float Bass { get; private set; }
    /// <summary>全频平均，0..1。</summary>
    public float Energy { get; private set; }
    /// <summary>鼓点脉冲：踩中时为 1，随后很快回落。</summary>
    public float Beat { get; private set; }
    /// <summary>每踩中一次加一，效果据此生成涟漪。</summary>
    public int BeatSerial { get; private set; }
    /// <summary>封面累计转过的角度。</summary>
    public double SpinDegrees { get; private set; }
    /// <summary>唱臂：0 抬起离盘，1 落在盘上。</summary>
    public float Arm { get; private set; }
    /// <summary>转到满速时每秒多少度；由当前显示方式决定。</summary>
    public double SpinRate { get; set; }

    public void Update(bool playing, Func<float[], bool> read, double dt)
    {
        Playing = playing;
        Time += dt;
        var hasReal = playing && read(_raw);
        var any = false;
        if (hasReal)
        {
            for (var i = 0; i < _raw.Length; i++)
            {
                if (_raw[i] > 0.012f) { any = true; break; }
            }
        }

        var attack = (float)(1 - Math.Exp(-dt * 26));
        var release = (float)(1 - Math.Exp(-dt * 7));
        for (var i = 0; i < Count; i++)
        {
            float target;
            if (!playing)
            {
                target = 0.02f;
            }
            else if (any)
            {
                var pos = i * (_raw.Length - 1) / (double)(Count - 1);
                var lo = (int)pos;
                var hi = Math.Min(_raw.Length - 1, lo + 1);
                var f = (float)(pos - lo);
                target = Math.Clamp(_raw[lo] * (1 - f) + _raw[hi] * f, 0.02f, 1f);
            }
            else
            {
                target = Synth(i);
            }

            Bands[i] += (target - Bands[i]) * (target > Bands[i] ? attack : release);

            if (Bands[i] >= Peaks[i])
            {
                Peaks[i] = Bands[i];
                _peakVel[i] = 0;
            }
            else
            {
                _peakVel[i] += (float)(dt * 1.6);
                Peaks[i] = Math.Max(Bands[i], Peaks[i] - _peakVel[i] * (float)dt);
            }
        }

        float bass = 0, all = 0;
        for (var i = 0; i < 6; i++) bass += Bands[i];
        for (var i = 0; i < Count; i++) all += Bands[i];
        Bass = bass / 6f;
        Energy = all / Count;

        _sinceBeat += dt;
        _bassAvg += (Bass - _bassAvg) * (float)(1 - Math.Exp(-dt * 2.2));
        Beat *= (float)Math.Exp(-dt * 5.5);
        if (playing && Bass > _bassAvg * 1.22f + 0.035f && _sinceBeat > 0.24)
        {
            Beat = 1;
            BeatSerial++;
            _sinceBeat = 0;
        }

        // 唱机式的起停：转速慢慢上来、慢慢停下，唱臂先落再转
        var targetSpeed = playing ? SpinRate : 0;
        _spinSpeed += (targetSpeed - _spinSpeed) * (1 - Math.Exp(-dt * (playing ? 1.6 : 2.4)));
        SpinDegrees = (SpinDegrees + _spinSpeed * dt) % 360;
        var armTarget = playing ? 1f : 0f;
        Arm += (armTarget - Arm) * (float)(1 - Math.Exp(-dt * 3.2));
    }

    /// <summary>拿不到本机频谱时（比如正在遥控音箱）按节拍造一份像样的律动。</summary>
    private float Synth(int i)
    {
        var t = Time;
        var n = i / (double)(Count - 1);
        var beatPhase = t * 2.05 % 1.0;
        var kick = Math.Exp(-beatPhase * 7) * Math.Exp(-n * 4.5) * 0.85;
        var body = (Math.Sin(t * 1.7 + i * 0.33) * 0.5 + 0.5) * Math.Sin(n * Math.PI) * 0.45;
        var air = (Math.Sin(t * 3.3 - i * 0.61) * 0.5 + 0.5) * n * 0.32;
        var floor = 0.10 + (Math.Sin(t * 0.8 + i * 0.15) * 0.5 + 0.5) * 0.12;
        return (float)Math.Clamp(kick + body + air + floor, 0.04, 0.98);
    }
}

internal enum StageLayer
{
    /// <summary>铺满整页，在底部画音波。</summary>
    Wave,
    /// <summary>封面后面：唱片盘、律动点环、涟漪、星轨后半圈、光晕。</summary>
    CoverBack,
    /// <summary>封面前面：唱臂、星轨前半圈。</summary>
    CoverFront,
}

/// <summary>
/// 播放页的音乐可视化，用 Win2D 直接画：
/// 封面显示（封面 / 唱片 / 律动 / 涟漪 / 星轨）与底部音波（经典柱状 / 方块电平 / 镜像声波 / 流光曲线 / 点阵）。
/// </summary>
public sealed class StageVisualizer : UserControl
{
    private const float WaveSide = 40f;

    private readonly CanvasControl _canvas;
    private readonly List<double> _ripples = new();
    private int _lastBeat;
    private double _lastRippleAt = -10;

    internal StageSpectrum? Source { get; set; }
    internal StageLayer Layer { get; set; }
    internal TrackFerryPalette Palette { get; set; } = DesignTokens.ForPreset(ThemePreset.Mist);
    /// <summary>bars / blocks / mirror / flow / dots / off。</summary>
    internal string WaveStyle { get; set; } = "flow";
    /// <summary>cover / vinyl / pulse / ripple / orbit。</summary>
    internal string CoverStyle { get; set; } = "cover";
    /// <summary>封面的半径（封面后/前两层用）。</summary>
    public double CoverRadius { get; set; } = 130;
    /// <summary>音波底边离控件底部多远。</summary>
    public double WaveBottom { get; set; } = 100;
    public double WaveHeight { get; set; } = 104;

    public StageVisualizer()
    {
        _canvas = new CanvasControl { IsHitTestVisible = false, ClearColor = Microsoft.UI.Colors.Transparent };
        _canvas.Draw += OnDraw;
        IsHitTestVisible = false;
        Content = _canvas;
    }

    public void Redraw() => _canvas.Invalidate();

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var s = Source;
        if (s is null) return;
        var w = (float)sender.ActualWidth;
        var h = (float)sender.ActualHeight;
        if (w < 20 || h < 20) return;
        var ds = args.DrawingSession;

        switch (Layer)
        {
            case StageLayer.Wave:
                if (WaveStyle != "off") DrawWave(sender, ds, w, h, s);
                break;
            case StageLayer.CoverBack:
                DrawCoverBack(sender, ds, w, h, s);
                break;
            case StageLayer.CoverFront:
                DrawCoverFront(ds, w, h, s);
                break;
        }
    }

    // ───────────────────────── 颜色 ─────────────────────────

    /// <summary>只在当前主题的青色和主色之间过渡，不另造颜色。</summary>
    private Color Spectral(double t, double alpha = 1)
    {
        var a = Palette.Teal;
        var b = Palette.Stone;
        var f = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            (byte)Math.Clamp(alpha * 255, 0, 255),
            (byte)(a.R + (b.R - a.R) * f),
            (byte)(a.G + (b.G - a.G) * f),
            (byte)(a.B + (b.B - a.B) * f));
    }

    private static Color WithAlpha(Color c, double alpha) =>
        Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), c.R, c.G, c.B);

    private Color Glint(double alpha) => Palette.IsDark
        ? Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), 255, 255, 255)
        : WithAlpha(Palette.Ink, alpha * 0.8);

    private CanvasGradientStop[] SpectralStops(double alpha)
    {
        var n = 2;
        var stops = new CanvasGradientStop[n];
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)(n - 1);
            stops[i] = new CanvasGradientStop { Position = (float)t, Color = Spectral(t, alpha) };
        }
        return stops;
    }

    /// <summary>先画到一张底片上，再叠一层高斯柔光，亮部才有发光感。</summary>
    private void WithGlow(ICanvasResourceCreator rc, CanvasDrawingSession ds, float blur, float glowOpacity, Action<CanvasDrawingSession> draw)
    {
        using var list = new CanvasCommandList(rc);
        using (var inner = list.CreateDrawingSession()) draw(inner);
        using var soft = new GaussianBlurEffect { Source = list, BlurAmount = blur, BorderMode = EffectBorderMode.Soft };
        using var faded = new OpacityEffect { Source = soft, Opacity = glowOpacity };
        if (Palette.IsDark)
        {
            var old = ds.Blend;
            ds.Blend = CanvasBlend.Add;
            ds.DrawImage(faded);
            ds.Blend = old;
        }
        else
        {
            ds.DrawImage(faded);
        }
        ds.DrawImage(list);
    }

    // ───────────────────────── 底部音波 ─────────────────────────

    private void DrawWave(ICanvasResourceCreator rc, CanvasDrawingSession ds, float w, float h, StageSpectrum s)
    {
        var baseY = h - (float)WaveBottom;
        var top = baseY - (float)WaveHeight;
        var left = WaveSide;
        var right = w - WaveSide;
        if (right - left < 80) return;

        WithGlow(rc, ds, Palette.IsDark ? 9f : 6f, Palette.IsDark ? 0.85f : 0.35f, g =>
        {
            switch (WaveStyle)
            {
                case "bars": DrawDottedBars(g, left, right, top, baseY, s); break;
                case "blocks": DrawLevelBlocks(g, left, right, top, baseY, s); break;
                case "mirror": DrawMirrorDots(g, left, right, top, baseY, s); break;
                case "dots": DrawDotMatrix(g, left, right, top, baseY, s); break;
                default: DrawFlowCurves(rc, g, left, right, top, baseY, s); break;
            }
        });
    }

    /// <summary>频带按位置取，两头稍微收一点，避免最高频那几格老是空着。</summary>
    private static float BandAt(StageSpectrum s, double t)
    {
        var pos = Math.Clamp(t, 0, 1) * (StageSpectrum.Count - 1) * 0.86;
        var lo = (int)pos;
        var f = (float)(pos - lo);
        return s.Bands[lo] * (1 - f) + s.Bands[Math.Min(StageSpectrum.Count - 1, lo + 1)] * f;
    }

    private static float PeakAt(StageSpectrum s, double t)
    {
        var idx = (int)Math.Round(Math.Clamp(t, 0, 1) * (StageSpectrum.Count - 1) * 0.86);
        return s.Peaks[idx];
    }

    /// <summary>经典柱状：一列列圆点堆起来，顶上一颗峰值点慢慢落下，底下一点倒影。</summary>
    private void DrawDottedBars(CanvasDrawingSession g, float left, float right, float top, float baseY, StageSpectrum s)
    {
        const int cols = 46;
        var step = (right - left) / cols;
        var r = Math.Min(step * 0.30f, 3.6f);
        var pitch = r * 2.7f;
        var rows = (int)((baseY - top) / pitch);
        for (var c = 0; c < cols; c++)
        {
            var t = c / (double)(cols - 1);
            var x = left + step * (c + 0.5f);
            var v = BandAt(s, t);
            var lit = v * rows;
            var color = Spectral(t);
            for (var k = 0; k < rows; k++)
            {
                var y = baseY - pitch * (k + 0.5f);
                var on = Math.Clamp(lit - k, 0, 1);
                if (on <= 0.02) break;
                var fade = 1 - k / (double)rows * 0.35;
                g.FillCircle(x, y, r * (0.75f + 0.25f * (float)on), WithAlpha(color, on * fade));
            }
            var py = baseY - pitch * (PeakAt(s, t) * rows + 0.9f);
            g.FillCircle(x, py, r * 0.9f, Glint(0.9));
            for (var k = 0; k < 3 && k < lit; k++)
            {
                g.FillCircle(x, baseY + pitch * (k + 0.7f), r * 0.7f, WithAlpha(color, 0.18 - k * 0.05));
            }
        }
    }

    /// <summary>方块电平：一格格亮起的电平表，下青上暖，熄灭的格子留一点底色。</summary>
    private void DrawLevelBlocks(CanvasDrawingSession g, float left, float right, float top, float baseY, StageSpectrum s)
    {
        const int cols = 32;
        const int rows = 14;
        var step = (right - left) / cols;
        var bw = step * 0.78f;
        var pitch = (baseY - top) / rows;
        var bh = pitch * 0.68f;
        var idle = Palette.IsDark ? Color.FromArgb(18, 255, 255, 255) : WithAlpha(Palette.Ink, 0.05);
        for (var c = 0; c < cols; c++)
        {
            var t = c / (double)(cols - 1);
            var x = left + step * c + (step - bw) / 2;
            var lit = BandAt(s, t) * rows;
            var peak = (int)Math.Min(rows - 1, PeakAt(s, t) * rows);
            for (var k = 0; k < rows; k++)
            {
                var y = baseY - pitch * (k + 1) + (pitch - bh) / 2;
                var rect = new Rect(x, y, bw, bh);
                var on = Math.Clamp(lit - k, 0, 1);
                if (on > 0.05)
                {
                    var color = Spectral(0.05 + k / (double)(rows - 1) * 0.9, 0.35 + 0.65 * on);
                    g.FillRoundedRectangle(rect, 2.2f, 2.2f, color);
                }
                else if (k == peak && peak > 0)
                {
                    g.FillRoundedRectangle(rect, 2.2f, 2.2f, Glint(0.75));
                }
                else
                {
                    g.FillRoundedRectangle(rect, 2.2f, 2.2f, idle);
                }
            }
        }
    }

    /// <summary>镜像声波：以中线为轴上下对称的点列，越往外越淡越小。</summary>
    private void DrawMirrorDots(CanvasDrawingSession g, float left, float right, float top, float baseY, StageSpectrum s)
    {
        const int cols = 58;
        var mid = (top + baseY) / 2;
        var half = (baseY - top) / 2;
        var step = (right - left) / cols;
        var r = Math.Min(step * 0.27f, 3.0f);
        var pitch = r * 2.6f;
        var rows = (int)(half / pitch);
        for (var c = 0; c < cols; c++)
        {
            var t = c / (double)(cols - 1);
            // 中间放低频，两边对称往高频走，左右看起来像一对翅膀
            var f = Math.Abs(t * 2 - 1);
            var v = BandAt(s, f);
            var x = left + step * (c + 0.5f);
            var color = Spectral(t);
            var lit = v * rows;
            g.FillCircle(x, mid, r, WithAlpha(color, 0.9));
            for (var k = 1; k <= rows; k++)
            {
                var on = Math.Clamp(lit - k + 1, 0, 1);
                if (on <= 0.02) break;
                var fall = 1 - (k / (double)rows) * 0.7;
                var rr = r * (float)(0.55 + 0.45 * fall);
                var a = on * fall;
                g.FillCircle(x, mid - pitch * k, rr, WithAlpha(color, a));
                g.FillCircle(x, mid + pitch * k, rr, WithAlpha(color, a * 0.8));
            }
        }
    }

    /// <summary>点阵：整片点阵都在，被音乐点亮的那部分变大变亮，熄灭处只剩细小的底点。</summary>
    private void DrawDotMatrix(CanvasDrawingSession g, float left, float right, float top, float baseY, StageSpectrum s)
    {
        const int cols = 64;
        const int rows = 12;
        var stepX = (right - left) / cols;
        var stepY = (baseY - top) / rows;
        var rMax = Math.Min(stepX, stepY) * 0.36f;
        var idle = Palette.IsDark ? Color.FromArgb(26, 255, 255, 255) : WithAlpha(Palette.Ink, 0.08);
        var sweep = s.Time * 0.35 % 1.0;
        for (var c = 0; c < cols; c++)
        {
            var t = c / (double)(cols - 1);
            var lit = BandAt(s, t) * rows;
            var x = left + stepX * (c + 0.5f);
            // 一道很淡的亮带从左往右扫，静音时点阵也不死板
            var shine = Math.Max(0, 1 - Math.Abs(t - sweep) * 9) * 0.25;
            for (var k = 0; k < rows; k++)
            {
                var y = baseY - stepY * (k + 0.5f);
                var on = Math.Clamp(lit - k, 0, 1);
                if (on > 0.04)
                {
                    g.FillCircle(x, y, rMax * (0.55f + 0.45f * (float)on), Spectral(t, 0.4 + 0.6 * on));
                }
                else
                {
                    g.FillCircle(x, y, rMax * 0.32f, shine > 0.01 ? Glint(0.12 + shine) : idle);
                }
            }
        }
    }

    /// <summary>流光曲线：三条错开的平滑曲线，主线渐变描边、底下淡淡的光幕，波峰上有亮点。</summary>
    private void DrawFlowCurves(ICanvasResourceCreator rc, CanvasDrawingSession g, float left, float right, float top, float baseY, StageSpectrum s)
    {
        const int pts = 40;
        var span = baseY - top;
        using var stroke = new CanvasLinearGradientBrush(rc, SpectralStops(1))
        {
            StartPoint = new Vector2(left, 0),
            EndPoint = new Vector2(right, 0),
        };
        using var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };

        for (var layer = 2; layer >= 0; layer--)
        {
            var p = new Vector2[pts];
            var amp = layer switch { 0 => 0.92, 1 => 0.66, _ => 0.44 };
            var shift = layer * 1.9;
            for (var i = 0; i < pts; i++)
            {
                var t = i / (double)(pts - 1);
                var env = Math.Pow(Math.Sin(t * Math.PI), 0.7);
                var drift = Math.Sin(s.Time * (1.1 + layer * 0.35) + t * 7 + shift) * 0.5 + 0.5;
                var v = BandAt(s, t) * 0.82 + drift * 0.18 * (s.Playing ? 1 : 0.3);
                p[i] = new Vector2(left + (right - left) * (float)t, baseY - (float)(Math.Max(0.015, v * env * amp) * span));
            }

            using var line = Smooth(rc, p, false, baseY);
            if (layer == 0)
            {
                using var fillPath = Smooth(rc, p, true, baseY);
                using var curtain = new CanvasLinearGradientBrush(rc, new[]
                {
                    new CanvasGradientStop { Position = 0, Color = Spectral(0.45, Palette.IsDark ? 0.30 : 0.18) },
                    new CanvasGradientStop { Position = 1, Color = Spectral(0.45, 0) },
                })
                {
                    StartPoint = new Vector2(0, top),
                    EndPoint = new Vector2(0, baseY),
                };
                g.FillGeometry(fillPath, curtain);
                g.DrawGeometry(line, stroke, 3.2f, round);

                // 波峰处点一颗亮珠
                for (var i = 2; i < pts - 2; i++)
                {
                    if (p[i].Y < p[i - 1].Y && p[i].Y <= p[i + 1].Y && baseY - p[i].Y > span * 0.22)
                    {
                        g.FillCircle(p[i], 3.2f, Glint(0.95));
                    }
                }
            }
            else
            {
                stroke.Opacity = layer == 1 ? 0.55f : 0.32f;
                g.DrawGeometry(line, stroke, layer == 1 ? 2.0f : 1.4f, round);
                stroke.Opacity = 1;
            }
        }
    }

    /// <summary>把点串成连续三次贝塞尔（Catmull-Rom），closed 时向下封口用来填色。</summary>
    private static CanvasGeometry Smooth(ICanvasResourceCreator rc, Vector2[] p, bool closed, float baseY)
    {
        using var pb = new CanvasPathBuilder(rc);
        if (closed)
        {
            pb.BeginFigure(new Vector2(p[0].X, baseY));
            pb.AddLine(p[0]);
        }
        else
        {
            pb.BeginFigure(p[0]);
        }
        for (var i = 0; i < p.Length - 1; i++)
        {
            var p0 = i > 0 ? p[i - 1] : p[i];
            var p1 = p[i];
            var p2 = p[i + 1];
            var p3 = i + 2 < p.Length ? p[i + 2] : p2;
            pb.AddCubicBezier(p1 + (p2 - p0) / 6f, p2 - (p3 - p1) / 6f, p2);
        }
        if (closed)
        {
            pb.AddLine(new Vector2(p[^1].X, baseY));
            pb.EndFigure(CanvasFigureLoop.Closed);
        }
        else
        {
            pb.EndFigure(CanvasFigureLoop.Open);
        }
        return CanvasGeometry.CreatePath(pb);
    }

    // ───────────────────────── 封面四周 ─────────────────────────

    private void DrawCoverBack(ICanvasResourceCreator rc, CanvasDrawingSession ds, float w, float h, StageSpectrum s)
    {
        var c = new Vector2(w / 2, h / 2);
        var r = (float)CoverRadius;
        var edge = Math.Min(w, h) / 2 - 4;

        switch (CoverStyle)
        {
            case "vinyl":
                DrawVinylDisc(rc, ds, c, edge - 6, s);
                break;
            case "pulse":
                DrawHalo(rc, ds, c, r, s, 1.4f);
                WithGlow(rc, ds, 5f, Palette.IsDark ? 0.9f : 0.3f, g => DrawPulseRing(g, c, r, edge, s));
                break;
            case "ripple":
                DrawHalo(rc, ds, c, r, s, 1.5f);
                DrawRipples(rc, ds, c, r, edge, s);
                break;
            case "orbit":
                DrawHalo(rc, ds, c, r, s, 1.3f);
                WithGlow(rc, ds, 4f, Palette.IsDark ? 0.9f : 0.3f, g => DrawOrbits(g, c, r, s, front: false));
                break;
            default:
                DrawHalo(rc, ds, c, r * 1.05f, s, 1.25f);
                break;
        }
    }

    private void DrawCoverFront(CanvasDrawingSession ds, float w, float h, StageSpectrum s)
    {
        var c = new Vector2(w / 2, h / 2);
        var r = (float)CoverRadius;
        switch (CoverStyle)
        {
            case "vinyl":
                DrawTonearm(ds, c, Math.Min(w, h) / 2 - 10, s);
                break;
            case "orbit":
                DrawOrbits(ds, c, r, s, front: true);
                break;
            case "ripple":
                // 玻璃唱盘的高光边：上亮下暗
                using (var rim = new CanvasLinearGradientBrush(ds, new[]
                {
                    new CanvasGradientStop { Position = 0, Color = Color.FromArgb(170, 255, 255, 255) },
                    new CanvasGradientStop { Position = 0.45f, Color = Color.FromArgb(20, 255, 255, 255) },
                    new CanvasGradientStop { Position = 1, Color = Color.FromArgb(90, 255, 255, 255) },
                })
                {
                    StartPoint = new Vector2(c.X - r, c.Y - r),
                    EndPoint = new Vector2(c.X + r, c.Y + r),
                })
                {
                    ds.DrawCircle(c, r - 0.5f, rim, 1.6f);
                }
                break;
        }
    }

    /// <summary>封面背后一团随低频呼吸的彩色柔光。</summary>
    private void DrawHalo(ICanvasResourceCreator rc, CanvasDrawingSession ds, Vector2 c, float r, StageSpectrum s, float reach)
    {
        var strength = Palette.IsDark ? 0.26 + s.Bass * 0.34 + s.Beat * 0.12 : 0.14 + s.Bass * 0.18;
        var tint = Spectral((s.Time * 0.04) % 1.0);
        using var brush = new CanvasRadialGradientBrush(rc, new[]
        {
            new CanvasGradientStop { Position = 0.55f, Color = WithAlpha(tint, strength) },
            new CanvasGradientStop { Position = 1f, Color = WithAlpha(tint, 0) },
        })
        {
            Center = c,
            RadiusX = r * reach,
            RadiusY = r * reach,
        };
        ds.FillCircle(c, r * reach, brush);
    }

    /// <summary>黑胶唱盘：细密纹路、两道不随盘转的反光、随盘转的几道暗纹，转起来才看得出来。</summary>
    private void DrawVinylDisc(ICanvasResourceCreator rc, CanvasDrawingSession ds, Vector2 c, float R, StageSpectrum s)
    {
        // 底下的投影
        using (var shadow = new CanvasRadialGradientBrush(rc, new[]
        {
            new CanvasGradientStop { Position = 0.86f, Color = Color.FromArgb(90, 0, 0, 0) },
            new CanvasGradientStop { Position = 1f, Color = Color.FromArgb(0, 0, 0, 0) },
        })
        {
            Center = c + new Vector2(0, 6),
            RadiusX = R * 1.06f,
            RadiusY = R * 1.06f,
        })
        {
            ds.FillCircle(c + new Vector2(0, 6), R * 1.06f, shadow);
        }

        using (var body = new CanvasRadialGradientBrush(rc, new[]
        {
            new CanvasGradientStop { Position = 0f, Color = Color.FromArgb(255, 30, 30, 34) },
            new CanvasGradientStop { Position = 0.7f, Color = Color.FromArgb(255, 18, 18, 21) },
            new CanvasGradientStop { Position = 1f, Color = Color.FromArgb(255, 8, 8, 10) },
        })
        {
            Center = c,
            RadiusX = R,
            RadiusY = R,
        })
        {
            ds.FillCircle(c, R, body);
        }

        var label = (float)CoverRadius;
        for (var g = label + 6; g < R - 4; g += 2.6f)
        {
            var a = 10 + (int)(Math.Sin(g * 0.9) * 5 + 5);
            ds.DrawCircle(c, g, Color.FromArgb((byte)a, 255, 255, 255), 0.6f);
        }
        // 两圈稍明显的曲间空白
        ds.DrawCircle(c, label + (R - label) * 0.38f, Color.FromArgb(34, 0, 0, 0), 2.4f);
        ds.DrawCircle(c, label + (R - label) * 0.70f, Color.FromArgb(34, 0, 0, 0), 2.4f);

        // 随盘转的暗纹
        var spin = (float)(s.SpinDegrees * Math.PI / 180);
        for (var k = 0; k < 3; k++)
        {
            var a0 = spin + k * 2.1f;
            using var pb = new CanvasPathBuilder(rc);
            var rr = label + (R - label) * (0.25f + k * 0.22f);
            pb.BeginFigure(c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * rr);
            pb.AddArc(c, rr, rr, a0, 0.9f);
            pb.EndFigure(CanvasFigureLoop.Open);
            using var arc = CanvasGeometry.CreatePath(pb);
            ds.DrawGeometry(arc, Color.FromArgb(22, 255, 255, 255), 1.2f);
        }

        // 固定的两道扇形反光（灯在上方，盘转反光不转）
        foreach (var mid in new[] { -0.75f, MathF.PI - 0.75f })
        {
            using var pb = new CanvasPathBuilder(rc);
            pb.BeginFigure(c + new Vector2(MathF.Cos(mid - 0.32f), MathF.Sin(mid - 0.32f)) * (label + 4));
            pb.AddArc(c, label + 4, label + 4, mid - 0.32f, 0.64f);
            pb.AddLine(c + new Vector2(MathF.Cos(mid + 0.32f), MathF.Sin(mid + 0.32f)) * (R - 2));
            pb.AddArc(c, R - 2, R - 2, mid + 0.32f, -0.64f);
            pb.EndFigure(CanvasFigureLoop.Closed);
            using var wedge = CanvasGeometry.CreatePath(pb);
            using var sheen = new CanvasRadialGradientBrush(rc, new[]
            {
                new CanvasGradientStop { Position = 0.3f, Color = Color.FromArgb(0, 255, 255, 255) },
                new CanvasGradientStop { Position = 0.75f, Color = Color.FromArgb(30, 255, 255, 255) },
                new CanvasGradientStop { Position = 1f, Color = Color.FromArgb(6, 255, 255, 255) },
            })
            {
                Center = c,
                RadiusX = R,
                RadiusY = R,
            };
            ds.FillGeometry(wedge, sheen);
        }

        // 外沿高光 + 随鼓点的一圈微光
        ds.DrawCircle(c, R - 0.8f, Color.FromArgb(60, 255, 255, 255), 1.2f);
        if (s.Beat > 0.05)
        {
            ds.DrawCircle(c, R + 3, WithAlpha(Spectral(0.5), s.Beat * 0.45), 2f);
        }
        // 标签外圈
        ds.DrawCircle(c, label + 2, Color.FromArgb(70, 0, 0, 0), 4f);
    }

    /// <summary>唱臂：右上角的金属底座，播放时落到盘面外圈，暂停抬回去。</summary>
    private void DrawTonearm(CanvasDrawingSession ds, Vector2 c, float R, StageSpectrum s)
    {
        var pivot = c + new Vector2(R * 0.93f, -R * 0.90f);
        var tip = c + new Vector2(R * 0.60f, R * 0.12f);
        var len = Vector2.Distance(pivot, tip);
        var playAngle = MathF.Atan2(tip.Y - pivot.Y, tip.X - pivot.X);
        var restAngle = MathF.PI / 2 - 0.12f;
        var ang = restAngle + (playAngle - restAngle) * s.Arm;
        var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
        var end = pivot + dir * len;
        var bend = pivot + dir * (len * 0.78f);

        using var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
        // 影子
        var sh = new Vector2(4, 7);
        ds.DrawLine(pivot + sh, bend + sh, Color.FromArgb(60, 0, 0, 0), 6f, round);
        // 臂杆：金属渐变
        using (var metal = new CanvasLinearGradientBrush(ds, new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(255, 236, 238, 242) },
            new CanvasGradientStop { Position = 0.5f, Color = Color.FromArgb(255, 168, 172, 180) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(255, 222, 224, 230) },
        })
        {
            StartPoint = pivot,
            EndPoint = end,
        })
        {
            ds.DrawLine(pivot, bend, metal, 4.4f, round);
            // 末端向内折一点，像真唱臂
            var hookDir = Vector2.Transform(dir, Matrix3x2.CreateRotation(0.45f));
            var head = bend + hookDir * (len * 0.22f);
            ds.DrawLine(bend, head, metal, 4.0f, round);
            // 唱头
            var old = ds.Transform;
            ds.Transform = Matrix3x2.CreateRotation(MathF.Atan2(hookDir.Y, hookDir.X), head);
            ds.FillRoundedRectangle(new Rect(head.X - 4, head.Y - 6, 16, 12), 2.5f, 2.5f, Color.FromArgb(255, 58, 60, 66));
            ds.FillRoundedRectangle(new Rect(head.X + 9, head.Y - 4.5, 5, 9), 1.5f, 1.5f, Color.FromArgb(255, 210, 170, 90));
            ds.Transform = old;
        }
        // 配重 + 底座
        var back = pivot - dir * 26;
        ds.DrawLine(pivot, back, Color.FromArgb(255, 120, 124, 132), 5f, round);
        ds.FillCircle(back, 8f, Color.FromArgb(255, 70, 72, 78));
        ds.FillCircle(back, 5.5f, Color.FromArgb(255, 110, 112, 120));
        ds.FillCircle(pivot + new Vector2(2, 4), 17f, Color.FromArgb(70, 0, 0, 0));
        using (var baseBrush = new CanvasRadialGradientBrush(ds, Color.FromArgb(255, 244, 245, 248), Color.FromArgb(255, 132, 136, 146))
        {
            Center = pivot - new Vector2(4, 5),
            RadiusX = 18,
            RadiusY = 18,
        })
        {
            ds.FillCircle(pivot, 15f, baseBrush);
        }
        ds.FillCircle(pivot, 5f, Color.FromArgb(255, 80, 82, 90));
    }

    /// <summary>律动：封面外一圈放射状的点列，顶上低频、左右对称，整圈慢慢转。</summary>
    private void DrawPulseRing(CanvasDrawingSession g, Vector2 c, float r, float edge, StageSpectrum s)
    {
        const int rays = 90;
        var start = r + 10;
        var room = edge - start - 2;
        const float pitch = 7.2f;
        var maxDots = Math.Max(2, (int)(room / pitch));
        var turn = (float)(s.Time * 0.06);
        for (var i = 0; i < rays; i++)
        {
            var a = i / (float)rays;
            var f = a < 0.5f ? a * 2 : (1 - a) * 2;
            var ang = -MathF.PI / 2 + a * MathF.PI * 2 + turn;
            var d = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            var v = BandAt(s, f);
            var lit = v * maxDots;
            var color = Spectral(f);
            g.FillCircle(c + d * start, 1.7f, WithAlpha(color, 0.55 + s.Beat * 0.3));
            for (var k = 1; k < maxDots; k++)
            {
                var on = Math.Clamp(lit - k + 1, 0, 1);
                if (on <= 0.03) break;
                var fall = 1 - k / (float)maxDots * 0.55f;
                g.FillCircle(c + d * (start + pitch * k), 2.3f * fall, WithAlpha(color, on * fall));
            }
        }
    }

    /// <summary>涟漪：每个鼓点从封面边上荡开一圈，没有明显鼓点时也按呼吸节奏荡。</summary>
    private void DrawRipples(ICanvasResourceCreator rc, CanvasDrawingSession ds, Vector2 c, float r, float edge, StageSpectrum s)
    {
        const double life = 2.6;
        if (s.Playing && (s.BeatSerial != _lastBeat || s.Time - _lastRippleAt > 1.9) && s.Time - _lastRippleAt > 0.32)
        {
            _ripples.Add(s.Time);
            _lastRippleAt = s.Time;
        }
        _lastBeat = s.BeatSerial;
        _ripples.RemoveAll(t => s.Time - t > life);

        WithGlow(rc, ds, 3.5f, Palette.IsDark ? 0.8f : 0.25f, g =>
        {
            foreach (var born in _ripples)
            {
                var p = (s.Time - born) / life;
                var ease = 1 - Math.Pow(1 - p, 2.4);
                var rr = r + (float)(ease * (edge - r));
                var a = Math.Pow(1 - p, 1.6);
                g.DrawCircle(c, rr, Glint(a * 0.75), (float)(2.2 - p * 1.6));
                g.DrawCircle(c, rr - 5, WithAlpha(Spectral((born * 0.1) % 1.0), a * 0.45), 1f);
            }
            // 静止的玻璃外圈
            g.DrawCircle(c, r + 6, Glint(0.18 + s.Bass * 0.25), 1f);
        });
    }

    /// <summary>星轨：三条倾斜的金属轨道，光点拖着尾巴绕封面转；前半圈画在封面前面，有穿过去的纵深感。</summary>
    private void DrawOrbits(CanvasDrawingSession g, Vector2 c, float r, StageSpectrum s, bool front)
    {
        var specs = new (float Rx, float Tilt, float Speed, float Offset)[]
        {
            (r + 22, -0.32f, 0.55f, 0f),
            (r + 40, 0.42f, -0.38f, 2.1f),
            (r + 56, 1.18f, 0.30f, 4.0f),
        };
        const int segs = 72;
        var energy = 0.6f + s.Energy * 1.8f;
        for (var o = 0; o < specs.Length; o++)
        {
            var (rx, tilt, speed, offset) = specs[o];
            var ry = rx * 0.30f;
            var rot = Matrix3x2.CreateRotation(tilt);
            Vector2 At(float th) => c + Vector2.Transform(new Vector2(MathF.Cos(th) * rx, MathF.Sin(th) * ry), rot);

            // 轨道线：前半圈（sin>0，更靠近人）亮一些
            for (var k = 0; k < segs; k++)
            {
                var t0 = k / (float)segs * MathF.PI * 2;
                var t1 = (k + 1) / (float)segs * MathF.PI * 2;
                var isFront = MathF.Sin((t0 + t1) / 2) > 0;
                if (isFront != front) continue;
                var shade = 0.5f + 0.5f * MathF.Cos((t0 + t1) / 2 - 0.8f);
                var a = (front ? 0.5 : 0.22) + shade * 0.3;
                g.DrawLine(At(t0), At(t1), Glint(a), front ? 1.3f : 1f);
            }

            // 光点和尾巴
            var head = (float)(s.Time * speed * energy + offset);
            for (var k = 0; k < 16; k++)
            {
                var th = head - Math.Sign(speed) * k * 0.045f;
                if (MathF.Sin(th) > 0 != front) continue;
                var fade = 1 - k / 16f;
                var col = Spectral((o / 2.0 * 0.8 + 0.1) % 1.0, fade * (front ? 1 : 0.6));
                g.FillCircle(At(th), (k == 0 ? 4.2f : 3f) * fade + 0.6f, col);
            }
            if (MathF.Sin(head) > 0 == front)
            {
                g.FillCircle(At(head), 2f, Glint(front ? 1 : 0.6));
            }
        }
    }
}
