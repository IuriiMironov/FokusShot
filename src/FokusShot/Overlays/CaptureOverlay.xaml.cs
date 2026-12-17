using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FokusShot.Annotations;
using FokusShot.Core;

namespace FokusShot.Overlays;

public partial class CaptureOverlay : Window
{
    private enum OverlayState
    {
        Hovering,
        Selecting,
        Editing
    }

    private enum DragMode
    {
        None,
        MoveSelection,
        ResizeNW,
        ResizeN,
        ResizeNE,
        ResizeE,
        ResizeSE,
        ResizeS,
        ResizeSW,
        ResizeW
    }

    private readonly CapturedScreen _screen;
    private readonly IReadOnlyList<Int32Rect> _windowRectsPhys;
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _saveSettings;
    private readonly bool _translateOnSelect;

    private const int MagnifierRadius = 7;
    private const int MagnifierSize = MagnifierRadius * 2 + 1;
    private const int MagnifierStride = MagnifierSize * 4;

    private readonly WriteableBitmap _magnifierBitmap = new(MagnifierSize, MagnifierSize, 96, 96, PixelFormats.Bgra32, null);
    private readonly byte[] _magnifierBuffer = new byte[MagnifierSize * MagnifierSize * 4];
    private readonly SolidColorBrush _magnifierSwatchBrush = new(System.Windows.Media.Colors.Black);
    private readonly RectangleGeometry _dimFullGeo = new();
    private readonly RectangleGeometry _dimHoleGeo = new();
    private readonly GeometryGroup _dimGeometryGroup = new() { FillRule = FillRule.EvenOdd };

    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private double _canvasW;
    private double _canvasH;

    private OverlayState _state = OverlayState.Hovering;
    private DragMode _dragMode = DragMode.None;
    private System.Windows.Point _dragStartDip;
    private Rect _dragStartSelectionDip;
    private Rect _selectionDip;
    private Rect? _hoveredWindowDip;
    private string _currentHex = "#000000";
    private bool _annotationsDragActive;
    private bool _isReleasingRootCapture;

    private int _lastMagImgX = -1;
    private int _lastMagImgY = -1;
    private string _lastMagSizeText = string.Empty;
    private string _lastSizeBadgeText = string.Empty;
    private bool _hasPendingMove;
    private System.Windows.Point _pendingMovePos;
    private bool _renderLoopHooked;

    internal IReadOnlyList<Rect> _monitorRectsDip = Array.Empty<Rect>();
    private bool _toolbarDragging;
    private bool _toolbarUserMoved;
    private bool _isPositioningToolbar;
    private System.Windows.Point _toolbarDragStartCanvas;
    private System.Windows.Point _toolbarDragStartOrigin;

    public event Action<PinWindow>? PinCreated;
    public event Action<TranslationWindow>? TranslationCreated;

    public CaptureOverlay(
        CapturedScreen screen,
        IReadOnlyList<Int32Rect> windowRectsPhys,
        AppSettings settings,
        Action<AppSettings> saveSettings,
        bool translateOnSelect = false)
    {
        InitializeComponent();
        _screen = screen;
        _windowRectsPhys = windowRectsPhys;
        _settings = settings;
        _saveSettings = saveSettings;
        _translateOnSelect = translateOnSelect;

        MagnifierImage.Source = _magnifierBitmap;
        MagnifierColorSwatch.Background = _magnifierSwatchBrush;
        _dimGeometryGroup.Children.Add(_dimFullGeo);
        _dimGeometryGroup.Children.Add(_dimHoleGeo);
        DimPath.Data = _dimGeometryGroup;

        if (_translateOnSelect)
        {
            HintBannerText.SetResourceReference(TextBlock.TextProperty, "Capture_HintTranslate");
        }

        ScreenshotImage.Source = _screen.Image;

        EditorToolbar.SetMode(Controls.ToolbarMode.Capture);
        WireToolbarEvents();
        ApplySettingsToEditor();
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
            NativeMethods.SWP_NOACTIVATE);

        var dpi = VisualTreeHelper.GetDpi(this);
        ApplyDpiAndLayout(dpi);

