using System.Windows;

namespace FokusShot.Annotations;

public interface IAnnotationCommand
{
    void Execute();
    void Undo();
}

public sealed class CommandHistory
{
    private readonly List<AnnotationBase> _items;
    private readonly Stack<IAnnotationCommand> _undoStack = new();
    private readonly Stack<IAnnotationCommand> _redoStack = new();

    public int NextBadgeNumber { get; set; } = 1;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public event Action? StateChanged;

    public CommandHistory(List<AnnotationBase> items)
    {
        _items = items;
    }

    public IList<AnnotationBase> Items => _items;

    public void Execute(IAnnotationCommand command)
    {
        command.Execute();
        _undoStack.Push(command);
        _redoStack.Clear();
        StateChanged?.Invoke();
    }

    public void RecordExecuted(IAnnotationCommand command)
    {
        _undoStack.Push(command);
        _redoStack.Clear();
        StateChanged?.Invoke();
    }

    public void Undo()
    {
        if (_undoStack.Count == 0) return;
        var cmd = _undoStack.Pop();
        cmd.Undo();
        _redoStack.Push(cmd);
        StateChanged?.Invoke();
    }

    public void Redo()
    {
        if (_redoStack.Count == 0) return;
        var cmd = _redoStack.Pop();
        cmd.Execute();
        _undoStack.Push(cmd);
        StateChanged?.Invoke();
    }

    public void ResetBadgeCounter()
    {
        NextBadgeNumber = 1;
        StateChanged?.Invoke();
    }

    public void ResetAll()
    {
        _items.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        NextBadgeNumber = 1;
        StateChanged?.Invoke();
    }
}

public sealed class AddAnnotationCommand : IAnnotationCommand
{
    private readonly CommandHistory _history;
    private readonly AnnotationBase _annotation;
    private readonly int _previousBadgeNumber;
    private readonly int _nextBadgeNumber;

    public AddAnnotationCommand(CommandHistory history, AnnotationBase annotation)
    {
        _history = history;
        _annotation = annotation;
        _previousBadgeNumber = history.NextBadgeNumber;
        _nextBadgeNumber = annotation is NumberBadgeAnnotation nb
            ? Math.Max(_previousBadgeNumber, nb.Number + 1)
            : _previousBadgeNumber;
    }

    public void Execute()
    {
        if (!_history.Items.Contains(_annotation))
            _history.Items.Add(_annotation);
        if (_annotation is NumberBadgeAnnotation)
            _history.NextBadgeNumber = _nextBadgeNumber;
    }

    public void Undo()
    {
        _history.Items.Remove(_annotation);
        if (_annotation is NumberBadgeAnnotation)
            _history.NextBadgeNumber = _previousBadgeNumber;
    }
}

public sealed class RemoveAnnotationCommand : IAnnotationCommand
{
    private readonly CommandHistory _history;
    private readonly AnnotationBase _annotation;
    private int _index = -1;

    public RemoveAnnotationCommand(CommandHistory history, AnnotationBase annotation)
    {
        _history = history;
        _annotation = annotation;
    }

    public void Execute()
    {
        _index = _history.Items.IndexOf(_annotation);
        if (_index >= 0)
            _history.Items.RemoveAt(_index);
    }

    public void Undo()
    {
        if (_history.Items.Contains(_annotation)) return;
        int idx = _index >= 0 && _index <= _history.Items.Count ? _index : _history.Items.Count;
        _history.Items.Insert(idx, _annotation);
    }
}

public sealed class MoveAnnotationCommand : IAnnotationCommand
{
    private readonly AnnotationBase _annotation;
    private readonly Vector _delta;

    public MoveAnnotationCommand(AnnotationBase annotation, Vector delta)
    {
        _annotation = annotation;
        _delta = delta;
    }

    public void Execute() => _annotation.Translate(_delta);

    public void Undo() => _annotation.Translate(-_delta);
}

public readonly record struct TextEditState(
    string Text,
    System.Windows.Media.Color Color,
    double FontSize,
    System.Windows.Point Position);

public sealed class EditTextCommand : IAnnotationCommand
{
    private readonly AnnotationBase _annotation;
    private readonly TextEditState _oldState;
    private readonly TextEditState _newState;

    public EditTextCommand(AnnotationBase annotation, TextEditState oldState, TextEditState newState)
    {
        _annotation = annotation;
        _oldState = oldState;
        _newState = newState;
    }

    public void Execute() => ApplyState(_newState);

    public void Undo() => ApplyState(_oldState);

    private void ApplyState(TextEditState state)
    {
        _annotation.Color = state.Color;
        switch (_annotation)
        {
            case TextAnnotation ta:
                ta.Text = state.Text;
                ta.FontSize = state.FontSize;
                ta.Position = state.Position;
                break;
            case TextCalloutAnnotation tc:
                tc.Text = state.Text;
                tc.FontSize = state.FontSize;
                tc.TextPosition = state.Position;
                break;
        }
    }
}

public sealed class ClearAllCommand : IAnnotationCommand
{
    private readonly CommandHistory _history;
    private readonly List<AnnotationBase> _snapshot;
    private readonly int _savedBadgeNumber;

