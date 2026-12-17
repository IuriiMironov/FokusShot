using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace FokusShot.Core;

public static class WindowEnumerator
{
    private static readonly HashSet<string> IgnoredClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "EdgeUiInputTopWndClass",
        "EdgeUiInputWndClass"
    };

    public static IReadOnlyList<Int32Rect> GetVisibleWindowBounds(Int32Rect virtualBounds, params IntPtr[] excludeHandles)
    {
        var excluded = new HashSet<IntPtr>(excludeHandles.Where(h => h != IntPtr.Zero));
        var results = new List<Int32Rect>();
        var classBuilder = new StringBuilder(256);

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (excluded.Contains(hWnd))
                return true;

            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                return true;

            if (NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            classBuilder.Clear();
            int len = NativeMethods.GetClassName(hWnd, classBuilder, classBuilder.Capacity);
            if (len > 0 && IgnoredClassNames.Contains(classBuilder.ToString()))
                return true;

            NativeMethods.RECT rect;
            int hr = NativeMethods.DwmGetWindowAttribute(
                hWnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect,
                Marshal.SizeOf<NativeMethods.RECT>());

            if (hr != 0 && !NativeMethods.GetWindowRect(hWnd, out rect))
                return true;

            int left = Math.Max(virtualBounds.X, rect.Left);
            int top = Math.Max(virtualBounds.Y, rect.Top);
            int right = Math.Min(virtualBounds.X + virtualBounds.Width, rect.Right);
            int bottom = Math.Min(virtualBounds.Y + virtualBounds.Height, rect.Bottom);

            int w = right - left;
            int h = bottom - top;
            if (w >= 12 && h >= 12)
            {
                results.Add(new Int32Rect(left, top, w, h));
            }

            return true;
        }, IntPtr.Zero);

        return results;
    }

    public static Int32Rect? FindWindowAtPoint(IReadOnlyList<Int32Rect> windowsInZOrder, int physX, int physY)
    {
        foreach (var rect in windowsInZOrder)
        {
            if (physX >= rect.X && physX < rect.X + rect.Width &&
                physY >= rect.Y && physY < rect.Y + rect.Height)
            {
                return rect;
            }
        }
        return null;
    }
}