        PositionHintBanner();
        if (NativeMethods.GetCursorPos(out var pt))
            InitializeFromPhysicalCursor(pt.X, pt.Y);
        else
            UpdateVisuals();

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            vb.X,
            vb.Y,
            vb.Width,
            vb.Height,
            NativeMethods.SWP_SHOWWINDOW);
        Activate();
        Focus();
    }

    internal void InitializeFromPhysicalCursor(int physX, int physY)
    {
        var vb = _screen.VirtualBounds;
        var initialDip = new System.Windows.Point(
            Math.Clamp((physX - vb.X) / _dpiX, 0, Math.Max(0, _canvasW)),
            Math.Clamp((physY - vb.Y) / _dpiY, 0, Math.Max(0, _canvasH)));

        if (_state == OverlayState.Hovering)
        {
            UpdateHoveredWindow(initialDip);
            UpdateVisuals();
            UpdateMagnifier(initialDip);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        UnhookRenderLoop();
        base.OnClosed(e);
    }

    private void ApplyDpiAndLayout(DpiScale dpi)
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
        ScreenshotImage.Width = _canvasW;
        ScreenshotImage.Height = _canvasH;
        AnnotationLayer.Width = _canvasW;
        AnnotationLayer.Height = _canvasH;
        AnnotationLayer.Screen = _screen;
        AnnotationLayer.DpiScaleX = _dpiX;
        AnnotationLayer.DpiScaleY = _dpiY;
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
        UpdateVisuals();
    }

    private void HookRenderLoop()
    {
        if (_renderLoopHooked) return;
        _renderLoopHooked = true;
        CompositionTarget.Rendering += OnCompositionTargetRendering;
    }

    private void UnhookRenderLoop()
    {
        if (!_renderLoopHooked) return;
        _renderLoopHooked = false;
        CompositionTarget.Rendering -= OnCompositionTargetRendering;
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        if (!_hasPendingMove)
        {
            UnhookRenderLoop();
            return;
        }

        _hasPendingMove = false;
        var pos = _pendingMovePos;

        if (_state == OverlayState.Hovering)
        {
            if (UpdateHoveredWindow(pos))
                UpdateVisuals();
            UpdateMagnifier(pos);
        }
        else if (_state == OverlayState.Selecting)
        {
            _selectionDip = CoordinateMapper.ClampDipRect(new Rect(_dragStartDip, pos), _canvasW, _canvasH);
            UpdateMagnifier(pos);
            UpdateVisuals();
        }
        else
        {
            UnhookRenderLoop();
        }
    }

    private void WireToolbarEvents()
    {
        EditorToolbar.ToolChanged += tool =>
        {
            AnnotationLayer.CommitTextEdit();
            AnnotationLayer.ActiveTool = tool;
            _settings.LastCaptureTool = tool;
            if (tool != AnnotationTool.Stamp)
                AnnotationLayer.UpdateHoverPosition(null);
            UpdateCursorForState();
        };

        EditorToolbar.StampSelected += stampId =>
        {
            AnnotationLayer.ActiveStampId = stampId;
            _settings.RecordRecentStamp(stampId);
            EditorToolbar.ConfigureStampState(stampId, AnnotationLayer.ActiveStampBackdrop, AnnotationLayer.ActiveStampRotation, _settings.RecentStampIds, _settings.StampCategoryOrder);
            AnnotationLayer.InvalidateVisual();
        };

        EditorToolbar.StampBackdropChanged += useBackdrop =>
        {
            AnnotationLayer.ActiveStampBackdrop = useBackdrop;
            _settings.StampUseBackdrop = useBackdrop;
            AnnotationLayer.InvalidateVisual();
        };

        EditorToolbar.StampRotateRequested += () =>
        {
            AnnotationLayer.RotateActiveOrSelected(45.0);
        };

        AnnotationLayer.StampRotationChanged += angle =>
        {
            EditorToolbar.UpdateStampRotation(angle);
        };

        EditorToolbar.ColorChanged += color =>
        {
            AnnotationLayer.SetActiveColor(color);
            _settings.LastColorHex = ColorSpaceHelper.FormatArgbHex(color);
        };

        EditorToolbar.RecentCustomColorsProvider = () => _settings.RecentCustomColors;
        EditorToolbar.CustomColorPicked += color =>
            _settings.RecordRecentCustomColor(ColorSpaceHelper.FormatArgbHex(color));

        EditorToolbar.ThicknessChanged += t =>
        {
            AnnotationLayer.SetActiveThickness(t);
            _settings.LastThickness = AnnotationLayer.ActiveThickness;
            _settings.LastFontSize = AnnotationLayer.ActiveFontSize;
        };

        EditorToolbar.UndoRequested += () => AnnotationLayer.Undo();
        EditorToolbar.RedoRequested += () => AnnotationLayer.Redo();
        EditorToolbar.ClearRequested += () => AnnotationLayer.ClearAll();
        EditorToolbar.ResetBadgeRequested += () => AnnotationLayer.History.ResetBadgeCounter();
        EditorToolbar.CopyRequested += CopyAndClose;
        EditorToolbar.SaveRequested += SaveToFileAndClose;
        EditorToolbar.PinRequested += PinAndClose;
        EditorToolbar.TranslateRequested += TranslateAndClose;
        EditorToolbar.CancelRequested += Close;
        EditorToolbar.DragRequested += OnToolbarDragRequested;
        EditorToolbar.SizeChanged += OnToolbarSizeChanged;

        AnnotationLayer.AnnotationsChanged += () =>
        {
            EditorToolbar.UpdateHistoryState(
                AnnotationLayer.History.CanUndo,
                AnnotationLayer.History.CanRedo,
                AnnotationLayer.History.NextBadgeNumber);
        };

        AnnotationLayer.ThicknessOrFontChanged += () =>
        {
            EditorToolbar.SelectThickness(AnnotationLayer.ActiveThickness, raiseEvent: false);
            _settings.LastThickness = AnnotationLayer.ActiveThickness;
            _settings.LastFontSize = AnnotationLayer.ActiveFontSize;
        };
    }

    private void ApplySettingsToEditor()
    {
        var tool = _settings.RememberLastStyle ? _settings.LastCaptureTool : AnnotationTool.Arrow;
        if (tool == AnnotationTool.LaserPointer) tool = AnnotationTool.Arrow;

        var defaultColor = System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30);
        var color = _settings.RememberLastStyle ? ParseHexColor(_settings.LastColorHex, defaultColor) : defaultColor;
        double thickness = _settings.RememberLastStyle ? _settings.LastThickness : 3.5;

        AnnotationLayer.ActiveTool = tool;
        AnnotationLayer.SetActiveColor(color);
        AnnotationLayer.SetActiveThickness(thickness);
        AnnotationLayer.ActiveStampId = _settings.LastStampId;
        AnnotationLayer.ActiveStampBackdrop = _settings.StampUseBackdrop;

        EditorToolbar.SelectTool(tool, raiseEvent: false);
        EditorToolbar.SelectColor(color, raiseEvent: false);
        EditorToolbar.SelectThickness(thickness, raiseEvent: false);
        RefreshSettings();
        EditorToolbar.UpdateHistoryState(false, false, 1);
    }

    internal void RefreshSettings()
    {
        AnnotationLayer.BlurStyle = _settings.BlurStyle;
        AnnotationLayer.BlurStrength = _settings.BlurStrength;
        EditorToolbar.SetRotateHotkeyLabel(_settings.RotateHotkey.FormatDisplay());
        EditorToolbar.ConfigureStampState(_settings.LastStampId, _settings.StampUseBackdrop, AnnotationLayer.ActiveStampRotation, _settings.RecentStampIds, _settings.StampCategoryOrder);
    }

    private void PositionHintBanner()
    {
        HintBanner.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double bw = HintBanner.DesiredSize.Width;

        // Place banner centered on the primary screen portion inside virtual canvas.
        var primary = CoordinateMapper.GetPrimaryMonitorInfo().MonitorBoundsPx;
        double primaryCenterX = (primary.X + primary.Width / 2.0 - _screen.VirtualBounds.X) / _dpiX;
        double x = Math.Clamp(primaryCenterX - bw / 2.0, 12, Math.Max(12, _canvasW - bw - 12));
        double y = Math.Max(12, (primary.Y - _screen.VirtualBounds.Y) / _dpiY + 14);

        Canvas.SetLeft(HintBanner, x);
        Canvas.SetTop(HintBanner, y);
    }

    private void RootCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(RootCanvas);

        if (IsOverToolbar(e.OriginalSource) || AnnotationLayer.IsElementInsideTextEditor(e.OriginalSource))
            return;

        if (_state == OverlayState.Hovering)
        {
            _hasPendingMove = false;
            UpdateHoveredWindow(pos);
            _dragStartDip = pos;
            _state = OverlayState.Selecting;
            _selectionDip = new Rect(pos, new System.Windows.Size(0, 0));
            RootCanvas.CaptureMouse();
            UpdateVisuals();
            return;
        }

        if (_state == OverlayState.Editing)
        {
            if (AnnotationLayer.IsEditingText)
            {
                AnnotationLayer.CommitTextEdit();
                return;
            }

            if (AnnotationLayer.HitTestSelectionHandle(pos) != SelectionHandle.None)
            {
                if (AnnotationLayer.HandleMouseDown(pos, e))
                {
                    _annotationsDragActive = true;
                    RootCanvas.CaptureMouse();
                }
                return;
            }

            var hitMode = HitTestSelectionFrame(pos);
            if (hitMode != DragMode.None)
            {
                _toolbarDragging = false;
                _toolbarUserMoved = false;
                _dragMode = hitMode;
                _dragStartDip = pos;
                _dragStartSelectionDip = _selectionDip;
                RootCanvas.CaptureMouse();
                return;
            }

            if (_selectionDip.Contains(pos))
            {
                if (AnnotationLayer.HandleMouseDown(pos, e))
                {
                    if (!AnnotationLayer.IsEditingText)
                    {
                        _annotationsDragActive = true;
                        RootCanvas.CaptureMouse();
                    }
                }
                else if (AnnotationLayer.ActiveTool == AnnotationTool.Select)
                {
                    if (e.ClickCount == 2)
                    {
                        CopyAndClose();
                        return;
                    }
                    _toolbarDragging = false;
                    _toolbarUserMoved = false;
                    _dragMode = DragMode.MoveSelection;
                    _dragStartDip = pos;
                    _dragStartSelectionDip = _selectionDip;
                    RootCanvas.CaptureMouse();
                }
            }
        }
    }

    private void RootCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pos = e.GetPosition(RootCanvas);

        if (_state == OverlayState.Hovering || _state == OverlayState.Selecting)
        {
            if (_state == OverlayState.Selecting && e.LeftButton != MouseButtonState.Pressed)
            {
                CancelInterruptedDrag();
                return;
            }
            _pendingMovePos = pos;
            _hasPendingMove = true;
            HookRenderLoop();
            return;
        }

        if (_state == OverlayState.Editing)
        {
            if ((_toolbarDragging || _annotationsDragActive || _dragMode != DragMode.None) &&
                e.LeftButton != MouseButtonState.Pressed)
            {
                CancelInterruptedDrag();
                return;
            }

            if (_toolbarDragging)
            {
                ApplyToolbarDrag(pos);
                return;
            }

            if (_annotationsDragActive)
            {
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                AnnotationLayer.HandleMouseMove(pos, shift);
                return;
            }

            if (_dragMode != DragMode.None)
            {
                ApplySelectionDrag(pos);
                UpdateVisuals();
                return;
            }

            AnnotationLayer.UpdateHoverPosition(_selectionDip.Contains(pos) ? pos : null);
            UpdateCursorAtPoint(pos);
        }
    }

    private void RootCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(RootCanvas);

        if (_state == OverlayState.Selecting)
        {
            _hasPendingMove = false;
            UnhookRenderLoop();
            ReleaseRootCapture();

            if ((pos - _dragStartDip).Length < 5.0)
            {
                if (_hoveredWindowDip is { } win && win.Width >= 8 && win.Height >= 8)
                {
                    _selectionDip = win;
                    EnterEditingState();
                }
                else
                {
                    _state = OverlayState.Hovering;
                    _selectionDip = Rect.Empty;
                    UpdateVisuals();
                }
            }
            else
            {
                _selectionDip = CoordinateMapper.ClampDipRect(new Rect(_dragStartDip, pos), _canvasW, _canvasH);
                if (_selectionDip.Width >= 6 && _selectionDip.Height >= 6)
                {
                    EnterEditingState();
                }
                else
                {
                    _state = OverlayState.Hovering;
                    _selectionDip = Rect.Empty;
                    UpdateVisuals();
                }
            }
            return;
        }

        if (_state == OverlayState.Editing)
        {
            if (_toolbarDragging)
            {
                _toolbarDragging = false;
                ReleaseRootCapture();
                return;
            }

            if (_annotationsDragActive)
            {
                _annotationsDragActive = false;
                ReleaseRootCapture();
                AnnotationLayer.HandleMouseUp(pos);
                return;
            }

            if (_dragMode != DragMode.None)
            {
                _dragMode = DragMode.None;
                ReleaseRootCapture();
                UpdateVisuals();
            }
        }
    }

    private void RootCanvas_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // LostMouseCapture bubbles: ignore capture changes of child elements (toolbar buttons,
        // text editor handles, popups) and our own intentional releases.
        if (_isReleasingRootCapture || !ReferenceEquals(e.OriginalSource, RootCanvas))
            return;

        CancelInterruptedDrag();
    }

    /// <summary>
    /// Releases the RootCanvas mouse capture without treating it as an interrupted drag.
    /// </summary>
    private void ReleaseRootCapture()
    {
        if (!RootCanvas.IsMouseCaptured)
            return;

        _isReleasingRootCapture = true;
        try
        {
            RootCanvas.ReleaseMouseCapture();
        }
        finally
        {
            _isReleasingRootCapture = false;
        }
    }

    internal void CancelInterruptedDrag()
    {
        ReleaseRootCapture();

        if (_state == OverlayState.Selecting)
        {
            _hasPendingMove = false;
            UnhookRenderLoop();
            _state = OverlayState.Hovering;
            _selectionDip = Rect.Empty;
            UpdateVisuals();
            UpdateCursorForState();
            return;
        }

        _toolbarDragging = false;
        _dragMode = DragMode.None;
        if (_annotationsDragActive)
        {
            _annotationsDragActive = false;
            AnnotationLayer.CancelActiveInteraction();
        }
    }

    private void RootCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsOverToolbar(e.OriginalSource))
            return;

        _hasPendingMove = false;
        UnhookRenderLoop();

        if (_state == OverlayState.Editing)
        {
            if (AnnotationLayer.IsEditingText)
            {
                AnnotationLayer.CancelTextEdit();
                return;
            }

            // Right-click returns to selection mode if user wants to pick another region.
            _toolbarDragging = false;
            _toolbarUserMoved = false;
            _annotationsDragActive = false;
            _dragMode = DragMode.None;
            ReleaseRootCapture();
            AnnotationLayer.CancelActiveInteraction();
            _state = OverlayState.Hovering;
            _selectionDip = Rect.Empty;
            AnnotationLayer.ClearAll();
            AnnotationLayer.History.ResetAll();
            AnnotationLayer.ClipSelectionDip = null;
            EditorToolbar.Visibility = Visibility.Collapsed;
            UpdateVisuals();
            UpdateCursorForState();
        }
        else
        {
            Close();
        }
    }

    private void EnterEditingState()
    {
        _hasPendingMove = false;
        UnhookRenderLoop();
        ReleaseRootCapture();

        if (_translateOnSelect)
        {
            TranslateAndClose();
            return;
        }

        _state = OverlayState.Editing;
        _toolbarDragging = false;
        _toolbarUserMoved = false;
        HintBanner.Visibility = Visibility.Collapsed;
        MagnifierHud.Visibility = Visibility.Collapsed;
        AnnotationLayer.ClipSelectionDip = _selectionDip;
        EditorToolbar.Visibility = Visibility.Visible;
        UpdateVisuals();
        UpdateCursorForState();
    }

    private bool UpdateHoveredWindow(System.Windows.Point dipPos)
    {
        var phys = CoordinateMapper.DipToPhysicalDesktop(dipPos, _screen.VirtualBounds, _dpiX, _dpiY);
        var found = WindowEnumerator.FindWindowAtPoint(_windowRectsPhys, (int)Math.Round(phys.X), (int)Math.Round(phys.Y));
        Rect? next = found is { } r
            ? CoordinateMapper.ClampDipRect(
                CoordinateMapper.PhysicalDesktopToDipRect(r, _screen.VirtualBounds, _dpiX, _dpiY),
                _canvasW,
                _canvasH)
            : null;

        bool changed = _hoveredWindowDip != next;
        _hoveredWindowDip = next;
        return changed;
    }

    private void UpdateMagnifier(System.Windows.Point dipPos)
    {
        int imgX = Math.Clamp((int)Math.Round(dipPos.X * _dpiX), 0, _screen.PixelWidth - 1);
        int imgY = Math.Clamp((int)Math.Round(dipPos.Y * _dpiY), 0, _screen.PixelHeight - 1);

        if (imgX != _lastMagImgX || imgY != _lastMagImgY)
        {
            _lastMagImgX = imgX;
            _lastMagImgY = imgY;

            var pixelColor = _screen.GetPixelColor(imgX, imgY);
            _currentHex = $"#{pixelColor.R:X2}{pixelColor.G:X2}{pixelColor.B:X2}";
            _magnifierSwatchBrush.Color = pixelColor;
            MagnifierHexText.Text = $"{_currentHex} ({imgX},{imgY})";

            // Build 15x15 pixel crop around cursor (clamped inside screen) into reusable buffer.
            for (int dy = -MagnifierRadius; dy <= MagnifierRadius; dy++)
            {
                int sy = Math.Clamp(imgY + dy, 0, _screen.PixelHeight - 1);
                int srcRowOffset = sy * _screen.PixelWidth;
                int dstRowOffset = (dy + MagnifierRadius) * MagnifierSize;
                for (int dx = -MagnifierRadius; dx <= MagnifierRadius; dx++)
                {
                    int sx = Math.Clamp(imgX + dx, 0, _screen.PixelWidth - 1);
                    int srcIdx = (srcRowOffset + sx) * 4;
                    int dstIdx = (dstRowOffset + dx + MagnifierRadius) * 4;
                    _magnifierBuffer[dstIdx] = _screen.PixelsBgra32[srcIdx];
                    _magnifierBuffer[dstIdx + 1] = _screen.PixelsBgra32[srcIdx + 1];
                    _magnifierBuffer[dstIdx + 2] = _screen.PixelsBgra32[srcIdx + 2];
                    _magnifierBuffer[dstIdx + 3] = 255;
                }
            }

            _magnifierBitmap.WritePixels(
                new Int32Rect(0, 0, MagnifierSize, MagnifierSize),
                _magnifierBuffer,
                MagnifierStride,
                0);
        }

        string sizeText;
        if (_state == OverlayState.Selecting && _selectionDip.Width >= 1 && _selectionDip.Height >= 1)
        {
            int pw = Math.Max(1, (int)Math.Round(_selectionDip.Width * _dpiX));
            int ph = Math.Max(1, (int)Math.Round(_selectionDip.Height * _dpiY));
            sizeText = $"{pw} × {ph} px";
        }
        else if (_hoveredWindowDip is { } win)
        {
            int pw = Math.Max(1, (int)Math.Round(win.Width * _dpiX));
            int ph = Math.Max(1, (int)Math.Round(win.Height * _dpiY));
            sizeText = LocalizationService.Format("Capture_WindowSize", pw, ph);
        }
        else
        {
            sizeText = LocalizationService.Get("Capture_SelectRegion");
        }

        if (!string.Equals(sizeText, _lastMagSizeText, StringComparison.Ordinal))
        {
            _lastMagSizeText = sizeText;
            MagnifierSizeText.Text = sizeText;
        }

        if (MagnifierHud.Visibility != Visibility.Visible)
            MagnifierHud.Visibility = Visibility.Visible;

        var mon = ToolbarPlacementHelper.FindMonitorForPoint(dipPos, _monitorRectsDip, _canvasW, _canvasH);
        double hudW = MagnifierHud.ActualWidth > 0 ? MagnifierHud.ActualWidth : 140;
        double hudH = MagnifierHud.ActualHeight > 0 ? MagnifierHud.ActualHeight : 170;

        double left = dipPos.X + 20;
        double top = dipPos.Y + 20;
        if (left + hudW > mon.Right - 8) left = dipPos.X - hudW - 18;
        if (top + hudH > mon.Bottom - 8) top = dipPos.Y - hudH - 18;

        var clampedHud = ToolbarPlacementHelper.ClampRectToMonitor(left, top, hudW, hudH, mon, margin: 8.0);
        MagnifierTransform.X = Math.Round(clampedHud.X);
        MagnifierTransform.Y = Math.Round(clampedHud.Y);
    }

    private void UpdateVisuals()
    {
        Rect activeRect = _state switch
        {
            OverlayState.Hovering => _hoveredWindowDip ?? Rect.Empty,
            OverlayState.Selecting => _selectionDip,
            OverlayState.Editing => _selectionDip,
            _ => Rect.Empty
        };

        var fullRect = new Rect(0, 0, _canvasW, _canvasH);
        if (_dimFullGeo.Rect != fullRect)
            _dimFullGeo.Rect = fullRect;

        if (!activeRect.IsEmpty && activeRect.Width > 0 && activeRect.Height > 0)
        {
            if (_dimHoleGeo.Rect != activeRect)
                _dimHoleGeo.Rect = activeRect;

            if (SelectionBorder.Visibility != Visibility.Visible)
                SelectionBorder.Visibility = Visibility.Visible;
            Canvas.SetLeft(SelectionBorder, activeRect.X);
            Canvas.SetTop(SelectionBorder, activeRect.Y);
            SelectionBorder.Width = activeRect.Width;
            SelectionBorder.Height = activeRect.Height;

            int pw = Math.Max(1, (int)Math.Round(activeRect.Width * _dpiX));
            int ph = Math.Max(1, (int)Math.Round(activeRect.Height * _dpiY));
            string badgeText = $"{pw} × {ph}";
            if (!string.Equals(badgeText, _lastSizeBadgeText, StringComparison.Ordinal))
            {
                _lastSizeBadgeText = badgeText;
                SizeBadgeText.Text = badgeText;
            }
            if (SizeBadge.Visibility != Visibility.Visible)
                SizeBadge.Visibility = Visibility.Visible;
        }
        else
        {
            if (!_dimHoleGeo.Rect.IsEmpty)
                _dimHoleGeo.Rect = Rect.Empty;
            if (SelectionBorder.Visibility != Visibility.Collapsed)
                SelectionBorder.Visibility = Visibility.Collapsed;
            if (SizeBadge.Visibility != Visibility.Collapsed)
                SizeBadge.Visibility = Visibility.Collapsed;
        }

        if (_state == OverlayState.Editing && !activeRect.IsEmpty)
        {
            if (HandlesCanvas.Visibility != Visibility.Visible)
                HandlesCanvas.Visibility = Visibility.Visible;
            PositionHandles(activeRect);

            bool placedAbove;
            if (!_toolbarUserMoved)
                placedAbove = PositionToolbar(activeRect);
            else
                placedAbove = ClampUserMovedToolbar();

            PositionSizeBadge(activeRect, placedAbove);
            AnnotationLayer.ClipSelectionDip = activeRect;
        }
        else
        {
            if (!activeRect.IsEmpty && activeRect.Width > 0 && activeRect.Height > 0)
                PositionSizeBadge(activeRect, toolbarAbove: false);

            if (HandlesCanvas.Visibility != Visibility.Collapsed)
                HandlesCanvas.Visibility = Visibility.Collapsed;
            if (EditorToolbar.Visibility != Visibility.Collapsed)
                EditorToolbar.Visibility = Visibility.Collapsed;
        }
    }

    private void PositionSizeBadge(Rect activeRect, bool toolbarAbove)
    {
        var mon = ToolbarPlacementHelper.FindMonitorForRect(activeRect, _monitorRectsDip, _canvasW, _canvasH);
        double badgeW = SizeBadge.ActualWidth > 0 ? SizeBadge.ActualWidth : 95;
        double badgeH = SizeBadge.ActualHeight > 0 ? SizeBadge.ActualHeight : 22;

        double badgeY = !toolbarAbove && activeRect.Y - mon.Top >= 28
            ? activeRect.Y - 26
            : activeRect.Y + 6;
        var clamped = ToolbarPlacementHelper.ClampRectToMonitor(activeRect.X, badgeY, badgeW, badgeH, mon, margin: 6.0);
        Canvas.SetLeft(SizeBadge, clamped.X);
        Canvas.SetTop(SizeBadge, clamped.Y);
    }

    private void PositionHandles(Rect r)
    {
        SetHandle(HandleNW, r.Left, r.Top);
        SetHandle(HandleN, r.Left + r.Width / 2, r.Top);
        SetHandle(HandleNE, r.Right, r.Top);
        SetHandle(HandleE, r.Right, r.Top + r.Height / 2);
        SetHandle(HandleSE, r.Right, r.Bottom);
        SetHandle(HandleS, r.Left + r.Width / 2, r.Bottom);
        SetHandle(HandleSW, r.Left, r.Bottom);
        SetHandle(HandleW, r.Left, r.Top + r.Height / 2);
    }

    private static void SetHandle(FrameworkElement handle, double cx, double cy)
    {
        Canvas.SetLeft(handle, cx - 4);
        Canvas.SetTop(handle, cy - 4);
    }

    private bool PositionToolbar(Rect r)
    {
        _isPositioningToolbar = true;
        try
        {
            double oldScale = EditorToolbar.ToolbarScale;

            var unscaledSize = EditorToolbar.MeasureUnscaledSize();
            var placement = ToolbarPlacementHelper.ComputePlacement(
                r,
                _monitorRectsDip,
                _canvasW,
                _canvasH,
                unscaledSize);

            EditorToolbar.SetScale(placement.Scale);

            double x = placement.X;
            double y = placement.Y;
            bool scaleUnchanged = Math.Abs(oldScale - placement.Scale) <= 0.001;
            if (scaleUnchanged && EditorToolbar.ActualWidth > 0 && EditorToolbar.ActualHeight > 0)
            {
                var clamped = ToolbarPlacementHelper.ClampRectToMonitor(
                    x,
                    y,
                    EditorToolbar.ActualWidth,
                    EditorToolbar.ActualHeight,
                    placement.MonitorBounds);
                x = clamped.X;
                y = clamped.Y;
            }

            Canvas.SetLeft(EditorToolbar, Math.Round(x));
            Canvas.SetTop(EditorToolbar, Math.Round(y));
            return placement.PlacedAboveSelection;
        }
        finally
        {
            _isPositioningToolbar = false;
        }
    }

    private void OnToolbarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isPositioningToolbar || _state != OverlayState.Editing || _selectionDip.IsEmpty)
            return;

        if (!_toolbarUserMoved)
        {
            bool placedAbove = PositionToolbar(_selectionDip);
            PositionSizeBadge(_selectionDip, placedAbove);
        }
        else
        {
            ClampUserMovedToolbar();
        }
    }

    private void OnToolbarDragRequested(MouseButtonEventArgs e)
    {
        if (_state != OverlayState.Editing)
            return;

        e.Handled = true;
        EditorToolbar.CloseStampPicker();
        _toolbarDragging = true;
        _toolbarUserMoved = true;
        _toolbarDragStartCanvas = e.GetPosition(RootCanvas);

        double curLeft = Canvas.GetLeft(EditorToolbar);
        double curTop = Canvas.GetTop(EditorToolbar);
        if (double.IsNaN(curLeft)) curLeft = 0;
        if (double.IsNaN(curTop)) curTop = 0;
        _toolbarDragStartOrigin = new System.Windows.Point(curLeft, curTop);
        RootCanvas.CaptureMouse();
    }

    private void ApplyToolbarDrag(System.Windows.Point canvasPos)
    {
        var delta = canvasPos - _toolbarDragStartCanvas;
        double nx = _toolbarDragStartOrigin.X + delta.X;
        double ny = _toolbarDragStartOrigin.Y + delta.Y;

        var mon = ToolbarPlacementHelper.FindMonitorForPoint(canvasPos, _monitorRectsDip, _canvasW, _canvasH);
        double tw = EditorToolbar.ActualWidth > 0 ? EditorToolbar.ActualWidth : 624;
        double th = EditorToolbar.ActualHeight > 0 ? EditorToolbar.ActualHeight : 82;

        var clamped = ToolbarPlacementHelper.ClampRectToMonitor(nx, ny, tw, th, mon);
        Canvas.SetLeft(EditorToolbar, Math.Round(clamped.X));
        Canvas.SetTop(EditorToolbar, Math.Round(clamped.Y));
    }

    private bool ClampUserMovedToolbar()
    {
        double curLeft = Canvas.GetLeft(EditorToolbar);
        double curTop = Canvas.GetTop(EditorToolbar);
        if (double.IsNaN(curLeft)) curLeft = 0;
        if (double.IsNaN(curTop)) curTop = 0;

        double tw = EditorToolbar.ActualWidth > 0 ? EditorToolbar.ActualWidth : 624;
        double th = EditorToolbar.ActualHeight > 0 ? EditorToolbar.ActualHeight : 82;
        var center = new System.Windows.Point(curLeft + tw / 2.0, curTop + th / 2.0);
        var mon = ToolbarPlacementHelper.FindMonitorForPoint(center, _monitorRectsDip, _canvasW, _canvasH);

        var clamped = ToolbarPlacementHelper.ClampRectToMonitor(curLeft, curTop, tw, th, mon);
        Canvas.SetLeft(EditorToolbar, Math.Round(clamped.X));
        Canvas.SetTop(EditorToolbar, Math.Round(clamped.Y));
        return false;
    }

    private DragMode HitTestSelectionFrame(System.Windows.Point p)
    {
        const double hr = 8.0;
        var r = _selectionDip;

        if ((p - new System.Windows.Point(r.Left, r.Top)).Length <= hr) return DragMode.ResizeNW;
        if ((p - new System.Windows.Point(r.Right, r.Top)).Length <= hr) return DragMode.ResizeNE;
        if ((p - new System.Windows.Point(r.Right, r.Bottom)).Length <= hr) return DragMode.ResizeSE;
        if ((p - new System.Windows.Point(r.Left, r.Bottom)).Length <= hr) return DragMode.ResizeSW;
        if ((p - new System.Windows.Point(r.Left + r.Width / 2, r.Top)).Length <= hr) return DragMode.ResizeN;
        if ((p - new System.Windows.Point(r.Right, r.Top + r.Height / 2)).Length <= hr) return DragMode.ResizeE;
        if ((p - new System.Windows.Point(r.Left + r.Width / 2, r.Bottom)).Length <= hr) return DragMode.ResizeS;
        if ((p - new System.Windows.Point(r.Left, r.Top + r.Height / 2)).Length <= hr) return DragMode.ResizeW;

        var outer = r;
        outer.Inflate(6, 6);
        var inner = r;
        if (inner.Width > 12 && inner.Height > 12) inner.Inflate(-6, -6);
        else inner = Rect.Empty;

        if (outer.Contains(p) && (inner.IsEmpty || !inner.Contains(p)))
            return DragMode.MoveSelection;

        return DragMode.None;
    }

    internal void ApplySelectionDrag(System.Windows.Point pos)
    {
        var d = pos - _dragStartDip;
        var r = _dragStartSelectionDip;
        const double minSize = 16.0;

        if (_dragMode == DragMode.MoveSelection)
        {
            double nx = Math.Clamp(r.X + d.X, 0, Math.Max(0, _canvasW - r.Width));
            double ny = Math.Clamp(r.Y + d.Y, 0, Math.Max(0, _canvasH - r.Height));
            _selectionDip = new Rect(nx, ny, r.Width, r.Height);
            return;
        }

        double left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
        double maxLeft = Math.Clamp(right - minSize, 0.0, right);
        double maxTop = Math.Clamp(bottom - minSize, 0.0, bottom);
        double minRight = Math.Clamp(left + minSize, left, Math.Max(left, _canvasW));
        double minBottom = Math.Clamp(top + minSize, top, Math.Max(top, _canvasH));
        double maxRight = Math.Max(minRight, _canvasW);
        double maxBottom = Math.Max(minBottom, _canvasH);

        switch (_dragMode)
        {
            case DragMode.ResizeNW:
                left = Math.Clamp(r.Left + d.X, 0, maxLeft);
                top = Math.Clamp(r.Top + d.Y, 0, maxTop);
                break;
            case DragMode.ResizeN:
                top = Math.Clamp(r.Top + d.Y, 0, maxTop);
                break;
            case DragMode.ResizeNE:
                right = Math.Clamp(r.Right + d.X, minRight, maxRight);
                top = Math.Clamp(r.Top + d.Y, 0, maxTop);
                break;
            case DragMode.ResizeE:
                right = Math.Clamp(r.Right + d.X, minRight, maxRight);
                break;
            case DragMode.ResizeSE:
                right = Math.Clamp(r.Right + d.X, minRight, maxRight);
                bottom = Math.Clamp(r.Bottom + d.Y, minBottom, maxBottom);
                break;
            case DragMode.ResizeS:
                bottom = Math.Clamp(r.Bottom + d.Y, minBottom, maxBottom);
                break;
            case DragMode.ResizeSW:
                left = Math.Clamp(r.Left + d.X, 0, maxLeft);
                bottom = Math.Clamp(r.Bottom + d.Y, minBottom, maxBottom);
                break;
            case DragMode.ResizeW:
                left = Math.Clamp(r.Left + d.X, 0, maxLeft);
                break;
        }

        _selectionDip = new Rect(left, top, right - left, bottom - top);
    }

    private void UpdateCursorAtPoint(System.Windows.Point p)
    {
        var handle = AnnotationLayer.HitTestSelectionHandle(p);
        if (handle != SelectionHandle.None)
        {
            Cursor = handle switch
            {
                SelectionHandle.ResizeNW or SelectionHandle.ResizeSE => System.Windows.Input.Cursors.SizeNWSE,
                SelectionHandle.ResizeNE or SelectionHandle.ResizeSW => System.Windows.Input.Cursors.SizeNESW,
                SelectionHandle.Rotate => System.Windows.Input.Cursors.Hand,
                _ => System.Windows.Input.Cursors.Arrow
            };
            return;
        }

        var hit = HitTestSelectionFrame(p);
        Cursor = hit switch
        {
            DragMode.ResizeNW or DragMode.ResizeSE => System.Windows.Input.Cursors.SizeNWSE,
            DragMode.ResizeNE or DragMode.ResizeSW => System.Windows.Input.Cursors.SizeNESW,
            DragMode.ResizeN or DragMode.ResizeS => System.Windows.Input.Cursors.SizeNS,
            DragMode.ResizeE or DragMode.ResizeW => System.Windows.Input.Cursors.SizeWE,
            DragMode.MoveSelection => System.Windows.Input.Cursors.SizeAll,
            _ => _selectionDip.Contains(p) ? GetToolCursor() : System.Windows.Input.Cursors.Arrow
        };
    }

    private void UpdateCursorForState()
    {
        if (_state != OverlayState.Editing)
        {
            Cursor = System.Windows.Input.Cursors.Cross;
            return;
        }
        Cursor = GetToolCursor();
    }

    private System.Windows.Input.Cursor GetToolCursor() => AnnotationLayer.ActiveTool switch
    {
        AnnotationTool.Select => System.Windows.Input.Cursors.Arrow,
        AnnotationTool.Text => System.Windows.Input.Cursors.IBeam,
        _ => System.Windows.Input.Cursors.Cross
    };

    private bool IsOverToolbar(object? originalSource)
    {
        if (originalSource is not DependencyObject d) return false;
        while (d is not null)
        {
            if (ReferenceEquals(d, EditorToolbar)) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void CopyAndClose()
    {
        if (_selectionDip.IsEmpty || _selectionDip.Width < 1 || _selectionDip.Height < 1)
            return;

        var bmp = AnnotationLayer.RenderCompositeToBitmap(_screen, _selectionDip, _dpiX, _dpiY);
        if (!ClipboardHelper.TrySetImage(bmp))
            return;
        _saveSettings(_settings);
        Close();
    }

    private void SaveToFileAndClose()
    {
        if (_selectionDip.IsEmpty || _selectionDip.Width < 1 || _selectionDip.Height < 1)
            return;

        var bmp = AnnotationLayer.RenderCompositeToBitmap(_screen, _selectionDip, _dpiX, _dpiY);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg",
            FileName = $"Screenshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
            DefaultExt = ".png"
        };

        // Temporarily drop Topmost so SaveFileDialog stays above overlay cleanly.
        Topmost = false;
        bool? ok = dlg.ShowDialog(this);
        Topmost = true;

        if (ok == true)
        {
            try
            {
                BitmapEncoder encoder = Path.GetExtension(dlg.FileName).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    ? new JpegBitmapEncoder { QualityLevel = 95 }
                    : new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(dlg.FileName);
                encoder.Save(fs);
                _saveSettings(_settings);
                Close();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to save screenshot to '{dlg.FileName}'.", ex);
                Topmost = false;
                System.Windows.MessageBox.Show(
                    this,
                    LocalizationService.Format("Save_ErrorMessage", ex.Message),
                    LocalizationService.Get("Save_ErrorTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Topmost = true;
            }
        }
    }

    internal Int32Rect GetSelectionPhysicalBounds()
    {
        var crop = CoordinateMapper.DipSelectionToImageRect(
            _selectionDip,
            _screen.PixelWidth,
            _screen.PixelHeight,
            _dpiX,
            _dpiY);
        return new Int32Rect(
            _screen.VirtualBounds.X + crop.X,
            _screen.VirtualBounds.Y + crop.Y,
            crop.Width,
            crop.Height);
    }

    private void PinAndClose()
    {
        if (_selectionDip.IsEmpty || _selectionDip.Width < 1 || _selectionDip.Height < 1)
            return;

        var bmp = AnnotationLayer.RenderCompositeToBitmap(_screen, _selectionDip, _dpiX, _dpiY);
        var physBounds = GetSelectionPhysicalBounds();
        var pin = new PinWindow(bmp, physBounds.X, physBounds.Y);
        PinCreated?.Invoke(pin);
        pin.Show();
        _saveSettings(_settings);
        Close();
    }

    private void TranslateAndClose()
    {
        if (_selectionDip.IsEmpty || _selectionDip.Width < 4 || _selectionDip.Height < 4)
            return;

        var (cropBmp, pixels) = AnnotationLayer.RenderForTranslation(_screen, _selectionDip, _dpiX, _dpiY);
        var cropPos = GetSelectionPhysicalBounds();
        var selectionBoundsPx = new Int32Rect(cropPos.X, cropPos.Y, cropBmp.PixelWidth, cropBmp.PixelHeight);

        var win = new TranslationWindow(
            cropBmp,
            pixels,
            cropBmp.PixelWidth,
            cropBmp.PixelHeight,
            selectionBoundsPx,
            _settings,
            _saveSettings);

        TranslationCreated?.Invoke(win);
        win.Show();
        _saveSettings(_settings);
        Close();
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_state == OverlayState.Editing)
            AnnotationLayer.HandleMouseWheel(e.Delta, adjustFontIfText: false);
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) =>
        HandleKeyDown(e, Keyboard.Modifiers);

    internal void HandleKeyDown(System.Windows.Input.KeyEventArgs e, ModifierKeys modifiers)
    {
        if (AnnotationLayer.IsEditingText)
            return;

        bool ctrl = (modifiers & ModifierKeys.Control) != 0;

        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        if (_state == OverlayState.Hovering && e.Key == Key.C && !ctrl)
        {
            if (ClipboardHelper.TrySetText(_currentHex))
            {
                HintBanner.Child = new TextBlock
                {
                    Text = LocalizationService.Format("Capture_ColorCopied", _currentHex),
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58)),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold
                };
            }
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.A)
        {
            _selectionDip = new Rect(0, 0, _canvasW, _canvasH);
            EnterEditingState();
            e.Handled = true;
            return;
        }

        if (_state != OverlayState.Editing) return;

        if (e.Key == Key.Enter || (ctrl && e.Key == Key.C))
        {
            CopyAndClose();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.S)
        {
            SaveToFileAndClose();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.P)
        {
            PinAndClose();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.T)
        {
            TranslateAndClose();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Z)
        {
            AnnotationLayer.Undo();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Y)
        {
            AnnotationLayer.Redo();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete || e.Key == Key.Back)
        {
            AnnotationLayer.DeleteSelected();
            e.Handled = true;
            return;
        }

        if (AnnotationLayer.ActiveTool == AnnotationTool.Stamp || AnnotationLayer.SelectedAnnotation is not null)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (_settings.RotateHotkey.MatchesKeyEvent(key, modifiers, out bool reverse))
            {
                AnnotationLayer.RotateActiveOrSelected(reverse ? -45.0 : 45.0);
                e.Handled = true;
                return;
            }
        }

        if (!ctrl)
        {
            if (e.Key == Key.S)
            {
                EditorToolbar.OpenStampPicker();
                e.Handled = true;
                return;
            }

            AnnotationTool? shortcut = e.Key switch
            {
                Key.V => AnnotationTool.Select,
                Key.P => AnnotationTool.Pencil,
                Key.H => AnnotationTool.Highlighter,
                Key.L => AnnotationTool.Line,
                Key.A => AnnotationTool.Arrow,
                Key.R => AnnotationTool.Rectangle,
                Key.E => AnnotationTool.Ellipse,
                Key.T => AnnotationTool.Text,
                Key.K => AnnotationTool.TextCallout,
                Key.N => AnnotationTool.NumberBadge,
                Key.B => AnnotationTool.Blur,
                _ => null
            };
            if (shortcut is { } tool)
            {
                EditorToolbar.SelectTool(tool);
                e.Handled = true;
            }
        }
    }

    private static System.Windows.Media.Color ParseHexColor(string hex, System.Windows.Media.Color fallback)
    {
        try
        {
            if (System.Windows.Media.ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color c)
                return c;
        }
        catch
        {
            // Use fallback color.
        }
        return fallback;
    }
}
