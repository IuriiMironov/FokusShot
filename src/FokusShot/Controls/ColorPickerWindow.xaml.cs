using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FokusShot.Core;
using FokusShot.Overlays;

namespace FokusShot.Controls;

public partial class ColorPickerWindow : Window
{
    private static readonly System.Windows.Media.Color[] PresetColors =
    {
        System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30),
        System.Windows.Media.Color.FromRgb(0xFF, 0x95, 0x00),
        System.Windows.Media.Color.FromRgb(0xFF, 0xCC, 0x00),
        System.Windows.Media.Color.FromRgb(0x34, 0xC7, 0x59),
        System.Windows.Media.Color.FromRgb(0x00, 0xC7, 0xBE),
        System.Windows.Media.Color.FromRgb(0x00, 0x7A, 0xFF),
        System.Windows.Media.Color.FromRgb(0xAF, 0x52, 0xDE),
        System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF),
        System.Windows.Media.Color.FromRgb(0x8E, 0x8E, 0x93),
        System.Windows.Media.Color.FromRgb(0x00, 0x00, 0x00)
    };

    private readonly System.Windows.Media.Color _initialColor;
    private readonly MonitorDisplayInfo? _monitorOverride;
    private MonitorDisplayInfo? _initialTargetMonitor;
    private (int X, int Y)? _targetCenterPx;

    private double _hue;
    private double _sat;
    private double _val;
    private byte _alpha;

    private bool _draggingSv;
    private bool _draggingHue;
    private bool _draggingAlpha;
    private bool _suppressSync;

    public System.Windows.Media.Color SelectedColor => ColorSpaceHelper.HsvToRgb(_hue, _sat, _val, _alpha);

    internal ColorPickerWindow(
        System.Windows.Media.Color initialColor,
        IReadOnlyList<string>? recentHexColors,
        MonitorDisplayInfo? monitorOverride = null,
        (int X, int Y)? targetCenterPx = null)
    {
        InitializeComponent();

        _initialColor = initialColor;
        _monitorOverride = monitorOverride;
        _initialTargetMonitor = monitorOverride;
        _targetCenterPx = targetCenterPx;

        PreviousBrush.Color = initialColor;
        SetFromColor(initialColor);

        BuildPresetSwatches();
        BuildRecentSwatches(recentHexColors);
    }

    public static System.Windows.Media.Color? Show(
        Window? owner,
        System.Windows.Media.Color initialColor,
        IReadOnlyList<string>? recentHexColors = null)
    {
        bool isFullDesktopOwner = owner is CaptureOverlay or LiveDrawOverlay or EyedropperOverlay ||
                                  (owner is not null &&
                                   owner.ActualWidth >= SystemParameters.VirtualScreenWidth - 100 &&
                                   owner.ActualHeight >= SystemParameters.VirtualScreenHeight - 100);

        MonitorDisplayInfo targetMonitor;
        (int X, int Y) centerPx;
        if (owner is not null && owner.IsLoaded && !isFullDesktopOwner)
        {
            targetMonitor = CoordinateMapper.GetMonitorForWindow(owner);
            var ownerHwnd = new WindowInteropHelper(owner).Handle;
            if (ownerHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(ownerHwnd, out var ownerRect))
            {
                centerPx = (ownerRect.Left + ownerRect.Width / 2, ownerRect.Top + ownerRect.Height / 2);
            }
            else
            {
                centerPx = (
                    targetMonitor.WorkAreaPx.X + targetMonitor.WorkAreaPx.Width / 2,
                    targetMonitor.WorkAreaPx.Y + targetMonitor.WorkAreaPx.Height / 2);
            }
        }
        else
        {
            targetMonitor = NativeMethods.GetCursorPos(out var pt)
                ? CoordinateMapper.GetMonitorForPhysicalPoint(pt.X, pt.Y)
                : CoordinateMapper.GetPrimaryMonitorInfo();
            centerPx = (
                targetMonitor.WorkAreaPx.X + targetMonitor.WorkAreaPx.Width / 2,
                targetMonitor.WorkAreaPx.Y + targetMonitor.WorkAreaPx.Height / 2);
        }

        var dialog = new ColorPickerWindow(initialColor, recentHexColors, targetCenterPx: centerPx)
        {
            _initialTargetMonitor = targetMonitor,
            WindowStartupLocation = WindowStartupLocation.Manual
        };

        if (owner is not null && owner.IsLoaded)
            dialog.Owner = owner;

        bool? result = dialog.ShowDialog();
        return result == true ? dialog.SelectedColor : null;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && _targetCenterPx is { } center && _monitorOverride is null)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                center.X,
                center.Y,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ClampToWorkArea();
        UpdateAllVisuals();
    }

    internal void ClampToWorkArea(MonitorDisplayInfo? monitorOverride = null)
    {
        var mon = monitorOverride ?? _monitorOverride ?? _initialTargetMonitor ?? CoordinateMapper.GetMonitorForWindow(this);
        _initialTargetMonitor = null;

        bool useRealHwnd = monitorOverride is null && _monitorOverride is null;
        var hwnd = useRealHwnd ? new WindowInteropHelper(this).Handle : IntPtr.Zero;

        double dpiX = mon.SafeDpiX;
        double dpiY = mon.SafeDpiY;
        if (useRealHwnd && PresentationSource.FromVisual(this) is not null)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            if (dpi.DpiScaleX > 0) dpiX = dpi.DpiScaleX;
            if (dpi.DpiScaleY > 0) dpiY = dpi.DpiScaleY;
        }

        double wDip = ActualWidth > 0 ? ActualWidth : Width;
        double hDip = ActualHeight > 0 ? ActualHeight : (!double.IsNaN(Height) && Height > 0 ? Height : 440);

        if (_targetCenterPx is { } center)
        {
            _targetCenterPx = null;
            int wPx = (int)Math.Round(wDip * dpiX);
            int hPx = (int)Math.Round(hDip * dpiY);
            int marginXPx = (int)Math.Round(4 * dpiX);
            int marginYPx = (int)Math.Round(4 * dpiY);

            int minLeftPx = mon.WorkAreaPx.X + marginXPx;
            int maxLeftPx = Math.Max(minLeftPx, mon.WorkAreaPx.X + mon.WorkAreaPx.Width - wPx - marginXPx);
            int minTopPx = mon.WorkAreaPx.Y + marginYPx;
            int maxTopPx = Math.Max(minTopPx, mon.WorkAreaPx.Y + mon.WorkAreaPx.Height - hPx - marginYPx);

            int leftPx = Math.Clamp(center.X - wPx / 2, minLeftPx, maxLeftPx);
            int topPx = Math.Clamp(center.Y - hPx / 2, minTopPx, maxTopPx);

            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    leftPx,
                    topPx,
                    0,
                    0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
            else
            {
                Left = leftPx / dpiX;
                Top = topPx / dpiY;
            }
            return;
        }

        if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var wr))
        {
            int marginXPx = (int)Math.Round(4 * dpiX);
            int marginYPx = (int)Math.Round(4 * dpiY);
            int minLeftPx = mon.WorkAreaPx.X + marginXPx;
            int maxLeftPx = Math.Max(minLeftPx, mon.WorkAreaPx.X + mon.WorkAreaPx.Width - wr.Width - marginXPx);
            int minTopPx = mon.WorkAreaPx.Y + marginYPx;
            int maxTopPx = Math.Max(minTopPx, mon.WorkAreaPx.Y + mon.WorkAreaPx.Height - wr.Height - marginYPx);

            int leftPx = Math.Clamp(wr.Left, minLeftPx, maxLeftPx);
            int topPx = Math.Clamp(wr.Top, minTopPx, maxTopPx);
            NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                leftPx,
                topPx,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            return;
        }

        var wa = mon.WorkAreaDip;
        Left = Math.Clamp(Left, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - wDip - 4));
        Top = Math.Clamp(Top, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - hDip - 4));
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseWithResult(false);
            e.Handled = true;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void SetFromColor(System.Windows.Media.Color color, bool updateInputs = true)
    {
        (_hue, _sat, _val) = ColorSpaceHelper.RgbToHsv(color);
        _alpha = color.A;
        UpdateAllVisuals(updateInputs);
    }

    private void UpdateAllVisuals(bool updateInputs = true)
    {
        var current = SelectedColor;
        var pureHue = ColorSpaceHelper.HsvToRgb(_hue, 1.0, 1.0);

        var hueBrush = new SolidColorBrush(pureHue);
        hueBrush.Freeze();
        SvHueBackground.Fill = hueBrush;

        CurrentBrush.Color = current;
        AlphaStopStart.Color = System.Windows.Media.Color.FromArgb(0, current.R, current.G, current.B);
        AlphaStopEnd.Color = System.Windows.Media.Color.FromArgb(255, current.R, current.G, current.B);

        int alphaPercent = ColorSpaceHelper.AlphaToPercent(_alpha);
        TxtOpacityPercent.Text = $"{alphaPercent}%";

        UpdateThumbPositions();

        if (updateInputs)
        {
            _suppressSync = true;
            try
            {
                TxtHex.Text = ColorSpaceHelper.FormatDisplayHex(current);
                TxtR.Text = current.R.ToString(CultureInfo.InvariantCulture);
                TxtG.Text = current.G.ToString(CultureInfo.InvariantCulture);
                TxtB.Text = current.B.ToString(CultureInfo.InvariantCulture);
                TxtA.Text = alphaPercent.ToString(CultureInfo.InvariantCulture);
            }
            finally
            {
                _suppressSync = false;
            }
        }
    }

    private void PickerTracks_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateThumbPositions();
    }

    private void UpdateThumbPositions()
    {
        if (SvArea.ActualWidth > 0 && SvArea.ActualHeight > 0)
        {
            double x = Math.Clamp(_sat, 0.0, 1.0) * SvArea.ActualWidth;
            double y = (1.0 - Math.Clamp(_val, 0.0, 1.0)) * SvArea.ActualHeight;
            Canvas.SetLeft(SvThumb, x - SvThumb.Width / 2.0);
            Canvas.SetTop(SvThumb, y - SvThumb.Height / 2.0);
        }

        if (HueTrack.ActualWidth > 0)
        {
            double usableW = Math.Max(1.0, HueTrack.ActualWidth - HueThumb.Width);
            double x = Math.Clamp(_hue / 360.0, 0.0, 1.0) * usableW;
            Canvas.SetLeft(HueThumb, x);
            Canvas.SetTop(HueThumb, (HueTrack.ActualHeight - HueThumb.Height) / 2.0);
        }

        if (AlphaTrack.ActualWidth > 0)
        {
            double usableW = Math.Max(1.0, AlphaTrack.ActualWidth - AlphaThumb.Width);
            double x = (_alpha / 255.0) * usableW;
            Canvas.SetLeft(AlphaThumb, x);
            Canvas.SetTop(AlphaThumb, (AlphaTrack.ActualHeight - AlphaThumb.Height) / 2.0);
        }
    }

    private void SvArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSv = true;
        SvArea.CaptureMouse();
        UpdateSvFromPoint(e.GetPosition(SvArea));
    }

    private void SvArea_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_draggingSv) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _draggingSv = false;
            if (SvArea.IsMouseCaptured) SvArea.ReleaseMouseCapture();
            return;
        }
        UpdateSvFromPoint(e.GetPosition(SvArea));
    }

    private void SvArea_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _draggingSv = false;
    }

    private void SvArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingSv) return;
        _draggingSv = false;
        if (SvArea.IsMouseCaptured)
            SvArea.ReleaseMouseCapture();
        UpdateSvFromPoint(e.GetPosition(SvArea));
    }

    private void UpdateSvFromPoint(System.Windows.Point p)
    {
        if (SvArea.ActualWidth <= 0 || SvArea.ActualHeight <= 0) return;
        _sat = Math.Clamp(p.X / SvArea.ActualWidth, 0.0, 1.0);
        _val = Math.Clamp(1.0 - p.Y / SvArea.ActualHeight, 0.0, 1.0);
        UpdateAllVisuals();
    }

    private void HueTrack_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _draggingHue = true;
        HueTrack.CaptureMouse();
        UpdateHueFromPoint(e.GetPosition(HueTrack));
    }

    private void HueTrack_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_draggingHue) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _draggingHue = false;
            if (HueTrack.IsMouseCaptured) HueTrack.ReleaseMouseCapture();
            return;
        }
        UpdateHueFromPoint(e.GetPosition(HueTrack));
    }

    private void HueTrack_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _draggingHue = false;
    }

    private void HueTrack_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingHue) return;
        _draggingHue = false;
        if (HueTrack.IsMouseCaptured)
            HueTrack.ReleaseMouseCapture();
        UpdateHueFromPoint(e.GetPosition(HueTrack));
    }

    private void UpdateHueFromPoint(System.Windows.Point p)
    {
        if (HueTrack.ActualWidth <= 0) return;
        double ratio = Math.Clamp(p.X / HueTrack.ActualWidth, 0.0, 1.0);
        _hue = ratio >= 1.0 ? 359.99 : ratio * 360.0;
        UpdateAllVisuals();
    }

    private void AlphaTrack_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _draggingAlpha = true;
        AlphaTrack.CaptureMouse();
        UpdateAlphaFromPoint(e.GetPosition(AlphaTrack));
    }

    private void AlphaTrack_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_draggingAlpha) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _draggingAlpha = false;
            if (AlphaTrack.IsMouseCaptured) AlphaTrack.ReleaseMouseCapture();
            return;
        }
        UpdateAlphaFromPoint(e.GetPosition(AlphaTrack));
    }

    private void AlphaTrack_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _draggingAlpha = false;
    }

    private void AlphaTrack_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingAlpha) return;
        _draggingAlpha = false;
        if (AlphaTrack.IsMouseCaptured)
            AlphaTrack.ReleaseMouseCapture();
        UpdateAlphaFromPoint(e.GetPosition(AlphaTrack));
    }

    private void UpdateAlphaFromPoint(System.Windows.Point p)
    {
        if (AlphaTrack.ActualWidth <= 0) return;
        double ratio = Math.Clamp(p.X / AlphaTrack.ActualWidth, 0.0, 1.0);
        _alpha = (byte)Math.Clamp((int)Math.Round(ratio * 255.0), 0, 255);
        UpdateAllVisuals();
    }

    private void TxtHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSync) return;

        if (ColorSpaceHelper.TryParseHex(TxtHex.Text, out var parsed))
        {
            (_hue, _sat, _val) = ColorSpaceHelper.RgbToHsv(parsed);
            _alpha = parsed.A;
            UpdateAllVisuals(updateInputs: false);

            _suppressSync = true;
            try
            {
                TxtR.Text = parsed.R.ToString(CultureInfo.InvariantCulture);
                TxtG.Text = parsed.G.ToString(CultureInfo.InvariantCulture);
                TxtB.Text = parsed.B.ToString(CultureInfo.InvariantCulture);
                TxtA.Text = ColorSpaceHelper.AlphaToPercent(parsed.A).ToString(CultureInfo.InvariantCulture);
            }
            finally
            {
                _suppressSync = false;
            }
        }
    }

    private void TxtRgbA_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSync) return;

        if (!byte.TryParse(TxtR.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r) ||
            !byte.TryParse(TxtG.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g) ||
            !byte.TryParse(TxtB.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b) ||
            !int.TryParse(TxtA.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int aPct) ||
            aPct < 0 || aPct > 100)
        {
            return;
        }

        byte a = ColorSpaceHelper.PercentToAlpha(aPct);
        var color = System.Windows.Media.Color.FromArgb(a, r, g, b);
        (_hue, _sat, _val) = ColorSpaceHelper.RgbToHsv(color);
        _alpha = a;
        UpdateAllVisuals(updateInputs: false);

        _suppressSync = true;
        try
        {
            TxtHex.Text = ColorSpaceHelper.FormatDisplayHex(color);
        }
        finally
        {
            _suppressSync = false;
        }
    }

    private void TxtInput_LostFocus(object sender, RoutedEventArgs e)
    {
        UpdateAllVisuals(updateInputs: true);
    }

    private void RevertOriginal_Click(object sender, RoutedEventArgs e)
    {
        SetFromColor(_initialColor);
    }

    private void Eyedropper_Click(object sender, RoutedEventArgs e)
    {
        double previousOpacity = Opacity;
        try
        {
            Opacity = 0;
            IsHitTestVisible = false;

            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(40);

            var screen = ScreenCaptureService.CaptureVirtualDesktop();
            var overlay = new EyedropperOverlay(screen)
            {
                Owner = this
            };
            bool? ok = overlay.ShowDialog();

            if (ok == true && overlay.PickedColor is { } picked)
            {
                byte targetAlpha = _alpha == 0 ? (byte)255 : _alpha;
                SetFromColor(System.Windows.Media.Color.FromArgb(targetAlpha, picked.R, picked.G, picked.B));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Eyedropper capture failed.", ex);
        }
        finally
        {
            Opacity = previousOpacity > 0 ? previousOpacity : 1.0;
            IsHitTestVisible = true;
            Activate();
        }
    }

    private void BuildPresetSwatches()
    {
        PresetsPanel.Children.Clear();
        foreach (var color in PresetColors)
        {
            PresetsPanel.Children.Add(CreateSwatchButton(color, () => SetFromColor(color)));
        }
    }

    private void BuildRecentSwatches(IReadOnlyList<string>? recentHexColors)
    {
        RecentPanel.Children.Clear();
        if (recentHexColors is null || recentHexColors.Count == 0)
        {
            RecentSection.Visibility = Visibility.Collapsed;
            return;
        }

        int added = 0;
        foreach (string hex in recentHexColors)
        {
            if (!ColorSpaceHelper.TryParseHex(hex, out var color))
                continue;

            RecentPanel.Children.Add(CreateSwatchButton(color, () => SetFromColor(color), showCheckerboard: true));
            added++;
            if (added >= 8)
                break;
        }

        RecentSection.Visibility = added > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private System.Windows.Controls.Button CreateSwatchButton(
        System.Windows.Media.Color color,
        Action onClick,
        bool showCheckerboard = false)
    {
        var btn = new System.Windows.Controls.Button
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(0, 0, 5, 4),
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
            ToolTip = ColorSpaceHelper.FormatDisplayHex(color),
            Template = CreateSwatchTemplate(color, showCheckerboard)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private ControlTemplate CreateSwatchTemplate(System.Windows.Media.Color color, bool showCheckerboard)
    {
        var template = new ControlTemplate(typeof(System.Windows.Controls.Button));
        var outer = new FrameworkElementFactory(typeof(Border));
        outer.Name = "Outer";
        outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        outer.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        outer.SetValue(Border.BorderBrushProperty, new SolidColorBrush(System.Windows.Media.Color.FromArgb(64, 255, 255, 255)));
        outer.SetValue(Border.PaddingProperty, new Thickness(1.5));

        var innerHost = new FrameworkElementFactory(typeof(Border));
        innerHost.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        if (showCheckerboard && Resources["CheckerboardBrush"] is System.Windows.Media.Brush checker)
            innerHost.SetValue(Border.BackgroundProperty, checker);

        var fill = new FrameworkElementFactory(typeof(Border));
        fill.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        fill.SetValue(Border.BackgroundProperty, brush);

        innerHost.AppendChild(fill);
        outer.AppendChild(innerHost);
        template.VisualTree = outer;

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, System.Windows.Media.Brushes.White, "Outer"));
        template.Triggers.Add(hoverTrigger);

        return template;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CloseWithResult(false);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        CloseWithResult(true);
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
}
