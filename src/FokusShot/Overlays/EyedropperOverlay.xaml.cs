using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FokusShot.Core;

namespace FokusShot.Overlays;

public partial class EyedropperOverlay : Window
{
    private readonly CapturedScreen _screen;
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private double _canvasW;
    private double _canvasH;
    private IReadOnlyList<Rect> _monitorRectsDip = Array.Empty<Rect>();
    private int _currentImgX;
    private int _currentImgY;

    public System.Windows.Media.Color? PickedColor { get; private set; }

    public EyedropperOverlay(CapturedScreen screen)
    {
        InitializeComponent();
        _screen = screen;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        var vb = _screen.VirtualBounds;
        NativeMethods.DisableDwmTransitions(hwnd);
        NativeMethods.DisableWindowRounding(hwnd);
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            vb.X,
            vb.Y,
            vb.Width,
            vb.Height,
            NativeMethods.SWP_SHOWWINDOW);

        ApplyDpiAndLayout(VisualTreeHelper.GetDpi(this));

        PositionHintBanner();

        if (NativeMethods.GetCursorPos(out var pt))
        {
            var initialDip = new System.Windows.Point(
                (pt.X - vb.X) / _dpiX,
                (pt.Y - vb.Y) / _dpiY);
            UpdateMagnifierFromDip(initialDip);
        }
        else
        {
            UpdateMagnifierAtPixel(_screen.PixelWidth / 2, _screen.PixelHeight / 2);
        }

