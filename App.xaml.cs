using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using KRLZPen.Core.Diagnostics;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Layers;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Online;
using KRLZPen.Core.Persistence;
using KRLZPen.Core.Security;
using KRLZPen.UI;

namespace KRLZPen;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\KRLZPen_SingleInstance_v1";
    private static readonly uint ShowToolbarMessage = NativeMethods.RegisterWindowMessage("KRLZPen_ShowToolbar_v1");

    private readonly CancellationTokenSource _shutdownCts = new();
    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private HwndSource? _broadcastHookSource;

    private AppState? _state;
    private LayerManager? _layerManager;
    private ScreenCaptureService? _screenCapture;
    private WindowTracker? _windowTracker;
    private HotkeyManager? _hotkeyManager;
    private TrayIconManager? _trayIcon;
    private OverlayWindow? _overlayWindow;
    private PopoverWindow? _popoverWindow;
    private SideSlidersWindow? _sideSlidersWindow;
    private ToolbarWindow? _toolbarWindow;
    private AuthorSignatureWindow? _authorSignatureWindow;
    private SettingsHubWindow? _settingsHubWindow;
    private GuestLobbyWindow? _guestLobbyWindow;
    private OnlineAuthService? _onlineAuth;
    private LobbySyncService? _lobbySync;

    private bool _lastGamingSafeMode;
    private bool _lastDrawModeForHotkeys;
    private bool _wasToolbarVisibleBeforeGuest = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        WireGlobalExceptionHandlers();

        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out _ownsInstanceMutex);
        }
        catch (AbandonedMutexException)
        {
            _ownsInstanceMutex = true;
        }
        catch
        {
            _ownsInstanceMutex = true;
        }

        if (!_ownsInstanceMutex)
        {
            if (ShowToolbarMessage != 0)
                _ = NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, ShowToolbarMessage, IntPtr.Zero, IntPtr.Zero);
            Shutdown();
            return;
        }

        GuestLobbyWindow.IsAppShuttingDown = false;
        StartupRegistrationService.RefreshRegisteredPathIfPresent();
        BuildIntegrityService.WarmUpAsync();
        base.OnStartup(e);

        _state = new AppState();
        var loadedSettings = SettingsStore.Load();
        SettingsStore.ApplyToState(loadedSettings, _state);

        bool startedFromWindowsLogon = e.Args.Any(a =>
            string.Equals(a, StartupRegistrationService.StartupArg, StringComparison.OrdinalIgnoreCase));
        if (startedFromWindowsLogon || _state.IsGamingSafeModeEnabled)
            _state.IsDrawMode = false;

        L.SetLanguage(_state.LanguageCode);
        FluentThemeManager.ApplyTheme(_state);
        _layerManager = new LayerManager(_state);
        _screenCapture = new ScreenCaptureService();
        _windowTracker = new WindowTracker();
        _hotkeyManager = new HotkeyManager();
        _trayIcon = new TrayIconManager();
        _onlineAuth = new OnlineAuthService();
        _lobbySync = new LobbySyncService(_onlineAuth);

        _overlayWindow = new OverlayWindow(_state, _layerManager);
        _overlayWindow.AttachOnlineServices(_onlineAuth, _lobbySync);
        _overlayWindow.SetZoomCaptureProvider((_, zoom, dpi) =>
            _screenCapture.CaptureAroundCursor(118f, zoom, dpi));

        _popoverWindow = new PopoverWindow(_state);
        _sideSlidersWindow = new SideSlidersWindow(_state, _overlayWindow);
        _toolbarWindow = new ToolbarWindow(
            _state,
            _layerManager,
            _overlayWindow,
            _popoverWindow,
            _sideSlidersWindow,
            loadedSettings.ToolbarLeft,
            loadedSettings.ToolbarTop,
            SaveCurrentSettings,
            _onlineAuth,
            _lobbySync,
            OpenSettingsHub,
            EnterGuestLobbyMode);

        _ = _onlineAuth.TryRestoreSessionAsync(_shutdownCts.Token);

        _overlayWindow.CanvasInteractionStarted += () => _toolbarWindow.ClosePopover(immediate: true);

        _overlayWindow.Show();
        _toolbarWindow.Owner = _overlayWindow;
        _toolbarWindow.Show();
        _popoverWindow.Owner = _toolbarWindow;
        _sideSlidersWindow.Owner = _toolbarWindow;

        _windowTracker.IgnoreHandle(_overlayWindow.Handle);
        _windowTracker.IgnoreHandle(_toolbarWindow.Handle);
        _popoverWindow.SourceInitialized += (_, _) => _windowTracker.IgnoreHandle(_popoverWindow.Handle);
        _sideSlidersWindow.SourceInitialized += (_, _) => _windowTracker.IgnoreHandle(_sideSlidersWindow.Handle);
        _windowTracker.ActiveWindowChanged += OnExternalWindowChanged;

        // Start global WinEventHook LAZILY only if Window-Pin is actually enabled (zero game overhead when off!)
        if (_state.IsWindowPinEnabled)
            _windowTracker.Start();

        _broadcastHookSource = HwndSource.FromHwnd(_overlayWindow.Handle);
        _broadcastHookSource?.AddHook(OnBroadcastWndProc);

        _lastGamingSafeMode = _state.IsGamingSafeModeEnabled;
        _lastDrawModeForHotkeys = _state.IsDrawMode;
        _hotkeyManager.Attach(_overlayWindow.Handle, _state.KeyBindings, _state.IsGamingSafeModeEnabled, _state.IsDrawMode);
        _hotkeyManager.HotkeyPressed += OnGlobalHotkeyPressed;
        _hotkeyManager.SetEscapeCaptureEnabled(_state.IsOverlayInteractive);

        _state.KeyBindings.BindingsChanged += OnKeyBindingsChanged;
        _state.StateVisualChanged += OnStateVisualChanged;

        _trayIcon.IsGamingSafeModeEnabled = _state.IsGamingSafeModeEnabled;
        _trayIcon.Attach(_overlayWindow.Handle);
        _trayIcon.ToggleToolbarRequested += ToggleToolbarVisibility;
        _trayIcon.ToggleDrawModeRequested += () => _state.IsDrawMode = !_state.IsDrawMode;
        _trayIcon.ToggleGamingSafeModeRequested += ToggleGamingSafeMode;
        _trayIcon.OpenSettingsRequested += () => OpenSettingsHub(SettingsHubWindow.HubTab.General);
        _trayIcon.ToggleSpotlightRequested += () => _state.IsSpotlightActive = !_state.IsSpotlightActive;
        _trayIcon.ToggleZoomRequested += () => _state.IsZoomActive = !_state.IsZoomActive;
        _trayIcon.ClearLayerRequested += () => _layerManager.ClearActiveLayer();
        _trayIcon.ExitRequested += Shutdown;

        L.LanguageChanged += OnLanguageChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        OnStateVisualChanged();
    }

    private IntPtr OnBroadcastWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (ShowToolbarMessage != 0 && (uint)msg == ShowToolbarMessage)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_guestLobbyWindow is { IsLoaded: true })
                {
                    if (_guestLobbyWindow.WindowState == WindowState.Minimized)
                        _guestLobbyWindow.WindowState = WindowState.Normal;
                    _guestLobbyWindow.Activate();
                }
                else if (_toolbarWindow is not null)
                {
                    if (!_toolbarWindow.IsVisible)
                        _toolbarWindow.Show();
                    _toolbarWindow.ClampToMonitorWorkArea();
                    _toolbarWindow.SyncSideSlidersVisibility();
                    _toolbarWindow.RefreshVisualStates();
                }
            });
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void OnKeyBindingsChanged()
    {
        if (_state is null || _hotkeyManager is null) return;
        _hotkeyManager.ApplyBindings(_state.KeyBindings, _state.IsGamingSafeModeEnabled, _state.IsDrawMode);
        SaveCurrentSettings();
    }

    private void ToggleGamingSafeMode()
    {
        if (_state is null) return;
        _state.IsGamingSafeModeEnabled = !_state.IsGamingSafeModeEnabled;
        SaveCurrentSettings();
    }

    public void OpenSettingsHub(SettingsHubWindow.HubTab tab = SettingsHubWindow.HubTab.General)
    {
        if (_state is null) return;

        _toolbarWindow?.ClosePopover(immediate: true);

        if (_settingsHubWindow is { IsLoaded: true })
        {
            _settingsHubWindow.SelectTab(tab);
            if (_settingsHubWindow.WindowState == WindowState.Minimized)
                _settingsHubWindow.WindowState = WindowState.Normal;
            _settingsHubWindow.Activate();
            return;
        }

        var win = new SettingsHubWindow(
            _state,
            onSettingsChanged: () =>
            {
                _layerManager?.SetWindowPinMode(_state.IsWindowPinEnabled);
                SaveCurrentSettings();
                _toolbarWindow?.RefreshThemeBackdrop();
                _toolbarWindow?.ApplyObsStealth();
                _toolbarWindow?.RefreshVisualStates();
                OnStateVisualChanged();
            },
            onSelectCustomStamp: _ =>
            {
                _toolbarWindow?.RefreshVisualStates();
            },
            initialTab: tab,
            onHotkeyCaptureChanged: capturing => _hotkeyManager?.SetSuspended(capturing),
            getFailedHotkeys: () => _hotkeyManager?.FailedActions ?? Array.Empty<HotkeyAction>());

        win.SourceInitialized += (_, _) => _windowTracker?.IgnoreHandle(win.Handle);
        win.Closed += (_, _) =>
        {
            _hotkeyManager?.SetSuspended(false);
            if (ReferenceEquals(_settingsHubWindow, win))
                _settingsHubWindow = null;
            OnStateVisualChanged();
        };
        _settingsHubWindow = win;
        OnStateVisualChanged();
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// Enters Guest Lobby Mode (v1.2.0 requirement #5):
    /// Hides the desktop OverlayWindow, ToolbarWindow, SideSlidersWindow, and Popovers,
    /// and opens the dedicated GuestLobbyWindow with left sliders, center shared screen,
    /// right drawing tools, and bottom-right "Leave Lobby" button.
    /// </summary>
    public void EnterGuestLobbyMode()
    {
        if (_state is null || _onlineAuth is null || _lobbySync is null || !_lobbySync.IsGuest)
            return;

        if (_guestLobbyWindow is { IsLoaded: true })
        {
            _guestLobbyWindow.Activate();
            return;
        }

        _wasToolbarVisibleBeforeGuest = _toolbarWindow?.IsVisible ?? true;
        _popoverWindow?.HidePopover(immediate: true);
        _sideSlidersWindow?.Hide();
        _toolbarWindow?.Hide();
        _overlayWindow?.Hide();

        var guestWin = new GuestLobbyWindow(_state, _onlineAuth, _lobbySync, ExitGuestLobbyMode);
        guestWin.SourceInitialized += (_, _) => _windowTracker?.IgnoreHandle(new System.Windows.Interop.WindowInteropHelper(guestWin).Handle);
        _guestLobbyWindow = guestWin;
        OnStateVisualChanged(); // Immediately release global Escape capture while in Guest Lobby Mode!
        guestWin.Show();
        guestWin.Activate();
    }

    /// <summary>
    /// Restores the normal desktop OverlayWindow + floating ToolbarWindow + SideSlidersWindow
    /// immediately after the guest leaves the lobby or the host closes it.
    /// </summary>
    private void ExitGuestLobbyMode(string? notice)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ExitGuestLobbyMode(notice));
            return;
        }

        _guestLobbyWindow = null;

        if (_overlayWindow is not null && !_shutdownCts.IsCancellationRequested)
        {
            _overlayWindow.Show();
            _overlayWindow.SyncVirtualScreenBounds();
        }

        if (_toolbarWindow is not null && !_shutdownCts.IsCancellationRequested)
        {
            if (_wasToolbarVisibleBeforeGuest)
                _toolbarWindow.Show();
            _toolbarWindow.ClampToMonitorWorkArea();
            _toolbarWindow.SyncSideSlidersVisibility();
            _toolbarWindow.RefreshVisualStates();
        }

        OnStateVisualChanged(); // Restore Escape capture & tray status cleanly

        if (!string.IsNullOrEmpty(notice) && _overlayWindow is not null)
        {
            string key = notice == "kicked" ? "online.toast_kicked" : "online.toast_closed";
            _overlayWindow.ShowToast(L.T(key), 3.0);
        }
    }

    private void OnLanguageChanged()
    {
        OnStateVisualChanged();
    }

    private void SaveCurrentSettings()
    {
        if (_state is null)
            return;

        double? left = _toolbarWindow is { IsLoaded: true } ? _toolbarWindow.Left : null;
        double? top = _toolbarWindow is { IsLoaded: true } ? _toolbarWindow.Top : null;
        SettingsStore.Save(SettingsStore.CaptureFromState(_state, left, top));
    }

    private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WindowGlassColor) && _state is not null && _state.UseSystemAccentColor)
        {
            Dispatcher.BeginInvoke(() =>
            {
                FluentThemeManager.ApplyTheme(_state);
                _toolbarWindow?.RefreshThemeBackdrop();
                _overlayWindow?.RequestRedraw();
            });
        }
    }

    private void WireGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLogger.LogException("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        CrashLogger.LogException("AppDomain.UnhandledException", e.ExceptionObject as Exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLogger.LogException("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private void OnStateVisualChanged()
    {
        if (_state is null || _hotkeyManager is null || _trayIcon is null)
            return;

        // Sync lazy WindowTracker hooks (ZERO global hooks when Window-Pin is OFF!)
        if (_windowTracker is not null)
        {
            if (_state.IsWindowPinEnabled && !_windowTracker.IsRunning)
                _windowTracker.Start();
            else if (!_state.IsWindowPinEnabled && _windowTracker.IsRunning)
                _windowTracker.Stop();
        }

        // CRIT-04 fix: Activating Gaming Safe Mode must immediately drop into click-through mode
        // so OverlayWindow never traps mouse clicks or focus while gaming-hazard hotkeys are unregistered!
        bool gamingSafeJustEnabled = !_lastGamingSafeMode && _state.IsGamingSafeModeEnabled;
        if (gamingSafeJustEnabled)
        {
            _lastGamingSafeMode = true;
            _toolbarWindow?.ClosePopover(immediate: true);
            if (_state.BackdropMode != CanvasBackdropMode.Transparent)
                _state.BackdropMode = CanvasBackdropMode.Transparent;
            if (_state.IsSpotlightActive)
                _state.IsSpotlightActive = false;
            if (_state.IsZoomActive)
                _state.IsZoomActive = false;
            if (_state.IsDrawMode)
                _state.IsDrawMode = false;
        }

        if (_lastGamingSafeMode != _state.IsGamingSafeModeEnabled ||
            (_state.IsGamingSafeModeEnabled && _lastDrawModeForHotkeys != _state.IsDrawMode))
        {
            _lastGamingSafeMode = _state.IsGamingSafeModeEnabled;
            _lastDrawModeForHotkeys = _state.IsDrawMode;
            _hotkeyManager.ApplyBindings(_state.KeyBindings, _state.IsGamingSafeModeEnabled, _state.IsDrawMode);
        }
        else
        {
            _lastDrawModeForHotkeys = _state.IsDrawMode;
        }

        _trayIcon.IsGamingSafeModeEnabled = _state.IsGamingSafeModeEnabled;
        bool settingsOpen = _settingsHubWindow is { IsVisible: true };
        _hotkeyManager.SetEscapeCaptureEnabled(_state.IsOverlayInteractive && _guestLobbyWindow is null && !settingsOpen);

        string mode = _state.IsDrawMode ? L.T("tray.mode_draw") : L.T("tray.mode_pass");
        string label = _state.IsWindowPinEnabled ? _state.PinnedWindowLabel : L.T("common.global");
        _trayIcon.UpdateTooltip(L.F("tray.tip_status", mode, label));
        _trayIcon.UpdateDrawModeStatus(_state.IsDrawMode);
    }

    private void OnExternalWindowChanged(IntPtr hwnd, string title)
    {
        Dispatcher.BeginInvoke(() => _layerManager?.SetPinnedWindow(hwnd, title));
    }

    private void OnGlobalHotkeyPressed(HotkeyAction action)
    {
        if (_state is null || _layerManager is null || _overlayWindow is null || _toolbarWindow is null)
            return;

        // Don't hijack focus from GuestLobbyWindow with desktop overlay hotkeys
        if (_guestLobbyWindow is { IsVisible: true })
            return;

        switch (action)
        {
            case HotkeyAction.ToggleDrawMode:
                _toolbarWindow.ClosePopover();
                _state.IsDrawMode = !_state.IsDrawMode;
                break;

            case HotkeyAction.ToggleHideDrawings:
                _state.IsDrawingsHidden = !_state.IsDrawingsHidden;
                _overlayWindow.RequestRedraw();
                break;

            case HotkeyAction.ToggleGamingSafeMode:
                ToggleGamingSafeMode();
                _overlayWindow.ShowToast(
                    L.T(_state.IsGamingSafeModeEnabled ? "toast.gaming_safe_on" : "toast.gaming_safe_off"),
                    2.0);
                break;

            case HotkeyAction.ToolSelect:
                SelectToolAndActivate(ToolType.Select);
                break;

            case HotkeyAction.ToolPencil:
                _state.ActiveBrush = _state.LastPencilKind;
                SelectToolAndActivate(ToolType.Brush);
                break;

            case HotkeyAction.ToolPaintBrush:
                _state.ActiveBrush = _state.LastPaintBrushKind;
                SelectToolAndActivate(ToolType.Brush);
                break;

            case HotkeyAction.ToolEraser:
                SelectToolAndActivate(_state.LastEraserTool);
                break;

            case HotkeyAction.ToolShape:
                if (_state.IsDrawMode && _state.ActiveTool == ToolType.Arrow)
                    SelectToolAndActivate(ToolType.Rectangle);
                else if (_state.IsDrawMode && _state.ActiveTool == ToolType.Rectangle)
                    SelectToolAndActivate(ToolType.Ellipse);
                else if (_state.IsDrawMode && _state.ActiveTool == ToolType.Ellipse)
                    SelectToolAndActivate(ToolType.Arrow);
                else
                    SelectToolAndActivate(_state.LastShapeTool);
                break;

            case HotkeyAction.ToolMarks:
                SelectToolAndActivate(_state.LastMarkTool);
                break;

            case HotkeyAction.ToolText:
                SelectToolAndActivate(ToolType.Text);
                break;

            case HotkeyAction.ToolLaser:
                SelectToolAndActivate(ToolType.Laser);
                break;

            case HotkeyAction.ToggleSpotlight:
                _state.IsSpotlightActive = !_state.IsSpotlightActive;
                break;

            case HotkeyAction.ToggleZoom:
                _state.IsZoomActive = !_state.IsZoomActive;
                break;

            case HotkeyAction.ClearLayer:
                _layerManager.ClearActiveLayer();
                break;

            case HotkeyAction.Escape:
                if (_authorSignatureWindow is { IsVisible: true })
                    _authorSignatureWindow.Close();
                else if (_popoverWindow is not null && _popoverWindow.IsVisible)
                    _toolbarWindow.ClosePopover();
                else
                    _overlayWindow.HandleEscapeAction();
                break;

            case HotkeyAction.ShowAuthorSignature:
                ToggleAuthorSignatureCard();
                break;
        }
    }

    private void ToggleAuthorSignatureCard()
    {
        if (_state is null)
            return;

        if (_authorSignatureWindow is { IsVisible: true })
        {
            _authorSignatureWindow.Close();
            _authorSignatureWindow = null;
            return;
        }

        _toolbarWindow?.ClosePopover(immediate: true);
        var card = new AuthorSignatureWindow(_state);
        if (_toolbarWindow is { IsVisible: true })
            card.Owner = _toolbarWindow;
        card.Closed += (_, _) =>
        {
            if (ReferenceEquals(_authorSignatureWindow, card))
                _authorSignatureWindow = null;
        };
        card.SourceInitialized += (_, _) => _windowTracker?.IgnoreHandle(card.Handle);
        _authorSignatureWindow = card;
        card.Show();
        card.Activate();
    }

    private void SelectToolAndActivate(ToolType tool)
    {
        if (_state is null)
            return;

        _toolbarWindow?.ClosePopover();
        _state.ActiveTool = tool;
        if (!_state.IsDrawMode)
            _state.IsDrawMode = true;
    }

    public void ToggleToolbarVisibility()
    {
        if (_toolbarWindow is null || _guestLobbyWindow is { IsVisible: true })
            return;

        if (_toolbarWindow.IsVisible)
        {
            _toolbarWindow.ClosePopover();
            _toolbarWindow.Hide();
            _toolbarWindow.SyncSideSlidersVisibility();
        }
        else
        {
            _toolbarWindow.Show();
            _toolbarWindow.ClampToMonitorWorkArea();
            _toolbarWindow.SyncSideSlidersVisibility();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        GuestLobbyWindow.IsAppShuttingDown = true;
        if (_ownsInstanceMutex)
            SaveCurrentSettings();
        _shutdownCts.Cancel();

        if (_broadcastHookSource is not null)
        {
            _broadcastHookSource.RemoveHook(OnBroadcastWndProc);
            _broadcastHookSource = null;
        }

        L.LanguageChanged -= OnLanguageChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        if (_state is not null)
        {
            _state.StateVisualChanged -= OnStateVisualChanged;
            _state.KeyBindings.BindingsChanged -= OnKeyBindingsChanged;
        }

        // Best-effort graceful disconnect on thread-pool thread (prevents WPF UI-thread sync-over-async deadlock!)
        if (_lobbySync is { IsConnected: true })
        {
            try
            {
                bool del = _lobbySync.IsHost;
                Task.Run(() => _lobbySync.DisconnectAsync(deleteIfHost: del)).Wait(TimeSpan.FromMilliseconds(1500));
            }
            catch { }
        }

        // Close all UI windows BEFORE disposing backing services!
        try { _guestLobbyWindow?.Close(); } catch { }
        try { _settingsHubWindow?.Close(); } catch { }
        try { _authorSignatureWindow?.Close(); } catch { }
        try { _sideSlidersWindow?.Close(); } catch { }
        try { _popoverWindow?.Close(); } catch { }
        try { _toolbarWindow?.Close(); } catch { }
        try { _overlayWindow?.Close(); } catch { }

        _trayIcon?.Dispose();
        _hotkeyManager?.Dispose();
        _windowTracker?.Dispose();
        _screenCapture?.Dispose();
        _layerManager?.Dispose();
        _lobbySync?.Dispose();
        _onlineAuth?.Dispose();
        _shutdownCts.Dispose();

        if (_instanceMutex is not null)
        {
            if (_ownsInstanceMutex)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                _ownsInstanceMutex = false;
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        base.OnExit(e);
    }
}
