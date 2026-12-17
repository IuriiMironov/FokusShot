using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FokusShot.Core;

namespace FokusShot.Annotations;

public sealed class FreehandAnnotation : AnnotationBase
{
    public List<System.Windows.Point> Points { get; } = new();
    public bool IsHighlighter { get; set; }

    public override void Render(DrawingContext dc)
    {
        if (Points.Count == 0) return;

        var color = Color;
        double width = IsHighlighter ? Math.Max(10.0, Thickness * 4.5) : Thickness;
        if (IsHighlighter)
        {
            byte hlAlpha = color.A == 0
                ? (byte)0
                : (byte)Math.Clamp((int)Math.Round(95.0 * color.A / 255.0), 1, 255);
            color = System.Windows.Media.Color.FromArgb(hlAlpha, color.R, color.G, color.B);
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();

        if (Points.Count == 1)
        {
            dc.DrawEllipse(brush, null, Points[0], width / 2.0, width / 2.0);
            return;
        }

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(Points[0], isFilled: false, isClosed: false);
            ctx.PolyLineTo(Points.Skip(1).ToList(), isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();

        var pen = new System.Windows.Media.Pen(brush, width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        dc.DrawGeometry(null, pen, geometry);
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        double effTol = tolerance + (IsHighlighter ? Thickness * 2.0 : Thickness * 0.5);
        if (Points.Count == 1)
            return (point - Points[0]).Length <= effTol;

        for (int i = 0; i < Points.Count - 1; i++)
        {
            if (DistanceToSegment(point, Points[i], Points[i + 1]) <= effTol)
                return true;
        }
        return false;
    }

    public override Rect GetBounds()
    {
        if (Points.Count == 0) return Rect.Empty;
        double minX = Points.Min(p => p.X);
        double minY = Points.Min(p => p.Y);
        double maxX = Points.Max(p => p.X);
        double maxY = Points.Max(p => p.Y);
        double pad = (IsHighlighter ? Thickness * 2.25 : Thickness / 2.0) + 2;
        return new Rect(minX - pad, minY - pad, (maxX - minX) + pad * 2, (maxY - minY) + pad * 2);
    }

    public override void Translate(Vector delta)
    {
        for (int i = 0; i < Points.Count; i++)
            Points[i] += delta;
    }

    public override object CaptureGeometrySnapshot() => Points.ToArray();

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is not System.Windows.Point[] pts) return;
        Points.Clear();
        Points.AddRange(pts);
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is not System.Windows.Point[] pts) return;
        Points.Clear();
        foreach (var pt in pts)
            Points.Add(ScalePoint(pt, anchor, scaleX, scaleY));
    }
}

public sealed class LineAnnotation : AnnotationBase
{
    public System.Windows.Point Start { get; set; }
    public System.Windows.Point End { get; set; }

    public void UpdateEnd(System.Windows.Point end, bool snap45) =>
        End = snap45 ? SnapAngle45(Start, end) : end;

    public override void Render(DrawingContext dc)
    {
        var brush = new SolidColorBrush(Color);
        brush.Freeze();
        var pen = new System.Windows.Media.Pen(brush, Thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        dc.DrawLine(pen, Start, End);
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0) =>
        DistanceToSegment(point, Start, End) <= tolerance + Thickness * 0.5;

    public override Rect GetBounds()
    {
        var rect = new Rect(Start, End);
        rect.Inflate(Thickness + 2, Thickness + 2);
        return rect;
    }

    public override void Translate(Vector delta)
    {
        Start += delta;
        End += delta;
    }

    public override object CaptureGeometrySnapshot() => (Start, End);

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is (System.Windows.Point s, System.Windows.Point e))
        {
            Start = s;
            End = e;
        }
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is (System.Windows.Point s, System.Windows.Point e))
        {
            Start = ScalePoint(s, anchor, scaleX, scaleY);
            End = ScalePoint(e, anchor, scaleX, scaleY);
        }
    }
}

