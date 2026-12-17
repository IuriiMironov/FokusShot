using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FokusShot.Annotations;
using FokusShot.Core;

namespace FokusShot.Overlays;

public partial class LiveDrawOverlay : Window
{
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _saveSettings;
    private readonly LiveDrawToolbarWindow _toolbarWindow;
    private readonly Int32Rect? _virtualBoundsOverride;
    private Int32Rect _virtualBounds;
    private IntPtr _hwnd;
    private bool _clickThrough;
    private bool _clickThroughRegistered;
    private bool _laserDragging;
    private bool _annotationDragging;
    private bool _isReleasingRootCapture;
    private bool _isClosing;
    private System.Windows.Media.Color _drawColor;
    private System.Windows.Media.Color _laserColor;

    public bool IsClickThrough => _clickThrough;

    public LiveDrawOverlay(
        AppSettings settings,
        Action<AppSettings> saveSettings,
        Int32Rect? virtualBoundsOverride = null)
    {
        InitializeComponent();
        _settings = settings;
        _saveSettings = saveSettings;
        _virtualBoundsOverride = virtualBoundsOverride;
        _virtualBounds = virtualBoundsOverride ?? CoordinateMapper.GetVirtualScreenBounds();
        _toolbarWindow = new LiveDrawToolbarWindow();

        WireToolbar();
        ApplyInitialSettings();
        _toolbarWindow.Closed += (_, _) =>
        {
            if (!_isClosing && IsLoaded)
                Close();
        };
        Closed += (_, _) =>
        {
            _isClosing = true;
            LaserLayer.Clear();
            if (_toolbarWindow.IsLoaded)
                _toolbarWindow.Close();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        if (_virtualBoundsOverride is null)
            _virtualBounds = CoordinateMapper.GetVirtualScreenBounds();

        NativeMethods.DisableDwmTransitions(_hwnd);
        NativeMethods.DisableWindowRounding(_hwnd);
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            _virtualBounds.X,
            _virtualBounds.Y,
            _virtualBounds.Width,
            _virtualBounds.Height,
            NativeMethods.SWP_SHOWWINDOW);

        ApplyDpiAndLayout(VisualTreeHelper.GetDpi(this));

        _toolbarWindow.Show();
        UpdateCursor();
        Activate();
        Focus();
    }

    internal void ApplyDpiAndLayout(DpiScale dpi)
    {
        double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        double wDip = _virtualBounds.Width / dpiX;
        double hDip = _virtualBounds.Height / dpiY;

        RootGrid.Width = wDip;
        RootGrid.Height = hDip;

        AnnotationLayer.Width = wDip;
        AnnotationLayer.Height = hDip;
        AnnotationLayer.DpiScaleX = dpiX;
        AnnotationLayer.DpiScaleY = dpiY;

        LaserLayer.Width = wDip;
        LaserLayer.Height = hDip;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        if (_virtualBoundsOverride is null)
            _virtualBounds = CoordinateMapper.GetVirtualScreenBounds();

        var hwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                _virtualBounds.X,
                _virtualBounds.Y,
                _virtualBounds.Width,
                _virtualBounds.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
        }

