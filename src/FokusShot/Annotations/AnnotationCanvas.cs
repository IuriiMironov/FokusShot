using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FokusShot.Annotations.Stamps;
using FokusShot.Core;

namespace FokusShot.Annotations;

public enum SelectionHandle
{
    None,
    ResizeNW,
    ResizeNE,
    ResizeSE,
    ResizeSW,
    Rotate
}

public sealed class AnnotationCanvas : Canvas
{
    private const double TextHandleWidth = 18.0;
    private const double TextOffsetX = TextHandleWidth + 7.5; // 1.5 border + 18 handle + 6 padding
    private const double TextOffsetY = 5.5;                   // 1.5 border + 4 padding
    private const double RotateHandleOffset = 18.0;

    private readonly List<AnnotationBase> _items = new();
    private AnnotationBase? _draft;
    private AnnotationBase? _selected;
    private System.Windows.Point _dragStart;
    private System.Windows.Point _lastDragPoint;
    private Vector _accumulatedMoveDelta;
    private bool _isCreating;
    private bool _isDraggingSelection;
    private SelectionHandle _activeSelectionHandle = SelectionHandle.None;
    private object? _transformStartSnapshot;
    private Rect _transformStartUnrotatedBounds;
    private System.Windows.Point _transformAnchor;
    private double _rotateStartAngle;
    private double _rotateStartPointerAngle;
    private System.Windows.Point? _hoverPosition;

    private Border? _activeTextEditorContainer;
    private System.Windows.Controls.TextBox? _activeTextBox;
    private AnnotationBase? _editingTextAnnotation;
    private StampAnnotation? _editingStampAnnotation;
    private string _editingStampOldLabel = string.Empty;
    private System.Windows.Media.Color _editingStampOldColor;
    private TextEditState _editingOldState;
    private System.Windows.Point? _pendingCalloutTarget;
    private bool _isDraggingTextEditor;
    private System.Windows.Point _textDragPointerStart;
    private System.Windows.Point _textDragContainerStart;

    public CommandHistory History { get; }

