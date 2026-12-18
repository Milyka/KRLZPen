using KRLZPen.Core.Interop;
using KRLZPen.Core.Models;

namespace KRLZPen.Core.Layers;

/// <summary>
/// A single named annotation layer supporting visibility, lock state, and vector items.
/// </summary>
public sealed class LayerData
{
    public Guid Id { get; } = Guid.NewGuid();
    public int DefaultSequenceNumber { get; }
    public string Name { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsLocked { get; set; }
    public List<CanvasItem> Items { get; } = [];
    public UndoManager Undo { get; }

    public LayerData(string name, UndoManager sharedUndo, int defaultSequenceNumber = 0)
    {
        Name = name;
        Undo = sharedUndo;
        DefaultSequenceNumber = defaultSequenceNumber;
    }

    public string GetDisplayName() =>
        DefaultSequenceNumber > 0 ? LayerContext.FormatDefaultLayerName(DefaultSequenceNumber) : Name;
}

/// <summary>
/// Holds an ordered stack of annotation layers for a single Window-Pin context (Global or a specific HWND).
/// </summary>
public sealed class LayerContext
{
    private int _nextLayerSeq = 2;

    public IntPtr WindowHandle { get; }
    public UndoManager Undo { get; }
    public List<LayerData> Layers { get; } = [];
    public int ActiveLayerIndex { get; set; }
    public int NextStepNumber { get; set; } = 1;

    public static string FormatDefaultLayerName(int seq) =>
        Localization.L.IsRussian ? $"Слой {seq}" : $"Layer {seq}";

    public LayerContext(IntPtr windowHandle)
    {
        WindowHandle = windowHandle;
        Undo = new UndoManager(EnumerateAllLiveItems);
        Layers.Add(new LayerData(FormatDefaultLayerName(1), Undo, defaultSequenceNumber: 1));
    }

    private IEnumerable<CanvasItem> EnumerateAllLiveItems()
    {
        foreach (var layer in Layers)
        {
            foreach (var item in layer.Items)
                yield return item;
        }
    }

    public LayerData ActiveLayer
    {
        get
        {
            if (Layers.Count == 0)
                Layers.Add(new LayerData(FormatDefaultLayerName(1), Undo, defaultSequenceNumber: 1));
            ActiveLayerIndex = Math.Clamp(ActiveLayerIndex, 0, Layers.Count - 1);
            return Layers[ActiveLayerIndex];
        }
    }

    public LayerData CreateNewLayerObject()
    {
        int seq = _nextLayerSeq++;
        return new LayerData(FormatDefaultLayerName(seq), Undo, defaultSequenceNumber: seq);
    }

    public LayerData AddLayer()
    {
        var layer = CreateNewLayerObject();
        Undo.ExecuteAndPush(new AddLayerCommand(this, layer));
        return layer;
    }

    public void DisposeAllItems()
    {
        foreach (var layer in Layers)
        {
            foreach (var item in layer.Items)
                item.Dispose();
            layer.Items.Clear();
        }
        Undo.Clear();
    }
}

public sealed class LayerManager : IDisposable
{
    private readonly LayerContext _globalContext = new(IntPtr.Zero);
    private readonly Dictionary<IntPtr, LayerContext> _windowContexts = [];
    private readonly AppState _state;

    public event Action? ActiveLayerChanged;

    public LayerManager(AppState state)
    {
        _state = state;
        _state.PropertyChanged += OnAppStatePropertyChanged;
    }

