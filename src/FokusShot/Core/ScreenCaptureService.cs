using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FokusShot.Core;

public sealed class CapturedScreen
{
    public BitmapSource Image { get; }
    public byte[] PixelsBgra32 { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public Int32Rect VirtualBounds { get; }

    public CapturedScreen(BitmapSource image, byte[] pixelsBgra32, int pixelWidth, int pixelHeight, Int32Rect virtualBounds)
    {
        Image = image;
        PixelsBgra32 = pixelsBgra32;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        VirtualBounds = virtualBounds;
    }

    public System.Windows.Media.Color GetPixelColor(int imageX, int imageY)
    {
        int x = Math.Clamp(imageX, 0, PixelWidth - 1);
        int y = Math.Clamp(imageY, 0, PixelHeight - 1);
        int idx = (y * PixelWidth + x) * 4;
        byte b = PixelsBgra32[idx];
        byte g = PixelsBgra32[idx + 1];
        byte r = PixelsBgra32[idx + 2];
        return System.Windows.Media.Color.FromRgb(r, g, b);
    }

    public byte[] CropPixels(Int32Rect imageRect)
    {
        int x = Math.Clamp(imageRect.X, 0, PixelWidth - 1);
        int y = Math.Clamp(imageRect.Y, 0, PixelHeight - 1);
        int w = Math.Clamp(imageRect.Width, 1, PixelWidth - x);
        int h = Math.Clamp(imageRect.Height, 1, PixelHeight - y);

        var output = new byte[w * h * 4];
        int srcStride = PixelWidth * 4;
        int dstStride = w * 4;

        for (int row = 0; row < h; row++)
        {
            Buffer.BlockCopy(PixelsBgra32, (y + row) * srcStride + x * 4, output, row * dstStride, dstStride);
        }

        return output;
    }
}

public readonly record struct MonitorDisplayInfo(
    Int32Rect MonitorBoundsPx,
    Int32Rect WorkAreaPx,
    double DpiScaleX,
    double DpiScaleY)
{
    public double SafeDpiX => DpiScaleX > 0 ? DpiScaleX : 1.0;
    public double SafeDpiY => DpiScaleY > 0 ? DpiScaleY : 1.0;

    public Rect WorkAreaDip => new(
        WorkAreaPx.X / SafeDpiX,
        WorkAreaPx.Y / SafeDpiY,
        Math.Max(1.0, WorkAreaPx.Width / SafeDpiX),
        Math.Max(1.0, WorkAreaPx.Height / SafeDpiY));
}

public static class CoordinateMapper
{
    public static MonitorDisplayInfo GetPrimaryMonitorInfo()
    {
        IntPtr hMonitor = NativeMethods.MonitorFromPoint(
            new NativeMethods.POINT { X = 0, Y = 0 },
            NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        if (hMonitor != IntPtr.Zero && TryGetMonitorInfoFromHandle(hMonitor, null, out var info))
            return info;

        var wa = SystemParameters.WorkArea;
        var monPx = new Int32Rect(
            0,
            0,
            Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenWidth)),
            Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenHeight)));
        var workPx = new Int32Rect(
            (int)Math.Round(wa.X),
            (int)Math.Round(wa.Y),
            Math.Max(1, (int)Math.Round(wa.Width)),
            Math.Max(1, (int)Math.Round(wa.Height)));
        return new MonitorDisplayInfo(monPx, workPx, 1.0, 1.0);
    }

    public static MonitorDisplayInfo GetMonitorForPhysicalPoint(int x, int y)
    {
        IntPtr hMonitor = NativeMethods.MonitorFromPoint(
            new NativeMethods.POINT { X = x, Y = y },
            NativeMethods.MONITOR_DEFAULTTONEAREST);
        return hMonitor != IntPtr.Zero && TryGetMonitorInfoFromHandle(hMonitor, null, out var info)
            ? info
            : GetPrimaryMonitorInfo();
    }

    public static MonitorDisplayInfo GetMonitorForPhysicalRect(Int32Rect physicalRect)
    {
        var rect = new NativeMethods.RECT
        {
            Left = physicalRect.X,
            Top = physicalRect.Y,
            Right = physicalRect.X + Math.Max(1, physicalRect.Width),
            Bottom = physicalRect.Y + Math.Max(1, physicalRect.Height)
        };
        IntPtr hMonitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONEAREST);
        return hMonitor != IntPtr.Zero && TryGetMonitorInfoFromHandle(hMonitor, null, out var info)
            ? info
            : GetPrimaryMonitorInfo();
    }

    public static MonitorDisplayInfo GetMonitorForWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            IntPtr hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            DpiScale? dpiOverride = PresentationSource.FromVisual(window) is not null
                ? VisualTreeHelper.GetDpi(window)
                : null;
            if (hMonitor != IntPtr.Zero && TryGetMonitorInfoFromHandle(hMonitor, dpiOverride, out var info))
                return info;
        }

        if (NativeMethods.GetCursorPos(out var pt))
            return GetMonitorForPhysicalPoint(pt.X, pt.Y);

        return GetPrimaryMonitorInfo();
    }

    internal static MonitorDisplayInfo GetMonitorInfoFromHandle(IntPtr hMonitor, DpiScale? dpiOverride = null)
    {
        if (hMonitor != IntPtr.Zero && TryGetMonitorInfoFromHandle(hMonitor, dpiOverride, out var info))
            return info;

        var primary = GetPrimaryMonitorInfo();
        if (dpiOverride is { } dpi)
        {
            return primary with
            {
                DpiScaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : primary.SafeDpiX,
                DpiScaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : primary.SafeDpiY
            };
        }

        return primary;
    }

    private static bool TryGetMonitorInfoFromHandle(
        IntPtr hMonitor,
        DpiScale? dpiOverride,
        out MonitorDisplayInfo result)
    {
        var info = new NativeMethods.MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
        };
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref info))
        {
            result = default;
            return false;
        }

        double dpiX = 1.0;
        double dpiY = 1.0;
        if (dpiOverride is { } dpi)
        {
            dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        }
        else
        {
            try
            {
                if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint rawX, out uint rawY) == 0)
                {
                    if (rawX > 0) dpiX = rawX / 96.0;
                    if (rawY > 0) dpiY = rawY / 96.0;
                }
            }
            catch
            {
                dpiX = 1.0;
                dpiY = 1.0;
            }
        }

        var monBounds = new Int32Rect(
            info.rcMonitor.Left,
            info.rcMonitor.Top,
            Math.Max(1, info.rcMonitor.Width),
            Math.Max(1, info.rcMonitor.Height));
        var workBounds = info.rcWork.Width > 0 && info.rcWork.Height > 0
            ? new Int32Rect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Width, info.rcWork.Height)
            : monBounds;

        result = new MonitorDisplayInfo(monBounds, workBounds, dpiX, dpiY);
        return true;
    }

    public static Int32Rect GetVirtualScreenBounds()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        return new Int32Rect(x, y, Math.Max(1, w), Math.Max(1, h));
    }

    public static IReadOnlyList<Int32Rect> GetMonitorBoundsPhysical()
    {
        var monitors = new List<Int32Rect>();

        NativeMethods.EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT lprcMonitor, IntPtr _) =>
            {
                var info = new NativeMethods.MONITORINFO
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>()
                };
                var rect = NativeMethods.GetMonitorInfo(hMonitor, ref info)
                    ? info.rcMonitor
                    : lprcMonitor;

                if (rect.Width > 0 && rect.Height > 0)
                    monitors.Add(new Int32Rect(rect.Left, rect.Top, rect.Width, rect.Height));

                return true;
            },
            IntPtr.Zero);

        if (monitors.Count == 0)
            monitors.Add(GetVirtualScreenBounds());

        return monitors;
    }

    public static System.Windows.Point DipToPhysicalDesktop(
        System.Windows.Point dipPoint,
        Int32Rect virtualBounds,
        double dpiScaleX,
        double dpiScaleY)
    {
        return new System.Windows.Point(
            virtualBounds.X + dipPoint.X * dpiScaleX,
            virtualBounds.Y + dipPoint.Y * dpiScaleY);
    }

    public static Rect PhysicalDesktopToDipRect(
        Int32Rect physicalRect,
        Int32Rect virtualBounds,
        double dpiScaleX,
        double dpiScaleY)
    {
        double sx = dpiScaleX > 0 ? dpiScaleX : 1.0;
        double sy = dpiScaleY > 0 ? dpiScaleY : 1.0;

        return new Rect(
            (physicalRect.X - virtualBounds.X) / sx,
            (physicalRect.Y - virtualBounds.Y) / sy,
            physicalRect.Width / sx,
            physicalRect.Height / sy);
    }

    public static Int32Rect DipSelectionToImageRect(
        Rect dipSelection,
        int imageWidth,
        int imageHeight,
        double dpiScaleX,
        double dpiScaleY)
    {
        double sx = dpiScaleX > 0 ? dpiScaleX : 1.0;
        double sy = dpiScaleY > 0 ? dpiScaleY : 1.0;

        int x = Math.Clamp((int)Math.Round(dipSelection.X * sx), 0, Math.Max(0, imageWidth - 1));
        int y = Math.Clamp((int)Math.Round(dipSelection.Y * sy), 0, Math.Max(0, imageHeight - 1));
        int right = Math.Clamp((int)Math.Round(dipSelection.Right * sx), x + 1, imageWidth);
        int bottom = Math.Clamp((int)Math.Round(dipSelection.Bottom * sy), y + 1, imageHeight);

        return new Int32Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }

    public static Rect ClampDipRect(Rect rect, double maxWidth, double maxHeight)
    {
        double x = Math.Clamp(rect.X, 0, Math.Max(0, maxWidth));
        double y = Math.Clamp(rect.Y, 0, Math.Max(0, maxHeight));
        double right = Math.Clamp(rect.Right, x, Math.Max(x, maxWidth));
        double bottom = Math.Clamp(rect.Bottom, y, Math.Max(y, maxHeight));
        return new Rect(x, y, right - x, bottom - y);
    }
}

