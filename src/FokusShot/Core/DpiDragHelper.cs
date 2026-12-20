using System.Runtime.InteropServices;
using System.Windows;

namespace FokusShot.Core;

internal static class DpiDragHelper
{
    public static Int32Rect ComputeCenteredPhysicalRect(double centerX, double centerY, int widthPx, int heightPx)
    {
        int w = Math.Max(1, widthPx);
        int h = Math.Max(1, heightPx);
        int left = (int)Math.Round(centerX - w / 2.0, MidpointRounding.AwayFromZero);
        int top = (int)Math.Round(centerY - h / 2.0, MidpointRounding.AwayFromZero);
        return new Int32Rect(left, top, w, h);
    }

    public static Int32Rect ComputeNudgedRectTowardsMonitor(
        Int32Rect candidate,
        Int32Rect targetMonitorBoundsPx,
        Func<Int32Rect, bool> isOwnedByTargetMonitor)
    {
        if (isOwnedByTargetMonitor(candidate))
            return candidate;

        double candCenterX = candidate.X + candidate.Width / 2.0;
        double candCenterY = candidate.Y + candidate.Height / 2.0;
        double monCenterX = targetMonitorBoundsPx.X + targetMonitorBoundsPx.Width / 2.0;
        double monCenterY = targetMonitorBoundsPx.Y + targetMonitorBoundsPx.Height / 2.0;

        int stepX = Math.Sign(monCenterX - candCenterX);
        int stepY = Math.Sign(monCenterY - candCenterY);
        bool preferX = Math.Abs(monCenterX - candCenterX) >= Math.Abs(monCenterY - candCenterY);

        static bool TryAtDistance(
            Int32Rect cand,
            int dist,
            int sx,
            int sy,
            bool prefX,
            Func<Int32Rect, bool> isOwned,
            out Int32Rect result)
        {
            int dx = sx * dist;
            int dy = sy * dist;

            if (prefX)
            {
                if (dx != 0)
                {
                    var rx = new Int32Rect(cand.X + dx, cand.Y, cand.Width, cand.Height);
                    if (isOwned(rx)) { result = rx; return true; }
                }
                if (dy != 0)
                {
                    var ry = new Int32Rect(cand.X, cand.Y + dy, cand.Width, cand.Height);
                    if (isOwned(ry)) { result = ry; return true; }
                }
            }
            else
            {
                if (dy != 0)
                {
                    var ry = new Int32Rect(cand.X, cand.Y + dy, cand.Width, cand.Height);
                    if (isOwned(ry)) { result = ry; return true; }
                }
                if (dx != 0)
                {
                    var rx = new Int32Rect(cand.X + dx, cand.Y, cand.Width, cand.Height);
                    if (isOwned(rx)) { result = rx; return true; }
                }
            }

            if (dx != 0 && dy != 0)
            {
                var rxy = new Int32Rect(cand.X + dx, cand.Y + dy, cand.Width, cand.Height);
                if (isOwned(rxy)) { result = rxy; return true; }
            }

            result = default;
            return false;
        }

        for (int dist = 1; dist <= 64; dist++)
        {
            if (TryAtDistance(candidate, dist, stepX, stepY, preferX, isOwnedByTargetMonitor, out var found))
                return found;
        }

        int maxExtendedDist = Math.Max(64, Math.Max(candidate.Width, candidate.Height));
        int maxCoarse = ((maxExtendedDist + 7) / 8) * 8;
        for (int coarse = 72; coarse <= maxCoarse; coarse += 8)
        {
            if (TryAtDistance(candidate, coarse, stepX, stepY, preferX, isOwnedByTargetMonitor, out var coarseFound))
            {
                for (int dist = coarse - 7; dist < coarse; dist++)
                {
                    if (TryAtDistance(candidate, dist, stepX, stepY, preferX, isOwnedByTargetMonitor, out var refined))
                        return refined;
                }
                return coarseFound;
            }
        }

        double clampedCenterX = Math.Clamp(
            candCenterX,
            targetMonitorBoundsPx.X + 1,
            Math.Max(targetMonitorBoundsPx.X + 1, targetMonitorBoundsPx.X + targetMonitorBoundsPx.Width - 1));
        double clampedCenterY = Math.Clamp(
            candCenterY,
            targetMonitorBoundsPx.Y + 1,
            Math.Max(targetMonitorBoundsPx.Y + 1, targetMonitorBoundsPx.Y + targetMonitorBoundsPx.Height - 1));
        var fallback = ComputeCenteredPhysicalRect(clampedCenterX, clampedCenterY, candidate.Width, candidate.Height);
        return isOwnedByTargetMonitor(fallback) ? fallback : candidate;
    }

    public static Int32Rect EnsureRectOwnedByWin32Monitor(Int32Rect candidate, IntPtr hTargetMonitor)
    {
        if (hTargetMonitor == IntPtr.Zero)
            return candidate;

        bool OwnsRect(Int32Rect r)
        {
            var nr = new NativeMethods.RECT
            {
                Left = r.X,
                Top = r.Y,
                Right = r.X + Math.Max(1, r.Width),
                Bottom = r.Y + Math.Max(1, r.Height)
            };
            return NativeMethods.MonitorFromRect(ref nr, NativeMethods.MONITOR_DEFAULTTONEAREST) == hTargetMonitor;
        }

        if (OwnsRect(candidate))
            return candidate;

        var mi = new NativeMethods.MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };
        if (!NativeMethods.GetMonitorInfo(hTargetMonitor, ref mi) ||
            mi.rcMonitor.Width <= 0 ||
            mi.rcMonitor.Height <= 0)
        {
            return candidate;
        }

        var monBounds = new Int32Rect(
            mi.rcMonitor.Left,
            mi.rcMonitor.Top,
            mi.rcMonitor.Width,
            mi.rcMonitor.Height);
        return ComputeNudgedRectTowardsMonitor(candidate, monBounds, OwnsRect);
    }
}