    private void OnAppStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.IsWindowPinEnabled))
        {
            SyncStateFromActiveLayer();
            ActiveLayerChanged?.Invoke();
        }
    }

    public IEnumerable<LayerContext> EnumerateAllContexts()
    {
        yield return _globalContext;
        foreach (var ctx in _windowContexts.Values)
            yield return ctx;
    }

    public LayerContext ActiveContext
    {
        get
        {
            if (!_state.IsWindowPinEnabled || _state.PinnedWindowHandle == IntPtr.Zero)
                return _globalContext;

            if (!_windowContexts.TryGetValue(_state.PinnedWindowHandle, out var ctx))
            {
                ctx = new LayerContext(_state.PinnedWindowHandle);
                _windowContexts[_state.PinnedWindowHandle] = ctx;
            }
            return ctx;
        }
    }

    public LayerData ActiveLayer => ActiveContext.ActiveLayer;
    public IReadOnlyList<LayerData> Layers => ActiveContext.Layers;

    public void SyncStateFromActiveLayer()
    {
        var ctx = ActiveContext;
        _state.CanUndo = ctx.Undo.CanUndo;
        _state.CanRedo = ctx.Undo.CanRedo;
        _state.NextStepNumber = ctx.NextStepNumber;
    }

    public void SetPinnedWindow(IntPtr hwnd, string title)
    {
        if (hwnd == IntPtr.Zero)
            return;

        bool changed = _state.PinnedWindowHandle != hwnd;
        _state.PinnedWindowHandle = hwnd;
        _state.PinnedWindowLabel = _state.IsWindowPinEnabled
            ? FormatWindowLabel(title)
            : (Core.Localization.L.IsRussian ? "Глобальный" : "Global");

        if (changed && _state.IsWindowPinEnabled)
        {
            PruneDeadWindows();
            SyncStateFromActiveLayer();
            ActiveLayerChanged?.Invoke();
        }
    }

    public void SetWindowPinMode(bool enabled)
    {
        _state.IsWindowPinEnabled = enabled;
        if (enabled && _state.PinnedWindowHandle != IntPtr.Zero && NativeMethods.IsWindow(_state.PinnedWindowHandle))
        {
            string title = NativeMethods.GetWindowTitle(_state.PinnedWindowHandle);
            _state.PinnedWindowLabel = FormatWindowLabel(title);
        }
        else
        {
            if (enabled && _state.PinnedWindowHandle != IntPtr.Zero && !NativeMethods.IsWindow(_state.PinnedWindowHandle))
                _state.PinnedWindowHandle = IntPtr.Zero;
            _state.PinnedWindowLabel = enabled
                ? (Core.Localization.L.IsRussian ? "Ожидание..." : "Waiting...")
                : (Core.Localization.L.IsRussian ? "Глобальный" : "Global");
        }

        PruneDeadWindows();
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
    }

    public void PruneDeadWindows()
    {
        if (_state.PinnedWindowHandle != IntPtr.Zero && !NativeMethods.IsWindow(_state.PinnedWindowHandle))
        {
            _state.PinnedWindowHandle = IntPtr.Zero;
            if (_state.IsWindowPinEnabled)
                _state.PinnedWindowLabel = Core.Localization.L.IsRussian ? "Ожидание..." : "Waiting...";
        }

        if (_windowContexts.Count == 0)
            return;

        List<IntPtr>? dead = null;
        foreach (var hwnd in _windowContexts.Keys)
        {
            if (!NativeMethods.IsWindow(hwnd))
            {
                dead ??= [];
                dead.Add(hwnd);
            }
        }

        if (dead is null)
            return;

        foreach (var hwnd in dead)
        {
            if (_windowContexts.TryGetValue(hwnd, out var deadCtx))
                deadCtx.DisposeAllItems();
            _windowContexts.Remove(hwnd);
        }
    }

    // Multi-layer operations inside ActiveContext
    public LayerData AddLayer()
    {
        var layer = ActiveContext.AddLayer();
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
        return layer;
    }

    public void SelectLayer(int index)
    {
        var ctx = ActiveContext;
        if (index < 0 || index >= ctx.Layers.Count)
            return;

        ctx.ActiveLayerIndex = index;
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
    }

    public void ToggleLayerVisibility(int index)
    {
        var ctx = ActiveContext;
        if (index < 0 || index >= ctx.Layers.Count)
            return;

        ctx.Layers[index].IsVisible = !ctx.Layers[index].IsVisible;
        ActiveLayerChanged?.Invoke();
    }

    public void ToggleLayerLock(int index)
    {
        var ctx = ActiveContext;
        if (index < 0 || index >= ctx.Layers.Count)
            return;

        ctx.Layers[index].IsLocked = !ctx.Layers[index].IsLocked;
        ActiveLayerChanged?.Invoke();
    }

    public void MoveLayer(int index, int delta)
    {
        var ctx = ActiveContext;
        int target = index + delta;
        if (index < 0 || index >= ctx.Layers.Count || target < 0 || target >= ctx.Layers.Count)
            return;

        ctx.Undo.ExecuteAndPush(new MoveLayerCommand(ctx, index, target));
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
    }

    public void RemoveOrClearLayer(int index)
    {
        var ctx = ActiveContext;
        if (index < 0 || index >= ctx.Layers.Count)
            return;

        if (ctx.Layers.Count == 1)
        {
            ClearLayer(index);
            return;
        }

        var target = ctx.Layers[index];
        if (target.IsLocked)
            return;

        ctx.Undo.ExecuteAndPush(new RemoveLayerCommand(ctx, target, index));
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
    }

    public void ClearLayer(int index)
    {
        var ctx = ActiveContext;
        if (index < 0 || index >= ctx.Layers.Count)
            return;

        var layer = ctx.Layers[index];
        if (layer.IsLocked || layer.Items.Count == 0)
            return;

        ctx.Undo.ExecuteAndPush(new ClearLayerCommand(layer));
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
    }

    public void ClearActiveLayer()
    {
        var layer = ActiveLayer;
        if (layer.IsLocked || layer.Items.Count == 0)
            return;

        ActiveContext.Undo.ExecuteAndPush(new ClearLayerCommand(layer));
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
    }

    public void ClearAllLayers()
    {
        var ctx = ActiveContext;
        var commands = new List<ICanvasCommand>();
        foreach (var layer in ctx.Layers)
        {
            if (layer.IsLocked || layer.Items.Count == 0)
                continue;
            commands.Add(new ClearLayerCommand(layer));
        }

        if (commands.Count == 0)
            return;

        ICanvasCommand batch = commands.Count == 1 ? commands[0] : new CompositeCommand(commands);
        ctx.Undo.ExecuteAndPush(batch);
        SyncStateFromActiveLayer();
        ActiveLayerChanged?.Invoke();
    }

    public bool Undo()
    {
        bool ok = ActiveContext.Undo.Undo();
        if (ok)
        {
            SyncStateFromActiveLayer();
            ActiveLayerChanged?.Invoke();
        }
        return ok;
    }

    public bool Redo()
    {
        bool ok = ActiveContext.Undo.Redo();
        if (ok)
        {
            SyncStateFromActiveLayer();
            ActiveLayerChanged?.Invoke();
        }
        return ok;
    }

    public void ResetStepCounter(int nextNumber = 1)
    {
        ActiveContext.NextStepNumber = Math.Max(1, nextNumber);
        _state.NextStepNumber = ActiveContext.NextStepNumber;
    }

    /// <summary>
    /// Adds a newly placed stamp item to <paramref name="layer"/> and, if auto-increment is active,
    /// groups the NextStepNumber increment into a single atomic Undo/Redo command.
    /// </summary>
    public void AddStampItemUndoable(LayerData layer, CanvasItem stampItem, bool didConsumeCounter, int stepBefore, int stepAfter)
    {
        var ctx = ActiveContext;
        ICanvasCommand addCmd = new AddItemCommand(layer, stampItem);
        if (didConsumeCounter && stepBefore != stepAfter)
        {
            var incCmd = new StepCounterIncrementCommand(ctx, stepBefore, stepAfter);
            ctx.Undo.ExecuteAndPush(new CompositeCommand([addCmd, incCmd]));
        }
        else
        {
            ctx.Undo.ExecuteAndPush(addCmd);
        }
        SyncStateFromActiveLayer();
    }

    public int PeekAndAdvanceStepNumber(out int before, out int after)
    {
        var ctx = ActiveContext;
        before = ctx.NextStepNumber;
        after = before + 1;
        return before;
    }

    public int ConsumeNextStepNumber()
    {
        var ctx = ActiveContext;
        int current = ctx.NextStepNumber;
        ctx.NextStepNumber = current + 1;
        _state.NextStepNumber = ctx.NextStepNumber;
        return current;
    }

    private static string FormatWindowLabel(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return Localization.L.IsRussian ? "Активное окно" : "Active Window";
        const int maxLen = 20;
        return title.Length <= maxLen ? title : string.Concat(title.AsSpan(0, maxLen - 1), "…");
    }

    public void Dispose()
    {
        _state.PropertyChanged -= OnAppStatePropertyChanged;
        _globalContext.DisposeAllItems();
        foreach (var ctx in _windowContexts.Values)
            ctx.DisposeAllItems();
        _windowContexts.Clear();
    }
}