    public ClearAllCommand(CommandHistory history)
    {
        _history = history;
        _snapshot = new List<AnnotationBase>(history.Items);
        _savedBadgeNumber = history.NextBadgeNumber;
    }

    public void Execute()
    {
        _history.Items.Clear();
        _history.NextBadgeNumber = 1;
    }

    public void Undo()
    {
        _history.Items.Clear();
        foreach (var item in _snapshot)
            _history.Items.Add(item);
        _history.NextBadgeNumber = _savedBadgeNumber;
    }
}

public sealed class RotateStampCommand : IAnnotationCommand
{
    private readonly Stamps.StampAnnotation _stamp;
    private readonly double _oldAngle;
    private readonly double _newAngle;

    public RotateStampCommand(Stamps.StampAnnotation stamp, double oldAngle, double newAngle)
    {
        _stamp = stamp;
        _oldAngle = oldAngle;
        _newAngle = newAngle;
    }

    public void Execute() => _stamp.RotationDegrees = _newAngle;
    public void Undo() => _stamp.RotationDegrees = _oldAngle;
}

public sealed class ResizeStampCommand : IAnnotationCommand
{
    private readonly Stamps.StampAnnotation _stamp;
    private readonly Rect _oldBounds;
    private readonly Rect _newBounds;

    public ResizeStampCommand(Stamps.StampAnnotation stamp, Rect oldBounds, Rect newBounds)
    {
        _stamp = stamp;
        _oldBounds = oldBounds;
        _newBounds = newBounds;
    }

    public void Execute() => _stamp.Bounds = _newBounds;
    public void Undo() => _stamp.Bounds = _oldBounds;
}

public sealed class EditStampLabelCommand : IAnnotationCommand
{
    private readonly Stamps.StampAnnotation _stamp;
    private readonly string _oldLabel;
    private readonly string _newLabel;
    private readonly System.Windows.Media.Color _oldColor;
    private readonly System.Windows.Media.Color _newColor;

    public EditStampLabelCommand(
        Stamps.StampAnnotation stamp,
        string oldLabel,
        string newLabel,
        System.Windows.Media.Color oldColor,
        System.Windows.Media.Color newColor)
    {
        _stamp = stamp;
        _oldLabel = oldLabel;
        _newLabel = newLabel;
        _oldColor = oldColor;
        _newColor = newColor;
    }

    public void Execute()
    {
        _stamp.Label = _newLabel;
        _stamp.Color = _newColor;
    }

    public void Undo()
    {
        _stamp.Label = _oldLabel;
        _stamp.Color = _oldColor;
    }
}

public readonly record struct AnnotationStyleState(
    System.Windows.Media.Color Color,
    double Thickness,
    double FontSize,
    double Radius)
{
    public static AnnotationStyleState Capture(AnnotationBase item) => item switch
    {
        TextAnnotation t => new(t.Color, t.Thickness, t.FontSize, 0),
        TextCalloutAnnotation tc => new(tc.Color, tc.Thickness, tc.FontSize, 0),
        NumberBadgeAnnotation nb => new(nb.Color, nb.Thickness, 0, nb.Radius),
        _ => new(item.Color, item.Thickness, 0, 0)
    };

    public void Apply(AnnotationBase item)
    {
        item.Color = Color;
        item.Thickness = Thickness;
        switch (item)
        {
            case TextAnnotation t when FontSize > 0:
                t.FontSize = FontSize;
                break;
            case TextCalloutAnnotation tc when FontSize > 0:
                tc.FontSize = FontSize;
                break;
            case NumberBadgeAnnotation nb when Radius > 0:
                nb.Radius = Radius;
                break;
        }
    }
}

public sealed class ChangeAnnotationStyleCommand : IAnnotationCommand
{
    private readonly AnnotationBase _target;
    private readonly AnnotationStyleState _oldStyle;
    private readonly AnnotationStyleState _newStyle;

    public ChangeAnnotationStyleCommand(AnnotationBase target, AnnotationStyleState oldStyle, AnnotationStyleState newStyle)
    {
        _target = target;
        _oldStyle = oldStyle;
        _newStyle = newStyle;
    }

    public void Execute() => _newStyle.Apply(_target);
    public void Undo() => _oldStyle.Apply(_target);
}

public sealed class RotateAnnotationCommand : IAnnotationCommand
{
    private readonly AnnotationBase _target;
    private readonly double _oldAngle;
    private readonly double _newAngle;

    public RotateAnnotationCommand(AnnotationBase target, double oldAngle, double newAngle)
    {
        _target = target;
        _oldAngle = oldAngle;
        _newAngle = newAngle;
    }

    public void Execute() => _target.RotationDegrees = _newAngle;
    public void Undo() => _target.RotationDegrees = _oldAngle;
}

public sealed class TransformAnnotationCommand : IAnnotationCommand
{
    private readonly AnnotationBase _target;
    private readonly object _oldSnapshot;
    private readonly object _newSnapshot;

    public TransformAnnotationCommand(AnnotationBase target, object oldSnapshot, object newSnapshot)
    {
        _target = target;
        _oldSnapshot = oldSnapshot;
        _newSnapshot = newSnapshot;
    }

    public void Execute() => _target.RestoreGeometrySnapshot(_newSnapshot);
    public void Undo() => _target.RestoreGeometrySnapshot(_oldSnapshot);
}