        ApplyDpiAndLayout(newDpi);
    }

    internal void RefreshSettings(bool clickThroughRegistered)
    {
        _clickThroughRegistered = clickThroughRegistered;
        var toolbar = _toolbarWindow.FloatingToolbar;
        toolbar.SetRotateHotkeyLabel(_settings.RotateHotkey.FormatDisplay());
        toolbar.SetClickThroughHotkeyLabel(clickThroughRegistered
            ? _settings.ClickThroughHotkey.FormatDisplay()
            : LocalizationService.Get("LiveDraw_ButtonOnly"));
        toolbar.ConfigureStampState(AnnotationLayer.ActiveStampId, AnnotationLayer.ActiveStampBackdrop,
            AnnotationLayer.ActiveStampRotation, _settings.RecentStampIds, _settings.StampCategoryOrder);
        _laserColor = ParseHex(_settings.LastLaserColorHex, _laserColor);
        LaserLayer.LaserColor = _laserColor;
        if (toolbar.SelectedTool == AnnotationTool.LaserPointer)
            toolbar.SelectColor(_laserColor, raiseEvent: false);

        if (!clickThroughRegistered || _clickThrough)
            ShowClickThroughHint();
        else
            _toolbarWindow.HideStatusToast();
    }

    private void ShowClickThroughHint()
    {
        string key = _clickThroughRegistered ? "LiveDraw_ClickThroughToast" : "LiveDraw_ClickThroughUnavailable";
        _toolbarWindow.ShowStatusToast(LocalizationService.Format(key, _settings.ClickThroughHotkey.FormatDisplay()), sticky: true);
    }

    public void ToggleClickThrough() => SetClickThrough(!_clickThrough);

    public void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        _toolbarWindow.FloatingToolbar.SetClickThroughState(enabled);

        if (_hwnd != IntPtr.Zero)
        {
            long style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if (enabled)
                style |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED;
            else
                style &= ~NativeMethods.WS_EX_TRANSPARENT;

            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
        }

        if (enabled)
        {
            _laserDragging = false;
            _annotationDragging = false;
            ReleaseRootCapture();
            AnnotationLayer.CancelActiveInteraction();
            AnnotationLayer.CommitTextEdit();
            LaserLayer.EndStroke();
            var transparent = System.Windows.Media.Brushes.Transparent;
            Background = transparent;
            RootGrid.Background = transparent;
            ShowClickThroughHint();
        }
        else
        {
            var hitBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0));
            hitBrush.Freeze();
            Background = hitBrush;
            RootGrid.Background = hitBrush;
            _toolbarWindow.HideStatusToast();
            ReturnFocusToOverlay();
        }
    }

    private void ReturnFocusToOverlay()
    {
        if (_isClosing || _clickThrough || !IsLoaded)
            return;

        if (AnnotationLayer.IsEditingText)
        {
            AnnotationLayer.FocusTextEditorIfActive();
            return;
        }

        Activate();
        Focus();
    }

    private void WireToolbar()
    {
        var tb = _toolbarWindow.FloatingToolbar;
        tb.SetClickThroughHotkeyLabel(_settings.ClickThroughHotkey.FormatDisplay());
        tb.SetRotateHotkeyLabel(_settings.RotateHotkey.FormatDisplay());

        _toolbarWindow.ToolbarKeyDown += e => HandleKeyDown(e, Keyboard.Modifiers);
        _toolbarWindow.FocusReturnRequested += ReturnFocusToOverlay;

        tb.ToolChanged += tool =>
        {
            AnnotationLayer.CommitTextEdit();
            AnnotationLayer.ActiveTool = tool;
            _settings.LastLiveDrawTool = tool;
            if (tool != AnnotationTool.Stamp)
                AnnotationLayer.UpdateHoverPosition(null);
            tb.SelectColor(tool == AnnotationTool.LaserPointer ? _laserColor : _drawColor, raiseEvent: false);
            if (_clickThrough) SetClickThrough(false);
            UpdateCursor();
            ReturnFocusToOverlay();
        };

        tb.StampSelected += stampId =>
        {
            AnnotationLayer.ActiveStampId = stampId;
            _settings.RecordRecentStamp(stampId);
            tb.ConfigureStampState(stampId, AnnotationLayer.ActiveStampBackdrop, AnnotationLayer.ActiveStampRotation, _settings.RecentStampIds, _settings.StampCategoryOrder);
            AnnotationLayer.InvalidateVisual();
            ReturnFocusToOverlay();
        };

        tb.StampBackdropChanged += useBackdrop =>
        {
            AnnotationLayer.ActiveStampBackdrop = useBackdrop;
            _settings.StampUseBackdrop = useBackdrop;
            AnnotationLayer.InvalidateVisual();
            ReturnFocusToOverlay();
        };

        tb.StampRotateRequested += () =>
        {
            AnnotationLayer.RotateActiveOrSelected(45.0);
            ReturnFocusToOverlay();
        };

        AnnotationLayer.StampRotationChanged += angle =>
        {
            tb.UpdateStampRotation(angle);
        };

        tb.ColorChanged += color =>
        {
            if (tb.SelectedTool == AnnotationTool.LaserPointer)
            {
                _laserColor = color;
                LaserLayer.LaserColor = color;
                _settings.LastLaserColorHex = ColorSpaceHelper.FormatArgbHex(color);
            }
            else
            {
                _drawColor = color;
                AnnotationLayer.SetActiveColor(color);
                _settings.LastColorHex = ColorSpaceHelper.FormatArgbHex(color);
            }
            ReturnFocusToOverlay();
        };

        tb.RecentCustomColorsProvider = () => _settings.RecentCustomColors;
        tb.CustomColorPicked += color =>
            _settings.RecordRecentCustomColor(ColorSpaceHelper.FormatArgbHex(color));

        tb.ThicknessChanged += t =>
        {
            AnnotationLayer.SetActiveThickness(t);
            LaserLayer.LaserThickness = AnnotationLayer.ActiveThickness;
            _settings.LastThickness = AnnotationLayer.ActiveThickness;
            _settings.LastFontSize = AnnotationLayer.ActiveFontSize;
            ReturnFocusToOverlay();
        };

        tb.UndoRequested += () =>
        {
            AnnotationLayer.Undo();
            ReturnFocusToOverlay();
        };
        tb.RedoRequested += () =>
        {
            AnnotationLayer.Redo();
            ReturnFocusToOverlay();
        };
        tb.ClearRequested += () =>
        {
            AnnotationLayer.ClearAll();
            LaserLayer.Clear();
            ReturnFocusToOverlay();
        };
        tb.ResetBadgeRequested += () =>
        {
            AnnotationLayer.History.ResetBadgeCounter();
            ReturnFocusToOverlay();
        };
        tb.ClickThroughToggled += SetClickThrough;
        tb.LiveSnapshotRequested += CaptureLiveScreenSnapshot;
        tb.CancelRequested += CloseAndSave;

        AnnotationLayer.AnnotationsChanged += () =>
        {
            tb.UpdateHistoryState(
                AnnotationLayer.History.CanUndo,
                AnnotationLayer.History.CanRedo,
                AnnotationLayer.History.NextBadgeNumber);
        };

        AnnotationLayer.ThicknessOrFontChanged += () =>
        {
            tb.SelectThickness(AnnotationLayer.ActiveThickness, raiseEvent: false);
            LaserLayer.LaserThickness = AnnotationLayer.ActiveThickness;
            _settings.LastThickness = AnnotationLayer.ActiveThickness;
            _settings.LastFontSize = AnnotationLayer.ActiveFontSize;
        };
    }

    private void ApplyInitialSettings()
    {
        var initialTool = _settings.LiveDrawRememberLastTool
            ? _settings.LastLiveDrawTool
            : _settings.LiveDrawDefaultTool;

        if (initialTool == AnnotationTool.Blur)
            initialTool = AnnotationTool.LaserPointer;

        _drawColor = ParseHex(_settings.LastColorHex, System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30));
        _laserColor = ParseHex(_settings.LastLaserColorHex, System.Windows.Media.Color.FromRgb(0xFF, 0x20, 0x20));
        double thickness = _settings.RememberLastStyle ? _settings.LastThickness : 3.5;

        AnnotationLayer.ActiveTool = initialTool;
        AnnotationLayer.SetActiveColor(_drawColor);
        AnnotationLayer.SetActiveThickness(thickness);
        AnnotationLayer.ActiveStampId = _settings.LastStampId;
        AnnotationLayer.ActiveStampBackdrop = _settings.StampUseBackdrop;
        LaserLayer.LaserColor = _laserColor;
        LaserLayer.LaserThickness = AnnotationLayer.ActiveThickness;

        var tb = _toolbarWindow.FloatingToolbar;
        tb.SelectTool(initialTool, raiseEvent: false);
        tb.SelectColor(initialTool == AnnotationTool.LaserPointer ? _laserColor : _drawColor, raiseEvent: false);
        tb.SelectThickness(thickness, raiseEvent: false);
        tb.ConfigureStampState(_settings.LastStampId, _settings.StampUseBackdrop, AnnotationLayer.ActiveStampRotation, _settings.RecentStampIds, _settings.StampCategoryOrder);
        tb.UpdateHistoryState(false, false, 1);
    }

    internal void PrepareForLiveSnapshot()
    {
        _laserDragging = false;
        _annotationDragging = false;
        ReleaseRootCapture();

        AnnotationLayer.CancelActiveInteraction();
        AnnotationLayer.CommitTextEdit();
        AnnotationLayer.SetSelection(null);
        AnnotationLayer.UpdateHoverPosition(null);
        _toolbarWindow.FloatingToolbar.CloseStampPicker();
    }

    private void CaptureLiveScreenSnapshot()
    {
        PrepareForLiveSnapshot();
        AnnotationLayer.InvalidateVisual();
        UpdateLayout();

        _toolbarWindow.Hide();
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        Thread.Sleep(50);

        try
        {
            var captured = ScreenCaptureService.CaptureVirtualDesktop();
            bool copied = ClipboardHelper.TrySetImage(captured.Image);
            _toolbarWindow.Show();
            if (copied)
                _toolbarWindow.ShowStatusToast(LocalizationService.Get("LiveDraw_SnapshotCopied"));
        }
        catch (Exception ex)
        {
            AppLogger.Error("LiveDraw snapshot failed.", ex);
            _toolbarWindow.Show();
        }
        finally
        {
            ReturnFocusToOverlay();
        }
    }

    private void RootGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_clickThrough || AnnotationLayer.IsElementInsideTextEditor(e.OriginalSource))
            return;

        var pos = e.GetPosition(RootGrid);

        if (_toolbarWindow.FloatingToolbar.SelectedTool == AnnotationTool.LaserPointer)
        {
            _laserDragging = true;
            RootGrid.CaptureMouse();
            LaserLayer.StartStroke(pos);
            return;
        }

        if (AnnotationLayer.HandleMouseDown(pos, e) && !AnnotationLayer.IsEditingText)
        {
            _annotationDragging = true;
            RootGrid.CaptureMouse();
        }
    }

    private void RootGrid_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_clickThrough) return;
        var pos = e.GetPosition(RootGrid);

        if (_laserDragging)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                CancelActiveMouseDrag();
                return;
            }
            LaserLayer.AddPoint(pos);
            return;
        }

        if (_annotationDragging)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                CancelActiveMouseDrag();
                return;
            }
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            AnnotationLayer.HandleMouseMove(pos, shift);
            return;
        }

        AnnotationLayer.UpdateHoverPosition(pos);
        var handle = AnnotationLayer.HitTestSelectionHandle(pos);
        if (handle != SelectionHandle.None)
        {
            Cursor = handle switch
            {
                SelectionHandle.ResizeNW or SelectionHandle.ResizeSE => System.Windows.Input.Cursors.SizeNWSE,
                SelectionHandle.ResizeNE or SelectionHandle.ResizeSW => System.Windows.Input.Cursors.SizeNESW,
                SelectionHandle.Rotate => System.Windows.Input.Cursors.Hand,
                _ => System.Windows.Input.Cursors.Arrow
            };
        }
        else
        {
            UpdateCursor();
        }
    }

    private void RootGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(RootGrid);

        if (_laserDragging)
        {
            _laserDragging = false;
            ReleaseRootCapture();
            LaserLayer.EndStroke();
            return;
        }

        if (_annotationDragging)
        {
            _annotationDragging = false;
            ReleaseRootCapture();
            AnnotationLayer.HandleMouseUp(pos);
        }
    }

    private void RootGrid_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // LostMouseCapture bubbles: ignore capture changes of child elements (e.g. the text
        // editor drag handle inside AnnotationLayer) and our own intentional releases.
        if (_isReleasingRootCapture || !ReferenceEquals(e.OriginalSource, RootGrid))
            return;

        CancelActiveMouseDrag();
    }

    /// <summary>
    /// Releases the RootGrid mouse capture without treating it as an interrupted drag.
    /// </summary>
    private void ReleaseRootCapture()
    {
        if (!RootGrid.IsMouseCaptured)
            return;

        _isReleasingRootCapture = true;
        try
        {
            RootGrid.ReleaseMouseCapture();
        }
        finally
        {
            _isReleasingRootCapture = false;
        }
    }

    private void CancelActiveMouseDrag()
    {
        ReleaseRootCapture();

        if (_laserDragging)
        {
            _laserDragging = false;
            LaserLayer.EndStroke();
        }

        if (_annotationDragging)
        {
            _annotationDragging = false;
            AnnotationLayer.CancelActiveInteraction();
        }
    }

    private void RootGrid_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (AnnotationLayer.IsEditingText)
            AnnotationLayer.CancelTextEdit();
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        AnnotationLayer.HandleMouseWheel(e.Delta, adjustFontIfText: false);
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) =>
        HandleKeyDown(e, Keyboard.Modifiers);

    internal void HandleKeyDown(System.Windows.Input.KeyEventArgs e, ModifierKeys modifiers)
    {
        if (AnnotationLayer.IsEditingText) return;

        bool ctrl = (modifiers & ModifierKeys.Control) != 0;

        if (e.Key == Key.Escape)
        {
            CloseAndSave();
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
                _toolbarWindow.FloatingToolbar.OpenStampPicker();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.C)
            {
                AnnotationLayer.ClearAll();
                LaserLayer.Clear();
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
                _ => null
            };
            if (shortcut is { } tool)
            {
                _toolbarWindow.FloatingToolbar.SelectTool(tool);
                e.Handled = true;
            }
        }
    }

    private void UpdateCursor()
    {
        Cursor = _toolbarWindow.FloatingToolbar.SelectedTool switch
        {
            AnnotationTool.Select => System.Windows.Input.Cursors.Arrow,
            AnnotationTool.Text => System.Windows.Input.Cursors.IBeam,
            _ => System.Windows.Input.Cursors.Cross
        };
    }

    private void CloseAndSave()
    {
        _saveSettings(_settings);
        Close();
    }

    private static System.Windows.Media.Color ParseHex(string hex, System.Windows.Media.Color fallback)
    {
        try
        {
            if (System.Windows.Media.ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color c)
                return c;
        }
        catch
        {
            // Ignore malformed hex.
        }
        return fallback;
    }
}
