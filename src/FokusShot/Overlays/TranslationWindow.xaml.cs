using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FokusShot.Core;
using FokusShot.Translation;

namespace FokusShot.Overlays;

public partial class TranslationWindow : Window
{
    private readonly BitmapSource _sourceImage;
    private readonly byte[] _sourcePixels;
    private readonly int _pixelWidth;
    private readonly int _pixelHeight;
    private readonly Int32Rect _selectionBoundsPx;
    private readonly MonitorDisplayInfo? _monitorOverride;
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _saveSettings;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _hoverTooltipTimer;
    private readonly System.Windows.Controls.ToolTip _blockTooltip;
    private readonly DispatcherTimer _footerHelpHoverTimer;
    private readonly System.Windows.Controls.ToolTip _footerHelpTooltip;
    private bool _footerHelpPinned;

    private CancellationTokenSource? _cts;
    private IReadOnlyList<OcrLineBox> _lastOcrLines = Array.Empty<OcrLineBox>();
    private List<TextBlockRegion> _blocks = new();
    private TextBlockRegion? _hoveredBlock;
    private BitmapSource? _renderedLensImage;
    private HwndSource? _hwndSource;
    private Int32Rect? _pendingDpiRect;
    private WindowDipLayout? _pendingDpiDipLayout;
    private bool _initializingSource;
    private bool _isDragging;
    private double _dragCursorToCenterX;
    private double _dragCursorToCenterY;
    private NativeMethods.POINT _lastDragCursorPx;
    private double _cachedRequiredChromeWidth = 660.0;

    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private int _initialWindowLeftPx;
    private int _initialWindowTopPx;
    private double _lensZoom = 1.0;
    private bool _isPanning;
    private bool _didPanMove;
    private System.Windows.Point _panStartPoint;
    private double _panStartHOffset;
    private double _panStartVOffset;
    private string _selectedOcrTag = string.Empty;
    private string _selectedTarget = string.Empty;
    private string _usedOcrName = string.Empty;
    private string? _usedOcrResourceKey = "Ocr_Auto";
    private string _detectedSourceLang = string.Empty;
    private string _usedProviderName = string.Empty;
    private string? _activeLoadingKey;
    private string? _activeErrorKey;
    private bool _hasPipelineResult;
    private bool _ocrResultsStale;
    private bool _allBlocksOnlyNonLetters;
    private bool _suppressSelectionEvents;
    private bool _isClosed;

    internal double BaseDipWidth => Math.Max(1.0, _pixelWidth / _dpiX);
    internal double BaseDipHeight => Math.Max(1.0, _pixelHeight / _dpiY);

    public event Action<PinWindow>? PinCreated;

    public TranslationWindow(
        BitmapSource sourceImage,
        byte[] sourcePixels,
        int pixelWidth,
        int pixelHeight,
        double dipWidth,
        double dipHeight,
        double leftDip,
        double topDip,
        AppSettings settings,
        Action<AppSettings> saveSettings)
        : this(
            sourceImage,
            sourcePixels,
            pixelWidth,
            pixelHeight,
            new Int32Rect(
                (int)Math.Round(leftDip),
                (int)Math.Round(topDip),
                Math.Max(1, pixelWidth),
                Math.Max(1, pixelHeight)),
            settings,
            saveSettings)
    {
    }

    public TranslationWindow(
        BitmapSource sourceImage,
        byte[] sourcePixels,
        int pixelWidth,
        int pixelHeight,
        Int32Rect selectionBoundsPx,
        AppSettings settings,
        Action<AppSettings> saveSettings,
        MonitorDisplayInfo? monitorOverride = null)
    {
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;

        _sourceImage = sourceImage;
        _sourcePixels = sourcePixels;
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        _selectionBoundsPx = selectionBoundsPx;
        _monitorOverride = monitorOverride;
        _settings = settings;
        _saveSettings = saveSettings;

        var mon = GetEffectiveMonitor(useInitialSelection: true);
        _dpiX = mon.SafeDpiX;
        _dpiY = mon.SafeDpiY;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            UpdateDefaultStatusText();
        };

        _blockTooltip = new System.Windows.Controls.ToolTip
        {
            Content = LocalizationService.Get("TransWin_BlockClickTip"),
            Placement = PlacementMode.Mouse,
            PlacementTarget = LensImage,
            HorizontalOffset = 12,
            VerticalOffset = 16,
            StaysOpen = true
        };

        _hoverTooltipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _hoverTooltipTimer.Tick += (_, _) =>
        {
            _hoverTooltipTimer.Stop();
            if (!_isClosed &&
                IsVisible &&
                _hoveredBlock is not null &&
                LensView.Visibility == Visibility.Visible &&
                BtnShowOriginal.IsChecked != true)
            {
                _blockTooltip.IsOpen = true;
            }
        };

        _footerHelpTooltip = new System.Windows.Controls.ToolTip
        {
            Content = TxtFooterHint.Text,
            Placement = PlacementMode.Top,
            PlacementTarget = BtnFooterHelp,
            VerticalOffset = -4,
            StaysOpen = true
        };

        _footerHelpHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _footerHelpHoverTimer.Tick += (_, _) =>
        {
            _footerHelpHoverTimer.Stop();
            if (!_isClosed && IsVisible && BtnFooterHelp.IsMouseOver)
            {
                OpenFooterHelpTooltip(pinned: false);
            }
        };

        InitializeSelectors();

        UpdateMinWidthForMonitor(mon);
        PositionAndSizeWindow(mon);
        ApplyLensZoom(_lensZoom, resizeWindow: true, showToast: false);
        ApplyDisplayMode(_settings.TranslationDisplayMode);

