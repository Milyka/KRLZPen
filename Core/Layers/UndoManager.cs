using KRLZPen.Core.Models;

namespace KRLZPen.Core.Layers;

public interface ICanvasCommand
{
    void Execute();
    void Undo();
}

public sealed class AddItemCommand : ICanvasCommand
{
    private readonly LayerData _layer;
    private readonly CanvasItem _item;

    public AddItemCommand(LayerData layer, CanvasItem item)
    {
        _layer = layer;
        _item = item;
    }

    public void Execute()
    {
        if (!_layer.Items.Contains(_item))
            _layer.Items.Add(_item);
    }

    public void Undo()
    {
        _layer.Items.Remove(_item);
    }
}

public sealed class RemoveItemCommand : ICanvasCommand
{
    private readonly LayerData _layer;
    private readonly CanvasItem _item;
    private int _removedIndex = -1;

    public RemoveItemCommand(LayerData layer, CanvasItem item)
    {
        _layer = layer;
        _item = item;
    }

    public void Execute()
    {
        _removedIndex = _layer.Items.IndexOf(_item);
        if (_removedIndex >= 0)
            _layer.Items.RemoveAt(_removedIndex);
    }

    public void Undo()
    {
        if (_removedIndex >= 0 && _removedIndex <= _layer.Items.Count)
            _layer.Items.Insert(_removedIndex, _item);
        else if (!_layer.Items.Contains(_item))
            _layer.Items.Add(_item);
    }
}

public sealed class ModifyItemCommand : ICanvasCommand
{
    private readonly CanvasItem _item;
    private readonly object _beforeSnapshot;
    private readonly object _afterSnapshot;

    public ModifyItemCommand(CanvasItem item, object beforeSnapshot, object afterSnapshot)
    {
        _item = item;
        _beforeSnapshot = beforeSnapshot;
        _afterSnapshot = afterSnapshot;
    }

    public void Execute() => _item.RestoreSnapshot(_afterSnapshot);
    public void Undo() => _item.RestoreSnapshot(_beforeSnapshot);
}

public sealed class ReplaceSingleItemCommand : ICanvasCommand
{
    private readonly LayerData _layer;
    private readonly CanvasItem _originalItem;
    private readonly CanvasItem _replacementItem;

    public ReplaceSingleItemCommand(LayerData layer, CanvasItem originalItem, CanvasItem replacementItem)
    {
        _layer = layer;
        _originalItem = originalItem;
        _replacementItem = replacementItem;
    }

    public void Execute()
    {
        int idx = _layer.Items.IndexOf(_originalItem);
        if (idx >= 0)
            _layer.Items[idx] = _replacementItem;
        else if (!_layer.Items.Contains(_replacementItem))
            _layer.Items.Add(_replacementItem);
    }

    public void Undo()
    {
        int idx = _layer.Items.IndexOf(_replacementItem);
        if (idx >= 0)
            _layer.Items[idx] = _originalItem;
        else if (!_layer.Items.Contains(_originalItem))
            _layer.Items.Add(_originalItem);
    }
}

public sealed class ReplaceLayerItemsCommand : ICanvasCommand
{
    private readonly LayerData _layer;
    private readonly List<CanvasItem> _before;
    private readonly List<CanvasItem> _after;

    public ReplaceLayerItemsCommand(LayerData layer, List<CanvasItem> before, List<CanvasItem> after)
    {
        _layer = layer;
        _before = before;
        _after = after;
    }

    public void Execute()
    {
        _layer.Items.Clear();
        _layer.Items.AddRange(_after);
    }

    public void Undo()
    {
        _layer.Items.Clear();
        _layer.Items.AddRange(_before);
    }
}

public sealed class ClearLayerCommand : ICanvasCommand
{
    private readonly LayerData _layer;
    private readonly List<CanvasItem> _previousItems;

    public ClearLayerCommand(LayerData layer)
    {
        _layer = layer;
        _previousItems = [.. layer.Items];
    }

    public void Execute() => _layer.Items.Clear();

    public void Undo()
    {
        _layer.Items.Clear();
        _layer.Items.AddRange(_previousItems);
    }
}

public sealed class UndoManager
{
    private readonly Stack<ICanvasCommand> _undoStack = new();
    private readonly Stack<ICanvasCommand> _redoStack = new();
    private const int MaxHistory = 150;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public void ExecuteAndPush(ICanvasCommand command)
    {
        command.Execute();
        PushExecuted(command);
    }

    public void PushExecuted(ICanvasCommand command)
    {
        _undoStack.Push(command);
        _redoStack.Clear();

        if (_undoStack.Count > MaxHistory)
        {
            var trimmed = _undoStack.ToArray();
            _undoStack.Clear();
            for (int i = MaxHistory - 1; i >= 0; i--)
                _undoStack.Push(trimmed[i]);
        }
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0)
            return false;

        var cmd = _undoStack.Pop();
        cmd.Undo();
        _redoStack.Push(cmd);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0)
            return false;

        var cmd = _redoStack.Pop();
        cmd.Execute();
        _undoStack.Push(cmd);
        return true;
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }
}
