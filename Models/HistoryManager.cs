namespace Screenwriter.Models;

public interface IHistoryAction
{
    void Execute(List<AnnotationItem> items);
    void Undo(List<AnnotationItem> items);
}

public sealed class AddAnnotationAction(AnnotationItem item) : IHistoryAction
{
    public void Execute(List<AnnotationItem> items) => items.Add(item);

    public void Undo(List<AnnotationItem> items) => items.Remove(item);
}

public sealed class ReplaceAnnotationAction(AnnotationItem original, AnnotationItem replacement) : IHistoryAction
{
    public void Execute(List<AnnotationItem> items)
    {
        int idx = items.IndexOf(original);
        if (idx >= 0)
        {
            items[idx] = replacement;
        }
        else
        {
            items.Add(replacement);
        }
    }

    public void Undo(List<AnnotationItem> items)
    {
        int idx = items.IndexOf(replacement);
        if (idx >= 0)
        {
            items[idx] = original;
        }
    }
}

public sealed class ReplaceItemsAction(
    List<(int Index, AnnotationItem Item)> removed,
    List<AnnotationItem> added) : IHistoryAction
{
    public void Execute(List<AnnotationItem> items)
    {
        foreach (var (_, item) in removed)
        {
            items.Remove(item);
        }

        items.AddRange(added);
    }

    public void Undo(List<AnnotationItem> items)
    {
        foreach (var item in added)
        {
            items.Remove(item);
        }

        foreach (var (index, item) in removed.OrderBy(r => r.Index))
        {
            int insertAt = Math.Clamp(index, 0, items.Count);
            items.Insert(insertAt, item);
        }
    }
}

public sealed class EraseAnnotationsAction(List<(int Index, AnnotationItem Item)> removed) : IHistoryAction
{
    public void Execute(List<AnnotationItem> items)
    {
        foreach (var (_, item) in removed)
        {
            items.Remove(item);
        }
    }

    public void Undo(List<AnnotationItem> items)
    {
        foreach (var (index, item) in removed.OrderBy(r => r.Index))
        {
            int insertAt = Math.Clamp(index, 0, items.Count);
            items.Insert(insertAt, item);
        }
    }
}

public sealed class ClearCanvasAction(List<AnnotationItem> snapshot) : IHistoryAction
{
    public void Execute(List<AnnotationItem> items) => items.Clear();

    public void Undo(List<AnnotationItem> items)
    {
        items.Clear();
        items.AddRange(snapshot);
    }
}

public sealed class HistoryManager
{
    private readonly Stack<IHistoryAction> _undoStack = new();
    private readonly Stack<IHistoryAction> _redoStack = new();

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public event Action? StateChanged;

    public void PushAndExecute(IHistoryAction action, List<AnnotationItem> items)
    {
        action.Execute(items);
        _undoStack.Push(action);
        _redoStack.Clear();
        StateChanged?.Invoke();
    }

    public void RecordAlreadyExecuted(IHistoryAction action)
    {
        _undoStack.Push(action);
        _redoStack.Clear();
        StateChanged?.Invoke();
    }

    public bool Undo(List<AnnotationItem> items)
    {
        if (_undoStack.Count == 0) return false;
        var action = _undoStack.Pop();
        action.Undo(items);
        _redoStack.Push(action);
        StateChanged?.Invoke();
        return true;
    }

    public bool Redo(List<AnnotationItem> items)
    {
        if (_redoStack.Count == 0) return false;
        var action = _redoStack.Pop();
        action.Execute(items);
        _undoStack.Push(action);
        StateChanged?.Invoke();
        return true;
    }

    public void Reset()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        StateChanged?.Invoke();
    }
}
