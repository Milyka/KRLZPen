using System.Windows.Interop;
using KRLZPen.Core.Models;

namespace KRLZPen.Core.Interop;

public enum HotkeyAction
{
    ToggleDrawMode = 100,
    ToolSelect = 101,
    ToolPencil = 102,
    ToolPaintBrush = 103,
    ToolEraser = 104,
    ToolShape = 105,
    ToolMarks = 106,
    ToolText = 107,
    ToolLaser = 108,
    ToggleSpotlight = 109,
    ToggleZoom = 110,
    ClearLayer = 111,
    Escape = 112,
    ShowAuthorSignature = 113,
    ToggleHideDrawings = 114,
    ToggleGamingSafeMode = 115
}

/// <summary>
/// Manages global Win32 RegisterHotKey bindings with live re-registration on remap,
/// Gaming Safe Mode filtering (prevents accidental focus-hijacking during games),
/// and safe cleanup on exit.
/// Escape is registered dynamically ONLY while the overlay is interactive so it never steals
/// Escape from games or other applications during Click-Through Mode.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private readonly List<int> _registeredIds = [];
    private readonly HashSet<HotkeyAction> _failedActions = [];
    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _escapeRegistered;
    private bool _suspended;
    private KeyBindingConfig? _lastConfig;
    private bool _lastGamingSafeMode;
    private bool _lastIsDrawModeActive;
    private bool _desiredEscapeEnabled;
    private bool _disposed;

    public IReadOnlyCollection<HotkeyAction> FailedActions => _failedActions;
    public event Action<HotkeyAction>? HotkeyPressed;

    public void Attach(IntPtr hwnd, KeyBindingConfig? config = null, bool gamingSafeMode = false, bool isDrawModeActive = false)
    {
        if (_hwnd != IntPtr.Zero || hwnd == IntPtr.Zero)
            return;

        _hwnd = hwnd;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        ApplyBindings(config ?? KeyBindingConfig.CreateDefault(), gamingSafeMode, isDrawModeActive);
    }

    /// <summary>
    /// Dynamically unregisters old bindings and registers the active KeyBindingConfig.
    /// When <paramref name="gamingSafeMode"/> is true, any binding flagged as a WASD/FPS hazard
    /// (such as Ctrl+Shift+D/S/1..8) is skipped while in click-through mode so it can never hijack a match,
    /// while preserving ToggleDrawMode whenever Draw Mode is currently active so the user can always exit!
    /// </summary>
    public void ApplyBindings(KeyBindingConfig config, bool gamingSafeMode, bool isDrawModeActive = false)
    {
        _lastConfig = config;
        _lastGamingSafeMode = gamingSafeMode;
        _lastIsDrawModeActive = isDrawModeActive;

        if (_disposed || _hwnd == IntPtr.Zero)
            return;

        foreach (int id in _registeredIds)
            _ = NativeMethods.UnregisterHotKey(_hwnd, id);
        _registeredIds.Clear();
        _failedActions.Clear();

        if (_suspended)
            return;

        foreach (var action in KeyBindingConfig.RemappableActions)
        {
            var spec = config.GetBinding(action);
            if (spec.IsEmpty)
                continue;

            bool keepToggleDrawToExit = isDrawModeActive && action == HotkeyAction.ToggleDrawMode;
            if (gamingSafeMode && !keepToggleDrawToExit && action != HotkeyAction.ToggleGamingSafeMode && KeyBindingConfig.IsGamingHazard(spec))
                continue;

            int id = (int)action;
            uint mods = spec.Modifiers | NativeMethods.MOD_NOREPEAT;
            if (NativeMethods.RegisterHotKey(_hwnd, id, mods, spec.VirtualKey))
                _registeredIds.Add(id);
            else
                _failedActions.Add(action);
        }

        // Hidden author signature shortcut (non-WASD)
        var sigSpec = config.GetBinding(HotkeyAction.ShowAuthorSignature);
        if (!sigSpec.IsEmpty)
        {
            int sigId = (int)HotkeyAction.ShowAuthorSignature;
            if (NativeMethods.RegisterHotKey(_hwnd, sigId, sigSpec.Modifiers | NativeMethods.MOD_NOREPEAT, sigSpec.VirtualKey))
                _registeredIds.Add(sigId);
        }
    }

    /// <summary>
    /// Temporarily suspends all global hotkeys (including Escape) while the user is capturing
    /// a new keybinding in Settings, so pressing Escape or an existing shortcut never hijacks capture.
    /// </summary>
    public void SetSuspended(bool suspended)
    {
        if (_disposed || _hwnd == IntPtr.Zero || _suspended == suspended)
            return;

        _suspended = suspended;
        if (suspended)
        {
            foreach (int id in _registeredIds)
                _ = NativeMethods.UnregisterHotKey(_hwnd, id);
            _registeredIds.Clear();

            if (_escapeRegistered)
            {
                _ = NativeMethods.UnregisterHotKey(_hwnd, (int)HotkeyAction.Escape);
                _escapeRegistered = false;
            }
        }
        else
        {
            if (_lastConfig is not null)
                ApplyBindings(_lastConfig, _lastGamingSafeMode, _lastIsDrawModeActive);
            if (_desiredEscapeEnabled)
                SetEscapeCaptureEnabled(true);
        }
    }

    public void SetEscapeCaptureEnabled(bool enabled)
    {
        _desiredEscapeEnabled = enabled;
        if (_disposed || _hwnd == IntPtr.Zero)
            return;

        bool actualEnabled = enabled && !_suspended;
        if (_escapeRegistered == actualEnabled)
            return;

        int escId = (int)HotkeyAction.Escape;
        if (actualEnabled)
        {
            if (NativeMethods.RegisterHotKey(_hwnd, escId, NativeMethods.MOD_NOREPEAT, NativeMethods.VK_ESCAPE))
                _escapeRegistered = true;
        }
        else
        {
            _ = NativeMethods.UnregisterHotKey(_hwnd, escId);
            _escapeRegistered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = unchecked((int)(long)wParam);
            if (Enum.IsDefined(typeof(HotkeyAction), id))
            {
                HotkeyPressed?.Invoke((HotkeyAction)id);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            foreach (int id in _registeredIds)
                _ = NativeMethods.UnregisterHotKey(_hwnd, id);
            _registeredIds.Clear();

            if (_escapeRegistered)
            {
                _ = NativeMethods.UnregisterHotKey(_hwnd, (int)HotkeyAction.Escape);
                _escapeRegistered = false;
            }
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _hwnd = IntPtr.Zero;
    }
}
