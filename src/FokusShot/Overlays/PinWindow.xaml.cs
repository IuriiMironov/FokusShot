using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using FokusShot.Core;

namespace FokusShot.Overlays;

public partial class PinWindow : Window
{
    internal const double FrameInsetDip = 11.5;

    private readonly BitmapSource _image;
    private readonly int _pixelWidth;
    private readonly int _pixelHeight;
    private readonly int _initialLeftPx;
    private readonly int _initialTopPx;
    private readonly MonitorDisplayInfo? _monitorOverride;

    private HwndSource? _hwndSource;
    private Int32Rect? _pendingDpiRect;
    private bool _initializingSource;
    private bool _isDragging;
    private double _dragCursorToCenterX;
    private double _dragCursorToCenterY;
    private NativeMethods.POINT _lastDragCursorPx;

    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private double _zoom = 1.0;

    internal double BaseDipWidth => ComputeBaseDipSize(_pixelWidth, _pixelHeight, _dpiX, _dpiY).Width;
    internal double BaseDipHeight => ComputeBaseDipSize(_pixelWidth, _pixelHeight, _dpiX, _dpiY).Height;

    public PinWindow(
        BitmapSource image,
        int leftPx,
        int topPx,
        MonitorDisplayInfo? monitorOverride = null,
        int? displayPixelWidth = null,
        int? displayPixelHeight = null)
    {
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;
        _image = image;
        _pixelWidth = Math.Max(1, displayPixelWidth ?? image.PixelWidth);
        _pixelHeight = Math.Max(1, displayPixelHeight ?? image.PixelHeight);
        _initialLeftPx = leftPx;
        _initialTopPx = topPx;
        _monitorOverride = monitorOverride;

        var mon = monitorOverride ?? CoordinateMapper.GetMonitorForPhysicalRect(new Int32Rect(leftPx, topPx, _pixelWidth, _pixelHeight));
        _dpiX = mon.SafeDpiX;
        _dpiY = mon.SafeDpiY;

        PinnedImage.Source = _image;
        Left = _initialLeftPx / _dpiX - FrameInsetDip;
        Top = _initialTopPx / _dpiY - FrameInsetDip;
        ApplyZoom(1.0);
    }

    public static (double Width, double Height) ComputeBaseDipSize(int pixelWidth, int pixelHeight, double dpiX, double dpiY)
    {
        double sx = dpiX > 0 ? dpiX : 1.0;
        double sy = dpiY > 0 ? dpiY : 1.0;
        return (Math.Max(20.0, pixelWidth / sx), Math.Max(20.0, pixelHeight / sy));
    }

    internal static (double ImageWidth, double ImageHeight, double WindowWidth, double WindowHeight) ComputeWindowDipSize(
        int pixelWidth,
        int pixelHeight,
        double dpiX,
        double dpiY,
        double zoom)
    {
        double clampedZoom = Math.Clamp(zoom, 0.25, 4.0);
        var (baseW, baseH) = ComputeBaseDipSize(pixelWidth, pixelHeight, dpiX, dpiY);
        double imgW = baseW * clampedZoom;
        double imgH = baseH * clampedZoom;
        return (imgW, imgH, imgW + FrameInsetDip * 2, imgH + FrameInsetDip * 2);
    }

    internal static (int WidthPx, int HeightPx) ComputeWindowPhysicalSize(
        int pixelWidth,
        int pixelHeight,
        double dpiX,
        double dpiY,
        double zoom)
    {
        double sx = dpiX > 0 ? dpiX : 1.0;
        double sy = dpiY > 0 ? dpiY : 1.0;
        var (_, _, winDipW, winDipH) = ComputeWindowDipSize(pixelWidth, pixelHeight, sx, sy, zoom);
        return (
            Math.Max(1, (int)Math.Round(winDipW * sx, MidpointRounding.AwayFromZero)),
            Math.Max(1, (int)Math.Round(winDipH * sy, MidpointRounding.AwayFromZero)));
    }

    internal static Int32Rect ComputeCenteredPhysicalRect(double centerX, double centerY, int widthPx, int heightPx)
    {
        int w = Math.Max(1, widthPx);
        int h = Math.Max(1, heightPx);
        int left = (int)Math.Round(centerX - w / 2.0, MidpointRounding.AwayFromZero);
        int top = (int)Math.Round(centerY - h / 2.0, MidpointRounding.AwayFromZero);
        return new Int32Rect(left, top, w, h);
    }

