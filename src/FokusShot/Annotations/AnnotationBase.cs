using System.Windows;
using System.Windows.Media;

namespace FokusShot.Annotations;

public abstract class AnnotationBase
{
    public System.Windows.Media.Color Color { get; set; } = Colors.Red;
    public double Thickness { get; set; } = 3.0;
    public double RotationDegrees { get; set; }

    public abstract void Render(DrawingContext dc);
    public abstract bool HitTest(System.Windows.Point point, double tolerance = 8.0);
    public abstract Rect GetBounds();
    public abstract void Translate(Vector delta);

    public virtual void RenderWithTransform(DrawingContext dc)
    {
        if (Math.Abs(RotationDegrees) <= 0.1)
        {
            Render(dc);
            return;
        }

        var bounds = GetBounds();
        var center = new System.Windows.Point(bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0);
        dc.PushTransform(new RotateTransform(RotationDegrees, center.X, center.Y));
        Render(dc);
        dc.Pop();
    }

    public virtual bool HitTestWithTransform(System.Windows.Point point, double tolerance = 8.0)
    {
        if (Math.Abs(RotationDegrees) <= 0.1)
            return HitTest(point, tolerance);

        var bounds = GetBounds();
        var center = new System.Windows.Point(bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0);
        var localPoint = RotatePoint(point, center, -RotationDegrees);
        return HitTest(localPoint, tolerance);
    }

    public virtual Rect GetUnrotatedBounds() => GetBounds();

    public virtual Rect GetTransformedBounds()
    {
        var bounds = GetBounds();
        if (bounds.IsEmpty || Math.Abs(RotationDegrees) <= 0.1)
            return bounds;

        var center = new System.Windows.Point(bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0);
        return RotateBoundingRect(bounds, center, RotationDegrees);
    }

    public virtual object CaptureGeometrySnapshot() => GetBounds();

    public virtual void RestoreGeometrySnapshot(object snapshot)
    {
    }

    public virtual void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
    }

    public static double NormalizeAngle(double degrees)
    {
        double angle = degrees % 360.0;
        if (angle < 0) angle += 360.0;
        if (Math.Abs(angle - 360.0) < 0.01) angle = 0.0;
        return angle;
    }

    public static System.Windows.Point RotatePoint(System.Windows.Point p, System.Windows.Point origin, double angleDegrees)
    {
        double rad = angleDegrees * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double dx = p.X - origin.X;
        double dy = p.Y - origin.Y;
        return new System.Windows.Point(
            origin.X + dx * cos - dy * sin,
            origin.Y + dx * sin + dy * cos);
    }

    protected static Rect RotateBoundingRect(Rect bounds, System.Windows.Point center, double angleDegrees)
    {
        var corners = new[]
        {
            RotatePoint(new System.Windows.Point(bounds.Left, bounds.Top), center, angleDegrees),
            RotatePoint(new System.Windows.Point(bounds.Right, bounds.Top), center, angleDegrees),
            RotatePoint(new System.Windows.Point(bounds.Right, bounds.Bottom), center, angleDegrees),
            RotatePoint(new System.Windows.Point(bounds.Left, bounds.Bottom), center, angleDegrees)
        };

        double minX = corners.Min(p => p.X);
        double minY = corners.Min(p => p.Y);
        double maxX = corners.Max(p => p.X);
        double maxY = corners.Max(p => p.Y);
        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    protected static System.Windows.Point ScalePoint(System.Windows.Point p, System.Windows.Point anchor, double sx, double sy) =>
        new(anchor.X + (p.X - anchor.X) * sx, anchor.Y + (p.Y - anchor.Y) * sy);

    protected static Rect ScaleRect(Rect rect, System.Windows.Point anchor, double sx, double sy, double minSize = 8.0)
    {
        var p1 = ScalePoint(new System.Windows.Point(rect.Left, rect.Top), anchor, sx, sy);
        var p2 = ScalePoint(new System.Windows.Point(rect.Right, rect.Bottom), anchor, sx, sy);
        var scaled = new Rect(p1, p2);
        return new Rect(scaled.X, scaled.Y, Math.Max(minSize, scaled.Width), Math.Max(minSize, scaled.Height));
    }

    protected static double DistanceToSegment(System.Windows.Point p, System.Windows.Point a, System.Windows.Point b)
    {
        var ab = b - a;
        double lenSq = ab.LengthSquared;
        if (lenSq < 1e-6)
            return (p - a).Length;

        double t = Math.Clamp(((p - a) * ab) / lenSq, 0.0, 1.0);
        var proj = a + t * ab;
        return (p - proj).Length;
    }

    protected static System.Windows.Point SnapAngle45(System.Windows.Point start, System.Windows.Point end)
    {
        var delta = end - start;
        double length = delta.Length;
        if (length < 1e-3) return end;

        double angle = Math.Atan2(delta.Y, delta.X);
        double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
        return new System.Windows.Point(
            start.X + length * Math.Cos(snapped),
            start.Y + length * Math.Sin(snapped));
    }

    protected static Rect MakeSquareOrCircle(System.Windows.Point start, System.Windows.Point end)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        double x = dx >= 0 ? start.X : start.X - side;
        double y = dy >= 0 ? start.Y : start.Y - side;
        return new Rect(x, y, side, side);
    }
}
