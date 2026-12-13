using System.Windows;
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
    private readonly CancellationTokenSource _shutdownCts = new();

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
    private bool _wasToolbarVisibleBeforeGuest = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        WireGlobalExceptionHandlers();
        BuildIntegrityService.WarmUpAsync();
        base.OnStartup(e);

        _state = new AppState();
        var loadedSettings = SettingsStore.Load();
        SettingsStore.ApplyToState(loadedSettings, _state);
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

        _lastGamingSafeMode = _state.IsGamingSafeModeEnabled;
        _hotkeyManager.Attach(_overlayWindow.Handle, _state.KeyBindings, _state.IsGamingSafeModeEnabled);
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

    private void OnKeyBindingsChanged()
    {
        if (_state is null || _hotkeyManager is null) return;
        _hotkeyManager.ApplyBindings(_state.KeyBindings, _state.IsGamingSafeModeEnabled);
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
            onHotkeyCaptureChanged: capturing => _hotkeyManager?.SetSuspended(capturing));

        win.SourceInitialized += (_, _) => _windowTracker?.IgnoreHandle(win.Handle);
        win.Closed += (_, _) =>
        {
            _hotkeyManager?.SetSuspended(false);
            if (ReferenceEquals(_settingsHubWindow, win))
                _settingsHubWindow = null;
        };
        _settingsHubWindow = win;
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

        // Re-apply global hotkeys whenever Gaming Safe Mode toggles
        if (_lastGamingSafeMode != _state.IsGamingSafeModeEnabled)
        {
            _lastGamingSafeMode = _state.IsGamingSafeModeEnabled;
            _hotkeyManager.ApplyBindings(_state.KeyBindings, _state.IsGamingSafeModeEnabled);
        }

        _trayIcon.IsGamingSafeModeEnabled = _state.IsGamingSafeModeEnabled;
        _hotkeyManager.SetEscapeCaptureEnabled(_state.IsOverlayInteractive && _guestLobbyWindow is null);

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
                    _state.IsGamingSafeModeEnabled
                        ? (L.IsRussian ? "🎮 Игровой режим ВКЛ — мышь защищена" : "🎮 Gaming Safe Mode ON — focus protected")
                        : (L.IsRussian ? "Игровой режим ВЫКЛ" : "Gaming Safe Mode OFF"),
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
        SaveCurrentSettings();
        _shutdownCts.Cancel();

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
        base.OnExit(e);
    }
}