public sealed class ArrowAnnotation : AnnotationBase
{
    public System.Windows.Point Start { get; set; }
    public System.Windows.Point End { get; set; }

    public void UpdateEnd(System.Windows.Point end, bool snap45) =>
        End = snap45 ? SnapAngle45(Start, end) : end;

    public override void Render(DrawingContext dc)
    {
        var vec = End - Start;
        double len = vec.Length;
        if (len < 1.0) return;

        var brush = new SolidColorBrush(Color);
        brush.Freeze();

        double desiredHeadLength = Math.Max(12.0, Thickness * 4.2 + 6.0);
        double headLength = Math.Min(desiredHeadLength, len * 0.65);
        double headWidth = headLength * 0.72;

        Vector dir = vec / len;
        Vector perp = new(-dir.Y, dir.X);

        // Shorten shaft so round cap stays neatly inside the arrowhead base.
        var shaftEnd = End - dir * (headLength * 0.72);
        var pen = new System.Windows.Media.Pen(brush, Thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Flat
        };
        pen.Freeze();
        dc.DrawLine(pen, Start, shaftEnd);

        var baseCenter = End - dir * headLength;
        var notchCenter = End - dir * (headLength * 0.75);
        var leftWing = baseCenter + perp * (headWidth * 0.5);
        var rightWing = baseCenter - perp * (headWidth * 0.5);

        var headGeo = new StreamGeometry();
        using (var ctx = headGeo.Open())
        {
            ctx.BeginFigure(End, isFilled: true, isClosed: true);
            ctx.LineTo(leftWing, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(notchCenter, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(rightWing, isStroked: false, isSmoothJoin: false);
        }
        headGeo.Freeze();

        dc.DrawGeometry(brush, null, headGeo);
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0) =>
        DistanceToSegment(point, Start, End) <= tolerance + Thickness;

    public override Rect GetBounds()
    {
        var rect = new Rect(Start, End);
        double pad = Thickness * 3 + 8;
        rect.Inflate(pad, pad);
        return rect;
    }

    public override void Translate(Vector delta)
    {
        Start += delta;
        End += delta;
    }

    public override object CaptureGeometrySnapshot() => (Start, End);

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is (System.Windows.Point s, System.Windows.Point e))
        {
            Start = s;
            End = e;
        }
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is (System.Windows.Point s, System.Windows.Point e))
        {
            Start = ScalePoint(s, anchor, scaleX, scaleY);
            End = ScalePoint(e, anchor, scaleX, scaleY);
        }
    }
}

public sealed class RectangleAnnotation : AnnotationBase
{
    public System.Windows.Point Start { get; set; }
    public Rect Bounds { get; set; }

    public void UpdateFromPoints(System.Windows.Point start, System.Windows.Point current, bool keepSquare)
    {
        Start = start;
        Bounds = keepSquare ? MakeSquareOrCircle(start, current) : new Rect(start, current);
    }

    public override void Render(DrawingContext dc)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        var brush = new SolidColorBrush(Color);
        brush.Freeze();
        var pen = new System.Windows.Media.Pen(brush, Thickness)
        {
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        dc.DrawRoundedRectangle(null, pen, Bounds, 2, 2);
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        double tol = tolerance + Thickness * 0.5;
        var outer = Bounds;
        outer.Inflate(tol, tol);
        if (!outer.Contains(point)) return false;

        var inner = Bounds;
        if (inner.Width > tol * 2 && inner.Height > tol * 2)
        {
            inner.Inflate(-tol, -tol);
            return !inner.Contains(point);
        }
        return true;
    }

    public override Rect GetBounds()
    {
        var rect = Bounds;
        rect.Inflate(Thickness + 2, Thickness + 2);
        return rect;
    }

    public override void Translate(Vector delta)
    {
        var b = Bounds;
        b.Offset(delta);
        Bounds = b;
        Start += delta;
    }

