using System.Text;
using System.Windows.Input;
using KRLZPen.Core.Interop;

namespace KRLZPen.Core.Models;

/// <summary>
/// Represents a single Win32 global hotkey binding (modifiers + virtual key) with
/// clean human-readable formatting, IME/System key unwrapping, and safety validation.
/// </summary>
public readonly record struct KeyBindingSpec(uint Modifiers, uint VirtualKey)
{
    private const uint AllValidModifiers =
        NativeMethods.MOD_ALT | NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_WIN;

    public static readonly KeyBindingSpec Empty = new(0, 0);
    public bool IsEmpty => VirtualKey == 0;

    public string ToDisplayString()
    {
        if (IsEmpty)
            return "—";

        var sb = new StringBuilder();
        if ((Modifiers & NativeMethods.MOD_CONTROL) != 0) sb.Append("Ctrl+");
        if ((Modifiers & NativeMethods.MOD_ALT) != 0) sb.Append("Alt+");
        if ((Modifiers & NativeMethods.MOD_SHIFT) != 0) sb.Append("Shift+");
        if ((Modifiers & NativeMethods.MOD_WIN) != 0) sb.Append("Win+");

        sb.Append(FormatVirtualKey(VirtualKey));
        return sb.ToString();
    }

    public string ToConfigToken() => IsEmpty ? "NONE" : $"{Modifiers}:{VirtualKey}";

    public static bool IsValidVirtualKeyAndModifiers(uint cleanMods, uint vk)
    {
        if (vk is 0 or > 0xFE)
            return false;

        // Reject IME VK_PROCESSKEY (0xE5), Escape (0x1B, reserved for context cancel), and lone modifier VKs
        if (vk is 0xE5 or 0x1B or (>= 0x10 and <= 0x12) or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5))
            return false;

        if (cleanMods == 0)
        {
            // Standalone (unmodified) bindings: allow F1..F11 (0x70..0x7A), F13..F24 (0x7C..0x87),
            // Pause (0x13), ScrollLock (0x91), and Insert (0x2D). Bare F12 (0x7B) is OS-reserved by Windows.
            bool isSafeFunctionKey = (vk is >= 0x70 and <= 0x7A) || (vk is >= 0x7C and <= 0x87);
            bool isSafeStandaloneKey = isSafeFunctionKey || vk is 0x13 or 0x91 or 0x2D;
            if (!isSafeStandaloneKey)
                return false;
        }

        return true;
    }

    public static bool TryParseConfigToken(string? token, out KeyBindingSpec spec)
    {
        spec = Empty;
        if (string.IsNullOrWhiteSpace(token))
            return false;

        if (string.Equals(token.Trim(), "NONE", StringComparison.OrdinalIgnoreCase))
        {
            spec = Empty;
            return true;
        }

        var parts = token.Split(':');
        if (parts.Length == 2 &&
            uint.TryParse(parts[0], out uint mods) &&
            uint.TryParse(parts[1], out uint vk))
        {
            uint cleanMods = mods & AllValidModifiers;
            if (IsValidVirtualKeyAndModifiers(cleanMods, vk))
            {
                spec = new KeyBindingSpec(cleanMods, vk);
                return true;
            }
        }
        return false;
    }

    public static Key UnwrapKeyEvent(KeyEventArgs e)
    {
        Key key = e.Key;
        if (key == Key.System)
            key = e.SystemKey;
        else if (key == Key.ImeProcessed)
            key = e.ImeProcessedKey;
        else if (key == Key.DeadCharProcessed)
            key = e.DeadCharProcessedKey;
        return key;
    }

    public static KeyBindingSpec FromWpfKey(ModifierKeys modifiers, Key key)
    {
        // Ignore lone modifier or special wrapper presses
        if (key is Key.System or Key.ImeProcessed or Key.DeadCharProcessed
            or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None)
        {
            return Empty;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || vk > 0xFE)
            return Empty;

        uint mods = 0;
        if ((modifiers & ModifierKeys.Control) != 0) mods |= NativeMethods.MOD_CONTROL;
        if ((modifiers & ModifierKeys.Alt) != 0) mods |= NativeMethods.MOD_ALT;
        if ((modifiers & ModifierKeys.Shift) != 0) mods |= NativeMethods.MOD_SHIFT;
        if ((modifiers & ModifierKeys.Windows) != 0) mods |= NativeMethods.MOD_WIN;

        return IsValidVirtualKeyAndModifiers(mods, (uint)vk)
            ? new KeyBindingSpec(mods, (uint)vk)
            : Empty;
    }

    public static string FormatVirtualKey(uint vk)
    {
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}"; // F1..F24

        return vk switch
        {
            0xC0 => "~",
            0xBD => "-",
            0xBB => "=",
            0xDB => "[",
            0xDD => "]",
            0xDC => "\\",
            0xBA => ";",
            0xDE => "'",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            0x20 => "Space",
            0x2E => "Del",
            0x2D => "Ins",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PgUp",
            0x22 => "PgDn",
            0x13 => "Pause",
            0x91 => "ScrollLock",
            0x09 => "Tab",
            0x08 => "Backspace",
            0x1B => "Esc",
            _ => KeyInterop.KeyFromVirtualKey((int)vk).ToString()
        };
    }
}

