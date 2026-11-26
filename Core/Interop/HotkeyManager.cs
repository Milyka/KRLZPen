using System.Windows.Interop;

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
    ShowAuthorSignature = 113
}

/// <summary>
/// Manages global Win32 RegisterHotKey bindings with safe cleanup on exit.
/// Escape is registered dynamically ONLY while the overlay is interactive so it never steals
/// Escape from games or other applications during Click-Through Mode.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private readonly List<int> _registeredIds = [];
    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _escapeRegistered;
    private bool _disposed;

    public event Action<HotkeyAction>? HotkeyPressed;

    public void Attach(IntPtr hwnd)
    {
        if (_hwnd != IntPtr.Zero || hwnd == IntPtr.Zero)
            return;

        _hwnd = hwnd;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        const uint ctrlShift = NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_NOREPEAT;

        Register(HotkeyAction.ToggleDrawMode, ctrlShift, NativeMethods.VK_D);
        Register(HotkeyAction.ToolSelect, ctrlShift, NativeMethods.VK_1);
        Register(HotkeyAction.ToolPencil, ctrlShift, NativeMethods.VK_2);
        Register(HotkeyAction.ToolPaintBrush, ctrlShift, NativeMethods.VK_3);
        Register(HotkeyAction.ToolEraser, ctrlShift, NativeMethods.VK_4);
        Register(HotkeyAction.ToolShape, ctrlShift, NativeMethods.VK_5);
        Register(HotkeyAction.ToolMarks, ctrlShift, NativeMethods.VK_6);
        Register(HotkeyAction.ToolText, ctrlShift, NativeMethods.VK_7);
        Register(HotkeyAction.ToolLaser, ctrlShift, NativeMethods.VK_8);
        Register(HotkeyAction.ToggleSpotlight, ctrlShift, NativeMethods.VK_S);
        Register(HotkeyAction.ToggleZoom, ctrlShift, NativeMethods.VK_Z);
        Register(HotkeyAction.ClearLayer, ctrlShift, NativeMethods.VK_C);

        const uint ctrlShiftAlt = NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT;
        Register(HotkeyAction.ShowAuthorSignature, ctrlShiftAlt, NativeMethods.VK_K);
    }

    public void SetEscapeCaptureEnabled(bool enabled)
    {
        if (_disposed || _hwnd == IntPtr.Zero || _escapeRegistered == enabled)
            return;

        int escId = (int)HotkeyAction.Escape;
        if (enabled)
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

    private void Register(HotkeyAction action, uint modifiers, uint vk)
    {
        int id = (int)action;
        if (NativeMethods.RegisterHotKey(_hwnd, id, modifiers, vk))
            _registeredIds.Add(id);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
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