    public override object CaptureGeometrySnapshot() => Bounds;

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is Rect r)
        {
            Bounds = r;
            Start = r.TopLeft;
        }
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is Rect r)
        {
            Bounds = ScaleRect(r, anchor, scaleX, scaleY, minSize: 8.0);
            Start = Bounds.TopLeft;
        }
    }
}

public sealed class EllipseAnnotation : AnnotationBase
{
    public System.Windows.Point Start { get; set; }
    public Rect Bounds { get; set; }

    public void UpdateFromPoints(System.Windows.Point start, System.Windows.Point current, bool keepCircle)
    {
        Start = start;
        Bounds = keepCircle ? MakeSquareOrCircle(start, current) : new Rect(start, current);
    }

    public override void Render(DrawingContext dc)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        var brush = new SolidColorBrush(Color);
        brush.Freeze();
        var pen = new System.Windows.Media.Pen(brush, Thickness);
        pen.Freeze();
        var center = new System.Windows.Point(Bounds.X + Bounds.Width / 2.0, Bounds.Y + Bounds.Height / 2.0);
        dc.DrawEllipse(null, pen, center, Bounds.Width / 2.0, Bounds.Height / 2.0);
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return false;
        double rx = Bounds.Width / 2.0;
        double ry = Bounds.Height / 2.0;
        double cx = Bounds.X + rx;
        double cy = Bounds.Y + ry;
        double dx = point.X - cx;
        double dy = point.Y - cy;

        double tol = tolerance + Thickness * 0.5;
        double outerNorm = (dx * dx) / Math.Pow(rx + tol, 2) + (dy * dy) / Math.Pow(ry + tol, 2);
        if (outerNorm > 1.0) return false;

        if (rx > tol && ry > tol)
        {
            double innerNorm = (dx * dx) / Math.Pow(rx - tol, 2) + (dy * dy) / Math.Pow(ry - tol, 2);
            return innerNorm >= 1.0;
        }
        return true;
    }

    public override Rect GetBounds()
    {
        var rect = Bounds;
        rect.Inflate(Thickness + 2, Thickness + 2);
        return rect;
    }

    public override void Translate(Vector delta)
    {
        var b = Bounds;
        b.Offset(delta);
        Bounds = b;
        Start += delta;
    }

    public override object CaptureGeometrySnapshot() => Bounds;

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is Rect r)
        {
            Bounds = r;
            Start = r.TopLeft;
        }
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is Rect r)
        {
            Bounds = ScaleRect(r, anchor, scaleX, scaleY, minSize: 8.0);
            Start = Bounds.TopLeft;
        }
    }
}

public sealed class TextAnnotation : AnnotationBase
{
    private static readonly Typeface DefaultTypeface = new(
        new System.Windows.Media.FontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    public System.Windows.Point Position { get; set; }
    public string Text { get; set; } = string.Empty;
    public double FontSize { get; set; } = 18.0;

    private FormattedText CreateFormattedText(System.Windows.Media.Brush brush)
    {
        return new FormattedText(
            Text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            DefaultTypeface,
            FontSize,
            brush,
            1.0);
    }

    public override void Render(DrawingContext dc)
    {
        if (string.IsNullOrWhiteSpace(Text)) return;

        // Subtle dark shadow/outline for readability over bright or dark UI.
        var shadowBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 0, 0, 0));
        shadowBrush.Freeze();
        var shadowText = CreateFormattedText(shadowBrush);
        dc.DrawText(shadowText, new System.Windows.Point(Position.X + 1.2, Position.Y + 1.2));