/// <summary>
/// Stores all user-customizable global hotkeys, detects conflicts and gaming WASD hazards,
/// and notifies HotkeyManager, Toolbar tooltips, and the human Shortcuts Guide immediately on change.
/// </summary>
public sealed class KeyBindingConfig
{
    public static readonly HotkeyAction[] RemappableActions =
    [
        HotkeyAction.ToggleDrawMode,
        HotkeyAction.ToggleHideDrawings,
        HotkeyAction.ToggleGamingSafeMode,
        HotkeyAction.ToolSelect,
        HotkeyAction.ToolPencil,
        HotkeyAction.ToolPaintBrush,
        HotkeyAction.ToolEraser,
        HotkeyAction.ToolShape,
        HotkeyAction.ToolMarks,
        HotkeyAction.ToolText,
        HotkeyAction.ToolLaser,
        HotkeyAction.ToggleSpotlight,
        HotkeyAction.ToggleZoom,
        HotkeyAction.ClearLayer
    ];

    private readonly Dictionary<HotkeyAction, KeyBindingSpec> _bindings = new();

    public event Action? BindingsChanged;

    public static KeyBindingConfig CreateDefault()
    {
        var cfg = new KeyBindingConfig();
        cfg.ApplyDefaultPreset(notify: false);
        return cfg;
    }

    public KeyBindingSpec GetBinding(HotkeyAction action) =>
        _bindings.TryGetValue(action, out var spec) ? spec : KeyBindingSpec.Empty;

    public string GetDisplay(HotkeyAction action) => GetBinding(action).ToDisplayString();

    public HotkeyAction? FindConflict(HotkeyAction targetAction, KeyBindingSpec candidate)
    {
        if (candidate.IsEmpty)
            return null;

        foreach (var kv in _bindings)
        {
            if (kv.Key != targetAction && !kv.Value.IsEmpty && kv.Value == candidate)
                return kv.Key;
        }
        return null;
    }

    public void SetBinding(HotkeyAction action, KeyBindingSpec spec, bool clearConflicts = true)
    {
        if (!spec.IsEmpty && !KeyBindingSpec.IsValidVirtualKeyAndModifiers(spec.Modifiers, spec.VirtualKey))
            return;

        if (clearConflicts && !spec.IsEmpty)
        {
            foreach (var key in _bindings.Keys.ToList())
            {
                if (key != action && _bindings[key] == spec)
                    _bindings[key] = KeyBindingSpec.Empty;
            }
        }

        _bindings[action] = spec;
        BindingsChanged?.Invoke();
    }

    public void ApplyDefaultPreset(bool notify = true)
    {
        const uint cs = NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT;
        const uint altShift = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
        const uint csa = NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT;

        _bindings[HotkeyAction.ToggleDrawMode] = new(cs, NativeMethods.VK_D);
        _bindings[HotkeyAction.ToggleHideDrawings] = new(cs, 0x48); // H
        _bindings[HotkeyAction.ToggleGamingSafeMode] = new(altShift, 0x47); // G
        _bindings[HotkeyAction.ToolSelect] = new(cs, NativeMethods.VK_1);
        _bindings[HotkeyAction.ToolPencil] = new(cs, NativeMethods.VK_2);
        _bindings[HotkeyAction.ToolPaintBrush] = new(cs, NativeMethods.VK_3);
        _bindings[HotkeyAction.ToolEraser] = new(cs, NativeMethods.VK_4);
        _bindings[HotkeyAction.ToolShape] = new(cs, NativeMethods.VK_5);
        _bindings[HotkeyAction.ToolMarks] = new(cs, NativeMethods.VK_6);
        _bindings[HotkeyAction.ToolText] = new(cs, NativeMethods.VK_7);
        _bindings[HotkeyAction.ToolLaser] = new(cs, NativeMethods.VK_8);
        _bindings[HotkeyAction.ToggleSpotlight] = new(cs, NativeMethods.VK_S);
        _bindings[HotkeyAction.ToggleZoom] = new(cs, NativeMethods.VK_Z);
        _bindings[HotkeyAction.ClearLayer] = new(cs, NativeMethods.VK_C);
        _bindings[HotkeyAction.ShowAuthorSignature] = new(csa, NativeMethods.VK_K);

        if (notify)
            BindingsChanged?.Invoke();
    }