        LensImage.Source = _sourceImage;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Loaded += (_, _) =>
        {
            UpdateMinWidthForMonitor(GetEffectiveMonitor(useInitialSelection: false), remeasure: true);
            if (LensView.Visibility == Visibility.Visible)
                ApplyLensZoom(_lensZoom, resizeWindow: true, showToast: false);
            _ = RunFullPipelineAsync();
        };
    }

    internal readonly record struct WindowDipLayout(
        double EffectiveMinWidth,
        double ImageWidth,
        double ImageHeight,
        double WindowWidth,
        double WindowHeight);

    internal static double ComputeEffectiveMinWidth(MonitorDisplayInfo mon, double dpiX, double requiredChromeWidth)
    {
        double sx = dpiX > 0 ? dpiX : 1.0;
        double workWidthDip = Math.Max(200.0, mon.WorkAreaPx.Width / sx);
        return Math.Min(Math.Max(520.0, workWidthDip - 20.0), Math.Max(660.0, requiredChromeWidth));
    }

    internal static WindowDipLayout ComputeWindowDipLayout(
        int pixelWidth,
        int pixelHeight,
        double dpiX,
        double dpiY,
        double lensZoom,
        MonitorDisplayInfo mon,
        bool isLensMode,
        double currentDipWidth,
        double currentDipHeight,
        double chromeW,
        double chromeH,
        double requiredChromeWidth,
        double minHeight)
    {
        double sx = dpiX > 0 ? dpiX : 1.0;
        double sy = dpiY > 0 ? dpiY : 1.0;
        double clampedZoom = Math.Clamp(lensZoom, 0.25, 4.0);
        double imgW = Math.Max(1.0, pixelWidth / sx) * clampedZoom;
        double imgH = Math.Max(1.0, pixelHeight / sy) * clampedZoom;

        double effectiveMinW = ComputeEffectiveMinWidth(mon, sx, requiredChromeWidth);
        double minW = Math.Max(effectiveMinW, 520.0);
        double workWidthDip = Math.Max(200.0, mon.WorkAreaPx.Width / sx);
        double workHeightDip = Math.Max(200.0, mon.WorkAreaPx.Height / sy);
        double maxW = Math.Max(minW, workWidthDip - 20.0);
        double maxH = Math.Max(minHeight, workHeightDip - 20.0);

        double winW;
        double winH;
        if (isLensMode)
        {
            winW = Math.Clamp(Math.Max(Math.Ceiling(imgW) + chromeW, minW), minW, maxW);
            winH = Math.Clamp(Math.Max(Math.Ceiling(imgH) + chromeH, minHeight), minHeight, maxH);
        }
        else
        {
            double baseW = !double.IsNaN(currentDipWidth) && currentDipWidth > 0 ? currentDipWidth : minW;
            double baseH = !double.IsNaN(currentDipHeight) && currentDipHeight > 0 ? currentDipHeight : minHeight;
            winW = Math.Clamp(baseW, minW, maxW);
            winH = Math.Clamp(baseH, minHeight, maxH);
        }

        return new WindowDipLayout(effectiveMinW, imgW, imgH, winW, winH);
    }

    internal static (int WidthPx, int HeightPx) ComputeWindowPhysicalSize(
        WindowDipLayout layout,
        double dpiX,
        double dpiY)
    {
        double sx = dpiX > 0 ? dpiX : 1.0;
        double sy = dpiY > 0 ? dpiY : 1.0;
        return (
            Math.Max(1, (int)Math.Round(layout.WindowWidth * sx, MidpointRounding.AwayFromZero)),
            Math.Max(1, (int)Math.Round(layout.WindowHeight * sy, MidpointRounding.AwayFromZero)));
    }

    internal WindowDipLayout ComputeCurrentWindowDipLayout(MonitorDisplayInfo mon, double dpiX, double dpiY)
    {
        bool isLensMode = LensView.Visibility == Visibility.Visible;
        var (chromeW, chromeH) = GetChromeMargins();
        double curW = ActualWidth > 0 ? ActualWidth : Width;
        double curH = ActualHeight > 0 ? ActualHeight : Height;
        return ComputeWindowDipLayout(
            _pixelWidth,
            _pixelHeight,
            dpiX,
            dpiY,
            _lensZoom,
            mon,
            isLensMode,
            curW,
            curH,
            chromeW,
            chromeH,
            _cachedRequiredChromeWidth,
            MinHeight);
    }

    private MonitorDisplayInfo GetEffectiveMonitor(bool useInitialSelection)
    {
        if (_monitorOverride is { } ov)
            return ov;

        if (useInitialSelection || new WindowInteropHelper(this).Handle == IntPtr.Zero)
            return CoordinateMapper.GetMonitorForPhysicalRect(_selectionBoundsPx);

        return CoordinateMapper.GetMonitorForWindow(this);
    }

    private double MeasureRequiredChromeWidth()
    {
        var infinite = new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity);
        HeaderGrid.Measure(infinite);
        FooterActionsPanel.Measure(infinite);
        double requiredHeaderWidth = Math.Ceiling(HeaderGrid.DesiredSize.Width) + 40;
        double requiredFooterWidth = Math.Ceiling(FooterActionsPanel.DesiredSize.Width) + 200;
        _cachedRequiredChromeWidth = Math.Max(requiredHeaderWidth, requiredFooterWidth);
        return _cachedRequiredChromeWidth;
    }

    private double UpdateMinWidthForMonitor(MonitorDisplayInfo mon, bool remeasure = true)
    {
        double requiredWidth = remeasure ? MeasureRequiredChromeWidth() : _cachedRequiredChromeWidth;
        double effectiveMinWidth = ComputeEffectiveMinWidth(mon, _dpiX, requiredWidth);
        MinWidth = effectiveMinWidth;
        return effectiveMinWidth;
    }

    private (double ChromeW, double ChromeH) GetChromeMargins()
    {
        if (IsLoaded &&
            LensView.Visibility == Visibility.Visible &&
            LensScrollViewer.ActualWidth > 0 &&
            LensScrollViewer.ActualHeight > 0)
        {
            double cw = Math.Ceiling(ActualWidth - LensScrollViewer.ActualWidth) + 6;
            double ch = Math.Ceiling(ActualHeight - LensScrollViewer.ActualHeight) + 6;
            return (Math.Max(40, cw), Math.Max(100, ch));
        }

        return (60.0, 144.0);
    }

    private void PositionAndSizeWindow(MonitorDisplayInfo mon)
    {
        double workWidthDip = Math.Max(200.0, mon.WorkAreaPx.Width / _dpiX);
        double workHeightDip = Math.Max(200.0, mon.WorkAreaPx.Height / _dpiY);
        double maxContentW = Math.Max(200, workWidthDip - 80);
        double maxContentH = Math.Max(150, workHeightDip - 168);

        double baseW = BaseDipWidth;
        double baseH = BaseDipHeight;

        if (baseW > maxContentW || baseH > maxContentH)
        {
            double fitScale = Math.Min(maxContentW / baseW, maxContentH / baseH);
            _lensZoom = Math.Clamp(fitScale, 0.25, 1.0);
        }
        else
        {
            _lensZoom = 1.0;
        }

        double imgW = baseW * _lensZoom;
        double imgH = baseH * _lensZoom;
        var (chromeW, chromeH) = GetChromeMargins();
        double minW = Math.Max(MinWidth, 520);
        double desiredW = Math.Clamp(Math.Max(Math.Ceiling(imgW) + chromeW, minW), minW, Math.Max(minW, workWidthDip - 20));
        double desiredH = Math.Clamp(Math.Max(Math.Ceiling(imgH) + chromeH, MinHeight), MinHeight, Math.Max(MinHeight, workHeightDip - 20));

        Width = desiredW;
        Height = desiredH;

        int winWidthPx = (int)Math.Round(desiredW * _dpiX, MidpointRounding.AwayFromZero);
        int winHeightPx = (int)Math.Round(desiredH * _dpiY, MidpointRounding.AwayFromZero);
        int marginXPx = (int)Math.Round(8 * _dpiX);
        int marginYPx = (int)Math.Round(8 * _dpiY);

        int rawLeftPx = _selectionBoundsPx.X - (int)Math.Round(16 * _dpiX);
        int rawTopPx = _selectionBoundsPx.Y - (int)Math.Round(48 * _dpiY);

        int minLeftPx = mon.WorkAreaPx.X + marginXPx;
        int maxLeftPx = Math.Max(minLeftPx, mon.WorkAreaPx.X + mon.WorkAreaPx.Width - winWidthPx - marginXPx);
        int minTopPx = mon.WorkAreaPx.Y + marginYPx;
        int maxTopPx = Math.Max(minTopPx, mon.WorkAreaPx.Y + mon.WorkAreaPx.Height - winHeightPx - marginYPx);

        _initialWindowLeftPx = Math.Clamp(rawLeftPx, minLeftPx, maxLeftPx);
        _initialWindowTopPx = Math.Clamp(rawTopPx, minTopPx, maxTopPx);

        Left = _initialWindowLeftPx / _dpiX;
        Top = _initialWindowTopPx / _dpiY;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || _monitorOverride is not null)
            return;

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        int initWidthPx = Math.Max(1, (int)Math.Round(Width * _dpiX, MidpointRounding.AwayFromZero));
        int initHeightPx = Math.Max(1, (int)Math.Round(Height * _dpiY, MidpointRounding.AwayFromZero));

        _initializingSource = true;
        _pendingDpiRect = new Int32Rect(_initialWindowLeftPx, _initialWindowTopPx, initWidthPx, initHeightPx);
        try
        {
            // Move and size to the target monitor atomically so PerMonitorV2 assigns target monitor DPI
            // without flashing WPF's default SuggestedRect.
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                _initialWindowLeftPx,
                _initialWindowTopPx,
                initWidthPx,
                initHeightPx,
                NativeMethods.SWP_NOACTIVATE);
        }
        finally
        {
            _initializingSource = false;
            _pendingDpiRect = null;
            _pendingDpiDipLayout = null;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        _dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var mon = CoordinateMapper.GetMonitorForWindow(this);
        UpdateMinWidthForMonitor(mon);
        PositionAndSizeWindow(mon);
        ApplyLensZoom(_lensZoom, resizeWindow: true, showToast: false);

        int winWidthPx = Math.Max(1, (int)Math.Round(Width * _dpiX, MidpointRounding.AwayFromZero));
        int winHeightPx = Math.Max(1, (int)Math.Round(Height * _dpiY, MidpointRounding.AwayFromZero));
        _initializingSource = true;
        _pendingDpiRect = new Int32Rect(_initialWindowLeftPx, _initialWindowTopPx, winWidthPx, winHeightPx);
        try
        {
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                _initialWindowLeftPx,
                _initialWindowTopPx,
                winWidthPx,
                winHeightPx,
                NativeMethods.SWP_NOACTIVATE);
        }
        finally
        {
            _initializingSource = false;
            _pendingDpiRect = null;
            _pendingDpiDipLayout = null;
        }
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
            var (resolvedRect, targetLayout) = ResolveDpiChangedRect(hwnd, newScaleX, newScaleY, suggested);
            _pendingDpiRect = resolvedRect;
            _pendingDpiDipLayout = targetLayout;

            Dispatcher.BeginInvoke(
                DispatcherPriority.Send,
                new Action(() =>
                {
                    _pendingDpiRect = null;
                    _pendingDpiDipLayout = null;
                }));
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

    private (Int32Rect RectPx, WindowDipLayout Layout) ResolveDpiChangedRect(
        IntPtr hwnd,
        double newScaleX,
        double newScaleY,
        NativeMethods.RECT suggested)
    {
        IntPtr hTargetMon = _isDragging
            ? (hwnd != IntPtr.Zero ? NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST) : IntPtr.Zero)
            : NativeMethods.MonitorFromRect(ref suggested, NativeMethods.MONITOR_DEFAULTTONEAREST);

        var targetMon = _monitorOverride ?? CoordinateMapper.GetMonitorInfoFromHandle(hTargetMon, new DpiScale(newScaleX, newScaleY));
        var layout = ComputeCurrentWindowDipLayout(targetMon, newScaleX, newScaleY);
        var (targetWidthPx, targetHeightPx) = ComputeWindowPhysicalSize(layout, newScaleX, newScaleY);

        if (_isDragging)
        {
            double centerX = _lastDragCursorPx.X - _dragCursorToCenterX;
            double centerY = _lastDragCursorPx.Y - _dragCursorToCenterY;
            var unNudged = DpiDragHelper.ComputeCenteredPhysicalRect(centerX, centerY, targetWidthPx, targetHeightPx);
            var resolved = DpiDragHelper.EnsureRectOwnedByWin32Monitor(unNudged, hTargetMon);

            int nudgeX = resolved.X - unNudged.X;
            int nudgeY = resolved.Y - unNudged.Y;
            if (nudgeX != 0 || nudgeY != 0)
            {
                _dragCursorToCenterX -= nudgeX;
                _dragCursorToCenterY -= nudgeY;
            }

            return (resolved, layout);
        }
        else
        {
            double centerX = (suggested.Left + suggested.Right) / 2.0;
            double centerY = (suggested.Top + suggested.Bottom) / 2.0;
            var unNudged = DpiDragHelper.ComputeCenteredPhysicalRect(centerX, centerY, targetWidthPx, targetHeightPx);
            var resolved = DpiDragHelper.EnsureRectOwnedByWin32Monitor(unNudged, hTargetMon);
            return (resolved, layout);
        }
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

        if (_pendingDpiDipLayout is { } pendingLayout)
        {
            _pendingDpiDipLayout = null;
            MinWidth = pendingLayout.EffectiveMinWidth;
            LensImage.Width = pendingLayout.ImageWidth;
            LensImage.Height = pendingLayout.ImageHeight;
            if (IsLoaded)
            {
                Width = pendingLayout.WindowWidth;
                Height = pendingLayout.WindowHeight;
            }
            return;
        }

        var mon = GetEffectiveMonitor(useInitialSelection: !IsLoaded);
        UpdateMinWidthForMonitor(mon, remeasure: !IsLoaded);
        var layout = ComputeCurrentWindowDipLayout(mon, _dpiX, _dpiY);

        MinWidth = layout.EffectiveMinWidth;
        LensImage.Width = layout.ImageWidth;
        LensImage.Height = layout.ImageHeight;

        if (IsLoaded)
        {
            Width = layout.WindowWidth;
            Height = layout.WindowHeight;
        }
    }

    internal void ApplyLensZoom(double zoom, bool resizeWindow = true, bool showToast = true)
    {
        _lensZoom = Math.Clamp(zoom, 0.25, 4.0);
        double w = BaseDipWidth * _lensZoom;
        double h = BaseDipHeight * _lensZoom;
        LensImage.Width = w;
        LensImage.Height = h;

        if (resizeWindow)
        {
            var mon = GetEffectiveMonitor(useInitialSelection: !IsLoaded);
            UpdateMinWidthForMonitor(mon);
            double workWidthDip = Math.Max(200.0, mon.WorkAreaPx.Width / _dpiX);
            double workHeightDip = Math.Max(200.0, mon.WorkAreaPx.Height / _dpiY);

            var (chromeW, chromeH) = GetChromeMargins();
            double minW = Math.Max(MinWidth, 520);
            double newW = Math.Clamp(Math.Max(Math.Ceiling(w) + chromeW, minW), minW, Math.Max(minW, workWidthDip - 20));
            double newH = Math.Clamp(Math.Max(Math.Ceiling(h) + chromeH, MinHeight), MinHeight, Math.Max(MinHeight, workHeightDip - 20));
            Width = newW;
            Height = newH;

            bool useRealHwnd = _monitorOverride is null;
            var hwnd = useRealHwnd ? new WindowInteropHelper(this).Handle : IntPtr.Zero;
            if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var wr))
            {
                int newWPx = (int)Math.Round(newW * _dpiX, MidpointRounding.AwayFromZero);
                int newHPx = (int)Math.Round(newH * _dpiY, MidpointRounding.AwayFromZero);
                int marginXPx = (int)Math.Round(8 * _dpiX);
                int marginYPx = (int)Math.Round(8 * _dpiY);
                int minLeftPx = mon.WorkAreaPx.X + marginXPx;
                int maxLeftPx = Math.Max(minLeftPx, mon.WorkAreaPx.X + mon.WorkAreaPx.Width - newWPx - marginXPx);
                int minTopPx = mon.WorkAreaPx.Y + marginYPx;
                int maxTopPx = Math.Max(minTopPx, mon.WorkAreaPx.Y + mon.WorkAreaPx.Height - newHPx - marginYPx);

                int clampedLeftPx = Math.Clamp(wr.Left, minLeftPx, maxLeftPx);
                int clampedTopPx = Math.Clamp(wr.Top, minTopPx, maxTopPx);
                NativeMethods.SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    clampedLeftPx,
                    clampedTopPx,
                    newWPx,
                    newHPx,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
            else
            {
                var workArea = mon.WorkAreaDip;
                Left = Math.Clamp(Left, workArea.Left + 8, Math.Max(workArea.Left + 8, workArea.Right - newW - 8));
                Top = Math.Clamp(Top, workArea.Top + 8, Math.Max(workArea.Top + 8, workArea.Bottom - newH - 8));
            }

            if (w <= newW - chromeW && h <= newH - chromeH)
            {
                LensScrollViewer.ScrollToHorizontalOffset(0);
                LensScrollViewer.ScrollToVerticalOffset(0);
            }

            if (_isDragging)
                RefreshDragAnchorFromCurrentWindow();
        }

        HideBlockTooltip(resetHovered: true);
        if (showToast)
        {
            ShowStatusToast(LocalizationService.Format("TransWin_ZoomStatus", Math.Round(_lensZoom * 100)));
        }
    }

    internal void CancelPendingTranslation()
    {
        _cts?.Cancel();
        if (LoadingOverlay.Visibility == Visibility.Visible)
        {
            SetLoading(false, null);
            SetErrorKey("TransWin_SettingsChanged");
        }
    }

    internal void SyncLanguageSelection()
    {
        bool ocrChanged = !string.Equals(
            _selectedOcrTag,
            RapidOcrService.NormalizeOcrTag(_settings.OcrLanguageTag),
            StringComparison.OrdinalIgnoreCase);
        bool targetChanged = !string.Equals(
            _selectedTarget,
            _settings.TranslateTargetLanguage,
            StringComparison.OrdinalIgnoreCase);

        if (!ocrChanged && !targetChanged)
            return;

        CancelPendingTranslation();
        RefreshSettings(languagesChanged: true, modeChanged: false, ocrLanguageChanged: ocrChanged);
    }

    internal void RefreshSettings(bool languagesChanged, bool modeChanged, bool ocrLanguageChanged = false, bool providersChanged = false)
    {
        bool effectiveOcrChanged = ocrLanguageChanged ||
            !string.Equals(
                _selectedOcrTag,
                RapidOcrService.NormalizeOcrTag(_settings.OcrLanguageTag),
                StringComparison.OrdinalIgnoreCase);

        if (effectiveOcrChanged)
        {
            _ocrResultsStale = true;
            _lastOcrLines = Array.Empty<OcrLineBox>();
            _blocks.Clear();
        }

        InitializeSelectors(modeChanged);
        if (modeChanged)
            ApplyDisplayMode(_settings.TranslationDisplayMode);

        RefreshLocalizedTexts();

        if ((languagesChanged || providersChanged) && IsLoaded)
        {
            // Do not submit another window's screenshot without an explicit retry.
            _toastTimer.Stop();
            SetErrorKey("TransWin_SettingsChanged");
        }
    }

    private void OnLanguageChanged()
    {
        if (_isClosed) return;
        RefreshLocalizedTexts();
    }

    internal void RefreshLocalizedTexts()
    {
        InitializeSelectors(updateMode: false);
        _blockTooltip.Content = LocalizationService.Get("TransWin_BlockClickTip");

        bool isTextMode = RbTextMode.IsChecked == true;
        TxtFooterHint.Text = isTextMode
            ? LocalizationService.Get("TransWin_FooterText")
            : LocalizationService.Get("TransWin_FooterLens");
        _footerHelpTooltip.Content = TxtFooterHint.Text;

        TxtSourceHeader.Text = _blocks.Count > 0 && !string.IsNullOrWhiteSpace(_detectedSourceLang)
            ? LocalizationService.Format("TransWin_SourceHeaderWithLang", _detectedSourceLang.ToUpperInvariant())
            : LocalizationService.Get("TransWin_SourceHeader");

        TxtTranslatedHeader.Text = _blocks.Count > 0
            ? LocalizationService.Format("TransWin_TranslatedHeaderWithLang", TranslationLanguages.GetDisplayName(_settings.TranslateTargetLanguage))
            : LocalizationService.Get("TransWin_TranslatedHeader");

        if (LoadingOverlay.Visibility == Visibility.Visible && !string.IsNullOrEmpty(_activeLoadingKey))
        {
            string status = LocalizationService.Get(_activeLoadingKey);
            TxtLoadingStatus.Text = status;
            TxtStatusBar.Text = status;
        }
        else if (ErrorBanner.Visibility == Visibility.Visible)
        {
            if (!string.IsNullOrEmpty(_activeErrorKey))
                TxtErrorBanner.Text = LocalizationService.Get(_activeErrorKey);
            TxtStatusBar.Text = LocalizationService.Get("TransWin_Error");
        }
        else if (_blocks.Count > 0 || _hasPipelineResult)
        {
            _toastTimer.Stop();
            UpdateDefaultStatusText();
        }
        else
        {
            TxtStatusBar.Text = LocalizationService.Get("TransWin_Ready");
        }

        UpdateMinWidthForMonitor(GetEffectiveMonitor(useInitialSelection: !IsLoaded));
    }

    private void InitializeSelectors(bool updateMode = true)
    {
        _suppressSelectionEvents = true;
        string normalizedOcrTag = RapidOcrService.NormalizeOcrTag(_settings.OcrLanguageTag);
        _selectedOcrTag = normalizedOcrTag;
        _selectedTarget = _settings.TranslateTargetLanguage;

        var ocrLanguages = RapidOcrService.GetAvailableLanguages();
        ComboOcrLanguage.Items.Clear();
        int selectedOcrIdx = 0;
        for (int i = 0; i < ocrLanguages.Count; i++)
        {
            var lang = ocrLanguages[i];
            ComboOcrLanguage.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Tag });
            if (string.Equals(lang.Tag, normalizedOcrTag, StringComparison.OrdinalIgnoreCase))
                selectedOcrIdx = i;
        }
        ComboOcrLanguage.SelectedIndex = selectedOcrIdx;

        ComboTargetLanguage.Items.Clear();
        int selectedTargetIdx = 0;
        for (int i = 0; i < TranslationLanguages.TargetLanguages.Count; i++)
        {
            var lang = TranslationLanguages.TargetLanguages[i];
            ComboTargetLanguage.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Code });
            if (string.Equals(lang.Code, _settings.TranslateTargetLanguage, StringComparison.OrdinalIgnoreCase))
                selectedTargetIdx = i;
        }
        ComboTargetLanguage.SelectedIndex = selectedTargetIdx;

        if (updateMode)
        {
            RbLensMode.IsChecked = _settings.TranslationDisplayMode == TranslationDisplayMode.LensOverlay;
            RbTextMode.IsChecked = _settings.TranslationDisplayMode == TranslationDisplayMode.SimpleCard;
        }

        _suppressSelectionEvents = false;
    }

    private void ApplyDisplayMode(TranslationDisplayMode mode)
    {
        bool isLens = mode == TranslationDisplayMode.LensOverlay;
        LensView.Visibility = isLens ? Visibility.Visible : Visibility.Collapsed;
        TextView.Visibility = isLens ? Visibility.Collapsed : Visibility.Visible;
        BtnShowOriginal.Visibility = isLens ? Visibility.Visible : Visibility.Collapsed;
        BtnCopyImage.Visibility = isLens ? Visibility.Visible : Visibility.Collapsed;
        TxtFooterHint.Text = isLens
            ? LocalizationService.Get("TransWin_FooterLens")
            : LocalizationService.Get("TransWin_FooterText");
        _footerHelpTooltip.Content = TxtFooterHint.Text;

        UpdateLensImageDisplay();
    }

    private void UpdateLensImageDisplay()
    {
        if (BtnShowOriginal.IsChecked == true || _renderedLensImage is null)
            LensImage.Source = _sourceImage;
        else
            LensImage.Source = _renderedLensImage;
    }

    private async Task RunFullPipelineAsync()
    {
        HideBlockTooltip(resetHovered: true);
        var token = ResetCancellation();
        _lastOcrLines = Array.Empty<OcrLineBox>();
        SetError(null);
        SetLoading(true, "TransWin_Recognizing");

        try
        {
            var ocrOutput = await RapidOcrService.RecognizeAsync(
                _sourcePixels,
                _pixelWidth,
                _pixelHeight,
                _settings.OcrLanguageTag,
                token);

            if (token.IsCancellationRequested || _isClosed) return;

            _ocrResultsStale = false;
            ResolveUsedOcrLabel(ocrOutput);
            _lastOcrLines = ocrOutput.Lines;
            _blocks = TextLayoutGrouper.GroupLines(
                _lastOcrLines,
                _sourcePixels,
                _pixelWidth,
                _pixelHeight,
                tableMode: BtnTableMode.IsChecked == true);

            if (_blocks.Count == 0)
            {
                _hasPipelineResult = true;
                _renderedLensImage = null;
                _detectedSourceLang = string.Empty;
                TxtSourceOutput.Text = string.Empty;
                TxtTranslatedOutput.Text = string.Empty;
                UpdateLensImageDisplay();
                SetLoading(false, null);
                SetErrorKey("TransWin_NoTextRecognized");
                return;
            }

            await TranslateCurrentBlocksAsync(token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by new request or window close.
        }
        catch (Exception ex)
        {
            if (!_isClosed && !token.IsCancellationRequested)
            {
                SetLoading(false, null);
                SetError(ex.Message);
            }
        }
    }

    private void ResolveUsedOcrLabel(OcrOutput ocrOutput)
    {
        if (string.Equals(ocrOutput.UsedLanguageTag, RapidOcrService.CyrillicTag, StringComparison.OrdinalIgnoreCase))
        {
            _usedOcrResourceKey = "Ocr_ScriptCyrillic";
            _usedOcrName = string.Empty;
            return;
        }

        if (string.Equals(ocrOutput.UsedLanguageTag, RapidOcrService.LatinTag, StringComparison.OrdinalIgnoreCase))
        {
            _usedOcrResourceKey = "Ocr_ScriptLatin";
            _usedOcrName = string.Empty;
            return;
        }

        if (string.Equals(ocrOutput.UsedLanguageTag, RapidOcrService.CjkTag, StringComparison.OrdinalIgnoreCase))
        {
            _usedOcrResourceKey = "Ocr_ScriptCjk";
            _usedOcrName = string.Empty;
            return;
        }

        if (string.Equals(ocrOutput.UsedLanguageTag, RapidOcrService.KoreanTag, StringComparison.OrdinalIgnoreCase))
        {
            _usedOcrResourceKey = "Ocr_ScriptKorean";
            _usedOcrName = string.Empty;
            return;
        }

        if ((LocalizationService.TryGetRussian("Ocr_AutoEnRu", out var ruAuto) && string.Equals(ocrOutput.UsedLanguageName, ruAuto, StringComparison.Ordinal)) ||
            (LocalizationService.TryGetEnglish("Ocr_AutoEnRu", out var enAuto) && string.Equals(ocrOutput.UsedLanguageName, enAuto, StringComparison.Ordinal)))
        {
            _usedOcrResourceKey = "Ocr_AutoEnRu";
            _usedOcrName = string.Empty;
            return;
        }

        if ((LocalizationService.TryGetRussian("Ocr_AutoMixed", out var ruMixed) && string.Equals(ocrOutput.UsedLanguageName, ruMixed, StringComparison.Ordinal)) ||
            (LocalizationService.TryGetEnglish("Ocr_AutoMixed", out var enMixed) && string.Equals(ocrOutput.UsedLanguageName, enMixed, StringComparison.Ordinal)))
        {
            _usedOcrResourceKey = "Ocr_AutoMixed";
            _usedOcrName = string.Empty;
            return;
        }

        if (string.Equals(ocrOutput.UsedLanguageTag, RapidOcrService.AutoLanguageTag, StringComparison.OrdinalIgnoreCase))
        {
            _usedOcrResourceKey = "Ocr_Auto";
            _usedOcrName = string.Empty;
            return;
        }

        _usedOcrResourceKey = null;
        _usedOcrName = ocrOutput.UsedLanguageName;
    }

    private string GetUsedOcrDisplayName() =>
        !string.IsNullOrEmpty(_usedOcrResourceKey)
            ? LocalizationService.Get(_usedOcrResourceKey)
            : (string.IsNullOrEmpty(_usedOcrName) ? LocalizationService.Get("Ocr_Auto") : _usedOcrName);

    private async Task TranslateOnlyAsync()
    {
        HideBlockTooltip(resetHovered: true);
        if (_ocrResultsStale || _blocks.Count == 0)
        {
            await RunFullPipelineAsync();
            return;
        }

        var token = ResetCancellation();
        SetError(null);
        try
        {
            await TranslateCurrentBlocksAsync(token);
        }
        catch (OperationCanceledException)
        {
            // Superseded.
        }
        catch (Exception ex)
        {
            if (!_isClosed && !token.IsCancellationRequested)
            {
                SetLoading(false, null);
                SetError(ex.Message);
            }
        }
    }

    private async Task TranslateCurrentBlocksAsync(CancellationToken token)
    {
        var toTranslate = new List<TextBlockRegion>();
        bool hasAnyTargetLanguageBlock = false;
        foreach (var block in _blocks)
        {
            var skipReason = TranslationFilter.GetSkipReason(block.SourceText, _settings.TranslateTargetLanguage);
            if (skipReason != TranslationSkipReason.None)
            {
                block.TranslatedText = block.SourceText;
                block.SkipOverlay = true;
                if (skipReason == TranslationSkipReason.AlreadyTargetLanguage)
                    hasAnyTargetLanguageBlock = true;
            }
            else
            {
                block.SkipOverlay = false;
                toTranslate.Add(block);
            }
        }

        if (toTranslate.Count == 0)
        {
            _allBlocksOnlyNonLetters = !hasAnyTargetLanguageBlock;
            _detectedSourceLang = hasAnyTargetLanguageBlock ? _settings.TranslateTargetLanguage : string.Empty;
            _usedProviderName = string.Empty;
            _renderedLensImage = _sourceImage;
        }
        else
        {
            _allBlocksOnlyNonLetters = false;
            SetLoading(true, "TransWin_Translating");

            var sourceTexts = toTranslate.Select(b => b.SourceText).ToList();
            string? sourceHint = RapidOcrService.ToTranslatorSourceHint(_settings.OcrLanguageTag);
            var translator = FallbackTranslatorProvider.CreateFromSettings(_settings);
            var result = await translator.TranslateBatchAsync(
                sourceTexts,
                _settings.TranslateTargetLanguage,
                token,
                sourceHint);

            if (token.IsCancellationRequested || _isClosed) return;

            for (int i = 0; i < toTranslate.Count; i++)
            {
                var block = toTranslate[i];
                block.ApplyTranslation(result.TranslatedTexts[i]);
            }

            _detectedSourceLang = result.DetectedSourceLanguage;
            _usedProviderName = result.ProviderName;

            _renderedLensImage = LensOverlayRenderer.Render(
                _sourceImage,
                _sourcePixels,
                _pixelWidth,
                _pixelHeight,
                _blocks);
        }

        _hasPipelineResult = true;
        TxtSourceOutput.Text = string.Join(Environment.NewLine + Environment.NewLine, _blocks.Select(b => b.SourceText));
        TxtTranslatedOutput.Text = string.Join(Environment.NewLine + Environment.NewLine, _blocks.Select(b => b.TranslatedText));

        TxtSourceHeader.Text = string.IsNullOrWhiteSpace(_detectedSourceLang)
            ? LocalizationService.Get("TransWin_SourceHeader")
            : LocalizationService.Format("TransWin_SourceHeaderWithLang", _detectedSourceLang.ToUpperInvariant());
        TxtTranslatedHeader.Text = LocalizationService.Format("TransWin_TranslatedHeaderWithLang", TranslationLanguages.GetDisplayName(_settings.TranslateTargetLanguage));

        UpdateLensImageDisplay();
        SetLoading(false, null);
        UpdateDefaultStatusText();
    }

    private CancellationToken ResetCancellation()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    private void SetLoading(bool visible, string? statusKey)
    {
        LoadingOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _activeLoadingKey = visible ? statusKey : null;
        if (!string.IsNullOrEmpty(statusKey))
        {
            string statusText = LocalizationService.Get(statusKey);
            TxtLoadingStatus.Text = statusText;
            TxtStatusBar.Text = statusText;
        }
    }

    private void SetErrorKey(string errorKey)
    {
        _activeErrorKey = errorKey;
        TxtErrorBanner.Text = LocalizationService.Get(errorKey);
        ErrorBanner.Visibility = Visibility.Visible;
        TxtStatusBar.Text = LocalizationService.Get("TransWin_Error");
    }

    private void SetError(string? message)
    {
        _activeErrorKey = null;
        if (string.IsNullOrWhiteSpace(message))
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
            TxtErrorBanner.Text = string.Empty;
        }
        else
        {
            TxtErrorBanner.Text = message;
            ErrorBanner.Visibility = Visibility.Visible;
            TxtStatusBar.Text = LocalizationService.Get("TransWin_Error");
        }
    }

    private void UpdateDefaultStatusText()
    {
        if (_blocks.Count == 0)
        {
            TxtStatusBar.Text = LocalizationService.Get("TransWin_NoTextFound");
            return;
        }

        string ocrDisplay = GetUsedOcrDisplayName();
        int translatedCount = _blocks.Count(b => !b.SkipOverlay);
        if (translatedCount == 0)
        {
            string statusKey = _allBlocksOnlyNonLetters
                ? "TransWin_OnlyNumbersOrSymbols"
                : "TransWin_AlreadyTargetLang";
            TxtStatusBar.Text = LocalizationService.Format(statusKey, ocrDisplay);
            return;
        }

        string skippedNote = translatedCount < _blocks.Count
            ? LocalizationService.Format("TransWin_SkippedBlocks", _blocks.Count - translatedCount)
            : string.Empty;
        string providerNote = string.IsNullOrWhiteSpace(_usedProviderName)
            ? string.Empty
            : _usedProviderName == FallbackTranslatorProvider.CacheProviderKey
                ? LocalizationService.Get("TransWin_ProviderCache")
                : _usedProviderName == "MyMemory"
                    ? LocalizationService.Get("TransWin_ProviderMyMemoryFallback")
                    : _usedProviderName == OfflineTranslatorProvider.ProviderDisplayName
                        ? (_settings.PrimaryTranslator == TranslatorProviderKind.Offline
                            ? LocalizationService.Get("TransWin_ProviderOffline")
                            : LocalizationService.Get("TransWin_ProviderOfflineFallback"))
                        : _usedProviderName == "Google"
                            ? (_settings.PrimaryTranslator == TranslatorProviderKind.Google
                                ? " • Google"
                                : LocalizationService.Get("TransWin_ProviderGoogleFallback"))
                            : $" • {_usedProviderName}";
        string detected = string.IsNullOrWhiteSpace(_detectedSourceLang)
            ? string.Empty
            : LocalizationService.Format("TransWin_DetectedLang", _detectedSourceLang.ToUpperInvariant());
        TxtStatusBar.Text = LocalizationService.Format("TransWin_StatusLine", ocrDisplay, translatedCount, skippedNote, providerNote, detected);
    }

    private void ShowStatusToast(string message)
    {
        _toastTimer.Stop();
        TxtStatusBar.Text = message;
        _toastTimer.Start();
    }

    internal string GetAllTranslatedText()
    {
        string fromBlocks = string.Join(Environment.NewLine + Environment.NewLine,
            _blocks.Select(b => b.TranslatedText).Where(t => !string.IsNullOrWhiteSpace(t)));
        if (!string.IsNullOrWhiteSpace(fromBlocks))
            return fromBlocks;

        return !string.IsNullOrWhiteSpace(TxtTranslatedOutput.Text)
            ? TxtTranslatedOutput.Text
            : string.Empty;
    }

    private void CopyTextToClipboard()
    {
        string text = GetAllTranslatedText();
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowStatusToast(LocalizationService.Get("TransWin_NoTextToCopy"));
            return;
        }

        if (ClipboardHelper.TrySetText(text))
            ShowStatusToast(LocalizationService.Get("TransWin_AllCopied"));
    }

    private void CopyImageToClipboard()
    {
        var bmp = BtnShowOriginal.IsChecked == true ? _sourceImage : (_renderedLensImage ?? _sourceImage);
        if (ClipboardHelper.TrySetImage(bmp))
            ShowStatusToast(LocalizationService.Get("TransWin_ImageCopied"));
    }

    private void PinRenderedImage()
    {
        var bmp = _renderedLensImage ?? _sourceImage;
        int pinLeftPx;
        int pinTopPx;
        if (IsLoaded && LensView.Visibility == Visibility.Visible && PresentationSource.FromVisual(LensImage) is not null)
        {
            var pt = LensImage.PointToScreen(new System.Windows.Point(0, 0));
            pinLeftPx = (int)Math.Round(pt.X);
            pinTopPx = (int)Math.Round(pt.Y);
        }
        else if (_monitorOverride is null &&
                 new WindowInteropHelper(this).Handle is var hwnd &&
                 hwnd != IntPtr.Zero &&
                 NativeMethods.GetWindowRect(hwnd, out var wr))
        {
            pinLeftPx = wr.Left + (int)Math.Round(16 * _dpiX);
            pinTopPx = wr.Top + (int)Math.Round(48 * _dpiY);
        }
        else
        {
            pinLeftPx = (int)Math.Round((Left + 16) * _dpiX);
            pinTopPx = (int)Math.Round((Top + 48) * _dpiY);
        }

        var pin = new PinWindow(bmp, pinLeftPx, pinTopPx, _monitorOverride, _pixelWidth, _pixelHeight);
        PinCreated?.Invoke(pin);
        pin.Show();
        ShowStatusToast(LocalizationService.Get("TransWin_Pinned"));
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left &&
            e.ClickCount == 1 &&
            e.LeftButton == MouseButtonState.Pressed &&
            !IsInteractiveElement(e.OriginalSource as DependencyObject))
        {
            if (TryBeginDrag())
                e.Handled = true;
        }
    }

    private void LensBackground_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left &&
            e.ClickCount == 1 &&
            e.LeftButton == MouseButtonState.Pressed &&
            !ReferenceEquals(e.OriginalSource, LensImage) &&
            !IsInteractiveElement(e.OriginalSource as DependencyObject))
        {
            if (TryBeginDrag())
                e.Handled = true;
        }
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);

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

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (_isDragging && e.ChangedButton == MouseButton.Left)
        {
            EndDrag();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (ReferenceEquals(e.OriginalSource, this) || (_isDragging && !IsMouseCaptured))
        {
            _isDragging = false;
            _pendingDpiRect = null;
            _pendingDpiDipLayout = null;
        }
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

        HideBlockTooltip(resetHovered: true);
        HideFooterHelpTooltip();

        if (!BeginDragAtPhysicalCursor(cursorPt.X, cursorPt.Y, winRect))
            return false;

        if (!CaptureMouse())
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
        var targetRect = DpiDragHelper.ComputeCenteredPhysicalRect(targetCenterX, targetCenterY, winRect.Width, winRect.Height);

        if (targetRect.X == winRect.Left && targetRect.Y == winRect.Top)
            return;

        _pendingDpiRect = null;
        _pendingDpiDipLayout = null;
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
            _pendingDpiDipLayout = null;
        }
    }

    internal void EndDrag()
    {
        _isDragging = false;
        _pendingDpiRect = null;
        _pendingDpiDipLayout = null;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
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

    private static bool IsInteractiveElement(DependencyObject? dep)
    {
        while (dep is not null)
        {
            if (dep is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.ComboBox
                or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.ScrollBar)
            {
                return true;
            }

            dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(dep)
                : LogicalTreeHelper.GetParent(dep);
        }

        return false;
    }

    private void OcrLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents || !IsLoaded) return;
        if (ComboOcrLanguage.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _selectedOcrTag = _settings.OcrLanguageTag = tag;
            _saveSettings(_settings);
            _ = RunFullPipelineAsync();
        }
    }

    private void TargetLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents || !IsLoaded) return;
        if (ComboTargetLanguage.SelectedItem is ComboBoxItem item && item.Tag is string code)
        {
            _selectedTarget = _settings.TranslateTargetLanguage = code;
            _saveSettings(_settings);

            if (_activeLoadingKey == "TransWin_Recognizing")
                return;

            _ = TranslateOnlyAsync();
        }
    }

    private void DisplayMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents || !IsLoaded) return;
        HideBlockTooltip(resetHovered: true);
        var mode = RbTextMode.IsChecked == true
            ? TranslationDisplayMode.SimpleCard
            : TranslationDisplayMode.LensOverlay;
        ApplyDisplayMode(mode);
    }

    private void TableMode_Click(object sender, RoutedEventArgs e)
    {
        HideBlockTooltip(resetHovered: true);
        if (_activeLoadingKey == "TransWin_Recognizing")
            return;

        if (_ocrResultsStale)
        {
            _ = RunFullPipelineAsync();
            return;
        }

        if (_lastOcrLines.Count == 0)
            return;

        _blocks = TextLayoutGrouper.GroupLines(
            _lastOcrLines,
            _sourcePixels,
            _pixelWidth,
            _pixelHeight,
            tableMode: BtnTableMode.IsChecked == true);
        _ = TranslateOnlyAsync();
    }

    private void ShowOriginal_Click(object sender, RoutedEventArgs e)
    {
        HideBlockTooltip(resetHovered: true);
        LensImage.Cursor = System.Windows.Input.Cursors.Arrow;
        UpdateLensImageDisplay();
    }
    private void CopyText_Click(object sender, RoutedEventArgs e) => CopyTextToClipboard();
    private void CopyImage_Click(object sender, RoutedEventArgs e) => CopyImageToClipboard();
    private void Pin_Click(object sender, RoutedEventArgs e) => PinRenderedImage();
    private void Retry_Click(object sender, RoutedEventArgs e) => _ = RunFullPipelineAsync();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void HideBlockTooltip(bool resetHovered = false)
    {
        _hoverTooltipTimer.Stop();
        if (_blockTooltip.IsOpen)
            _blockTooltip.IsOpen = false;
        if (resetHovered)
            _hoveredBlock = null;
    }

    private TextBlockRegion? HitTestBlock(System.Windows.Point posOnImage)
    {
        if (_blocks.Count == 0 ||
            LensImage.ActualWidth <= 0 ||
            LensImage.ActualHeight <= 0 ||
            BtnShowOriginal.IsChecked == true)
        {
            return null;
        }

        double imgX = posOnImage.X * (_pixelWidth / LensImage.ActualWidth);
        double imgY = posOnImage.Y * (_pixelHeight / LensImage.ActualHeight);
        return HitTestBlocks(_blocks, imgX, imgY);
    }

    internal static TextBlockRegion? HitTestBlocks(IReadOnlyList<TextBlockRegion> blocks, double imgX, double imgY)
    {
        const double maxFallbackDistSq = 4.0 * 4.0;

        TextBlockRegion? bestExact = null;
        double bestExactDistSq = double.PositiveInfinity;
        TextBlockRegion? bestNear = null;
        double bestNearDistSq = double.PositiveInfinity;

        foreach (var block in blocks)
        {
            if (block.SkipOverlay || string.IsNullOrWhiteSpace(block.TranslatedText))
                continue;

            Rect hitRect = block.RenderedBoundsPx is { IsEmpty: false, Width: > 0, Height: > 0 }
                ? block.RenderedBoundsPx
                : block.BoundsPx;
            if (hitRect.IsEmpty || hitRect.Width <= 0 || hitRect.Height <= 0)
                continue;

            double centerDx = imgX - (hitRect.X + hitRect.Width * 0.5);
            double centerDy = imgY - (hitRect.Y + hitRect.Height * 0.5);
            double centerDistSq = centerDx * centerDx + centerDy * centerDy;

            if (hitRect.Contains(imgX, imgY))
            {
                if (centerDistSq < bestExactDistSq)
                {
                    bestExactDistSq = centerDistSq;
                    bestExact = block;
                }
                continue;
            }

            if (bestExact is not null)
                continue;

            double dx = imgX < hitRect.Left ? hitRect.Left - imgX : (imgX > hitRect.Right ? imgX - hitRect.Right : 0.0);
            double dy = imgY < hitRect.Top ? hitRect.Top - imgY : (imgY > hitRect.Bottom ? imgY - hitRect.Bottom : 0.0);
            double edgeDistSq = dx * dx + dy * dy;
            if (edgeDistSq <= maxFallbackDistSq && edgeDistSq < bestNearDistSq)
            {
                bestNearDistSq = edgeDistSq;
                bestNear = block;
            }
        }

        return bestExact ?? bestNear;
    }

    private void LensImage_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isPanning)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _isPanning = false;
                _didPanMove = false;
                if (LensImage.IsMouseCaptured)
                    LensImage.ReleaseMouseCapture();
                return;
            }
            var cur = e.GetPosition(LensScrollViewer);
            double dx = cur.X - _panStartPoint.X;
            double dy = cur.Y - _panStartPoint.Y;
            if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
            {
                _didPanMove = true;
                HideBlockTooltip();
            }

            if (_didPanMove)
            {
                LensScrollViewer.ScrollToHorizontalOffset(_panStartHOffset - dx);
                LensScrollViewer.ScrollToVerticalOffset(_panStartVOffset - dy);
            }
            return;
        }

        var hit = HitTestBlock(e.GetPosition(LensImage));
        bool canPan = LensScrollViewer.ScrollableWidth > 1 || LensScrollViewer.ScrollableHeight > 1;
        LensImage.Cursor = hit is not null
            ? System.Windows.Input.Cursors.Hand
            : (canPan ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow);

        if (!ReferenceEquals(hit, _hoveredBlock))
        {
            HideBlockTooltip();
            _hoveredBlock = hit;
            if (hit is not null)
                _hoverTooltipTimer.Start();
        }
    }

    private void LensImage_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        HideBlockTooltip(resetHovered: true);
        if (!_isPanning)
            LensImage.Cursor = System.Windows.Input.Cursors.Arrow;
    }

    private void LensImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HideBlockTooltip();

        bool canPan = LensScrollViewer.ScrollableWidth > 1 || LensScrollViewer.ScrollableHeight > 1;
        if (canPan)
        {
            _isPanning = true;
            _didPanMove = false;
            _panStartPoint = e.GetPosition(LensScrollViewer);
            _panStartHOffset = LensScrollViewer.HorizontalOffset;
            _panStartVOffset = LensScrollViewer.VerticalOffset;
            LensImage.CaptureMouse();
            return;
        }

        var hit = HitTestBlock(e.GetPosition(LensImage));
        if (hit is not null && ClipboardHelper.TrySetText(hit.TranslatedText))
        {
            ShowStatusToast(LocalizationService.Get("TransWin_FragmentCopied"));
            return;
        }

        if (e.ChangedButton == MouseButton.Left &&
            e.ClickCount == 1 &&
            e.LeftButton == MouseButtonState.Pressed)
        {
            if (TryBeginDrag())
                e.Handled = true;
        }
    }

    private void LensImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;

        bool wasMoved = _didPanMove;
        _isPanning = false;
        _didPanMove = false;
        if (LensImage.IsMouseCaptured)
            LensImage.ReleaseMouseCapture();

        if (!wasMoved)
        {
            var hit = HitTestBlock(e.GetPosition(LensImage));
            if (hit is not null && ClipboardHelper.TrySetText(hit.TranslatedText))
            {
                ShowStatusToast(LocalizationService.Get("TransWin_FragmentCopied"));
            }
        }
    }

    private void LensImage_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPanning = false;
        _didPanMove = false;
    }

    private void LensScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (LensView.Visibility != Visibility.Visible)
            return;

        double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
        ApplyLensZoom(_lensZoom * factor, resizeWindow: true, showToast: true);
        e.Handled = true;
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            EndDrag();
            Close();
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.C && TextView.Visibility != Visibility.Visible)
            {
                CopyTextToClipboard();
                e.Handled = true;
            }
            else if (e.Key == Key.P)
            {
                PinRenderedImage();
                e.Handled = true;
            }
        }
        else if (LensView.Visibility == Visibility.Visible)
        {
            if (e.Key is Key.OemPlus or Key.Add)
            {
                ApplyLensZoom(_lensZoom + 0.25);
                e.Handled = true;
            }
            else if (e.Key is Key.OemMinus or Key.Subtract)
            {
                ApplyLensZoom(_lensZoom - 0.25);
                e.Handled = true;
            }
            else if (e.Key is Key.D0 or Key.NumPad0)
            {
                ApplyLensZoom(1.0);
                e.Handled = true;
            }
        }
    }

    private void OpenFooterHelpTooltip(bool pinned)
    {
        _footerHelpTooltip.Content = TxtFooterHint.Text;
        _footerHelpPinned = _footerHelpPinned || pinned;
        _footerHelpTooltip.IsOpen = true;
        UpdateFooterHelpVisual();
    }

    private void HideFooterHelpTooltip()
    {
        _footerHelpHoverTimer.Stop();
        _footerHelpPinned = false;
        _footerHelpTooltip.IsOpen = false;
        UpdateFooterHelpVisual();
    }

    private void UpdateFooterHelpVisual()
    {
        bool active = _footerHelpTooltip.IsOpen || BtnFooterHelp.IsMouseOver;
        BtnFooterHelp.Background = new SolidColorBrush(
            active ? System.Windows.Media.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)
                   : System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    }

    private void FooterHelp_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        UpdateFooterHelpVisual();
        if (!_footerHelpTooltip.IsOpen)
            _footerHelpHoverTimer.Start();
    }

    private void FooterHelp_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _footerHelpHoverTimer.Stop();
        if (!_footerHelpPinned)
            _footerHelpTooltip.IsOpen = false;
        UpdateFooterHelpVisual();
    }

    private void FooterHelp_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _footerHelpHoverTimer.Stop();
        if (_footerHelpTooltip.IsOpen && _footerHelpPinned)
            HideFooterHelpTooltip();
        else
            OpenFooterHelpTooltip(pinned: true);
        e.Handled = true;
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_footerHelpTooltip.IsOpen)
            return;

        if (e.OriginalSource is DependencyObject dep && IsDescendantOf(dep, BtnFooterHelp))
            return;

        HideFooterHelpTooltip();
    }

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        DependencyObject? current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        EndDrag();
        HideBlockTooltip(resetHovered: true);
        HideFooterHelpTooltip();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        EndDrag();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        _toastTimer.Stop();
        HideBlockTooltip(resetHovered: true);
        HideFooterHelpTooltip();
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