        var mainBrush = new SolidColorBrush(Color);
        mainBrush.Freeze();
        var mainText = CreateFormattedText(mainBrush);
        dc.DrawText(mainText, Position);
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        var bounds = GetBounds();
        bounds.Inflate(tolerance, tolerance);
        return bounds.Contains(point);
    }

    public override Rect GetBounds()
    {
        if (string.IsNullOrWhiteSpace(Text))
            return new Rect(Position, new System.Windows.Size(20, FontSize + 6));

        var ft = CreateFormattedText(System.Windows.Media.Brushes.White);
        return new Rect(Position.X - 3, Position.Y - 2, Math.Max(16, ft.Width + 8), Math.Max(16, ft.Height + 6));
    }

    public override void Translate(Vector delta)
    {
        Position += delta;
    }

    public override object CaptureGeometrySnapshot() => (Position, FontSize);

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is (System.Windows.Point p, double fs))
        {
            Position = p;
            FontSize = fs;
        }
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is (System.Windows.Point p, double fs))
        {
            double s = Math.Max(0.25, (Math.Abs(scaleX) + Math.Abs(scaleY)) / 2.0);
            FontSize = Math.Clamp(fs * s, 10.0, 96.0);
            Position = ScalePoint(p, anchor, scaleX, scaleY);
        }
    }
}

public sealed class TextCalloutAnnotation : AnnotationBase
{
    private static readonly Typeface CalloutTypeface = new(
        new System.Windows.Media.FontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    public const double PadX = 10.0;
    public const double PadY = 6.0;

    public System.Windows.Point TargetPoint { get; set; }
    public System.Windows.Point TextPosition { get; set; }
    public string Text { get; set; } = string.Empty;
    public double FontSize { get; set; } = 18.0;

    private FormattedText CreateFormattedText(System.Windows.Media.Brush brush)
    {
        return new FormattedText(
            Text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            CalloutTypeface,
            FontSize,
            brush,
            1.0);
    }

    public Rect GetBoxRect()
    {
        if (string.IsNullOrWhiteSpace(Text))
            return new Rect(TextPosition.X, TextPosition.Y, 92, FontSize + PadY * 2 + 4);

        var ft = CreateFormattedText(System.Windows.Media.Brushes.White);
        return new Rect(
            TextPosition.X,
            TextPosition.Y,
            Math.Max(36, ft.Width + PadX * 2),
            Math.Max(26, ft.Height + PadY * 2));
    }

    public static System.Windows.Point ComputeEdgeAnchor(Rect box, System.Windows.Point target)
    {
        var center = new System.Windows.Point(box.X + box.Width / 2.0, box.Y + box.Height / 2.0);
        double dx = target.X - center.X;
        double dy = target.Y - center.Y;
        if (Math.Abs(dx) < 1e-3 && Math.Abs(dy) < 1e-3)
            return center;

        double halfW = Math.Max(1.0, box.Width / 2.0);
        double halfH = Math.Max(1.0, box.Height / 2.0);
        double tx = Math.Abs(dx) > 1e-6 ? halfW / Math.Abs(dx) : double.PositiveInfinity;
        double ty = Math.Abs(dy) > 1e-6 ? halfH / Math.Abs(dy) : double.PositiveInfinity;
        double t = Math.Min(tx, ty);

        return new System.Windows.Point(center.X + dx * t, center.Y + dy * t);
    }

    public override void Render(DrawingContext dc)
    {
        var box = GetBoxRect();
        var anchor = ComputeEdgeAnchor(box, TargetPoint);
        if (!box.Contains(TargetPoint) && (TargetPoint - anchor).Length > 8.0)
        {
            var arrow = new ArrowAnnotation
            {
                Start = anchor,
                End = TargetPoint,
                Color = Color,
                Thickness = Math.Max(2.0, Thickness)
            };
            arrow.Render(dc);
        }

        var bgBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 24, 24, 30));
        bgBrush.Freeze();
        var borderBrush = new SolidColorBrush(Color);
        borderBrush.Freeze();
        var borderPen = new System.Windows.Media.Pen(borderBrush, Math.Clamp(Thickness * 0.55, 1.5, 4.0));
        borderPen.Freeze();

        dc.DrawRoundedRectangle(bgBrush, borderPen, box, 7, 7);

        if (!string.IsNullOrWhiteSpace(Text))
        {
            var textBrush = new SolidColorBrush(Color);
            textBrush.Freeze();
            var ft = CreateFormattedText(textBrush);
            dc.DrawText(ft, new System.Windows.Point(box.X + PadX, box.Y + PadY));
        }
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        var box = GetBoxRect();
        box.Inflate(tolerance, tolerance);
        if (box.Contains(point))
            return true;