    /// <summary>
    /// Gaming-friendly preset with zero Ctrl/Shift+WASD / 1..8 collisions so crouching,
    /// sprinting, strafing, and switching weapons in shooters/MMOs can never trigger drawing!
    /// </summary>
    public void ApplyGamingSafePreset(bool notify = true)
    {
        const uint alt = NativeMethods.MOD_ALT;
        const uint altShift = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
        const uint csa = NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT;

        _bindings[HotkeyAction.ToggleDrawMode] = new(0, 0x77); // F8
        _bindings[HotkeyAction.ToggleHideDrawings] = new(0, 0x78); // F9
        _bindings[HotkeyAction.ToggleGamingSafeMode] = new(0, 0x79); // F10
        _bindings[HotkeyAction.ToolSelect] = new(alt, NativeMethods.VK_1);
        _bindings[HotkeyAction.ToolPencil] = new(alt, NativeMethods.VK_2);
        _bindings[HotkeyAction.ToolPaintBrush] = new(alt, NativeMethods.VK_3);
        _bindings[HotkeyAction.ToolEraser] = new(alt, NativeMethods.VK_4);
        _bindings[HotkeyAction.ToolShape] = new(alt, NativeMethods.VK_5);
        _bindings[HotkeyAction.ToolMarks] = new(alt, NativeMethods.VK_6);
        _bindings[HotkeyAction.ToolText] = new(alt, NativeMethods.VK_7);
        _bindings[HotkeyAction.ToolLaser] = new(alt, NativeMethods.VK_8);
        _bindings[HotkeyAction.ToggleSpotlight] = new(altShift, 0x74); // Alt+Shift+F5
        _bindings[HotkeyAction.ToggleZoom] = new(altShift, 0x75); // Alt+Shift+F6
        _bindings[HotkeyAction.ClearLayer] = new(altShift, 0x2E); // Alt+Shift+Del
        _bindings[HotkeyAction.ShowAuthorSignature] = new(csa, NativeMethods.VK_K);

        if (notify)
            BindingsChanged?.Invoke();
    }

    public bool MatchesGamingSafePreset()
    {
        var probe = new KeyBindingConfig();
        probe.ApplyGamingSafePreset(notify: false);
        foreach (var action in RemappableActions)
        {
            if (GetBinding(action) != probe.GetBinding(action))
                return false;
        }
        return true;
    }

    public bool MatchesDefaultPreset()
    {
        var probe = CreateDefault();
        foreach (var action in RemappableActions)
        {
            if (GetBinding(action) != probe.GetBinding(action))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Returns true if this shortcut is likely to be accidentally pressed while gaming
    /// (Ctrl, Shift, or Ctrl+Shift without Alt/Win combined with WASD/QERFGVZXC/Space/Tab/0..9).
    /// </summary>
    public static bool IsGamingHazard(KeyBindingSpec spec)
    {
        if (spec.IsEmpty)
            return false;

        if ((spec.Modifiers & (NativeMethods.MOD_ALT | NativeMethods.MOD_WIN)) != 0)
            return false;

        bool hasCtrlOrShift = (spec.Modifiers & (NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT)) != 0;
        if (!hasCtrlOrShift)
            return false;

        uint vk = spec.VirtualKey;
        return vk is 0x57 /* W */ or 0x41 /* A */ or 0x53 /* S */ or 0x44 /* D */
            or 0x51 /* Q */ or 0x45 /* E */ or 0x52 /* R */ or 0x46 /* F */ or 0x47 /* G */ or 0x56 /* V */
            or 0x43 /* C */ or 0x5A /* Z */ or 0x58 /* X */
            or 0x20 /* Space */ or 0x09 /* Tab */
            or (>= 0x30 and <= 0x39); // 0..9
    }

    public Dictionary<string, string> ExportToMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in RemappableActions)
            map[action.ToString()] = GetBinding(action).ToConfigToken();

        var sig = GetBinding(HotkeyAction.ShowAuthorSignature);
        if (sig.IsEmpty)
            map[HotkeyAction.ShowAuthorSignature.ToString()] = sig.ToConfigToken();

        return map;
    }

    public void ImportFromMap(Dictionary<string, string>? map, bool notify = false)
    {
        ApplyDefaultPreset(notify: false);
        if (map is not null)
        {
            foreach (var kv in map)
            {
                if (Enum.TryParse<HotkeyAction>(kv.Key, ignoreCase: true, out var action) &&
                    Enum.IsDefined(action) &&
                    action != HotkeyAction.Escape &&
                    KeyBindingSpec.TryParseConfigToken(kv.Value, out var spec))
                {
                    if (!spec.IsEmpty)
                    {
                        foreach (var existingKey in _bindings.Keys.ToList())
                        {
                            if (existingKey != action && _bindings[existingKey] == spec)
                                _bindings[existingKey] = KeyBindingSpec.Empty;
                        }
                    }
                    _bindings[action] = spec;
                }
            }
        }
        if (notify)
            BindingsChanged?.Invoke();
    }
}
