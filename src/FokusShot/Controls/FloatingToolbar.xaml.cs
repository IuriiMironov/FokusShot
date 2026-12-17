using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FokusShot.Annotations;
using FokusShot.Annotations.Stamps;
using FokusShot.Core;

namespace FokusShot.Controls;

public enum ToolbarMode
{
    Capture,
    LiveDraw
}

public partial class FloatingToolbar : System.Windows.Controls.UserControl
{
    private static readonly System.Windows.Media.Color[] QuickColors =
    {
        System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30),
        System.Windows.Media.Color.FromRgb(0xFF, 0x95, 0x00),
        System.Windows.Media.Color.FromRgb(0xFF, 0xCC, 0x00),
        System.Windows.Media.Color.FromRgb(0x34, 0xC7, 0x59),
        System.Windows.Media.Color.FromRgb(0x00, 0xC7, 0xBE),
        System.Windows.Media.Color.FromRgb(0x00, 0x7A, 0xFF),
        System.Windows.Media.Color.FromRgb(0xAF, 0x52, 0xDE),
        System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF)
    };

    private static readonly double[] ThicknessPresets = { 2.0, 3.5, 6.0, 9.0 };

    private readonly List<ToggleButton> _toolButtons = new();
    private readonly List<(ToggleButton Button, System.Windows.Media.Color Color)> _colorButtons = new();
    private readonly List<(ToggleButton Button, double Thickness)> _thicknessButtons = new();

    private ToolbarMode _mode = ToolbarMode.Capture;
    private string _stampId = "status_check";
    private bool _stampBackdrop;
    private double _stampRotation;
    private IReadOnlyList<string> _recentStampIds = Array.Empty<string>();
    private IReadOnlyList<StampCategory> _stampCategoryOrder = AppSettings.DefaultStampCategoryOrder;
    private string _clickThroughHotkeyName = "F2";
    private DateTime _stampPopupClosedUtc = DateTime.MinValue;

    internal IReadOnlyList<(ToggleButton Button, double Thickness)> ThicknessButtons => _thicknessButtons;

    public AnnotationTool SelectedTool { get; private set; } = AnnotationTool.Arrow;
    public System.Windows.Media.Color SelectedColor { get; private set; } = QuickColors[0];
    public double SelectedThickness { get; private set; } = 3.5;
    public double ToolbarScale { get; private set; } = 1.0;

    public Func<IReadOnlyList<string>>? RecentCustomColorsProvider { get; set; }

    public event Action<AnnotationTool>? ToolChanged;
    public event Action<System.Windows.Media.Color>? ColorChanged;
    public event Action<System.Windows.Media.Color>? CustomColorPicked;
    public event Action<double>? ThicknessChanged;
    public event Action<string>? StampSelected;
    public event Action<bool>? StampBackdropChanged;
    public event Action? StampRotateRequested;
    public event Action? UndoRequested;
    public event Action? RedoRequested;
    public event Action? ClearRequested;
    public event Action? ResetBadgeRequested;
    public event Action? CopyRequested;
    public event Action? SaveRequested;
    public event Action? PinRequested;
    public event Action? TranslateRequested;
    public event Action<bool>? ClickThroughToggled;
    public event Action? LiveSnapshotRequested;
    public event Action? CancelRequested;
    public event Action<MouseButtonEventArgs>? DragRequested;
    public event Action? PopupClosed;

    public FloatingToolbar()
    {
        InitializeComponent();

        _toolButtons.AddRange(new[]
        {
            BtnLaser, BtnSelect, BtnPencil, BtnHighlighter, BtnLine,
            BtnArrow, BtnRectangle, BtnEllipse, BtnText, BtnTextCallout, BtnNumberBadge, BtnBlur, BtnStamp
        });

        BuildColorButtons();
        BuildThicknessButtons();

        StampPicker.StampPicked += id =>
        {
            _stampId = id;
            StampPopup.IsOpen = false;
            SelectTool(AnnotationTool.Stamp);
            StampSelected?.Invoke(id);
        };
        StampPicker.BackdropChanged += useBackdrop =>
        {
            _stampBackdrop = useBackdrop;
            StampBackdropChanged?.Invoke(useBackdrop);
        };
        StampPicker.RotateRequested += () => StampRotateRequested?.Invoke();

        DragGrip.MouseLeftButtonDown += (_, e) => DragRequested?.Invoke(e);
        StampPopup.Closed += (_, _) =>
        {
            _stampPopupClosedUtc = DateTime.UtcNow;
            PopupClosed?.Invoke();
        };
        SetClickThroughHotkeyLabel("F2");
        SetMode(ToolbarMode.Capture);
        SelectColor(QuickColors[0], raiseEvent: false);
        SelectThickness(3.5, raiseEvent: false);

        RegisterWeakLanguageChangedHandler(this);
    }

    private static void RegisterWeakLanguageChangedHandler(FloatingToolbar toolbar)
    {
        var weak = new WeakReference<FloatingToolbar>(toolbar);
        Action? handler = null;
        handler = () =>
        {
            if (weak.TryGetTarget(out var target))
                target.RefreshLocalizedTexts();
            else
                LocalizationService.LanguageChanged -= handler;
        };
        LocalizationService.LanguageChanged += handler;
    }

    public void SetMode(ToolbarMode mode)
    {
        _mode = mode;
        bool isLive = mode == ToolbarMode.LiveDraw;

        DragGrip.Visibility = Visibility.Visible;
        BtnLaser.Visibility = isLive ? Visibility.Visible : Visibility.Collapsed;
        BtnBlur.Visibility = isLive ? Visibility.Collapsed : Visibility.Visible;
        CaptureActionsPanel.Visibility = isLive ? Visibility.Collapsed : Visibility.Visible;
        LiveDrawActionsPanel.Visibility = isLive ? Visibility.Visible : Visibility.Collapsed;

        InvalidateMeasureUpToSelf(ToolsGroup);
        InvalidateMeasureUpToSelf(ActionsGroup);
    }

    public void SetScale(double scale)
    {
        double clampedScale = Math.Clamp(scale, 0.5, 1.0);
        if (Math.Abs(ToolbarScale - clampedScale) > 0.001)
        {
            ToolbarScale = clampedScale;
            ToolbarScaleTransform.ScaleX = clampedScale;
            ToolbarScaleTransform.ScaleY = clampedScale;
            InvalidateMeasureUpToSelf(RootBorder);
        }
    }

    private void InvalidateMeasureUpToSelf(DependencyObject? start)
    {
        var current = start;
        while (current is not null)
        {
            if (current is UIElement ui)
                ui.InvalidateMeasure();
            if (ReferenceEquals(current, this))
                break;
            current = VisualTreeHelper.GetParent(current);
        }
        InvalidateMeasure();
    }

    public System.Windows.Size MeasureUnscaledSize()
    {
        Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));

        if (RowsStackPanel.DesiredSize.Width > 0 && RowsStackPanel.DesiredSize.Height > 0)
            return new System.Windows.Size(RowsStackPanel.DesiredSize.Width + 16.0, RowsStackPanel.DesiredSize.Height + 12.0);

        return new System.Windows.Size(624.0, 82.0);
    }

    public void ApplyAdaptiveScale(double maxAvailableWidth, double maxAvailableHeight = double.PositiveInfinity)
    {
        var size = MeasureUnscaledSize();
        double scaleW = maxAvailableWidth < double.PositiveInfinity
            ? maxAvailableWidth / Math.Max(1.0, size.Width)
            : 1.0;
        double scaleH = maxAvailableHeight < double.PositiveInfinity
            ? maxAvailableHeight / Math.Max(1.0, size.Height)
            : 1.0;
        double scale = Math.Clamp(Math.Min(scaleW, scaleH), 0.5, 1.0);

        SetScale(scale);
    }

    public void SelectTool(AnnotationTool tool, bool raiseEvent = true)
    {
        if (_mode == ToolbarMode.LiveDraw && tool == AnnotationTool.Blur)
            tool = AnnotationTool.Pencil;
        if (_mode == ToolbarMode.Capture && tool == AnnotationTool.LaserPointer)
            tool = AnnotationTool.Arrow;

        SelectedTool = tool;
        string tag = tool.ToString();
        foreach (var btn in _toolButtons)
        {
            btn.IsChecked = string.Equals(btn.Tag as string, tag, StringComparison.Ordinal);
        }

        if (raiseEvent)
            ToolChanged?.Invoke(tool);
    }

    public void SelectColor(System.Windows.Media.Color color, bool raiseEvent = true)
    {
        SelectedColor = color;
        bool matchedPreset = false;
        foreach (var (btn, preset) in _colorButtons)
        {
            bool isMatch = preset.A == color.A && preset.R == color.R && preset.G == color.G && preset.B == color.B;
            btn.IsChecked = isMatch;
            if (isMatch)
                matchedPreset = true;
        }

        if (matchedPreset)
        {
            CustomColorRing.BorderBrush = System.Windows.Media.Brushes.Transparent;
            CustomColorCenterDot.Visibility = Visibility.Collapsed;
        }
        else
        {
            CustomColorRing.BorderBrush = System.Windows.Media.Brushes.White;
            var dotBrush = new SolidColorBrush(color);
            dotBrush.Freeze();
            CustomColorCenterDot.Fill = dotBrush;
            CustomColorCenterDot.Visibility = Visibility.Visible;
        }

        if (raiseEvent)
            ColorChanged?.Invoke(color);
    }

    public void SelectThickness(double thickness, bool raiseEvent = true)
    {
        SelectedThickness = thickness;
        double bestDiff = double.MaxValue;
        ToggleButton? bestBtn = null;

        foreach (var (btn, preset) in _thicknessButtons)
        {
            btn.IsChecked = false;
            double diff = Math.Abs(preset - thickness);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestBtn = btn;
            }
        }

        if (bestBtn is not null && bestDiff <= 1.2)
            bestBtn.IsChecked = true;

        if (raiseEvent)
            ThicknessChanged?.Invoke(thickness);
    }

    public void UpdateHistoryState(bool canUndo, bool canRedo, int nextBadgeNumber)
    {
        BtnUndo.IsEnabled = canUndo;
        BtnRedo.IsEnabled = canRedo;
        NextBadgeText.Text = nextBadgeNumber.ToString();
    }

    public void SetClickThroughState(bool enabled)
    {
        BtnClickThrough.IsChecked = enabled;
    }

    public void SetClickThroughHotkeyLabel(string hotkeyName)
    {
        _clickThroughHotkeyName = hotkeyName;
        BtnClickThrough.Content = LocalizationService.Format("Toolbar_ClickThroughLabel", hotkeyName);
        BtnClickThrough.ToolTip = LocalizationService.Format("Toolbar_ClickThroughTip", hotkeyName);
    }

    internal void RefreshLocalizedTexts()
    {
        foreach (var (btn, thickness) in _thicknessButtons)
        {
            btn.ToolTip = LocalizationService.Format("Toolbar_ThicknessTip", thickness);
        }

        SetClickThroughHotkeyLabel(_clickThroughHotkeyName);
        StampPicker.RefreshLocalizedTexts();
    }

    public void SetRotateHotkeyLabel(string hotkeyName)
    {
        StampPicker.SetRotateHotkeyLabel(hotkeyName);
    }

    public void ConfigureStampState(
        string stampId,
        bool useBackdrop,
        double rotationDegrees,
        IReadOnlyList<string> recentIds,
        IReadOnlyList<StampCategory>? categoryOrder = null)
    {
        _stampId = stampId;
        _stampBackdrop = useBackdrop;
        _stampRotation = rotationDegrees;
        _recentStampIds = recentIds;
        _stampCategoryOrder = categoryOrder ?? AppSettings.DefaultStampCategoryOrder;
        StampPicker.UpdateRotationLabel(rotationDegrees);
    }

    public void UpdateStampRotation(double rotationDegrees)
    {
        _stampRotation = rotationDegrees;
        StampPicker.UpdateRotationLabel(rotationDegrees);
    }

    public void OpenStampPicker()
    {
        SelectTool(AnnotationTool.Stamp);
        StampPicker.Configure(_stampId, _stampBackdrop, _stampRotation, _recentStampIds, SelectedColor, _stampCategoryOrder);
        StampPopup.IsOpen = true;
    }

    public void CloseStampPicker() => StampPopup.IsOpen = false;

    private void BuildColorButtons()
    {
        ColorPanel.Children.Clear();
        _colorButtons.Clear();

        foreach (var color in QuickColors)
        {
            var btn = new ToggleButton
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(1.5, 0, 1.5, 0),
                Focusable = false,
                Cursor = System.Windows.Input.Cursors.Hand,
                Template = CreateColorSwatchTemplate(color)
            };
            btn.Click += (_, _) => SelectColor(color);
            _colorButtons.Add((btn, color));
            ColorPanel.Children.Add(btn);
        }
    }

    private void BuildThicknessButtons()
    {
        ThicknessPanel.Children.Clear();
        _thicknessButtons.Clear();

        foreach (var t in ThicknessPresets)
        {
            double dotSize = 4.0 + t * 1.15;
            var btn = new ToggleButton
            {
                Width = 24,
                Height = 26,
                Margin = new Thickness(1, 0, 1, 0),
                Focusable = false,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = LocalizationService.Format("Toolbar_ThicknessTip", t),
                Template = CreateThicknessTemplate(dotSize)
            };
            btn.Click += (_, _) => SelectThickness(t);
            _thicknessButtons.Add((btn, t));
            ThicknessPanel.Children.Add(btn);
        }
    }

    private static ControlTemplate CreateColorSwatchTemplate(System.Windows.Media.Color color)
    {
        var template = new ControlTemplate(typeof(ToggleButton));
        var outer = new FrameworkElementFactory(typeof(Border));
        outer.Name = "Outer";
        outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        outer.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        outer.SetValue(Border.BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
        outer.SetValue(Border.PaddingProperty, new Thickness(2));

        var inner = new FrameworkElementFactory(typeof(Border));
        inner.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        inner.SetValue(Border.BackgroundProperty, brush);
        outer.AppendChild(inner);

        template.VisualTree = outer;

        var checkedTrigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        checkedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, System.Windows.Media.Brushes.White, "Outer"));
        template.Triggers.Add(checkedTrigger);

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 255, 255, 255)), "Outer"));
        template.Triggers.Add(hoverTrigger);

        return template;
    }

    private static ControlTemplate CreateThicknessTemplate(double dotSize)
    {
        var template = new ControlTemplate(typeof(ToggleButton));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "Bd";
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        bd.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);

        var dot = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
        dot.Name = "Dot";
        dot.SetValue(FrameworkElement.WidthProperty, dotSize);
        dot.SetValue(FrameworkElement.HeightProperty, dotSize);
        dot.SetValue(System.Windows.Shapes.Shape.FillProperty, new SolidColorBrush(System.Windows.Media.Color.FromArgb(215, 255, 255, 255)));
        dot.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        dot.SetValue(FrameworkElement.VerticalAlignmentProperty, System.Windows.VerticalAlignment.Center);

        bd.AppendChild(dot);
        template.VisualTree = bd;

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(System.Windows.Media.Color.FromArgb(36, 255, 255, 255)), "Bd"));
        template.Triggers.Add(hoverTrigger);

        var checkedTrigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        checkedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x99, 0xFF)), "Bd"));
        checkedTrigger.Setters.Add(new Setter(System.Windows.Shapes.Shape.FillProperty, System.Windows.Media.Brushes.White, "Dot"));
        template.Triggers.Add(checkedTrigger);

        return template;
    }

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        StampPopup.IsOpen = false;
        if (sender is ToggleButton btn && btn.Tag is string tag && Enum.TryParse<AnnotationTool>(tag, out var tool))
        {
            SelectTool(tool);
        }
    }

    private void StampButton_Click(object sender, RoutedEventArgs e)
    {
        bool closedByThisClick = (DateTime.UtcNow - _stampPopupClosedUtc).TotalMilliseconds < 250;
        if (StampPopup.IsOpen || closedByThisClick)
        {
            StampPopup.IsOpen = false;
            SelectTool(AnnotationTool.Stamp);
        }
        else
        {
            OpenStampPicker();
        }
    }

    private void CustomColor_Click(object sender, RoutedEventArgs e)
    {
        var picked = ColorPickerWindow.Show(
            Window.GetWindow(this),
            SelectedColor,
            recentHexColors: RecentCustomColorsProvider?.Invoke());

        if (picked is { } color)
        {
            CustomColorPicked?.Invoke(color);
            SelectColor(color);
        }
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();
    private void Redo_Click(object sender, RoutedEventArgs e) => RedoRequested?.Invoke();
    private void Clear_Click(object sender, RoutedEventArgs e) => ClearRequested?.Invoke();
    private void ResetBadge_Click(object sender, RoutedEventArgs e) => ResetBadgeRequested?.Invoke();
    private void Pin_Click(object sender, RoutedEventArgs e) => PinRequested?.Invoke();
    private void Translate_Click(object sender, RoutedEventArgs e) => TranslateRequested?.Invoke();
    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke();
    private void Copy_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke();
    private void ClickThrough_Click(object sender, RoutedEventArgs e) => ClickThroughToggled?.Invoke(BtnClickThrough.IsChecked == true);
    private void LiveSnapshot_Click(object sender, RoutedEventArgs e) => LiveSnapshotRequested?.Invoke();
    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelRequested?.Invoke();
}
