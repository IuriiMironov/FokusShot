using System.Windows;
using System.Windows.Media;

namespace FokusShot.Annotations.Stamps;

public sealed class StampAnnotation : AnnotationBase
{
    public string StampId { get; set; } = "zra_gate_valve";
    public Rect Bounds { get; set; }
    public bool HasBackdrop { get; set; }
    public string Label { get; set; } = string.Empty;

    public StampDefinition Definition => StampCatalog.GetOrDefault(StampId);

    public void RotateBy(double deltaDegrees)
    {
        double angle = NormalizeAngle(RotationDegrees + deltaDegrees);
        RotationDegrees = NormalizeAngle(Math.Round(angle / 45.0) * 45.0);
    }

    public override void RenderWithTransform(DrawingContext dc) => Render(dc);

    public override bool HitTestWithTransform(System.Windows.Point point, double tolerance = 8.0) =>
        HitTest(point, tolerance);

    public override Rect GetUnrotatedBounds() => Bounds;

    public override Rect GetTransformedBounds() => GetBounds();

    public override object CaptureGeometrySnapshot() => Bounds;

    public override void RestoreGeometrySnapshot(object snapshot)
    {
        if (snapshot is Rect r)
            Bounds = r;
    }

    public override void ScaleFromSnapshot(object snapshot, System.Windows.Point anchor, double scaleX, double scaleY)
    {
        if (snapshot is not Rect r) return;

        if (Definition.Category == StampCategory.ZraKip)
        {
            double uni = Math.Max(scaleX, scaleY);
            double minScale = Math.Max(18.0 / Math.Max(1.0, r.Width), 18.0 / Math.Max(1.0, r.Height));
            double s = Math.Max(uni, minScale);
            Bounds = ScaleRect(r, anchor, s, s, minSize: 1.0);
        }
        else
        {
            Bounds = ScaleRect(r, anchor, scaleX, scaleY, minSize: 18.0);
        }
    }

    public System.Windows.Point GetUprightLabelCenter()
    {
        var def = Definition;
        var anchor = new System.Windows.Point(
            Bounds.X + Bounds.Width * def.LabelAnchorNormalized.X,
            Bounds.Y + Bounds.Height * def.LabelAnchorNormalized.Y);
        var center = new System.Windows.Point(Bounds.X + Bounds.Width / 2.0, Bounds.Y + Bounds.Height / 2.0);
        return RotatePoint(anchor, center, RotationDegrees);
    }

    public override void Render(DrawingContext dc)
    {
        if (Bounds.Width < 2 || Bounds.Height < 2) return;

        var def = Definition;
        var center = new System.Windows.Point(Bounds.X + Bounds.Width / 2.0, Bounds.Y + Bounds.Height / 2.0);

        if (HasBackdrop)
        {
            var bgRect = GetBounds();
            bgRect.Inflate(2, 2);
            var bgBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(205, 22, 22, 28));
            bgBrush.Freeze();
            var bgBorder = new System.Windows.Media.Pen(
                new SolidColorBrush(System.Windows.Media.Color.FromArgb(70, 255, 255, 255)), 1.0);
            bgBorder.Freeze();
            dc.DrawRoundedRectangle(bgBrush, bgBorder, bgRect, 7, 7);
        }

        if (Math.Abs(RotationDegrees) > 0.1)
            dc.PushTransform(new RotateTransform(RotationDegrees, center.X, center.Y));

        def.RenderGeometry(dc, Bounds, Color, Thickness);

        if (Math.Abs(RotationDegrees) > 0.1)
            dc.Pop();

        if (def.SupportsEditableLabel)
        {
            string label = string.IsNullOrWhiteSpace(Label) ? def.DefaultLabel : Label;
            if (!string.IsNullOrWhiteSpace(label))
            {
                double minSide = Math.Min(Bounds.Width, Bounds.Height);
                double fontSize = Math.Clamp(minSide * 0.24, 9.0, 28.0);
                if (label.Length >= 4)
                    fontSize = Math.Max(8.5, fontSize * (3.2 / label.Length));
                StampCatalog.DrawCenteredTextAtPoint(dc, label, GetUprightLabelCenter(), Color, fontSize);
            }
        }
    }

    public override bool HitTest(System.Windows.Point point, double tolerance = 8.0)
    {
        var center = new System.Windows.Point(Bounds.X + Bounds.Width / 2.0, Bounds.Y + Bounds.Height / 2.0);
        var localPt = Math.Abs(RotationDegrees) > 0.1
            ? RotatePoint(point, center, -RotationDegrees)
            : point;

        var rect = Bounds;
        rect.Inflate(tolerance, tolerance);
        return rect.Contains(localPt);
    }

    public override Rect GetBounds()
    {
        if (Math.Abs(RotationDegrees) <= 0.1)
        {
            var r = Bounds;
            r.Inflate(4, 4);
            return r;
        }

        var center = new System.Windows.Point(Bounds.X + Bounds.Width / 2.0, Bounds.Y + Bounds.Height / 2.0);
        var rotated = RotateBoundingRect(Bounds, center, RotationDegrees);
        rotated.Inflate(4, 4);
        return rotated;
    }

    public override void Translate(Vector delta)
    {
        var b = Bounds;
        b.Offset(delta);
        Bounds = b;
    }
}