public static class ScreenCaptureService
{
    public static CapturedScreen CaptureVirtualDesktop()
    {
        var bounds = CoordinateMapper.GetVirtualScreenBounds();
        return CapturePhysicalRect(bounds);
    }

    public static CapturedScreen CapturePhysicalRect(Int32Rect bounds)
    {
        int width = Math.Max(1, bounds.Width);
        int height = Math.Max(1, bounds.Height);

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            hBitmap = NativeMethods.CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
                throw new InvalidOperationException("CreateDIBSection failed.");

            oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);
            bool bltOk = NativeMethods.BitBlt(
                memDc,
                0,
                0,
                width,
                height,
                screenDc,
                bounds.X,
                bounds.Y,
                NativeMethods.SRCCOPY);

            if (!bltOk)
                throw new InvalidOperationException("BitBlt screen capture failed.");

            int byteCount = width * height * 4;
            var pixels = new byte[byteCount];
            Marshal.Copy(bitsPtr, pixels, 0, byteCount);

            // GDI BitBlt can leave desktop alpha bytes as 0; force opaque alpha=255.
            for (int i = 3; i < byteCount; i += 4)
            {
                pixels[i] = 255;
            }

            var bitmapSource = BitmapSource.Create(
                width,
                height,
                96.0,
                96.0,
                PixelFormats.Bgra32,
                null,
                pixels,
                width * 4);
            bitmapSource.Freeze();

            return new CapturedScreen(bitmapSource, pixels, width, height, bounds);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                NativeMethods.SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                NativeMethods.DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero)
                NativeMethods.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero)
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