        Activate();
        Focus();
    }

    internal void ApplyDpiAndLayout(DpiScale dpi)
    {
        _dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        _dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var vb = _screen.VirtualBounds;
        _canvasW = vb.Width / _dpiX;
        _canvasH = vb.Height / _dpiY;
        _monitorRectsDip = ToolbarPlacementHelper.MapMonitorsToCanvasDip(
            CoordinateMapper.GetMonitorBoundsPhysical(),
            vb,
            _dpiX,
            _dpiY,
            _canvasW,
            _canvasH);

        RootCanvas.Width = _canvasW;
        RootCanvas.Height = _canvasH;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        var hwnd = new WindowInteropHelper(this).Handle;
        var vb = _screen.VirtualBounds;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                vb.X,
                vb.Y,
                vb.Width,
                vb.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
        }

        ApplyDpiAndLayout(newDpi);
        PositionHintBanner();
        UpdateMagnifierAtPixel(_currentImgX, _currentImgY);
    }

    private void PositionHintBanner()
    {
        HintBanner.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double bw = HintBanner.DesiredSize.Width;
        var primary = CoordinateMapper.GetPrimaryMonitorInfo().MonitorBoundsPx;
        double primaryCenterX = (primary.X + primary.Width / 2.0 - _screen.VirtualBounds.X) / _dpiX;
        double x = Math.Clamp(primaryCenterX - bw / 2.0, 12, Math.Max(12, _canvasW - bw - 12));
        double y = Math.Max(12, (primary.Y - _screen.VirtualBounds.Y) / _dpiY + 14);

        Canvas.SetLeft(HintBanner, x);
        Canvas.SetTop(HintBanner, y);
    }

    private void RootCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        UpdateMagnifierFromDip(e.GetPosition(RootCanvas));
    }

    private void RootCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        UpdateMagnifierFromDip(e.GetPosition(RootCanvas));
        ConfirmCurrentPixel();
    }

    private void RootCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        CancelSelection();
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CancelSelection();
                e.Handled = true;
                break;

            case Key.Enter:
            case Key.Space:
                ConfirmCurrentPixel();
                e.Handled = true;
                break;

            case Key.Left:
                UpdateMagnifierAtPixel(_currentImgX - 1, _currentImgY);
                e.Handled = true;
                break;

            case Key.Right:
                UpdateMagnifierAtPixel(_currentImgX + 1, _currentImgY);
                e.Handled = true;
                break;

            case Key.Up:
                UpdateMagnifierAtPixel(_currentImgX, _currentImgY - 1);
                e.Handled = true;
                break;

            case Key.Down:
                UpdateMagnifierAtPixel(_currentImgX, _currentImgY + 1);
                e.Handled = true;
                break;
        }
    }

    private void ConfirmCurrentPixel()
    {
        PickedColor = _screen.GetPixelColor(_currentImgX, _currentImgY);
        CloseWithResult(true);
    }

    private void CancelSelection()
    {
        PickedColor = null;
        CloseWithResult(false);
    }

    private void CloseWithResult(bool accepted)
    {
        try
        {
            DialogResult = accepted;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }

    private void UpdateMagnifierFromDip(System.Windows.Point dipPos)
    {
        int imgX;
        int imgY;
        if (NativeMethods.GetCursorPos(out var pt))
        {
            imgX = Math.Clamp(pt.X - _screen.VirtualBounds.X, 0, _screen.PixelWidth - 1);
            imgY = Math.Clamp(pt.Y - _screen.VirtualBounds.Y, 0, _screen.PixelHeight - 1);
        }
        else
        {
            imgX = Math.Clamp((int)Math.Round(dipPos.X * _dpiX), 0, _screen.PixelWidth - 1);
            imgY = Math.Clamp((int)Math.Round(dipPos.Y * _dpiY), 0, _screen.PixelHeight - 1);
        }

        UpdateMagnifierAtPixel(imgX, imgY, dipPos);
    }

    private void UpdateMagnifierAtPixel(int imgX, int imgY, System.Windows.Point? dipHint = null)
    {
        _currentImgX = Math.Clamp(imgX, 0, _screen.PixelWidth - 1);
        _currentImgY = Math.Clamp(imgY, 0, _screen.PixelHeight - 1);

        var pixelColor = _screen.GetPixelColor(_currentImgX, _currentImgY);
        var swatchBrush = new SolidColorBrush(pixelColor);
        swatchBrush.Freeze();

        MagnifierColorSwatch.Background = swatchBrush;
        MagnifierHexText.Text = ColorSpaceHelper.FormatRgbHex(pixelColor);
        MagnifierRgbText.Text = $"RGB({pixelColor.R}, {pixelColor.G}, {pixelColor.B})";
        MagnifierCoordText.Text = $"({_currentImgX}, {_currentImgY})";

        const int radius = 7;
        const int size = radius * 2 + 1;
        var cropBytes = new byte[size * size * 4];
        for (int dy = -radius; dy <= radius; dy++)
        {
            int sy = Math.Clamp(_currentImgY + dy, 0, _screen.PixelHeight - 1);
            for (int dx = -radius; dx <= radius; dx++)
            {
                int sx = Math.Clamp(_currentImgX + dx, 0, _screen.PixelWidth - 1);
                int srcIdx = (sy * _screen.PixelWidth + sx) * 4;
                int dstIdx = ((dy + radius) * size + (dx + radius)) * 4;
                cropBytes[dstIdx] = _screen.PixelsBgra32[srcIdx];
                cropBytes[dstIdx + 1] = _screen.PixelsBgra32[srcIdx + 1];
                cropBytes[dstIdx + 2] = _screen.PixelsBgra32[srcIdx + 2];
                cropBytes[dstIdx + 3] = 255;
            }
        }

        var magBmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, cropBytes, size * 4);
        magBmp.Freeze();
        MagnifierImage.Source = magBmp;
        MagnifierHud.Visibility = Visibility.Visible;

        var dipPos = dipHint ?? new System.Windows.Point(_currentImgX / _dpiX, _currentImgY / _dpiY);
        MagnifierHud.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double hudW = MagnifierHud.DesiredSize.Width > 0 ? MagnifierHud.DesiredSize.Width : 140;
        double hudH = MagnifierHud.DesiredSize.Height > 0 ? MagnifierHud.DesiredSize.Height : 185;

        var mon = ToolbarPlacementHelper.FindMonitorForPoint(dipPos, _monitorRectsDip, _canvasW, _canvasH);
        double left = dipPos.X + 20;
        double top = dipPos.Y + 20;
        if (left + hudW > mon.Right - 8) left = dipPos.X - hudW - 18;
        if (top + hudH > mon.Bottom - 8) top = dipPos.Y - hudH - 18;

        var clamped = ToolbarPlacementHelper.ClampRectToMonitor(left, top, hudW, hudH, mon, margin: 8.0);
        Canvas.SetLeft(MagnifierHud, clamped.X);
        Canvas.SetTop(MagnifierHud, clamped.Y);
    }
}
