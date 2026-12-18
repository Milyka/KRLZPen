namespace KRLZPen.Core.Interop;

/// <summary>
/// Tracks the active external foreground window via Win32 SetWinEventHook,
/// explicitly ignoring KRLZ Pen's own OverlayWindow and ToolbarWindow handles.
/// Hooks are installed lazily ONLY when Window-Pin is active so zero global hooks run during gaming.
/// </summary>
public sealed class WindowTracker : IDisposable
{
    private readonly HashSet<IntPtr> _ignoredHandles = [];
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly NativeMethods.WinEventDelegate _eventCallback;

    private IntPtr _foregroundHook;
    private IntPtr _nameChangeHook;
    private IntPtr _currentExternalHwnd;
    private bool _disposed;

    public bool IsRunning => _foregroundHook != IntPtr.Zero;

    public event Action<IntPtr, string>? ActiveWindowChanged;

    public WindowTracker()
    {
        // Keep a strong reference to the delegate so GC never collects it while hooked
        _eventCallback = OnWinEvent;
    }

    public void IgnoreHandle(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
            _ignoredHandles.Add(hwnd);
    }

    public void Start()
    {
        if (_disposed || _foregroundHook != IntPtr.Zero)
            return;

        _foregroundHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _eventCallback,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _nameChangeHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_NAMECHANGE,
            NativeMethods.EVENT_OBJECT_NAMECHANGE,
            IntPtr.Zero,
            _eventCallback,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        // Seed initial foreground window
        var current = NativeMethods.GetForegroundWindow();
        if (IsValidExternalWindow(current))
        {
            _currentExternalHwnd = current;
            ActiveWindowChanged?.Invoke(current, NativeMethods.GetWindowTitle(current));
        }
    }

    public void Stop()
    {
        if (_foregroundHook != IntPtr.Zero)
        {
            _ = NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        if (_nameChangeHook != IntPtr.Zero)
        {
            _ = NativeMethods.UnhookWinEvent(_nameChangeHook);
            _nameChangeHook = IntPtr.Zero;
        }
        _currentExternalHwnd = IntPtr.Zero;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero)
            return;

        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            if (!IsValidExternalWindow(hwnd))
                return;

            _currentExternalHwnd = hwnd;
            string title = NativeMethods.GetWindowTitle(hwnd);
            ActiveWindowChanged?.Invoke(hwnd, title);
        }
        else if (eventType == NativeMethods.EVENT_OBJECT_NAMECHANGE && idObject == 0 && idChild == 0)
        {
            if (hwnd == _currentExternalHwnd && IsValidExternalWindow(hwnd))
            {
                string title = NativeMethods.GetWindowTitle(hwnd);
                ActiveWindowChanged?.Invoke(hwnd, title);
            }
        }
    }

    private static readonly HashSet<string> IgnoredShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd",
        "ForegroundStaging",
        "Progman",
        "WorkerW",
        "DV2ControlHost"
    };

    private bool IsValidExternalWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _ignoredHandles.Contains(hwnd))
            return false;

        if (!NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
            return false;

        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _ownProcessId)
            return false;

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((exStyle & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0)
            return false;

        string cls = NativeMethods.GetWindowClassName(hwnd);
        if (!string.IsNullOrEmpty(cls) && IgnoredShellClasses.Contains(cls))
            return false;

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Stop();
    }
}
