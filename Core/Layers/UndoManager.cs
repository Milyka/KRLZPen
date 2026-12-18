using KRLZPen.Core.Models;

namespace KRLZPen.Core.Layers;

public interface ICanvasCommand
{
    void Execute();
    void Undo();
    void CollectReferencedItems(HashSet<CanvasItem> collector) { }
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

    public void CollectReferencedItems(HashSet<CanvasItem> collector) => collector.Add(_item);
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

    public void CollectReferencedItems(HashSet<CanvasItem> collector) => collector.Add(_item);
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
    public void CollectReferencedItems(HashSet<CanvasItem> collector) => collector.Add(_item);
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

    public void CollectReferencedItems(HashSet<CanvasItem> collector)
    {
        collector.Add(_originalItem);
        collector.Add(_replacementItem);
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

    public void CollectReferencedItems(HashSet<CanvasItem> collector)
    {
        foreach (var item in _before) collector.Add(item);
        foreach (var item in _after) collector.Add(item);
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

    public void CollectReferencedItems(HashSet<CanvasItem> collector)
    {
        foreach (var item in _previousItems) collector.Add(item);
    }
}

/// <summary>
/// Groups multiple atomic commands (e.g. Clear All Layers) into a single Undo/Redo step.
/// </summary>
public sealed class CompositeCommand : ICanvasCommand
{
    private readonly IReadOnlyList<ICanvasCommand> _commands;

    public CompositeCommand(IReadOnlyList<ICanvasCommand> commands)
    {
        _commands = commands;
    }

    public void Execute()
    {
        for (int i = 0; i < _commands.Count; i++)
            _commands[i].Execute();
    }

    public void Undo()
    {
        for (int i = _commands.Count - 1; i >= 0; i--)
            _commands[i].Undo();
    }

    public void CollectReferencedItems(HashSet<CanvasItem> collector)
    {
        foreach (var cmd in _commands)
            cmd.CollectReferencedItems(collector);
    }
}

/// <summary>
/// Undoable layer addition so adding + deleting + undoing layers never desynchronizes indices.
/// </summary>
public sealed class AddLayerCommand : ICanvasCommand
{
    private readonly LayerContext _context;
    private readonly LayerData _layer;
    private readonly int _previousActiveIndex;

    public AddLayerCommand(LayerContext context, LayerData layer)
    {
        _context = context;
        _layer = layer;
        _previousActiveIndex = context.ActiveLayerIndex;
    }

    public void Execute()
    {
        if (!_context.Layers.Contains(_layer))
            _context.Layers.Add(_layer);
        _context.ActiveLayerIndex = _context.Layers.IndexOf(_layer);
    }

    public void Undo()
    {
        if (_context.Layers.Count > 1)
            _context.Layers.Remove(_layer);
        _context.ActiveLayerIndex = Math.Clamp(_previousActiveIndex, 0, _context.Layers.Count - 1);
    }

    public void CollectReferencedItems(HashSet<CanvasItem> collector)
    {
        foreach (var item in _layer.Items) collector.Add(item);
    }
}

/// <summary>
/// Undoable layer reorder command keeping active layer selection and RemoveLayerCommand ordering consistent.
/// </summary>
public sealed class MoveLayerCommand : ICanvasCommand
{
    private readonly LayerContext _context;
    private readonly int _fromIndex;
    private readonly int _toIndex;

    public MoveLayerCommand(LayerContext context, int fromIndex, int toIndex)
    {
        _context = context;
        _fromIndex = fromIndex;
        _toIndex = toIndex;
    }

    public void Execute() => Move(_fromIndex, _toIndex);
    public void Undo() => Move(_toIndex, _fromIndex);

    private void Move(int src, int dst)
    {
        if (src < 0 || src >= _context.Layers.Count || dst < 0 || dst >= _context.Layers.Count || src == dst)
            return;

        var layer = _context.Layers[src];
        _context.Layers.RemoveAt(src);
        _context.Layers.Insert(dst, layer);

        if (_context.ActiveLayerIndex == src)
            _context.ActiveLayerIndex = dst;
        else if (_context.ActiveLayerIndex == dst)
            _context.ActiveLayerIndex = src;
    }
}

/// <summary>
/// Undoable counter increment so pressing Ctrl+Z after placing a step stamp restores NextStepNumber too.
/// </summary>
public sealed class StepCounterIncrementCommand : ICanvasCommand
{
    private readonly LayerContext _context;
    private readonly int _before;
    private readonly int _after;

    public StepCounterIncrementCommand(LayerContext context, int before, int after)
    {
        _context = context;
        _before = before;
        _after = after;
    }

    public void Execute() => _context.NextStepNumber = _after;
    public void Undo() => _context.NextStepNumber = _before;
}

/// <summary>
/// Undoable layer removal so pressing Ctrl+Z restores the deleted layer and keeps prior history consistent.
/// Orphaned items are disposed safely when evicted from Undo history.
/// </summary>
public sealed class RemoveLayerCommand : ICanvasCommand
{
    private readonly LayerContext _context;
    private readonly LayerData _layer;
    private readonly int _index;
    private readonly int _previousActiveIndex;

    public RemoveLayerCommand(LayerContext context, LayerData layer, int index)
    {
        _context = context;
        _layer = layer;
        _index = index;
        _previousActiveIndex = context.ActiveLayerIndex;
    }

    public void Execute()
    {
        _context.Layers.Remove(_layer);
        if (_context.Layers.Count == 0)
            _context.Layers.Add(new LayerData(LayerContext.FormatDefaultLayerName(1), _context.Undo));
        _context.ActiveLayerIndex = Math.Clamp(_context.ActiveLayerIndex, 0, _context.Layers.Count - 1);
    }

    public void Undo()
    {
        if (!_context.Layers.Contains(_layer))
        {
            int insertAt = Math.Clamp(_index, 0, _context.Layers.Count);
            _context.Layers.Insert(insertAt, _layer);
        }
        _context.ActiveLayerIndex = Math.Clamp(_previousActiveIndex, 0, _context.Layers.Count - 1);
    }

    public void CollectReferencedItems(HashSet<CanvasItem> collector)
    {
        foreach (var item in _layer.Items) collector.Add(item);
    }
}

public sealed class UndoManager
{
    private readonly Stack<ICanvasCommand> _undoStack = new();
    private readonly Stack<ICanvasCommand> _redoStack = new();
    private readonly Func<IEnumerable<CanvasItem>>? _liveItemsProvider;
    private const int MaxHistory = 150;

    public UndoManager(Func<IEnumerable<CanvasItem>>? liveItemsProvider = null)
    {
        _liveItemsProvider = liveItemsProvider;
    }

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

        List<ICanvasCommand>? discarded = null;
        if (_redoStack.Count > 0)
        {
            discarded = [.. _redoStack];
            _redoStack.Clear();
        }

        if (_undoStack.Count > MaxHistory)
        {
            var trimmed = _undoStack.ToArray();
            _undoStack.Clear();
            for (int i = MaxHistory - 1; i >= 0; i--)
                _undoStack.Push(trimmed[i]);

            discarded ??= [];
            for (int i = MaxHistory; i < trimmed.Length; i++)
                discarded.Add(trimmed[i]);
        }

        if (discarded is not null && discarded.Count > 0)
            DisposeUnreferencedItems(discarded);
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
        List<ICanvasCommand>? discarded = null;
        if (_undoStack.Count > 0 || _redoStack.Count > 0)
        {
            discarded = [.. _undoStack, .. _redoStack];
        }
        _undoStack.Clear();
        _redoStack.Clear();
        if (discarded is not null)
            DisposeUnreferencedItems(discarded);
    }

    private void DisposeUnreferencedItems(List<ICanvasCommand> discardedCommands)
    {
        var candidates = new HashSet<CanvasItem>(ReferenceEqualityComparer.Instance);
        foreach (var cmd in discardedCommands)
            cmd.CollectReferencedItems(candidates);

        if (candidates.Count == 0)
            return;

        // Exclude anything still live on any layer or still referenced in active undo/redo history
        var stillReferenced = new HashSet<CanvasItem>(ReferenceEqualityComparer.Instance);
        if (_liveItemsProvider is not null)
        {
            foreach (var live in _liveItemsProvider())
                stillReferenced.Add(live);
        }
        foreach (var cmd in _undoStack)
            cmd.CollectReferencedItems(stillReferenced);
        foreach (var cmd in _redoStack)
            cmd.CollectReferencedItems(stillReferenced);

        foreach (var item in candidates)
        {
            if (!stillReferenced.Contains(item))
                item.Dispose();
        }
    }
}