    public AnnotationTool ActiveTool { get; set; } = AnnotationTool.Arrow;
    public System.Windows.Media.Color ActiveColor { get; set; } = System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30);
    public double ActiveThickness { get; set; } = 3.5;
    public double ActiveFontSize { get; set; } = 19.0;
    public string ActiveStampId { get; set; } = "status_check";
    public double ActiveStampRotation { get; set; }
    public bool ActiveStampBackdrop { get; set; }
    public BlurStyle BlurStyle { get; set; } = BlurStyle.Pixelate;
    public int BlurStrength { get; set; } = 12;

    public CapturedScreen? Screen { get; set; }
    public double DpiScaleX { get; set; } = 1.0;
    public double DpiScaleY { get; set; } = 1.0;
    public Rect? ClipSelectionDip { get; set; }

    public bool IsEditingText => _activeTextBox is not null;
    public AnnotationBase? SelectedAnnotation => _selected;

    public event Action? ThicknessOrFontChanged;
    public event Action? AnnotationsChanged;
    public event Action<double>? StampRotationChanged;

    public AnnotationCanvas()
    {
        History = new CommandHistory(_items);
        History.StateChanged += () =>
        {
            InvalidateVisual();
            AnnotationsChanged?.Invoke();
        };
        Background = System.Windows.Media.Brushes.Transparent;
        Focusable = true;
    }

    public static double ThicknessToFontSize(double thickness) =>
        Math.Clamp(Math.Round(8.0 + thickness * 3.0), 11.0, 72.0);

    public void SetActiveColor(System.Windows.Media.Color color)
    {
        ActiveColor = color;
        if (_activeTextBox is not null && _activeTextEditorContainer is not null)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            _activeTextBox.Foreground = brush;
            if (_pendingCalloutTarget.HasValue)
                _activeTextEditorContainer.BorderBrush = brush;
            InvalidateVisual();
            FocusTextEditorIfActive();
            return;
        }

        if (ActiveTool == AnnotationTool.Select && _selected is not null && _selected.Color != color)
        {
            var oldStyle = AnnotationStyleState.Capture(_selected);
            var newStyle = oldStyle with { Color = color };
            History.Execute(new ChangeAnnotationStyleCommand(_selected, oldStyle, newStyle));
        }
    }

    public void SetActiveThickness(double thickness)
    {
        ActiveThickness = Math.Clamp(thickness, 1.0, 24.0);
        ActiveFontSize = ThicknessToFontSize(ActiveThickness);

        if (_activeTextBox is not null)
        {
            _activeTextBox.FontSize = ActiveFontSize;
            InvalidateVisual();
            FocusTextEditorIfActive();
            return;
        }

        if (ActiveTool == AnnotationTool.Select && _selected is not null)
        {
            var oldStyle = AnnotationStyleState.Capture(_selected);
            double nextFont = _selected is TextAnnotation or TextCalloutAnnotation ? ActiveFontSize : oldStyle.FontSize;
            double nextRadius = _selected is NumberBadgeAnnotation ? Math.Clamp(12.0 + ActiveThickness * 0.8, 12.0, 22.0) : oldStyle.Radius;
            var newStyle = oldStyle with
            {
                Thickness = ActiveThickness,
                FontSize = nextFont,
                Radius = nextRadius
            };
            if (newStyle != oldStyle)
            {
                History.Execute(new ChangeAnnotationStyleCommand(_selected, oldStyle, newStyle));
            }
        }
    }

    public void FocusTextEditorIfActive()
    {
        if (_activeTextBox is null) return;
        Window.GetWindow(this)?.Activate();
        _activeTextBox.Focus();
    }

    public void UpdateHoverPosition(System.Windows.Point? pos)
    {
        _hoverPosition = pos;
        if (ActiveTool == AnnotationTool.Stamp && !_isCreating && _activeTextBox is null)
            InvalidateVisual();
    }

    public void RotateActiveOrSelected(double deltaDegrees = 45.0)
    {
        if (ActiveTool == AnnotationTool.Select && _selected is not null)
        {
            double oldAngle = _selected.RotationDegrees;
            double snapped = AnnotationBase.NormalizeAngle(Math.Round((oldAngle + deltaDegrees) / 45.0) * 45.0);
            if (Math.Abs(snapped - oldAngle) > 0.1)
            {
                History.Execute(new RotateAnnotationCommand(_selected, oldAngle, snapped));
            }
            return;
        }

        double next = AnnotationBase.NormalizeAngle(Math.Round((ActiveStampRotation + deltaDegrees) / 45.0) * 45.0);
        ActiveStampRotation = next;
        StampRotationChanged?.Invoke(ActiveStampRotation);
        InvalidateVisual();
    }

    public SelectionHandle HitTestSelectionHandle(System.Windows.Point pos)
    {
        if (ActiveTool != AnnotationTool.Select || _selected is null)
            return SelectionHandle.None;

        var b = GetSelectionVisualRect(_selected);
        if (b.IsEmpty) return SelectionHandle.None;

        var rotateCenter = new System.Windows.Point(b.X + b.Width / 2.0, b.Top - RotateHandleOffset);
        if ((pos - rotateCenter).Length <= 9.0) return SelectionHandle.Rotate;
        if ((pos - b.TopLeft).Length <= 9.0) return SelectionHandle.ResizeNW;
        if ((pos - b.TopRight).Length <= 9.0) return SelectionHandle.ResizeNE;
        if ((pos - b.BottomRight).Length <= 9.0) return SelectionHandle.ResizeSE;
        if ((pos - b.BottomLeft).Length <= 9.0) return SelectionHandle.ResizeSW;

        return SelectionHandle.None;
    }

    private static Rect GetSelectionVisualRect(AnnotationBase item)
    {
        var b = item.GetTransformedBounds();
        if (b.IsEmpty) return Rect.Empty;
        b.Inflate(4, 4);
        return b;
    }

    public bool IsElementInsideTextEditor(object? originalSource)
    {
        if (_activeTextEditorContainer is null || originalSource is not DependencyObject d)
            return false;

        while (d is not null)
        {
            if (ReferenceEquals(d, _activeTextEditorContainer))
                return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    public void SetSelection(AnnotationBase? item)
    {
        _selected = item;
        InvalidateVisual();
    }

    public void CancelActiveInteraction()
    {
        _isCreating = false;
        _draft = null;
        _isDraggingSelection = false;
        _activeSelectionHandle = SelectionHandle.None;
        _transformStartSnapshot = null;
        InvalidateVisual();
    }

    public void ClearAll()
    {
        CommitTextEdit();
        if (_items.Count == 0)
        {
            History.ResetBadgeCounter();
            return;
        }
        _selected = null;
        History.Execute(new ClearAllCommand(History));
    }

    public void Undo()
    {
        CommitTextEdit();
        _selected = null;
        History.Undo();
    }

    public void Redo()
    {
        CommitTextEdit();
        _selected = null;
        History.Redo();
    }

    public bool DeleteSelected()
    {
        if (_selected is null) return false;
        var toRemove = _selected;
        _selected = null;
        History.Execute(new RemoveAnnotationCommand(History, toRemove));
        return true;
    }

    public void CommitTextEdit()
    {
        if (_activeTextBox is null || _activeTextEditorContainer is null) return;

        var container = _activeTextEditorContainer;
        var box = _activeTextBox;
        var target = _editingTextAnnotation;
        var stampTarget = _editingStampAnnotation;
        var oldStampLabel = _editingStampOldLabel;
        var oldStampColor = _editingStampOldColor;
        var oldState = _editingOldState;
        var calloutTarget = _pendingCalloutTarget;

        string newText = box.Text.TrimEnd('\r', '\n');
        var editorColor = (box.Foreground as SolidColorBrush)?.Color ?? ActiveColor;
        double editorFontSize = box.FontSize;
        double left = GetLeft(container);
        double top = GetTop(container);

        _isDraggingTextEditor = false;
        _activeTextEditorContainer = null;
        _activeTextBox = null;
        _editingTextAnnotation = null;
        _editingStampAnnotation = null;
        _pendingCalloutTarget = null;
        Children.Remove(container);

        if (stampTarget is not null)
        {
            string finalLabel = string.IsNullOrWhiteSpace(newText) ? stampTarget.Definition.DefaultLabel : newText.Trim();
            if (!string.Equals(finalLabel, oldStampLabel, StringComparison.Ordinal) || editorColor != oldStampColor)
            {
                var cmd = new EditStampLabelCommand(stampTarget, oldStampLabel, finalLabel, oldStampColor, editorColor);
                cmd.Execute();
                History.RecordExecuted(cmd);
            }
        }
        else if (target is not null)
        {
            if (string.IsNullOrWhiteSpace(newText))
            {
                if (_items.Contains(target))
                    History.Execute(new RemoveAnnotationCommand(History, target));
            }
            else
            {
                var newPos = target is TextCalloutAnnotation
                    ? new System.Windows.Point(left + TextHandleWidth, top)
                    : new System.Windows.Point(left + TextOffsetX, top + TextOffsetY);
                var newState = new TextEditState(newText, editorColor, editorFontSize, newPos);
                if (newState != oldState)
                {
                    var cmd = new EditTextCommand(target, oldState, newState);
                    cmd.Execute();
                    History.RecordExecuted(cmd);
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(newText))
        {
            if (calloutTarget is { } targetPt)
            {
                var callout = new TextCalloutAnnotation
                {
                    TargetPoint = targetPt,
                    TextPosition = new System.Windows.Point(left + TextHandleWidth, top),
                    Text = newText,
                    Color = editorColor,
                    FontSize = editorFontSize,
                    Thickness = ActiveThickness
                };
                History.Execute(new AddAnnotationCommand(History, callout));
                _selected = callout;
            }
            else
            {
                var textItem = new TextAnnotation
                {
                    Position = new System.Windows.Point(left + TextOffsetX, top + TextOffsetY),
                    Text = newText,
                    Color = editorColor,
                    FontSize = editorFontSize
                };
                History.Execute(new AddAnnotationCommand(History, textItem));
                _selected = textItem;
            }
        }

        InvalidateVisual();
    }

    public void CancelTextEdit()
    {
        if (_activeTextEditorContainer is null) return;
        Children.Remove(_activeTextEditorContainer);
        _isDraggingTextEditor = false;
        _activeTextEditorContainer = null;
        _activeTextBox = null;
        _editingTextAnnotation = null;
        _editingStampAnnotation = null;
        _pendingCalloutTarget = null;
        InvalidateVisual();
    }

    public bool HandleMouseDown(System.Windows.Point pos, MouseButtonEventArgs e)
    {
        if (ActiveTool == AnnotationTool.LaserPointer)
            return false;

        if (IsElementInsideTextEditor(e.OriginalSource))
            return true;

        if (_activeTextBox is not null)
        {
            CommitTextEdit();
            return true;
        }

        if (e.ChangedButton != MouseButton.Left)
            return false;

        _dragStart = pos;
        _lastDragPoint = pos;

        if (ActiveTool == AnnotationTool.Select)
        {
            var handle = HitTestSelectionHandle(pos);
            if (handle != SelectionHandle.None && _selected is not null)
            {
                _activeSelectionHandle = handle;
                _dragStart = pos;
                if (handle == SelectionHandle.Rotate)
                {
                    _rotateStartAngle = _selected.RotationDegrees;
                    var b = _selected.GetUnrotatedBounds();
                    var center = new System.Windows.Point(b.X + b.Width / 2.0, b.Y + b.Height / 2.0);
                    _rotateStartPointerAngle = Math.Atan2(pos.Y - center.Y, pos.X - center.X) * 180.0 / Math.PI;
                }
                else
                {
                    _transformStartSnapshot = _selected.CaptureGeometrySnapshot();
                    _transformStartUnrotatedBounds = _selected.GetUnrotatedBounds();
                    _transformAnchor = handle switch
                    {
                        SelectionHandle.ResizeNW => _transformStartUnrotatedBounds.BottomRight,
                        SelectionHandle.ResizeNE => _transformStartUnrotatedBounds.BottomLeft,
                        SelectionHandle.ResizeSE => _transformStartUnrotatedBounds.TopLeft,
                        SelectionHandle.ResizeSW => _transformStartUnrotatedBounds.TopRight,
                        _ => _transformStartUnrotatedBounds.TopLeft
                    };
                }
                InvalidateVisual();
                return true;
            }

            var hit = HitTestTopMost(pos);
            _selected = hit;
            if (hit is TextAnnotation textAnn && e.ClickCount == 2)
            {
                BeginTextEdit(textAnn);
                return true;
            }

            if (hit is TextCalloutAnnotation calloutAnn && e.ClickCount == 2)
            {
                BeginCalloutEdit(calloutAnn);
                return true;
            }

            if (hit is StampAnnotation stampAnn && stampAnn.Definition.SupportsEditableLabel && e.ClickCount == 2)
            {
                BeginStampLabelEdit(stampAnn);
                return true;
            }

            if (hit is not null)
            {
                _isDraggingSelection = true;
                _accumulatedMoveDelta = new Vector(0, 0);
                InvalidateVisual();
                return true;
            }

            InvalidateVisual();
            return false;
        }

        if (ActiveTool == AnnotationTool.Text)
        {
            BeginNewTextBox(pos, calloutTarget: null);
            return true;
        }

        _selected = null;
        _isCreating = true;
        _draft = CreateDraft(ActiveTool, pos);
        InvalidateVisual();
        return true;
    }

    public void HandleMouseMove(System.Windows.Point pos, bool shiftDown)
    {
        if (_activeSelectionHandle != SelectionHandle.None && _selected is not null)
        {
            if (_activeSelectionHandle == SelectionHandle.Rotate)
            {
                var b = _selected.GetUnrotatedBounds();
                var center = new System.Windows.Point(b.X + b.Width / 2.0, b.Y + b.Height / 2.0);
                double curPointerAngle = Math.Atan2(pos.Y - center.Y, pos.X - center.X) * 180.0 / Math.PI;
                double rawAngle = AnnotationBase.NormalizeAngle(_rotateStartAngle + (curPointerAngle - _rotateStartPointerAngle));
                _selected.RotationDegrees = shiftDown
                    ? AnnotationBase.NormalizeAngle(Math.Round(rawAngle / 15.0) * 15.0)
                    : rawAngle;
                InvalidateVisual();
                return;
            }

            if (_transformStartSnapshot is not null)
            {
                var ub = _transformStartUnrotatedBounds;
                var center = new System.Windows.Point(ub.X + ub.Width / 2.0, ub.Y + ub.Height / 2.0);
                var localPos = Math.Abs(_selected.RotationDegrees) > 0.1
                    ? AnnotationBase.RotatePoint(pos, center, -_selected.RotationDegrees)
                    : pos;

                double baseW = Math.Max(12.0, ub.Width);
                double baseH = Math.Max(12.0, ub.Height);

                double newW = _activeSelectionHandle is SelectionHandle.ResizeNE or SelectionHandle.ResizeSE
                    ? localPos.X - _transformAnchor.X
                    : _transformAnchor.X - localPos.X;
                double newH = _activeSelectionHandle is SelectionHandle.ResizeSE or SelectionHandle.ResizeSW
                    ? localPos.Y - _transformAnchor.Y
                    : _transformAnchor.Y - localPos.Y;

                double sx = Math.Clamp(newW / baseW, 0.15, 8.0);
                double sy = Math.Clamp(newH / baseH, 0.15, 8.0);
                bool lockAspect = shiftDown || (_selected is StampAnnotation sa && sa.Definition.Category == StampCategory.ZraKip);
                if (lockAspect)
                {
                    double uni = Math.Max(sx, sy);
                    sx = uni;
                    sy = uni;
                }

                _selected.ScaleFromSnapshot(_transformStartSnapshot, _transformAnchor, sx, sy);
                InvalidateVisual();
                return;
            }
        }

        if (_isDraggingSelection && _selected is not null)
        {
            var step = pos - _lastDragPoint;
            _lastDragPoint = pos;
            _accumulatedMoveDelta += step;
            _selected.Translate(step);
            InvalidateVisual();
            return;
        }

        if (!_isCreating || _draft is null) return;

        switch (_draft)
        {
            case FreehandAnnotation fh:
                if ((pos - fh.Points[^1]).Length >= 1.5)
                    fh.Points.Add(pos);
                break;
            case LineAnnotation line:
                line.UpdateEnd(pos, shiftDown);
                break;
            case ArrowAnnotation arrow:
                arrow.UpdateEnd(pos, shiftDown);
                break;
            case RectangleAnnotation rect:
                rect.UpdateFromPoints(_dragStart, pos, shiftDown);
                break;
            case EllipseAnnotation ellipse:
                ellipse.UpdateFromPoints(_dragStart, pos, shiftDown);
                break;
            case NumberBadgeAnnotation badge:
                badge.TargetPoint = (pos - badge.Center).Length > badge.Radius + 8.0 ? pos : null;
                break;
            case TextCalloutAnnotation callout:
                callout.TextPosition = pos;
                break;
            case StampAnnotation stamp:
                var rectBounds = new Rect(_dragStart, pos);
                if (shiftDown || stamp.Definition.Category == StampCategory.ZraKip)
                {
                    var def = stamp.Definition;
                    double ratio = def.DefaultWidth / Math.Max(1.0, def.DefaultHeight);
                    double dx = pos.X - _dragStart.X;
                    double dy = pos.Y - _dragStart.Y;
                    double w = Math.Max(Math.Abs(dx), Math.Abs(dy) * ratio);
                    double h = w / ratio;
                    double x = dx >= 0 ? _dragStart.X : _dragStart.X - w;
                    double y = dy >= 0 ? _dragStart.Y : _dragStart.Y - h;
                    rectBounds = new Rect(x, y, w, h);
                }
                stamp.Bounds = rectBounds;
                break;
            case BlurAnnotation blur:
                blur.UpdateBounds(new Rect(_dragStart, pos));
                break;
        }

        InvalidateVisual();
    }

    public void HandleMouseUp(System.Windows.Point pos)
    {
        if (_activeSelectionHandle != SelectionHandle.None && _selected is not null)
        {
            var handle = _activeSelectionHandle;
            _activeSelectionHandle = SelectionHandle.None;

            if (handle == SelectionHandle.Rotate)
            {
                double newAngle = _selected.RotationDegrees;
                if (Math.Abs(newAngle - _rotateStartAngle) > 0.1)
                    History.RecordExecuted(new RotateAnnotationCommand(_selected, _rotateStartAngle, newAngle));
            }
            else if (_transformStartSnapshot is not null)
            {
                var newSnapshot = _selected.CaptureGeometrySnapshot();
                History.RecordExecuted(new TransformAnnotationCommand(_selected, _transformStartSnapshot, newSnapshot));
                _transformStartSnapshot = null;
            }

            InvalidateVisual();
            return;
        }

        if (_isDraggingSelection)
        {
            _isDraggingSelection = false;
            if (_selected is not null && _accumulatedMoveDelta.Length > 0.5)
            {
                History.RecordExecuted(new MoveAnnotationCommand(_selected, _accumulatedMoveDelta));
            }
            InvalidateVisual();
            return;
        }

        if (!_isCreating || _draft is null) return;
        _isCreating = false;

        var completed = _draft;
        _draft = null;

        if (completed is TextCalloutAnnotation callout)
        {
            var boxPos = (pos - callout.TargetPoint).Length < 14.0
                ? new System.Windows.Point(
                    Math.Min(Math.Max(8, ActualWidth - 180), callout.TargetPoint.X + 42),
                    Math.Max(8, callout.TargetPoint.Y - 48))
                : pos;
            BeginNewTextBox(boxPos, callout.TargetPoint);
            InvalidateVisual();
            return;
        }

        if (completed is StampAnnotation stamp)
        {
            if ((pos - _dragStart).Length < 10.0)
            {
                var size = GetDefaultStampSize(stamp.StampId);
                stamp.Bounds = new Rect(_dragStart.X - size.Width / 2.0, _dragStart.Y - size.Height / 2.0, size.Width, size.Height);
            }

            if (stamp.Bounds.Width >= 14.0 && stamp.Bounds.Height >= 14.0)
            {
                History.Execute(new AddAnnotationCommand(History, stamp));
            }
            InvalidateVisual();
            return;
        }

        bool valid = completed switch
        {
            LineAnnotation l => (l.End - l.Start).Length >= 3.0,
            ArrowAnnotation a => (a.End - a.Start).Length >= 4.0,
            RectangleAnnotation r => r.Bounds.Width >= 3.0 && r.Bounds.Height >= 3.0,
            EllipseAnnotation el => el.Bounds.Width >= 3.0 && el.Bounds.Height >= 3.0,
            BlurAnnotation b => b.Bounds.Width >= 4.0 && b.Bounds.Height >= 4.0,
            _ => true
        };

        if (valid)
        {
            History.Execute(new AddAnnotationCommand(History, completed));
        }

        InvalidateVisual();
    }

    public void HandleMouseWheel(int delta, bool adjustFontIfText)
    {
        double step = delta > 0 ? 1.0 : -1.0;
        double nextThickness = Math.Clamp(ActiveThickness + step * 0.5, 1.0, 20.0);
        SetActiveThickness(nextThickness);
        ThicknessOrFontChanged?.Invoke();
    }

    private AnnotationBase? HitTestTopMost(System.Windows.Point pos)
    {
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i].HitTestWithTransform(pos))
                return _items[i];
        }
        return null;
    }

    private AnnotationBase CreateDraft(AnnotationTool tool, System.Windows.Point start)
    {
        return tool switch
        {
            AnnotationTool.Pencil => MakeFreehand(start, highlighter: false),
            AnnotationTool.Highlighter => MakeFreehand(start, highlighter: true),
            AnnotationTool.Line => new LineAnnotation { Start = start, End = start, Color = ActiveColor, Thickness = ActiveThickness },
            AnnotationTool.Arrow => new ArrowAnnotation { Start = start, End = start, Color = ActiveColor, Thickness = ActiveThickness },
            AnnotationTool.Rectangle => new RectangleAnnotation { Start = start, Bounds = new Rect(start, start), Color = ActiveColor, Thickness = ActiveThickness },
            AnnotationTool.Ellipse => new EllipseAnnotation { Start = start, Bounds = new Rect(start, start), Color = ActiveColor, Thickness = ActiveThickness },
            AnnotationTool.NumberBadge => new NumberBadgeAnnotation
            {
                Center = start,
                Number = History.NextBadgeNumber,
                Color = ActiveColor,
                Thickness = ActiveThickness,
                Radius = Math.Clamp(12.0 + ActiveThickness * 0.8, 12.0, 22.0)
            },
            AnnotationTool.TextCallout => new TextCalloutAnnotation
            {
                TargetPoint = start,
                TextPosition = start,
                Color = ActiveColor,
                FontSize = ActiveFontSize,
                Thickness = ActiveThickness
            },
            AnnotationTool.Stamp => CreateStampInstance(new Rect(start, new System.Windows.Size(0, 0))),
            AnnotationTool.Blur => new BlurAnnotation(Screen, DpiScaleX, DpiScaleY, BlurStyle, BlurStrength)
            {
                Bounds = new Rect(start, start),
                Color = ActiveColor,
                Thickness = ActiveThickness
            },
            _ => MakeFreehand(start, highlighter: false)
        };
    }

    private FreehandAnnotation MakeFreehand(System.Windows.Point start, bool highlighter)
    {
        var fh = new FreehandAnnotation
        {
            Color = ActiveColor,
            Thickness = ActiveThickness,
            IsHighlighter = highlighter
        };
        fh.Points.Add(start);
        return fh;
    }

    private void BeginNewTextBox(System.Windows.Point pos, System.Windows.Point? calloutTarget)
    {
        double left = calloutTarget.HasValue ? pos.X - TextHandleWidth : pos.X - TextOffsetX;
        double top = calloutTarget.HasValue ? pos.Y : pos.Y - ActiveFontSize * 0.5 - TextOffsetY;

        ShowInlineTextEditor(
            initialText: string.Empty,
            color: ActiveColor,
            fontSize: ActiveFontSize,
            containerLeft: Math.Max(4, left),
            containerTop: Math.Max(4, top),
            editingTarget: null,
            oldState: default,
            calloutTarget: calloutTarget,
            selectAll: false);
    }

    private void BeginTextEdit(TextAnnotation existing)
    {
        var oldState = new TextEditState(existing.Text, existing.Color, existing.FontSize, existing.Position);
        ShowInlineTextEditor(
            initialText: existing.Text,
            color: existing.Color,
            fontSize: existing.FontSize,
            containerLeft: existing.Position.X - TextOffsetX,
            containerTop: existing.Position.Y - TextOffsetY,
            editingTarget: existing,
            oldState: oldState,
            calloutTarget: null,
            selectAll: true);
    }

    private System.Windows.Size GetDefaultStampSize(string stampId)
    {
        var def = StampCatalog.GetOrDefault(stampId);
        double scale = Math.Clamp(0.85 + ActiveThickness * 0.08, 0.9, 1.55);
        return new System.Windows.Size(def.DefaultWidth * scale, def.DefaultHeight * scale);
    }

    private StampAnnotation CreateStampInstance(Rect bounds)
    {
        var def = StampCatalog.GetOrDefault(ActiveStampId);
        return new StampAnnotation
        {
            StampId = def.Id,
            Bounds = bounds,
            RotationDegrees = ActiveStampRotation,
            HasBackdrop = ActiveStampBackdrop,
            Label = def.DefaultLabel,
            Color = ActiveColor,
            Thickness = ActiveThickness
        };
    }

    private void BeginStampLabelEdit(StampAnnotation stamp)
    {
        var center = stamp.GetUprightLabelCenter();
        string current = string.IsNullOrWhiteSpace(stamp.Label) ? stamp.Definition.DefaultLabel : stamp.Label;
        _editingStampAnnotation = stamp;
        _editingStampOldLabel = current;
        _editingStampOldColor = stamp.Color;

        ShowInlineTextEditor(
            initialText: current,
            color: stamp.Color,
            fontSize: 15.0,
            containerLeft: Math.Max(4, center.X - 48),
            containerTop: Math.Max(4, center.Y - 16),
            editingTarget: null,
            oldState: default,
            calloutTarget: null,
            selectAll: true);
    }

    private void BeginCalloutEdit(TextCalloutAnnotation existing)
    {
        var oldState = new TextEditState(existing.Text, existing.Color, existing.FontSize, existing.TextPosition);
        ShowInlineTextEditor(
            initialText: existing.Text,
            color: existing.Color,
            fontSize: existing.FontSize,
            containerLeft: existing.TextPosition.X - TextHandleWidth,
            containerTop: existing.TextPosition.Y,
            editingTarget: existing,
            oldState: oldState,
            calloutTarget: existing.TargetPoint,
            selectAll: true);
    }

    private void ShowInlineTextEditor(
        string initialText,
        System.Windows.Media.Color color,
        double fontSize,
        double containerLeft,
        double containerTop,
        AnnotationBase? editingTarget,
        TextEditState oldState,
        System.Windows.Point? calloutTarget,
        bool selectAll)
    {
        var colorBrush = new SolidColorBrush(color);
        colorBrush.Freeze();

        var borderBrush = calloutTarget.HasValue
            ? colorBrush
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x99, 0xFF));
        if (!borderBrush.IsFrozen) borderBrush.Freeze();

        var box = new System.Windows.Controls.TextBox
        {
            Text = initialText,
            AcceptsReturn = true,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = fontSize,
            Foreground = colorBrush,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 4, 8, 4),
            CaretBrush = System.Windows.Media.Brushes.White,
            MinWidth = 88
        };

        var gripPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M4,4 A1.1,1.1 0 1 1 6.2,4 A1.1,1.1 0 1 1 4,4 M9.5,4 A1.1,1.1 0 1 1 11.7,4 A1.1,1.1 0 1 1 9.5,4 M4,10 A1.1,1.1 0 1 1 6.2,10 A1.1,1.1 0 1 1 4,10 M9.5,10 A1.1,1.1 0 1 1 11.7,10 A1.1,1.1 0 1 1 9.5,10 M4,16 A1.1,1.1 0 1 1 6.2,16 A1.1,1.1 0 1 1 4,16 M9.5,16 A1.1,1.1 0 1 1 11.7,16 A1.1,1.1 0 1 1 9.5,16"),
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 255, 255, 255)),
            Stretch = Stretch.None,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };

        var dragHandle = new Border
        {
            Width = TextHandleWidth,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(32, 255, 255, 255)),
            CornerRadius = new CornerRadius(5, 0, 0, 5),
            Cursor = System.Windows.Input.Cursors.SizeAll,
            ToolTip = LocalizationService.Get("Canvas_DragText"),
            Child = gripPath
        };

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(dragHandle, Dock.Left);
        dock.Children.Add(dragHandle);
        dock.Children.Add(box);

        var container = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(205, 20, 20, 26)),
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(7),
            Child = dock
        };

        dragHandle.MouseLeftButtonDown += (_, args) =>
        {
            _isDraggingTextEditor = true;
            _textDragPointerStart = args.GetPosition(this);
            _textDragContainerStart = new System.Windows.Point(GetLeft(container), GetTop(container));
            dragHandle.CaptureMouse();
            args.Handled = true;
        };

        dragHandle.MouseMove += (_, args) =>
        {
            if (!_isDraggingTextEditor) return;
            if (args.LeftButton != MouseButtonState.Pressed)
            {
                _isDraggingTextEditor = false;
                if (dragHandle.IsMouseCaptured)
                    dragHandle.ReleaseMouseCapture();
                return;
            }
            var cur = args.GetPosition(this);
            double maxLeft = ActualWidth > 40 ? ActualWidth - 40 : 4000;
            double maxTop = ActualHeight > 28 ? ActualHeight - 28 : 4000;
            double nextLeft = Math.Clamp(_textDragContainerStart.X + (cur.X - _textDragPointerStart.X), 0, maxLeft);
            double nextTop = Math.Clamp(_textDragContainerStart.Y + (cur.Y - _textDragPointerStart.Y), 0, maxTop);
            SetLeft(container, nextLeft);
            SetTop(container, nextTop);
            InvalidateVisual();
            args.Handled = true;
        };

        dragHandle.MouseLeftButtonUp += (_, args) =>
        {
            if (!_isDraggingTextEditor) return;
            _isDraggingTextEditor = false;
            if (dragHandle.IsMouseCaptured)
                dragHandle.ReleaseMouseCapture();
            box.Focus();
            args.Handled = true;
        };

        dragHandle.LostMouseCapture += (_, _) => _isDraggingTextEditor = false;

        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                CancelTextEdit();
                args.Handled = true;
            }
            else if (args.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                CommitTextEdit();
                args.Handled = true;
            }
        };

        container.SizeChanged += (_, _) =>
        {
            if (_pendingCalloutTarget.HasValue)
                InvalidateVisual();
        };

        SetLeft(container, containerLeft);
        SetTop(container, containerTop);

        _activeTextEditorContainer = container;
        _activeTextBox = box;
        _editingTextAnnotation = editingTarget;
        _editingOldState = oldState;
        _pendingCalloutTarget = calloutTarget;

        Children.Add(container);
        box.Focus();
        if (selectAll)
            box.SelectAll();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (ClipSelectionDip is { } clip && clip.Width > 0 && clip.Height > 0)
        {
            dc.PushClip(new RectangleGeometry(clip));
        }

        foreach (var item in _items)
        {
            if (ReferenceEquals(item, _editingTextAnnotation) && _activeTextBox is not null)
                continue;
            item.RenderWithTransform(dc);
        }

        _draft?.RenderWithTransform(dc);

        if (ActiveTool == AnnotationTool.Stamp && !_isCreating && _activeTextBox is null && _hoverPosition is { } hoverPos)
        {
            var size = GetDefaultStampSize(ActiveStampId);
            var previewBounds = new Rect(hoverPos.X - size.Width / 2.0, hoverPos.Y - size.Height / 2.0, size.Width, size.Height);
            var ghost = CreateStampInstance(previewBounds);
            dc.PushOpacity(0.55);
            ghost.Render(dc);
            dc.Pop();
        }

        if (_activeTextEditorContainer is not null && _activeTextBox is not null && _pendingCalloutTarget is { } calloutTarget)
        {
            double w = _activeTextEditorContainer.ActualWidth > TextHandleWidth + 10
                ? _activeTextEditorContainer.ActualWidth - TextHandleWidth
                : 96;
            double h = _activeTextEditorContainer.ActualHeight > 10
                ? _activeTextEditorContainer.ActualHeight
                : _activeTextBox.FontSize + 14;
            var boxRect = new Rect(
                GetLeft(_activeTextEditorContainer) + TextHandleWidth,
                GetTop(_activeTextEditorContainer),
                w,
                h);
            var anchor = TextCalloutAnnotation.ComputeEdgeAnchor(boxRect, calloutTarget);
            if (!boxRect.Contains(calloutTarget) && (calloutTarget - anchor).Length > 8.0)
            {
                var liveColor = (_activeTextBox.Foreground as SolidColorBrush)?.Color ?? ActiveColor;
                var liveArrow = new ArrowAnnotation
                {
                    Start = anchor,
                    End = calloutTarget,
                    Color = liveColor,
                    Thickness = Math.Max(2.0, ActiveThickness)
                };
                liveArrow.Render(dc);
            }
        }

        if (_selected is not null && ActiveTool == AnnotationTool.Select)
        {
            var b = GetSelectionVisualRect(_selected);
            if (!b.IsEmpty)
            {
                var accentBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x99, 0xFF));
                accentBrush.Freeze();
                var dashPen = new System.Windows.Media.Pen(accentBrush, 1.5)
                {
                    DashStyle = DashStyles.Dash
                };
                dashPen.Freeze();
                dc.DrawRectangle(null, dashPen, b);

                var handlePen = new System.Windows.Media.Pen(accentBrush, 1.5);
                handlePen.Freeze();

                // 4 corner resize handles
                dc.DrawRectangle(System.Windows.Media.Brushes.White, handlePen, new Rect(b.Left - 4, b.Top - 4, 8, 8));
                dc.DrawRectangle(System.Windows.Media.Brushes.White, handlePen, new Rect(b.Right - 4, b.Top - 4, 8, 8));
                dc.DrawRectangle(System.Windows.Media.Brushes.White, handlePen, new Rect(b.Right - 4, b.Bottom - 4, 8, 8));
                dc.DrawRectangle(System.Windows.Media.Brushes.White, handlePen, new Rect(b.Left - 4, b.Bottom - 4, 8, 8));

                // Top rotation stem + circle handle
                var topCenter = new System.Windows.Point(b.X + b.Width / 2.0, b.Top);
                var rotateCenter = new System.Windows.Point(topCenter.X, b.Top - RotateHandleOffset);
                dc.DrawLine(handlePen, topCenter, rotateCenter);
                dc.DrawEllipse(System.Windows.Media.Brushes.White, handlePen, rotateCenter, 4.8, 4.8);

                if (_activeSelectionHandle == SelectionHandle.Rotate)
                {
                    var pill = new Rect(rotateCenter.X + 10, rotateCenter.Y - 10, 40, 20);
                    var pillBg = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 24, 24, 30));
                    pillBg.Freeze();
                    dc.DrawRoundedRectangle(pillBg, handlePen, pill, 4, 4);
                    StampCatalog.DrawCenteredTextAtPoint(
                        dc,
                        $"{_selected.RotationDegrees:0}°",
                        new System.Windows.Point(pill.X + pill.Width / 2.0, pill.Y + pill.Height / 2.0),
                        Colors.White,
                        10.5);
                }
            }
        }

        if (ClipSelectionDip is { } clip2 && clip2.Width > 0 && clip2.Height > 0)
        {
            dc.Pop();
        }
    }

    internal (BitmapSource Image, byte[] OcrPixels) RenderForTranslation(
        CapturedScreen screen, Rect selectionDip, double dpiX, double dpiY)
    {
        double sx = dpiX > 0 ? dpiX : 1.0;
        double sy = dpiY > 0 ? dpiY : 1.0;

        var image = RenderCompositeToBitmap(screen, selectionDip, sx, sy);
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);

        // Even a visually blurred word may still be legible to OCR. Cover the entire
        // transformed area, rounding outwards at fractional DPI and clipping to the crop.
        foreach (var blur in _items.OfType<BlurAnnotation>())
        {
            var bounds = blur.GetTransformedBounds();
            if (bounds.IsEmpty) continue;

            int left = Math.Max(0, (int)Math.Floor((bounds.Left - selectionDip.Left) * sx));
            int top = Math.Max(0, (int)Math.Floor((bounds.Top - selectionDip.Top) * sy));
            int right = Math.Min(image.PixelWidth, (int)Math.Ceiling((bounds.Right - selectionDip.Left) * sx));
            int bottom = Math.Min(image.PixelHeight, (int)Math.Ceiling((bounds.Bottom - selectionDip.Top) * sy));
            if (right <= left) continue;

            for (int y = top; y < bottom; y++)
                Array.Fill(pixels, (byte)255, y * stride + left * 4, (right - left) * 4);
        }
        return (image, pixels);
    }

    public BitmapSource RenderCompositeToBitmap(CapturedScreen screen, Rect selectionDip, double dpiX, double dpiY)
    {
        CommitTextEdit();

        double sx = dpiX > 0 ? dpiX : 1.0;
        double sy = dpiY > 0 ? dpiY : 1.0;

        var crop = CoordinateMapper.DipSelectionToImageRect(selectionDip, screen.PixelWidth, screen.PixelHeight, sx, sy);
        var croppedBg = new CroppedBitmap(screen.Image, crop);
        croppedBg.Freeze();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(croppedBg, new Rect(0, 0, crop.Width, crop.Height));

            dc.PushClip(new RectangleGeometry(new Rect(0, 0, crop.Width, crop.Height)));
            dc.PushTransform(new ScaleTransform(sx, sy));
            dc.PushTransform(new TranslateTransform(-selectionDip.X, -selectionDip.Y));

            foreach (var item in _items)
            {
                item.RenderWithTransform(dc);
            }

            dc.Pop();
            dc.Pop();
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(crop.Width, crop.Height, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}