        var anchor = ComputeEdgeAnchor(GetBoxRect(), TargetPoint);
        return DistanceToSegment(point, anchor, TargetPoint) <= tolerance + Thickness;
    }

    public override Rect GetBounds()
    {
        var rect = GetBoxRect();
        rect.Union(TargetPoint);
        rect.Inflate(6, 6);
        return rect;
    }

    public override void Translate(Vector delta)
    {
        TextPosition += delta;
        TargetPoint += delta;
    }

    public override object CaptureGeometrySnapshot() => (TextPosition, TargetPoint, FontSize);

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is (System.Windows.Point tp, System.Windows.Point tgt, double fs))
        {
            TextPosition = tp;
            TargetPoint = tgt;
            FontSize = fs;
        }
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is (System.Windows.Point tp, System.Windows.Point tgt, double fs))
        {
            double s = Math.Max(0.25, (Math.Abs(scaleX) + Math.Abs(scaleY)) / 2.0);
            FontSize = Math.Clamp(fs * s, 10.0, 96.0);
            TextPosition = ScalePoint(tp, anchor, scaleX, scaleY);
            TargetPoint = ScalePoint(tgt, anchor, scaleX, scaleY);
        }
    }
}

public sealed class NumberBadgeAnnotation : AnnotationBase
{
    private static readonly Typeface BadgeTypeface = new(
        new System.Windows.Media.FontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.Bold,
        FontStretches.Normal);

    public System.Windows.Point Center { get; set; }
    public System.Windows.Point? TargetPoint { get; set; }
    public int Number { get; set; } = 1;
    public double Radius { get; set; } = 14.0;

    public static double GetLuminance(System.Windows.Media.Color color) =>
        (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;

    public static bool ShouldUseDarkForeground(System.Windows.Media.Color color) =>
        GetLuminance(color) > 0.68;

    public override void Render(DrawingContext dc)
    {
        var fillBrush = new SolidColorBrush(Color);
        fillBrush.Freeze();

        if (TargetPoint is { } target && (target - Center).Length > Radius + 6.0)
        {
            var arrow = new ArrowAnnotation
            {
                Start = Center,
                End = target,
                Color = Color,
                Thickness = Math.Max(2.5, Thickness)
            };
            arrow.Render(dc);
        }

        // Shadow ring
        var shadowBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 0, 0, 0));
        shadowBrush.Freeze();
        dc.DrawEllipse(shadowBrush, null, new System.Windows.Point(Center.X, Center.Y + 1.5), Radius + 1, Radius + 1);

        double lum = GetLuminance(Color);
        var borderColor = lum > 0.85
            ? System.Windows.Media.Color.FromRgb(0x30, 0x30, 0x38)
            : Colors.White;
        var borderBrush = new SolidColorBrush(borderColor);
        borderBrush.Freeze();
        var borderPen = new System.Windows.Media.Pen(borderBrush, 2.0);
        borderPen.Freeze();
        dc.DrawEllipse(fillBrush, borderPen, Center, Radius, Radius);

