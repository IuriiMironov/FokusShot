using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace FokusShot.Overlays;

public sealed class LaserPointerLayer : FrameworkElement
{
    private readonly record struct LaserPoint(System.Windows.Point Position, double Timestamp, bool IsBreak);

    private const double TrailLifetimeSeconds = 1.45;
    private readonly List<LaserPoint> _points = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private bool _isSubscribed;
    private bool _isDrawing;
    private System.Windows.Point _currentPointer;

    public System.Windows.Media.Color LaserColor { get; set; } = System.Windows.Media.Color.FromRgb(0xFF, 0x20, 0x20);
    public double LaserThickness { get; set; } = 3.5;

    public LaserPointerLayer()
    {
        IsHitTestVisible = false;
    }

    public void StartStroke(System.Windows.Point point)
    {
        _isDrawing = true;
        _currentPointer = point;
        _points.Add(new LaserPoint(point, _clock.Elapsed.TotalSeconds, IsBreak: true));
        EnsureRenderingLoop();
        InvalidateVisual();
    }

    public void AddPoint(System.Windows.Point point)
    {
        if (!_isDrawing) return;
        _currentPointer = point;
        if (_points.Count == 0 || (point - _points[^1].Position).Length >= 1.5)
        {
            _points.Add(new LaserPoint(point, _clock.Elapsed.TotalSeconds, IsBreak: false));
            EnsureRenderingLoop();
        }
    }

    public void EndStroke()
    {
        _isDrawing = false;
        InvalidateVisual();
    }

    public void Clear()
    {
        _isDrawing = false;
        _points.Clear();
        StopRenderingLoop();
        InvalidateVisual();
    }

    private void EnsureRenderingLoop()
    {
        if (_isSubscribed) return;
        _isSubscribed = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRenderingLoop()
    {
        if (!_isSubscribed) return;
        _isSubscribed = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        _points.RemoveAll(p => now - p.Timestamp > TrailLifetimeSeconds);

        InvalidateVisual();

        if (!_isDrawing && _points.Count == 0)
        {
            StopRenderingLoop();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double now = _clock.Elapsed.TotalSeconds;
        double baseGlowWidth = Math.Max(7.0, LaserThickness * 2.8 + 4.0);
        double baseCoreWidth = Math.Max(2.0, LaserThickness * 0.85 + 1.0);
        double opacity = LaserColor.A / 255.0;

        for (int i = 1; i < _points.Count; i++)
        {
            var prev = _points[i - 1];
            var curr = _points[i];
            if (curr.IsBreak) continue;

            double age = now - curr.Timestamp;
            double life = Math.Clamp(1.0 - age / TrailLifetimeSeconds, 0.0, 1.0);
            if (life <= 0.01) continue;

            byte glowAlpha = (byte)(110 * life * life * opacity);
            byte coreAlpha = (byte)(245 * life * opacity);

            var glowPen = new System.Windows.Media.Pen(
                FreezeBrush(System.Windows.Media.Color.FromArgb(glowAlpha, LaserColor.R, LaserColor.G, LaserColor.B)),
                baseGlowWidth * (0.35 + 0.65 * life))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            glowPen.Freeze();
            dc.DrawLine(glowPen, prev.Position, curr.Position);

            var corePen = new System.Windows.Media.Pen(
                FreezeBrush(System.Windows.Media.Color.FromArgb(coreAlpha, 255, 245, 245)),
                baseCoreWidth * (0.3 + 0.7 * life))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            corePen.Freeze();
            dc.DrawLine(corePen, prev.Position, curr.Position);
        }

        if (_isDrawing)
        {
            double outerR = Math.Max(9.0, LaserThickness * 2.2 + 5.0);
            double innerR = Math.Max(3.2, LaserThickness * 0.9);
            var haloBrush = new RadialGradientBrush(
                System.Windows.Media.Color.FromArgb((byte)(200 * opacity), LaserColor.R, LaserColor.G, LaserColor.B),
                System.Windows.Media.Color.FromArgb(0, LaserColor.R, LaserColor.G, LaserColor.B));
            haloBrush.Freeze();

            dc.DrawEllipse(haloBrush, null, _currentPointer, outerR, outerR);
            dc.DrawEllipse(
                FreezeBrush(System.Windows.Media.Color.FromArgb((byte)(255 * opacity), 255, 255, 255)),
                null,
                _currentPointer,
                innerR,
                innerR);
        }
    }

    private static SolidColorBrush FreezeBrush(System.Windows.Media.Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