    internal static Int32Rect ComputeNudgedRectTowardsMonitor(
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

        for (int dist = 1; dist <= 64; dist++)
        {
            int dx = stepX * dist;
            int dy = stepY * dist;

            if (preferX)
            {
                if (dx != 0)
                {
                    var rx = new Int32Rect(candidate.X + dx, candidate.Y, candidate.Width, candidate.Height);
                    if (isOwnedByTargetMonitor(rx)) return rx;
                }
                if (dy != 0)
                {
                    var ry = new Int32Rect(candidate.X, candidate.Y + dy, candidate.Width, candidate.Height);
                    if (isOwnedByTargetMonitor(ry)) return ry;
                }
            }
            else
            {
                if (dy != 0)
                {
                    var ry = new Int32Rect(candidate.X, candidate.Y + dy, candidate.Width, candidate.Height);
                    if (isOwnedByTargetMonitor(ry)) return ry;
                }
                if (dx != 0)
                {
                    var rx = new Int32Rect(candidate.X + dx, candidate.Y, candidate.Width, candidate.Height);
                    if (isOwnedByTargetMonitor(rx)) return rx;
                }
            }

            if (dx != 0 && dy != 0)
            {
                var rxy = new Int32Rect(candidate.X + dx, candidate.Y + dy, candidate.Width, candidate.Height);
                if (isOwnedByTargetMonitor(rxy)) return rxy;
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

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || _monitorOverride is not null)
            return;

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        var targetMon = CoordinateMapper.GetMonitorForPhysicalRect(
            new Int32Rect(_initialLeftPx, _initialTopPx, _pixelWidth, _pixelHeight));
        double targetDpiX = targetMon.SafeDpiX;
        double targetDpiY = targetMon.SafeDpiY;
        var (initWidthPx, initHeightPx) = ComputeWindowPhysicalSize(
            _pixelWidth, _pixelHeight, targetDpiX, targetDpiY, _zoom);
        int initLeftPx = _initialLeftPx - (int)Math.Round(FrameInsetDip * targetDpiX, MidpointRounding.AwayFromZero);
        int initTopPx = _initialTopPx - (int)Math.Round(FrameInsetDip * targetDpiY, MidpointRounding.AwayFromZero);

        _initializingSource = true;
        _pendingDpiRect = new Int32Rect(initLeftPx, initTopPx, initWidthPx, initHeightPx);
        try
        {
            // Move and size to the target monitor atomically so PerMonitorV2 assigns the right DPI
            // without shrinking/enlarging the HWND via WPF's default SuggestedRect scaling.
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                initLeftPx,
                initTopPx,
                initWidthPx,
                initHeightPx,
                NativeMethods.SWP_NOACTIVATE);
        }
        finally
        {
            _initializingSource = false;
            _pendingDpiRect = null;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        _dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        ApplyZoom(_zoom);

        int winLeftPx = _initialLeftPx - (int)Math.Round(FrameInsetDip * _dpiX, MidpointRounding.AwayFromZero);
        int winTopPx = _initialTopPx - (int)Math.Round(FrameInsetDip * _dpiY, MidpointRounding.AwayFromZero);
        int winWidthPx = Math.Max(1, (int)Math.Round(Width * _dpiX, MidpointRounding.AwayFromZero));
        int winHeightPx = Math.Max(1, (int)Math.Round(Height * _dpiY, MidpointRounding.AwayFromZero));

        if (winLeftPx != initLeftPx || winTopPx != initTopPx || winWidthPx != initWidthPx || winHeightPx != initHeightPx)
        {
            _initializingSource = true;
            _pendingDpiRect = new Int32Rect(winLeftPx, winTopPx, winWidthPx, winHeightPx);
            try
            {
                NativeMethods.SetWindowPos(
                    hwnd,
                    NativeMethods.HWND_TOPMOST,
                    winLeftPx,
                    winTopPx,
                    winWidthPx,
                    winHeightPx,
                    NativeMethods.SWP_NOACTIVATE);
            }
            finally
            {
                _initializingSource = false;
                _pendingDpiRect = null;
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        EndDrag();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_DPICHANGED && lParam != IntPtr.Zero)
        {
            if (_initializingSource && _pendingDpiRect is not null)
                return IntPtr.Zero;

            int newDpiX = (short)(wParam.ToInt64() & 0xFFFF);
            int newDpiY = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            double newScaleX = newDpiX > 0 ? newDpiX / 96.0 : 1.0;
            double newScaleY = newDpiY > 0 ? newDpiY / 96.0 : 1.0;

            var currentDpi = VisualTreeHelper.GetDpi(this);
            if (Math.Abs(newScaleX - currentDpi.DpiScaleX) < 1e-6 &&
                Math.Abs(newScaleY - currentDpi.DpiScaleY) < 1e-6)
            {
                return IntPtr.Zero;
            }

            var suggested = Marshal.PtrToStructure<NativeMethods.RECT>(lParam);
            _pendingDpiRect = ResolveDpiChangedRect(hwnd, newScaleX, newScaleY, suggested);

            Dispatcher.BeginInvoke(
                DispatcherPriority.Send,
                new Action(() => _pendingDpiRect = null));
        }
        else if (msg == NativeMethods.WM_WINDOWPOSCHANGING &&
                 lParam != IntPtr.Zero &&
                 _pendingDpiRect is { } rect)
        {
            var wp = Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(lParam);
            if ((wp.flags & (NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE)) !=
                (NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE))
            {
                wp.x = rect.X;
                wp.y = rect.Y;
                wp.cx = rect.Width;
                wp.cy = rect.Height;
                wp.flags &= ~(NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
                Marshal.StructureToPtr(wp, lParam, fDeleteOld: false);
            }
        }

        return IntPtr.Zero;
    }

    private Int32Rect ResolveDpiChangedRect(
        IntPtr hwnd,
        double newScaleX,
        double newScaleY,
        NativeMethods.RECT suggested)
    {
        var (targetWidthPx, targetHeightPx) = ComputeWindowPhysicalSize(
            _pixelWidth, _pixelHeight, newScaleX, newScaleY, _zoom);

        if (_isDragging)
        {
            double centerX = _lastDragCursorPx.X - _dragCursorToCenterX;
            double centerY = _lastDragCursorPx.Y - _dragCursorToCenterY;
            var unNudged = ComputeCenteredPhysicalRect(centerX, centerY, targetWidthPx, targetHeightPx);
            IntPtr hTargetMon = hwnd != IntPtr.Zero
                ? NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST)
                : IntPtr.Zero;
            var resolved = EnsureRectOwnedByWin32Monitor(unNudged, hTargetMon);

            int nudgeX = resolved.X - unNudged.X;
            int nudgeY = resolved.Y - unNudged.Y;
            if (nudgeX != 0 || nudgeY != 0)
            {
                _dragCursorToCenterX -= nudgeX;
                _dragCursorToCenterY -= nudgeY;
            }

            return resolved;
        }
        else
        {
            double centerX = (suggested.Left + suggested.Right) / 2.0;
            double centerY = (suggested.Top + suggested.Bottom) / 2.0;
            var unNudged = ComputeCenteredPhysicalRect(centerX, centerY, targetWidthPx, targetHeightPx);
            IntPtr hTargetMon = NativeMethods.MonitorFromRect(ref suggested, NativeMethods.MONITOR_DEFAULTTONEAREST);
            return EnsureRectOwnedByWin32Monitor(unNudged, hTargetMon);
        }
    }

    private static Int32Rect EnsureRectOwnedByWin32Monitor(Int32Rect candidate, IntPtr hTargetMonitor)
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

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyDpi(newDpi);
    }

    internal void ApplyDpi(DpiScale newDpi)
    {
        _dpiX = newDpi.DpiScaleX > 0 ? newDpi.DpiScaleX : 1.0;
        _dpiY = newDpi.DpiScaleY > 0 ? newDpi.DpiScaleY : 1.0;
        ApplyZoom(_zoom);
    }

    private void ApplyZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 0.25, 4.0);
        var (imgW, imgH, winW, winH) = ComputeWindowDipSize(_pixelWidth, _pixelHeight, _dpiX, _dpiY, _zoom);
        PinnedImage.Width = imgW;
        PinnedImage.Height = imgH;
        Width = winW;
        Height = winH;
    }

    private void SetUserZoom(double zoom)
    {
        ApplyZoom(zoom);
        if (_isDragging)
            RefreshDragAnchorFromCurrentWindow();
    }

    private void RefreshDragAnchorFromCurrentWindow()
    {
        if (!_isDragging || _monitorOverride is not null)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero ||
            !NativeMethods.GetCursorPos(out var cursorPt) ||
            !NativeMethods.GetWindowRect(hwnd, out var winRect))
        {
            return;
        }

        _dragCursorToCenterX = cursorPt.X - (winRect.Left + winRect.Right) / 2.0;
        _dragCursorToCenterY = cursorPt.Y - (winRect.Top + winRect.Bottom) / 2.0;
        _lastDragCursorPx = cursorPt;
    }

    private void FrameBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (e.ClickCount >= 2)
        {
            EndDrag();
            Close();
            e.Handled = true;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            if (!IsKeyboardFocusWithin)
                Focus();

            if (TryBeginDrag())
                e.Handled = true;
        }
    }

    private void FrameBorder_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }

        if (NativeMethods.GetCursorPos(out var cursorPt))
            DragToPhysicalCursor(cursorPt.X, cursorPt.Y);
    }

    private void FrameBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDragging)
        {
            EndDrag();
            e.Handled = true;
        }
    }

    private void FrameBorder_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isDragging = false;
        _pendingDpiRect = null;
    }

    private bool TryBeginDrag()
    {
        if (_monitorOverride is not null)
            return false;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero ||
            !NativeMethods.GetCursorPos(out var cursorPt) ||
            !NativeMethods.GetWindowRect(hwnd, out var winRect))
        {
            return false;
        }

        if (!BeginDragAtPhysicalCursor(cursorPt.X, cursorPt.Y, winRect))
            return false;

        if (!FrameBorder.CaptureMouse())
        {
            _isDragging = false;
            return false;
        }

        return true;
    }

    internal bool BeginDragAtPhysicalCursor(int cursorX, int cursorY, NativeMethods.RECT currentWindowRect)
    {
        if (currentWindowRect.Width <= 0 || currentWindowRect.Height <= 0)
            return false;

        _dragCursorToCenterX = cursorX - (currentWindowRect.Left + currentWindowRect.Right) / 2.0;
        _dragCursorToCenterY = cursorY - (currentWindowRect.Top + currentWindowRect.Bottom) / 2.0;
        _lastDragCursorPx = new NativeMethods.POINT { X = cursorX, Y = cursorY };
        _isDragging = true;
        return true;
    }

    internal void DragToPhysicalCursor(int cursorX, int cursorY)
    {
        if (!_isDragging || _monitorOverride is not null)
            return;

        if (cursorX == _lastDragCursorPx.X && cursorY == _lastDragCursorPx.Y)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var winRect))
            return;

        _lastDragCursorPx = new NativeMethods.POINT { X = cursorX, Y = cursorY };

        double targetCenterX = cursorX - _dragCursorToCenterX;
        double targetCenterY = cursorY - _dragCursorToCenterY;
        var targetRect = ComputeCenteredPhysicalRect(targetCenterX, targetCenterY, winRect.Width, winRect.Height);

        if (targetRect.X == winRect.Left && targetRect.Y == winRect.Top)
            return;

        _pendingDpiRect = null;
        try
        {
            NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                targetRect.X,
                targetRect.Y,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
        finally
        {
            _pendingDpiRect = null;
        }
    }

    internal void EndDrag()
    {
        _isDragging = false;
        _pendingDpiRect = null;
        if (FrameBorder.IsMouseCaptured)
            FrameBorder.ReleaseMouseCapture();
    }

    private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        EndDrag();
        Close();
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            double delta = e.Delta > 0 ? 0.1 : -0.1;
            Opacity = Math.Clamp(Opacity + delta, 0.2, 1.0);
        }
        else
        {
            double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
            SetUserZoom(_zoom * factor);
        }
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            EndDrag();
            Close();
        }
        else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            CopyToClipboard();
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SaveToFile();
        }
        else if (e.Key is Key.OemPlus or Key.Add)
        {
            SetUserZoom(_zoom + 0.25);
        }
        else if (e.Key is Key.OemMinus or Key.Subtract)
        {
            SetUserZoom(_zoom - 0.25);
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            SetUserZoom(1.0);
        }
    }

    private void CopyToClipboard()
    {
        ClipboardHelper.TrySetImage(_image);
    }

    private void SaveToFile()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg",
            FileName = $"Pin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
            DefaultExt = ".png"
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            BitmapEncoder encoder = Path.GetExtension(dlg.FileName).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                ? new JpegBitmapEncoder { QualityLevel = 95 }
                : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(_image));

            using var fs = File.Create(dlg.FileName);
            encoder.Save(fs);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to save pinned image to '{dlg.FileName}'.", ex);
            System.Windows.MessageBox.Show(
                this,
                LocalizationService.Format("Save_ErrorMessage", ex.Message),
                LocalizationService.Get("Save_ErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void PinContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        ZoomMenu.Header = LocalizationService.Format("Pin_ZoomFormat", Math.Round(_zoom * 100));
    }

    private void MenuCopy_Click(object sender, RoutedEventArgs e) => CopyToClipboard();
    private void MenuSave_Click(object sender, RoutedEventArgs e) => SaveToFile();
    private void MenuZoomIn_Click(object sender, RoutedEventArgs e) => SetUserZoom(_zoom + 0.25);
    private void MenuZoomOut_Click(object sender, RoutedEventArgs e) => SetUserZoom(_zoom - 0.25);

    private void MenuZoomPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item &&
            item.Tag is string tag &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double zoom))
        {
            SetUserZoom(zoom);
        }
    }

    private void MenuOpacity100_Click(object sender, RoutedEventArgs e) => Opacity = 1.0;
    private void MenuOpacity75_Click(object sender, RoutedEventArgs e) => Opacity = 0.75;
    private void MenuOpacity50_Click(object sender, RoutedEventArgs e) => Opacity = 0.50;
    private void MenuClose_Click(object sender, RoutedEventArgs e)
    {
        EndDrag();
        Close();
    }
}