        var textBrush = ShouldUseDarkForeground(Color)
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x18, 0x18, 0x1C))
            : System.Windows.Media.Brushes.White;
        if (!textBrush.IsFrozen) textBrush.Freeze();

        var text = new FormattedText(
            Number.ToString(CultureInfo.InvariantCulture),
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            BadgeTypeface,
            Radius * 1.15,
            textBrush,
            1.0);

        var textOrigin = new System.Windows.Point(
            Center.X - text.Width / 2.0,
            Center.Y - text.Height / 2.0);
        dc.DrawText(text, textOrigin);
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        if ((point - Center).Length <= Radius + tolerance)
            return true;

        if (TargetPoint is { } target)
            return DistanceToSegment(point, Center, target) <= tolerance + Thickness;

        return false;
    }

    public override Rect GetBounds()
    {
        var rect = new Rect(Center.X - Radius, Center.Y - Radius, Radius * 2, Radius * 2);
        if (TargetPoint is { } target)
            rect.Union(target);
        rect.Inflate(4, 4);
        return rect;
    }

    public override void Translate(Vector delta)
    {
        Center += delta;
        if (TargetPoint is { } target)
            TargetPoint = target + delta;
    }

    private readonly record struct BadgeSnapshot(System.Windows.Point Center, System.Windows.Point? TargetPoint, double Radius);

    public override object CaptureGeometrySnapshot() => new BadgeSnapshot(Center, TargetPoint, Radius);

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is BadgeSnapshot s)
        {
            Center = s.Center;
            TargetPoint = s.TargetPoint;
            Radius = s.Radius;
        }
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is BadgeSnapshot snap)
        {
            double s = Math.Max(0.3, (Math.Abs(scaleX) + Math.Abs(scaleY)) / 2.0);
            Radius = Math.Clamp(snap.Radius * s, 10.0, 44.0);
            Center = ScalePoint(snap.Center, anchor, scaleX, scaleY);
            TargetPoint = snap.TargetPoint is { } t ? ScalePoint(t, anchor, scaleX, scaleY) : null;
        }
    }
}

public sealed class BlurAnnotation : AnnotationBase
{
    private readonly CapturedScreen? _screen;
    private readonly double _dpiX;
    private readonly double _dpiY;
    private BitmapSource? _cachedTile;
    private Rect _cachedBounds;

    public Rect Bounds { get; set; }
    public BlurStyle BlurStyle { get; set; }
    public int Strength { get; set; }

    public BlurAnnotation(CapturedScreen? screen, double dpiX, double dpiY, BlurStyle style, int strength)
    {
        _screen = screen;
        _dpiX = dpiX > 0 ? dpiX : 1.0;
        _dpiY = dpiY > 0 ? dpiY : 1.0;
        BlurStyle = style;
        Strength = strength;
    }

    public void UpdateBounds(Rect bounds)
    {
        Bounds = bounds;
        _cachedTile = null;
    }

    public override void Render(DrawingContext dc)
    {
        if (Bounds.Width < 2 || Bounds.Height < 2) return;

        if (_screen is null)
        {
            var fallback = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 40, 40, 48));
            fallback.Freeze();
            dc.DrawRectangle(fallback, null, Bounds);
            return;
        }

        if (_cachedTile is null || _cachedBounds != Bounds)
        {
            RebuildTile();
        }

        if (_cachedTile is not null)
        {
            dc.DrawImage(_cachedTile, Bounds);
        }
    }

    private void RebuildTile()
    {
        if (_screen is null) return;

        var imgRect = CoordinateMapper.DipSelectionToImageRect(
            Bounds,
            _screen.PixelWidth,
            _screen.PixelHeight,
            _dpiX,
            _dpiY);

        var cropped = _screen.CropPixels(imgRect);
        var blurred = BlurRenderer.RenderBlurRegion(cropped, imgRect.Width, imgRect.Height, BlurStyle, Strength);
        if (blurred.Length == 0) return;

        var bmp = BitmapSource.Create(
            imgRect.Width,
            imgRect.Height,
            96.0,
            96.0,
            PixelFormats.Bgra32,
            null,
            blurred,
            imgRect.Width * 4);
        bmp.Freeze();

        _cachedTile = bmp;
        _cachedBounds = Bounds;
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        var rect = Bounds;
        rect.Inflate(tolerance, tolerance);
        return rect.Contains(point);
    }

    public override Rect GetBounds() => Bounds;

    public override void Translate(Vector delta)
    {
        var b = Bounds;
        b.Offset(delta);
        Bounds = b;
        _cachedTile = null;
    }

    public override object CaptureGeometrySnapshot() => Bounds;

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is Rect r)
            UpdateBounds(r);
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is Rect r)
            UpdateBounds(ScaleRect(r, anchor, scaleX, scaleY, minSize: 12.0));
    }
}
