using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TrackFerry.Desktop.Design;
using Windows.UI;

namespace TrackFerry.Desktop.Controls;

public sealed class WaterStageCanvas : UserControl
{
    private readonly CanvasControl _canvas = new() { IsHitTestVisible = false };
    private TrackFerryPalette _palette = DesignTokens.Night;
    private string _scene = "lake";
    private float _phase;
    private float _energy;
    private float _sinceDraw;

    public WaterStageCanvas()
    {
        Content = _canvas;
        _canvas.Draw += Draw;
        Unloaded += (_, _) => _canvas.RemoveFromVisualTree();
    }

    internal void Configure(TrackFerryPalette palette, string scene)
    {
        _palette = palette;
        _scene = scene;
        _canvas.Invalidate();
    }

    internal void Advance(double seconds, float energy)
    {
        if (_scene == "paper") return;
        _phase += (float)seconds;
        _energy += (energy - _energy) * (1 - MathF.Exp(-4 * (float)seconds));
        _sinceDraw += (float)seconds;
        if (_sinceDraw < 1f / 30) return;
        _sinceDraw = 0;
        _canvas.Invalidate();
    }

    private void Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var width = (float)sender.ActualWidth;
        var height = (float)sender.ActualHeight;
        if (width < 2 || height < 2) return;
        var drawing = args.DrawingSession;
        var lake = _scene == "lake";
        var quiet = _scene == "paper";
        var dark = _palette.IsDark;
        var baseColor = _palette.Bg;
        drawing.Clear(lake ? Microsoft.UI.Colors.Transparent : baseColor);
        void Wash(Color color, float centerX, float centerY, float radiusX, float radiusY, float opacity)
        {
            using var light = new CanvasRadialGradientBrush(sender, new[]
            {
                new CanvasGradientStop { Position = 0, Color = color with { A = (byte)(255 * opacity) } },
                new CanvasGradientStop { Position = 0.46f, Color = color with { A = (byte)(120 * opacity) } },
                new CanvasGradientStop { Position = 1, Color = color with { A = 0 } }
            })
            {
                Center = new Vector2(width * centerX, height * centerY),
                RadiusX = radiusX * width,
                RadiusY = radiusY * height
            };
            drawing.FillEllipse(light.Center, light.RadiusX, light.RadiusY, light);
        }

        var drift = quiet ? 0 : MathF.Sin(_phase * 0.15f);
        var strength = quiet ? 0.12f : lake ? 0.23f : dark ? 0.62f : 0.44f;
        Wash(_palette.Teal, 0.24f + drift * 0.09f, 0.38f, 0.58f, 0.86f, strength);
        Wash(_palette.Stone, 0.25f, 0.74f - drift * 0.08f, 0.43f, 0.42f, strength * (quiet ? 0.5f : 0.62f + _energy * 0.25f));
        if (_scene == "aurora")
            Wash(_palette.StoneHi, 0.88f, 0.09f + drift * 0.12f, 0.48f, 0.55f, dark ? 0.21f : 0.15f);
        if (quiet) return;
        using var shade = new CanvasLinearGradientBrush(sender, new[]
        {
            new CanvasGradientStop { Position = 0, Color = baseColor with { A = 52 } },
            new CanvasGradientStop { Position = 0.63f, Color = baseColor with { A = 0 } },
            new CanvasGradientStop { Position = 1, Color = baseColor with { A = 206 } }
        })
        {
            StartPoint = Vector2.Zero, EndPoint = new Vector2(0, height)
        };
        drawing.FillRectangle(0, 0, width, height, shade);
    }
}
