using System.Windows;

namespace FokusShot.Core;

public readonly record struct ToolbarPlacementResult(
    double X,
    double Y,
    double Scale,
    Rect MonitorBounds,
    bool PlacedAboveSelection);

public static class ToolbarPlacementHelper
{
    public static IReadOnlyList<Rect> MapMonitorsToCanvasDip(
        IReadOnlyList<Int32Rect> physicalMonitors,
        Int32Rect virtualBounds,
        double dpiX,
        double dpiY,
        double canvasW,
        double canvasH)
    {
        double safeW = Math.Max(1.0, canvasW);
        double safeH = Math.Max(1.0, canvasH);
        var mapped = new List<Rect>(physicalMonitors.Count);

        foreach (var phys in physicalMonitors)
        {
            var dip = CoordinateMapper.PhysicalDesktopToDipRect(phys, virtualBounds, dpiX, dpiY);
            var clamped = CoordinateMapper.ClampDipRect(dip, safeW, safeH);
            if (clamped.Width >= 1.0 && clamped.Height >= 1.0)
                mapped.Add(clamped);
        }

        if (mapped.Count == 0)
            mapped.Add(new Rect(0, 0, safeW, safeH));

        return mapped;
    }

    public static Rect FindMonitorForRect(Rect selection, IReadOnlyList<Rect> monitors, double canvasW, double canvasH)
    {
        if (monitors.Count == 0)
            return new Rect(0, 0, Math.Max(1.0, canvasW), Math.Max(1.0, canvasH));

        Rect? bestByArea = null;
        double bestArea = 0;

        foreach (var monitor in monitors)
        {
            var intersection = Rect.Intersect(selection, monitor);
            if (!intersection.IsEmpty)
            {
                double area = intersection.Width * intersection.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    bestByArea = monitor;
                }
            }
        }

        if (bestByArea is { } found)
            return found;

        var center = new System.Windows.Point(
            selection.X + selection.Width / 2.0,
            selection.Y + selection.Height / 2.0);
        return FindMonitorForPoint(center, monitors, canvasW, canvasH);
    }

    public static Rect FindMonitorForPoint(
        System.Windows.Point point,
        IReadOnlyList<Rect> monitors,
        double canvasW,
        double canvasH)
    {
        if (monitors.Count == 0)
            return new Rect(0, 0, Math.Max(1.0, canvasW), Math.Max(1.0, canvasH));

        Rect best = monitors[0];
        double bestDistSq = double.MaxValue;

        foreach (var monitor in monitors)
        {
            if (monitor.Contains(point))
                return monitor;

            double cx = Math.Clamp(point.X, monitor.Left, monitor.Right);
            double cy = Math.Clamp(point.Y, monitor.Top, monitor.Bottom);
            double dx = point.X - cx;
            double dy = point.Y - cy;
            double distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = monitor;
            }
        }

        return best;
    }

    public static System.Windows.Point ClampRectToMonitor(
        double x,
        double y,
        double width,
        double height,
        Rect monitor,
        double margin = 8.0)
    {
        var (safeLeft, safeTop, safeRight, safeBottom) = GetSafeBounds(monitor, margin);
        double maxX = Math.Max(safeLeft, safeRight - width);
        double maxY = Math.Max(safeTop, safeBottom - height);
        return new System.Windows.Point(
            Math.Clamp(x, safeLeft, maxX),
            Math.Clamp(y, safeTop, maxY));
    }

    public static ToolbarPlacementResult ComputePlacement(
        Rect selection,
        IReadOnlyList<Rect> monitors,
        double canvasW,
        double canvasH,
        System.Windows.Size toolbarSize,
        double margin = 8.0,
        double gap = 8.0)
    {
        var monitor = FindMonitorForRect(selection, monitors, canvasW, canvasH);
        var (safeLeft, safeTop, safeRight, safeBottom) = GetSafeBounds(monitor, margin);
        double safeW = Math.Max(1.0, safeRight - safeLeft);
        double safeH = Math.Max(1.0, safeBottom - safeTop);

        double tw = Math.Max(1.0, toolbarSize.Width);
        double th = Math.Max(1.0, toolbarSize.Height);

        double scale = 1.0;
        if (tw > safeW || th > safeH)
        {
            scale = Math.Clamp(Math.Min(safeW / tw, safeH / th), 0.5, 1.0);
        }

        double effW = tw * scale;
        double effH = th * scale;

        double ComputeHorizontalX(double width)
        {
            double desired = selection.Left + (selection.Width - width) / 2.0;
            return Math.Clamp(desired, safeLeft, Math.Max(safeLeft, safeRight - width));
        }

        double ComputeSideY(double height)
        {
            return Math.Clamp(selection.Bottom - height, safeTop, Math.Max(safeTop, safeBottom - height));
        }

        if (selection.Bottom + gap + effH <= safeBottom)
            return new ToolbarPlacementResult(ComputeHorizontalX(effW), selection.Bottom + gap, scale, monitor, false);

        if (selection.Top - gap - effH >= safeTop)
            return new ToolbarPlacementResult(ComputeHorizontalX(effW), selection.Top - gap - effH, scale, monitor, true);

        if (selection.Right + gap + effW <= safeRight)
            return new ToolbarPlacementResult(selection.Right + gap, ComputeSideY(effH), scale, monitor, false);

        if (selection.Left - gap - effW >= safeLeft)
            return new ToolbarPlacementResult(selection.Left - gap - effW, ComputeSideY(effH), scale, monitor, false);

        double fallbackY = Math.Clamp(selection.Bottom - gap - effH, safeTop, Math.Max(safeTop, safeBottom - effH));
        return new ToolbarPlacementResult(ComputeHorizontalX(effW), fallbackY, scale, monitor, false);
    }

    private static (double SafeLeft, double SafeTop, double SafeRight, double SafeBottom) GetSafeBounds(
        Rect monitor,
        double margin)
    {
        bool useMarginX = monitor.Width > margin * 2;
        bool useMarginY = monitor.Height > margin * 2;

        double safeLeft = useMarginX ? monitor.Left + margin : monitor.Left;
        double safeRight = useMarginX ? monitor.Right - margin : monitor.Right;
        double safeTop = useMarginY ? monitor.Top + margin : monitor.Top;
        double safeBottom = useMarginY ? monitor.Bottom - margin : monitor.Bottom;

        return (safeLeft, safeTop, Math.Max(safeLeft, safeRight), Math.Max(safeTop, safeBottom));
    }
}
