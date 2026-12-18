using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Persistence;
using KRLZPen.Core.Security;
using KRLZPen.UI.Popovers;
using Microsoft.Win32;
using SkiaSharp;

namespace KRLZPen.UI;

/// <summary>
/// Full KRLZ Pen Settings Studio with 4 tabs:
/// 1. General & Gaming Focus Protection
/// 2. Plain Human-Written Shortcuts Guide (dynamically synced with KeyBindingConfig)
/// 3. Interactive Hotkey Remapper (with conflict detection & Gaming Preset)
/// 4. Custom Shapes & Stamps Studio (built-in Pixel-Art Editor + Image Importer)
/// </summary>
public sealed class SettingsHubWindow : Window
{
    public enum HubTab
    {
        General = 0,
        Guide = 1,
        Hotkeys = 2,
        CustomShapes = 3
    }

    private readonly AppState _state;
    private readonly Action _onSettingsChanged;
    private readonly Action<string>? _onSelectCustomStamp;
    private readonly Action<bool>? _onHotkeyCaptureChanged;
    private readonly Func<IReadOnlyCollection<HotkeyAction>>? _getFailedHotkeys;

    private IntPtr _hwnd;
    private HubTab _activeTab;
    private ContentControl _tabHost = null!;
    private readonly Dictionary<HubTab, Button> _navButtons = new();
    private bool _suppressExternalRefresh;
    private bool _suppressStampsChangedRefresh;

    // Hotkey capture state
    private HotkeyAction? _capturingAction;

    // Pixel-Art & Image Stamp Studio state
    private int _pixelGridSize = 16;
    private SKColor[,] _pixelBuffer = new SKColor[16, 16];
    private readonly Stack<SKColor[,]> _pixelUndo = new();
    private SKColor _pixelBrushColor = new(0x60, 0xCD, 0xFF);
    private string _pixelTool = "pen"; // pen | eraser | bucket | pick
    private bool _mirrorX;
    private bool _mirrorY;
    private bool _stampTintMode;
    private bool _isPixelPainting;
    private bool _isPixelRightErasing;
    private SKBitmap? _importedPreviewBitmap;
    private string? _editingStampId;
    private string _stampNameDraft = string.Empty;
    private Image? _pixelCanvasImage;
    private TextBox? _stampNameBox;

    private static readonly SKColor[] PixelPalette =
    [
        new(0xFF, 0xFF, 0xFF), new(0x14, 0x16, 0x1D), new(0x60, 0xCD, 0xFF), new(0xFF, 0x3B, 0x5C),
        new(0x3D, 0xDC, 0x84), new(0xFF, 0xC4, 0x00), new(0xA7, 0x8B, 0xFA), new(0xFB, 0x92, 0x3C),
        new(0x2D, 0xD4, 0xBF), new(0xF4, 0x72, 0xB6), new(0x94, 0xA3, 0xB8), new(0xEF, 0x44, 0x44)
    ];

    public IntPtr Handle => _hwnd;

    public SettingsHubWindow(
        AppState state,
        Action onSettingsChanged,
        Action<string>? onSelectCustomStamp = null,
        HubTab initialTab = HubTab.General,
        Action<bool>? onHotkeyCaptureChanged = null,
        Func<IReadOnlyCollection<HotkeyAction>>? getFailedHotkeys = null)
    {
        _state = state;
        _onSettingsChanged = onSettingsChanged;
        _onSelectCustomStamp = onSelectCustomStamp;
        _onHotkeyCaptureChanged = onHotkeyCaptureChanged;
        _getFailedHotkeys = getFailedHotkeys;
        _activeTab = initialTab;

        Title = L.IsRussian ? "KRLZ Pen — Настройки и студия" : "KRLZ Pen — Settings & Studio";
        Width = 880;
        Height = 640;
        MinWidth = 760;
        MinHeight = 530;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        Topmost = true;
        ShowInTaskbar = true;

        try
        {
            Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/KRLZPen.ico", UriKind.Absolute));
        }
        catch { }

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        Closed += OnWindowClosed;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        _state.PropertyChanged += OnAppStatePropertyChanged;
        _state.KeyBindings.BindingsChanged += OnBindingsChanged;
        FluentThemeManager.ThemeChanged += OnExternalThemeChanged;
        L.LanguageChanged += OnLanguageChanged;
        CustomStampStore.StampsChanged += OnStampsChanged;

        BuildChrome();
        SwitchTab(_activeTab);
    }

    public void SelectTab(HubTab tab)
    {
        SwitchTab(tab);
        Activate();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        FluentBackdropHelper.Apply(this, !_state.IsLightTheme);
        ApplyObsStealth();
    }

    public void ApplyObsStealth()
    {
        if (_hwnd != IntPtr.Zero)
        {
            uint affinity = _state.IsObsStealthEnabled
                ? NativeMethods.WDA_EXCLUDEFROMCAPTURE
                : NativeMethods.WDA_NONE;
            NativeMethods.SetWindowDisplayAffinity(_hwnd, affinity);
        }
    }

    private void SetCapturingAction(HotkeyAction? action)
    {
        bool was = _capturingAction.HasValue;
        _capturingAction = action;
        bool now = _capturingAction.HasValue;
        if (was != now)
            _onHotkeyCaptureChanged?.Invoke(now);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_capturingAction.HasValue)
        {
            SetCapturingAction(null);
            RenderActiveTab();
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        SetCapturingAction(null);
        Deactivated -= OnWindowDeactivated;
        _state.PropertyChanged -= OnAppStatePropertyChanged;
        _state.KeyBindings.BindingsChanged -= OnBindingsChanged;
        FluentThemeManager.ThemeChanged -= OnExternalThemeChanged;
        L.LanguageChanged -= OnLanguageChanged;
        CustomStampStore.StampsChanged -= OnStampsChanged;
        _importedPreviewBitmap?.Dispose();
        _importedPreviewBitmap = null;
    }

    private void NotifySettingsChangedInternal()
    {
        _suppressExternalRefresh = true;
        try
        {
            _onSettingsChanged();
        }
        finally
        {
            _suppressExternalRefresh = false;
        }
    }

    private void OnExternalThemeChanged()
    {
        if (_suppressExternalRefresh)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnExternalThemeChanged);
            return;
        }
        if (_hwnd != IntPtr.Zero)
            FluentBackdropHelper.RefreshTheme(this, !_state.IsLightTheme);
        BuildChrome();
        SwitchTab(_activeTab);
    }

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressExternalRefresh)
            return;
        if (e.PropertyName is not (
            nameof(AppState.IsGamingSafeModeEnabled) or
            nameof(AppState.IsCompactDockEnabled) or
            nameof(AppState.IsObsStealthEnabled) or
            nameof(AppState.IsWindowPinEnabled) or
            nameof(AppState.HoldToSnapEnabled) or
            nameof(AppState.SelectedCustomStampId)))
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnAppStatePropertyChanged(sender, e));
            return;
        }
        if (e.PropertyName == nameof(AppState.IsObsStealthEnabled))
            ApplyObsStealth();
        if (_activeTab is HubTab.General or HubTab.CustomShapes)
            RenderActiveTab();
    }

    private void OnBindingsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnBindingsChanged);
            return;
        }
        if (_activeTab is HubTab.Guide or HubTab.Hotkeys)
            RenderActiveTab();
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnLanguageChanged);
            return;
        }
        Title = L.IsRussian ? "KRLZ Pen — Настройки и студия" : "KRLZ Pen — Settings & Studio";
        BuildChrome();
        SwitchTab(_activeTab);
    }

    private void OnStampsChanged()
    {
        if (_suppressStampsChangedRefresh)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnStampsChanged);
            return;
        }
        if (_activeTab == HubTab.CustomShapes)
            RenderActiveTab();
    }

    private void BuildChrome()
    {
        Background = _state.IsLightTheme
            ? PopoverUi.MakeFrozenBrush(Color.FromRgb(0xF3, 0xF5, 0xF9))
            : PopoverUi.MakeFrozenBrush(Color.FromRgb(0x12, 0x15, 0x1D));

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left navigation rail
        var navBg = _state.IsLightTheme
            ? PopoverUi.MakeFrozenBrush(Color.FromRgb(0xE9, 0xEE, 0xF5))
            : PopoverUi.MakeFrozenBrush(Color.FromRgb(0x0D, 0x10, 0x17));

        var sidebar = new Border
        {
            Background = navBg,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12, 16, 12, 14)
        };

        var navDock = new DockPanel();

        var brandStack = new StackPanel { Margin = new Thickness(6, 0, 0, 16) };
        brandStack.Children.Add(new TextBlock
        {
            Text = "KRLZ Pen",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = PopoverUi.TextPrimary
        });
        string ver = BuildIntegrityService.Current.Version;
        brandStack.Children.Add(new TextBlock
        {
            Text = L.IsRussian ? $"v{ver} · Студия и защита" : $"v{ver} · Studio & Safety",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.Accent,
            Margin = new Thickness(0, 2, 0, 0)
        });
        DockPanel.SetDock(brandStack, Dock.Top);
        navDock.Children.Add(brandStack);

        var closeBtn = PopoverUi.CreatePillToggle(
            L.IsRussian ? "Готово" : "Done",
            isActive: true,
            onClick: Close,
            minWidth: 160);
        closeBtn.Height = 34;
        closeBtn.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(closeBtn, Dock.Bottom);
        navDock.Children.Add(closeBtn);

        var navList = new StackPanel();
        _navButtons.Clear();
        AddNavButton(
            navList,
            HubTab.General,
            "M3,5.5 L15,5.5 M3,12.5 L15,12.5 M7,3.5 A2,2 0 1 1 6.99,3.5 Z M11,10.5 A2,2 0 1 1 10.99,10.5 Z",
            L.IsRussian ? "Основные и Игры" : "General & Gaming");
        AddNavButton(
            navList,
            HubTab.Guide,
            "M3.5,3.5 L8.5,4.2 L8.5,14.5 L3.5,13.8 Z M14.5,3.5 L9.5,4.2 L9.5,14.5 L14.5,13.8 Z",
            L.IsRussian ? "Справочник клавиш" : "Shortcuts Guide");
        AddNavButton(
            navList,
            HubTab.Hotkeys,
            "M2.5,5 L15.5,5 L15.5,13 L2.5,13 Z M5,8 L6,8 M8,8 L10,8 M12,8 L13,8 M6,10.5 L12,10.5",
            L.IsRussian ? "Переназначение клавиш" : "Remap Hotkeys");
        AddNavButton(
            navList,
            HubTab.CustomShapes,
            "M9,2.5 L10.9,6.7 L15.5,7.2 L12,10.3 L13,14.8 L9,12.4 L5,14.8 L6,10.3 L2.5,7.2 L7.1,6.7 Z",
            L.IsRussian ? "Свои фигуры / Штампы" : "Custom Shapes");
        navDock.Children.Add(navList);

        sidebar.Child = navDock;
        Grid.SetColumn(sidebar, 0);
        root.Children.Add(sidebar);

        // Right main content host
        _tabHost = new ContentControl
        {
            Margin = new Thickness(20, 16, 20, 16)
        };
        Grid.SetColumn(_tabHost, 1);
        root.Children.Add(_tabHost);

        Content = root;
    }

    private void AddNavButton(Panel parent, HubTab tab, string iconPathData, string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var iconEl = IconFactory.MakeStrokePath(iconPathData, PopoverUi.Accent, 14, 1.4);
        row.Children.Add(new Border
        {
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = iconEl
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var btn = new Button
        {
            Content = row,
            Height = 38,
            Padding = new Thickness(11, 0, 10, 0),
            Margin = new Thickness(0, 2, 0, 4),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12.5,
            BorderThickness = new Thickness(1),
            Template = PopoverUi.BuildRoundedButtonTemplate(8)
        };
        btn.Click += (_, _) => SwitchTab(tab);
        _navButtons[tab] = btn;
        parent.Children.Add(btn);
    }

    private void SwitchTab(HubTab tab)
    {
        SetCapturingAction(null);
        _activeTab = tab;

        foreach (var kv in _navButtons)
        {
            bool active = kv.Key == tab;
            FluentDockProps.SetIsActiveTool(kv.Value, active);
            kv.Value.Background = active ? PopoverUi.AccentSoft : Brushes.Transparent;
            kv.Value.BorderBrush = active ? PopoverUi.AccentBorder : Brushes.Transparent;
            kv.Value.Foreground = active ? PopoverUi.TextPrimary : PopoverUi.TextSecondary;
            kv.Value.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        RenderActiveTab();
    }

    private void RenderActiveTab()
    {
        _tabHost.Content = _activeTab switch
        {
            HubTab.General => BuildGeneralTab(),
            HubTab.Guide => BuildHumanGuideTab(),
            HubTab.Hotkeys => BuildHotkeysTab(),
            HubTab.CustomShapes => BuildCustomShapesTab(),
            _ => BuildGeneralTab()
        };
    }

    // ──────────────────────────────────────────────────────────────────────────
    // TAB 1: General & Gaming Focus Protection
    // ──────────────────────────────────────────────────────────────────────────

    private UIElement BuildGeneralTab()
    {
        bool ru = L.IsRussian;
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();

        stack.Children.Add(MakePageHeader(
            ru ? "Основные настройки и защита в играх" : "General Settings & Gaming Focus Lock",
            ru ? "Настрой KRLZ Pen под себя — чтобы в играх мышка никогда не слетала, а в работе всё было под рукой."
               : "Configure KRLZ Pen so your mouse never slips during games while keeping daily tools one click away."));

        // Gaming Safe Mode featured card
        var gameCardStack = new StackPanel();
        var gameCheck = MakeSettingToggle(
            ru ? "Игровой режим (Защита мыши и фокуса)" : "Gaming Safe Mode (Focus & Mouse Lock)",
            ru ? "Отключает опасные в играх комбинации Ctrl+Shift+W/A/S/D/1..8, пока вы в режиме просмотра, чтобы присед + спринт + шаг в сторону случайно не включили рисование посреди катки. Линии друзей на экране всё равно видны в реальном времени!"
               : "Blocks WASD-colliding Ctrl+Shift+D/S/1..8 shortcuts while in click-through mode so crouching + sprinting + moving never hijacks your mouse mid-fight. Friends' drawings still appear live!",
            _state.IsGamingSafeModeEnabled,
            val =>
            {
                _state.IsGamingSafeModeEnabled = val;
                NotifySettingsChangedInternal();
            });
        gameCardStack.Children.Add(gameCheck);

        var applyPresetBtn = PopoverUi.CreatePillToggle(
            ru ? "Поставить игровые клавиши (F8 / F9 / Alt+1..8)" : "Apply Gaming Key Preset (F8 / F9 / Alt+1..8)",
            isActive: _state.KeyBindings.MatchesGamingSafePreset(),
            onClick: () =>
            {
                _state.KeyBindings.ApplyGamingSafePreset(notify: true);
                NotifySettingsChangedInternal();
                SwitchTab(HubTab.Hotkeys);
            });
        applyPresetBtn.Margin = new Thickness(26, 6, 0, 2);
        applyPresetBtn.HorizontalAlignment = HorizontalAlignment.Left;
        gameCardStack.Children.Add(applyPresetBtn);
        stack.Children.Add(MakeHighlightedCard(gameCardStack, PopoverUi.AccentBorder));

        // Everyday & Visual toggles
        var dailyStack = new StackPanel();
        dailyStack.Children.Add(MakeSettingToggle(
            ru ? "Компактная панель инструментов (удобно на ноутбуках)" : "Compact Dock Mode (ideal for laptops)",
            ru ? "Уменьшает высоту плавающей панели, чтобы она полностью помещалась на экранах с масштабом 125%–150%."
               : "Reduces floating dock height so every button fits cleanly on 125%–150% scaled laptop displays.",
            _state.IsCompactDockEnabled,
            val => { _state.IsCompactDockEnabled = val; NotifySettingsChangedInternal(); }));

        dailyStack.Children.Add(MakeSettingToggle(
            ru ? "Невидимость для OBS / записи экрана (Stealth)" : "OBS / Capture Stealth Mode",
            ru ? "Прячет саму панель и поповеры от захвата экрана (рисунки на экране остаются видны)."
               : "Excludes KRLZ Pen floating panels from OBS and screen capture tools.",
            _state.IsObsStealthEnabled,
            val => { _state.IsObsStealthEnabled = val; ApplyObsStealth(); NotifySettingsChangedInternal(); }));

        dailyStack.Children.Add(MakeSettingToggle(
            ru ? "Привязка слоёв к окнам (Window-Pin)" : "Per-Window Layer Pinning (Window-Pin)",
            ru ? "У каждого окна будет свой отдельный слой рисунков. Если выключено — глобальные хуки Windows вообще не работают (максимум FPS в играх)."
               : "Gives each application window its own drawing layer. When off, global Win32 window hooks stay completely unloaded for maximum game FPS.",
            _state.IsWindowPinEnabled,
            val => { _state.IsWindowPinEnabled = val; NotifySettingsChangedInternal(); }));

        dailyStack.Children.Add(MakeSettingToggle(
            ru ? "Умное выравнивание фигур (Hold-to-Snap)" : "Hold-to-Snap Shape Recognition",
            ru ? "Нарисовал от руки круг, стрелку или квадрат и задержал мышку на секунду — линия сама выровняется."
               : "Pause briefly at the end of a freehand stroke to snap it into a crisp arrow, circle, or box.",
            _state.HoldToSnapEnabled,
            val => { _state.HoldToSnapEnabled = val; NotifySettingsChangedInternal(); }));

        dailyStack.Children.Add(MakeSettingToggle(
            ru ? "Запускать вместе с Windows" : "Start with Windows",
            ru ? "Автоматический тихий старт в трее в режиме пропуска кликов без прав администратора."
               : "Starts quietly in the system tray in click-through mode at Windows sign-in (no admin rights needed).",
            StartupRegistrationService.IsEnabled(),
            val => StartupRegistrationService.SetEnabled(val)));

        stack.Children.Add(PopoverUi.MakeSectionCard(dailyStack, new Thickness(0, 10, 0, 8), new Thickness(14, 12, 14, 12)));

        // Theme & Language row
        var appearanceRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        appearanceRow.Children.Add(PopoverUi.CreatePillToggle(
            ru ? "Тёмная тема" : "Dark Theme",
            !_state.IsLightTheme,
            () => { _state.IsLightTheme = false; NotifySettingsChangedInternal(); FluentBackdropHelper.RefreshTheme(this, true); BuildChrome(); SwitchTab(HubTab.General); }));
        appearanceRow.Children.Add(PopoverUi.CreatePillToggle(
            ru ? "Светлая тема" : "Light Theme",
            _state.IsLightTheme,
            () => { _state.IsLightTheme = true; NotifySettingsChangedInternal(); FluentBackdropHelper.RefreshTheme(this, false); BuildChrome(); SwitchTab(HubTab.General); }));
        appearanceRow.Children.Add(new Border { Width = 16 });
        appearanceRow.Children.Add(PopoverUi.CreatePillToggle(
            "Русский",
            ru,
            () => { _state.LanguageCode = "ru"; L.SetLanguage("ru"); NotifySettingsChangedInternal(); }));
        appearanceRow.Children.Add(PopoverUi.CreatePillToggle(
            "English",
            !ru,
            () => { _state.LanguageCode = "en"; L.SetLanguage("en"); NotifySettingsChangedInternal(); }));

        stack.Children.Add(PopoverUi.MakeSectionCard(appearanceRow, new Thickness(0, 4, 0, 8), new Thickness(12, 10, 12, 10)));

        scroll.Content = stack;
        return scroll;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // TAB 2: Plain Human-Written Shortcuts Guide (Live Synced with KeyBindings!)
    // ──────────────────────────────────────────────────────────────────────────

    private UIElement BuildHumanGuideTab()
    {
        bool ru = L.IsRussian;
        var kb = _state.KeyBindings;
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();

        stack.Children.Add(MakePageHeader(
            ru ? "Справочник клавиш — простыми словами" : "Shortcuts Guide — Plain & Simple",
            ru ? "Все кнопки обновляются сами, если ты поменяешь их во вкладке «Переназначение клавиш». Без заумных терминов — только то, что реально пригодится."
               : "Every key shown here stays live-synced if you remap it in the Remap Hotkeys tab. No fluff — just what actually helps."));

        // Section 1: Main controls (Global)
        stack.Children.Add(MakeGuideSectionTitle(ru ? "Главное — работает поверх любых программ и игр" : "Main Controls — Work Over Any App or Game"));
        var globalCard = new StackPanel();
        AddGuideRow(globalCard, kb.GetDisplay(HotkeyAction.ToggleDrawMode),
            ru ? "Включить / выключить рисование" : "Toggle Draw Mode",
            ru ? "Нажал — можно рисовать прямо поверх экрана. Нажал ещё раз — мышка снова твоя, кликай по игре или окнам как обычно."
               : "Press once to draw over anything. Press again and your clicks go straight back to your game or browser.");
        AddGuideRow(globalCard, kb.GetDisplay(HotkeyAction.ToggleHideDrawings),
            ru ? "Спрятать / вернуть рисунки (не удаляя)" : "Hide / Show Drawings (without deleting)",
            ru ? "Нужно на секунду глянуть, что там под твоими стрелками? Скрыл одним нажатием — потом вернул обратно."
               : "Need a quick peek underneath your annotations? Hide everything in one tap, then bring it right back.");
        AddGuideRow(globalCard, kb.GetDisplay(HotkeyAction.ToggleGamingSafeMode),
            ru ? "Игровой режим (Защита мыши)" : "Gaming Safe Mode",
            ru ? "Блокирует случайные нажатия Ctrl+Shift+WASD в разгар катки. Друзья всё равно могут рисовать и давать инфу на твоём экране."
               : "Stops accidental Ctrl+Shift+WASD presses during a match while still showing your friends' live drawings.");
        AddGuideRow(globalCard, kb.GetDisplay(HotkeyAction.ClearLayer),
            ru ? "Очистить весь экран" : "Clear Screen",
            ru ? "Сносит все твои рисунки разом. Если промахнулся — просто нажми Ctrl+Z, всё вернётся."
               : "Wipes your active layer clean. Hit it by accident? Ctrl+Z brings everything right back.");
        AddGuideRow(globalCard, "Esc",
            ru ? "Быстро выйти из рисования" : "Quick Exit Drawing",
            ru ? "Закрывает открытое меню, отменяет выделение или сразу возвращает мышку обратно в игру/окна. В режиме просмотра Esc НЕ перехватывается."
               : "Closes popovers, cancels text/selection, or drops straight back to click-through. Never steals Esc when you're not drawing.");
        stack.Children.Add(PopoverUi.MakeSectionCard(globalCard, new Thickness(0, 4, 0, 12), new Thickness(12, 8, 12, 8)));

        // Section 2: Quick Tools (Global)
        stack.Children.Add(MakeGuideSectionTitle(ru ? "Быстрый выбор инструментов" : "Quick Tool Switching"));
        var toolsCard = new StackPanel();
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolSelect), ru ? "Выбор и перетаскивание" : "Select & Move",
            ru ? "Двигать, крутить и менять размер уже нарисованных фигур, текста и своих штампов." : "Move, rotate, resize, or double-click text to edit.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolPencil), ru ? "Карандаш" : "Pencil",
            ru ? "Тонкая и чёткая линия для заметок, схем и быстрых стрелочек." : "Crisp, precise lines for quick notes and sketches.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolPaintBrush), ru ? "Кисть / Маркер" : "Paint Brush / Marker",
            ru ? "Толстые мазки, каллиграфия, маркер-выделитель и акварель." : "Calligraphy, highlighter marker, oil, and soft brushes.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolEraser), ru ? "Ластик" : "Eraser",
            ru ? "Стирает объект целиком одним кликом или аккуратно вырезает кусочек линии." : "Delete whole objects in one tap or carve pieces out of strokes.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolShape), ru ? "Фигуры и стрелки" : "Shapes & Arrows",
            ru ? "Стрелки, рамки, круги, блок-схемы и твои собственные пиксельные/картиночные фигуры." : "Arrows, boxes, circles, flowcharts, and your custom stamps.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolMarks), ru ? "Штампы, номера и замазка (Blur)" : "Stamps, Counters & Blur",
            ru ? "Шаги 1-2-3, галочки, стикеры и быстрое размытие паролей/ников перед скрином." : "Step 1-2-3 badges, checkmarks, and instant password/name blur.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolText), ru ? "Текст" : "Text",
            ru ? "Подписать что угодно прямо на экране. Enter — готово, Shift+Enter — новая строка." : "Drop callouts anywhere. Enter to finish, Shift+Enter for new line.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToolLaser), ru ? "Лазерная указка" : "Laser Pointer",
            ru ? "Яркий след, который сам исчезает через пару секунд — идеально объяснять что-то голосом." : "Glowing pointer trail that fades out automatically — great on calls.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToggleSpotlight), ru ? "Прожектор" : "Spotlight",
            ru ? "Затемняет весь экран кроме круга вокруг курсора, чтобы все смотрели туда, куда ты показываешь." : "Dims the screen except a bright circle around your mouse.");
        AddGuideRow(toolsCard, kb.GetDisplay(HotkeyAction.ToggleZoom), ru ? "Лупа" : "Magnifier",
            ru ? "Приближает мелкий текст или пиксели прямо под курсором. Крути колёсико — зум меняется." : "Zooms into tiny details right under your cursor. Scroll wheel adjusts zoom.");
        stack.Children.Add(PopoverUi.MakeSectionCard(toolsCard, new Thickness(0, 4, 0, 12), new Thickness(12, 8, 12, 8)));

        // Section 3: Everyday Tricks inside Draw Mode
        stack.Children.Add(MakeGuideSectionTitle(ru ? "Фишки во время рисования (очень экономят время)" : "Drawing Tricks That Save Tons of Time"));
        var tricksCard = new StackPanel();
        AddGuideRow(tricksCard, "Ctrl + Z / Ctrl + Y", ru ? "Отменить / Вернуть" : "Undo / Redo",
            ru ? "Ошибся? Откатывай хоть на 50 шагов назад. После авто-выравнивания фигуры 1-й Ctrl+Z вернёт кривую линию от руки." : "Step back or forward anytime. After Hold-to-Snap, 1st Undo restores your raw hand stroke.");
        AddGuideRow(tricksCard, ru ? "Shift + ЛКМ" : "Shift + LMB", ru ? "Идеально ровно" : "Snap Straight / Square",
            ru ? "Держи Shift, когда тянешь линию, стрелку, круг или квадрат — выйдет ровно под 15° или идеальный круг/квадрат." : "Hold Shift while drawing lines, circles, or boxes for exact 15° angles and perfect squares/circles.");
        AddGuideRow(tricksCard, ru ? "Зажать и не двигать ~1.5с" : "Hold Still ~1.5s", ru ? "Авто-выравнивание (Hold-to-Snap)" : "Auto-Snap Freehand",
            ru ? "Нарисовал от руки косой круг или стрелку, придержал мышку в конце — оно само станет ровным." : "Draw a rough circle or arrow and pause at the end — it snaps into a clean shape automatically.");
        AddGuideRow(tricksCard, ru ? "Ctrl + Колёсико" : "Ctrl + Wheel", ru ? "Быстрый размер кисти" : "Quick Brush Size",
            ru ? "Крути колёсико с зажатым Ctrl, чтобы менять толщину на лету, не залезая в ползунки." : "Scroll with Ctrl held to resize your brush on the fly.");
        AddGuideRow(tricksCard, "X", ru ? "Поменять Цвет 1 и Цвет 2" : "Swap Color 1 & Color 2",
            ru ? "Мгновенно меняет основной цвет линии и цвет заливки местами." : "Instantly flips stroke color and fill color.");
        AddGuideRow(tricksCard, ru ? "Shift + Скриншот" : "Shift + Screenshot", ru ? "Сохранить скрин в PNG-файл" : "Save Screenshot to PNG",
            ru ? "Обычный скриншот области копирует картинку в буфер (Ctrl+V в Discord/Telegram). Зажми Shift при выделении — ещё и сохранит PNG в «Изображения\\KRLZPen»!"
               : "Normal region screenshot copies to clipboard. Hold Shift while dragging to also save a PNG into Pictures\\KRLZPen!");
        AddGuideRow(tricksCard, ru ? "ПКМ по инструменту" : "Right-click Tool", ru ? "Открыть тонкие настройки" : "Open Tool Settings",
            ru ? "Правый клик (или повторный левый клик по уже выбранному инструменту) открывает все его настройки и пресеты."
               : "Right-click (or click an already-active tool again) to open its full options popover.");
        stack.Children.Add(PopoverUi.MakeSectionCard(tricksCard, new Thickness(0, 4, 0, 8), new Thickness(12, 8, 12, 8)));

        // Shortcut button to jump to Remapper
        var jumpBtn = PopoverUi.CreatePillToggle(
            ru ? "Хочу поменять клавиши под себя →" : "Customize these shortcuts →",
            isActive: true,
            onClick: () => SwitchTab(HubTab.Hotkeys));
        jumpBtn.HorizontalAlignment = HorizontalAlignment.Left;
        jumpBtn.Height = 32;
        jumpBtn.Margin = new Thickness(0, 4, 0, 12);
        stack.Children.Add(jumpBtn);

        scroll.Content = stack;
        return scroll;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // TAB 3: Interactive Keybinding Remapper
    // ──────────────────────────────────────────────────────────────────────────

    private UIElement BuildHotkeysTab()
    {
        bool ru = L.IsRussian;
        var kb = _state.KeyBindings;

        var dock = new DockPanel();

        var topStack = new StackPanel();
        topStack.Children.Add(MakePageHeader(
            ru ? "Переназначение горячих клавиш" : "Remap Global Hotkeys",
            ru ? "Нажми на кнопку справа от действия и нажми нужную комбинацию на клавиатуре. Справочник и все подсказки обновятся сразу."
               : "Click any key button and press your desired shortcut. The Shortcuts Guide and all tooltips update immediately."));

        var failedActions = _getFailedHotkeys?.Invoke() ?? Array.Empty<HotkeyAction>();
        bool gamingPresetActive = kb.MatchesGamingSafePreset();
        bool defaultPresetActive = kb.MatchesDefaultPreset();

        var presetBar = new WrapPanel { Margin = new Thickness(0, 2, 0, 10) };
        presetBar.Children.Add(PopoverUi.CreatePillToggle(
            ru ? "Игровой пресет (F8 / F9 / Alt+1..8)" : "Gaming Preset (F8 / F9 / Alt+1..8)",
            isActive: gamingPresetActive,
            onClick: () =>
            {
                SetCapturingAction(null);
                kb.ApplyGamingSafePreset(notify: true);
                NotifySettingsChangedInternal();
                RenderActiveTab();
            }));
        presetBar.Children.Add(PopoverUi.CreatePillToggle(
            ru ? "Сбросить по умолчанию" : "Reset Defaults",
            isActive: defaultPresetActive,
            onClick: () =>
            {
                SetCapturingAction(null);
                kb.ApplyDefaultPreset(notify: true);
                NotifySettingsChangedInternal();
                RenderActiveTab();
            }));
        topStack.Children.Add(presetBar);
        DockPanel.SetDock(topStack, Dock.Top);
        dock.Children.Add(topStack);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var list = new StackPanel();

        foreach (var action in KeyBindingConfig.RemappableActions)
        {
            var spec = kb.GetBinding(action);
            bool isCapturing = _capturingAction == action;
            bool isHazard = KeyBindingConfig.IsGamingHazard(spec);
            bool isFailedInOs = !spec.IsEmpty && failedActions.Contains(action) &&
                                !(_state.IsGamingSafeModeEnabled && isHazard);

            var rowGrid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labelStack.Children.Add(new TextBlock
            {
                Text = GetActionTitle(action, ru),
                FontFamily = PopoverUi.FluentFont,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = PopoverUi.TextPrimary
            });
            if (isFailedInOs)
            {
                labelStack.Children.Add(new TextBlock
                {
                    Text = ru ? "Конфликт в Windows: комбинация занята другой программой — выбери другую"
                              : "OS shortcut conflict: already claimed by another app — choose a different key",
                    FontFamily = PopoverUi.FluentFont,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PopoverUi.Danger,
                    Margin = new Thickness(0, 1, 0, 0)
                });
            }
            else if (isHazard)
            {
                labelStack.Children.Add(new TextBlock
                {
                    Text = ru ? "Может совпасть с управлением в играх (автоматически блокируется в Игровом режиме)"
                              : "May collide with game controls (auto-blocked in Gaming Safe Mode)",
                    FontFamily = PopoverUi.FluentFont,
                    FontSize = 10.5,
                    Foreground = PopoverUi.MakeFrozenBrush(Color.FromRgb(0xFF, 0xC4, 0x00)),
                    Margin = new Thickness(0, 1, 0, 0)
                });
            }
            Grid.SetColumn(labelStack, 0);
            rowGrid.Children.Add(labelStack);

            string btnText = isCapturing
                ? (ru ? "Нажми клавиши… (Esc — отмена)" : "Press shortcut… (Esc cancels)")
                : spec.ToDisplayString();

            var bindBtn = PopoverUi.CreatePillToggle(
                btnText,
                isActive: isCapturing,
                onClick: () =>
                {
                    SetCapturingAction(isCapturing ? null : action);
                    RenderActiveTab();
                },
                minWidth: 165);
            bindBtn.Height = 30;
            Grid.SetColumn(bindBtn, 1);
            rowGrid.Children.Add(bindBtn);

            var clearBtn = PopoverUi.CreatePillToggle(
                "×",
                isActive: false,
                onClick: () =>
                {
                    SetCapturingAction(null);
                    kb.SetBinding(action, KeyBindingSpec.Empty);
                    NotifySettingsChangedInternal();
                    RenderActiveTab();
                },
                tooltip: ru ? "Убрать клавишу" : "Unbind shortcut",
                minWidth: 30);
            clearBtn.Height = 30;
            clearBtn.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(clearBtn, 2);
            rowGrid.Children.Add(clearBtn);

            var card = new Border
            {
                Background = PopoverUi.CardFill,
                BorderBrush = isCapturing
                    ? PopoverUi.Accent
                    : (isFailedInOs ? PopoverUi.Danger : PopoverUi.BorderSubtle),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = rowGrid
            };
            list.Children.Add(card);
        }

        scroll.Content = list;
        dock.Children.Add(scroll);
        return dock;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturingAction.HasValue)
            return;

        Key key = KeyBindingSpec.UnwrapKeyEvent(e);
        if (key == Key.Escape)
        {
            SetCapturingAction(null);
            e.Handled = true;
            RenderActiveTab();
            return;
        }

        var spec = KeyBindingSpec.FromWpfKey(Keyboard.Modifiers, key);
        if (spec.IsEmpty)
        {
            // Ignore bare modifiers, IME process key, reserved F12, or unsafe standalone letter keys
            e.Handled = true;
            return;
        }

        var target = _capturingAction.Value;
        SetCapturingAction(null);
        _state.KeyBindings.SetBinding(target, spec, clearConflicts: true);
        NotifySettingsChangedInternal();
        RenderActiveTab();
        e.Handled = true;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // TAB 4: Custom Shapes & Stamps Studio (Pixel-Art Grid + Image Import)
    // ──────────────────────────────────────────────────────────────────────────

    private UIElement BuildCustomShapesTab()
    {
        bool ru = L.IsRussian;
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var rootStack = new StackPanel();

        rootStack.Children.Add(MakePageHeader(
            ru ? "Свои фигуры и штампы" : "Custom Shapes & Stamps Studio",
            ru ? "Нарисуй свою фигуру пикселями прямо здесь или выбери любую картинку (PNG/JPG) — она сразу появится в «Фигурах» и на холсте!"
               : "Draw your own pixel-art shape right here or pick any image (PNG/JPG) — it becomes instantly usable on your screen!"));

        // Editor split: Left = Pixel/Image Canvas (288px = exact integer multiple of 16, 24, and 32!), Right = Tools & Save
        var editorGrid = new Grid { Margin = new Thickness(0, 4, 0, 12) };
        editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(294) });
        editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: Canvas box
        var canvasBorder = new Border
        {
            Width = 291,
            Height = 291,
            CornerRadius = new CornerRadius(10),
            BorderBrush = PopoverUi.AccentBorder,
            BorderThickness = new Thickness(1.5),
            Background = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x16, 0x19, 0x22)),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Top
        };

        _pixelCanvasImage = new Image
        {
            Width = 288,
            Height = 288,
            Stretch = Stretch.Fill,
            Cursor = Cursors.Cross
        };
        RenderOptions.SetBitmapScalingMode(_pixelCanvasImage, BitmapScalingMode.NearestNeighbor);
        _pixelCanvasImage.MouseLeftButtonDown += OnPixelCanvasMouseDown;
        _pixelCanvasImage.MouseRightButtonDown += OnPixelCanvasMouseDown;
        _pixelCanvasImage.MouseMove += OnPixelCanvasMouseMove;
        _pixelCanvasImage.MouseLeftButtonUp += OnPixelCanvasMouseUp;
        _pixelCanvasImage.MouseRightButtonUp += OnPixelCanvasMouseUp;
        _pixelCanvasImage.LostMouseCapture += (_, _) => { _isPixelPainting = false; _isPixelRightErasing = false; };

        RefreshPixelPreviewImage();
        canvasBorder.Child = _pixelCanvasImage;
        Grid.SetColumn(canvasBorder, 0);
        editorGrid.Children.Add(canvasBorder);

        // Right: Controls
        var ctrlStack = new StackPanel();

        // Source mode row: Pixel grid sizes + Import Image button
        var modeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (int sz in new[] { 16, 24, 32 })
        {
            bool active = _importedPreviewBitmap is null && _pixelGridSize == sz;
            modeRow.Children.Add(PopoverUi.CreatePillToggle($"{sz}×{sz}", active, () =>
            {
                _importedPreviewBitmap?.Dispose();
                _importedPreviewBitmap = null;
                ResizePixelGrid(sz);
                RenderActiveTab();
            }));
        }

        var importBtn = PopoverUi.CreatePillToggle(
            ru ? "Выбрать картинку…" : "Pick Image…",
            isActive: _importedPreviewBitmap is not null,
            onClick: ImportImageForStamp);
        importBtn.Margin = new Thickness(6, 0, 0, 0);
        modeRow.Children.Add(importBtn);
        ctrlStack.Children.Add(modeRow);

        // Pixel drawing tools (when not in imported-image mode)
        if (_importedPreviewBitmap is null)
        {
            var toolsRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            toolsRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "Карандаш" : "Pencil", _pixelTool == "pen", () => { _pixelTool = "pen"; RenderActiveTab(); }));
            toolsRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "Ластик" : "Eraser", _pixelTool == "eraser", () => { _pixelTool = "eraser"; RenderActiveTab(); }));
            toolsRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "Заливка" : "Fill", _pixelTool == "bucket", () => { _pixelTool = "bucket"; RenderActiveTab(); }));
            toolsRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "Пипетка" : "Pick", _pixelTool == "pick", () => { _pixelTool = "pick"; RenderActiveTab(); }));
            ctrlStack.Children.Add(toolsRow);

            var mirrorRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            mirrorRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "↔ Симм. X" : "↔ Mirror X", _mirrorX, () => { _mirrorX = !_mirrorX; RenderActiveTab(); }));
            mirrorRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "↕ Симм. Y" : "↕ Mirror Y", _mirrorY, () => { _mirrorY = !_mirrorY; RenderActiveTab(); }));
            mirrorRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "↩ Отмена" : "↩ Undo", false, () =>
            {
                if (_pixelUndo.Count > 0)
                {
                    int prevSize = _pixelGridSize;
                    _pixelBuffer = _pixelUndo.Pop();
                    _pixelGridSize = _pixelBuffer.GetLength(0);
                    if (_pixelGridSize != prevSize)
                        RenderActiveTab();
                    else
                        RefreshPixelPreviewImage();
                }
            }));
            mirrorRow.Children.Add(PopoverUi.CreatePillToggle(ru ? "Очистить" : "Clear", false, () =>
            {
                if (!HasAnyPaintedPixels())
                    return;
                PushPixelUndo();
                _pixelBuffer = new SKColor[_pixelGridSize, _pixelGridSize];
                RefreshPixelPreviewImage();
            }));
            ctrlStack.Children.Add(mirrorRow);

            // Pixel palette
            var palWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var col in PixelPalette)
            {
                bool sel = col == _pixelBrushColor;
                palWrap.Children.Add(PopoverUi.CreateCircularSwatchButton(
                    col,
                    $"#{col.Red:X2}{col.Green:X2}{col.Blue:X2}",
                    sel,
                    () =>
                    {
                        _pixelBrushColor = col;
                        if (_pixelTool == "eraser") _pixelTool = "pen";
                        RenderActiveTab();
                    },
                    diameter: 24));
            }
            ctrlStack.Children.Add(palWrap);
        }
        else
        {
            var imgInfo = new TextBlock
            {
                Text = ru
                    ? $"Загружена картинка ({_importedPreviewBitmap.Width}×{_importedPreviewBitmap.Height}). Выбери режим цвета и нажми «Сохранить фигуру»."
                    : $"Loaded image ({_importedPreviewBitmap.Width}×{_importedPreviewBitmap.Height}). Pick color mode and click Save Shape.",
                FontFamily = PopoverUi.FluentFont,
                FontSize = 12,
                Foreground = PopoverUi.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 8)
            };
            ctrlStack.Children.Add(imgInfo);
        }

        // Tint vs Full-Color toggle
        var tintCheck = new CheckBox
        {
            IsChecked = _stampTintMode,
            Content = ru
                ? "Красить в текущий цвет кисти (штамп-фигура)"
                : "Tint to active brush color (shape mask)",
            Foreground = PopoverUi.TextPrimary,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 10)
        };
        tintCheck.Checked += (_, _) => _stampTintMode = true;
        tintCheck.Unchecked += (_, _) => _stampTintMode = false;
        ctrlStack.Children.Add(tintCheck);

        // Name + Save Row
        var saveRow = new Grid();
        saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _stampNameBox = new TextBox
        {
            Text = _stampNameDraft,
            Height = 32,
            Padding = new Thickness(8, 5, 8, 5),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12.5,
            Background = PopoverUi.CardFill,
            Foreground = PopoverUi.TextPrimary,
            CaretBrush = PopoverUi.Accent,
            BorderBrush = PopoverUi.BorderSubtle,
            ToolTip = ru ? "Название фигуры (например: Прицел, Меч, Звезда)" : "Shape name (e.g. Crosshair, Star, Logo)"
        };
        _stampNameBox.TextChanged += (_, _) => _stampNameDraft = _stampNameBox.Text;
        Grid.SetColumn(_stampNameBox, 0);
        saveRow.Children.Add(_stampNameBox);

        var saveBtn = PopoverUi.CreatePillToggle(
            ru ? "Сохранить фигуру" : "Save Shape",
            isActive: true,
            onClick: SaveCurrentStamp,
            minWidth: 130);
        saveBtn.Height = 32;
        Grid.SetColumn(saveBtn, 2);
        saveRow.Children.Add(saveBtn);

        ctrlStack.Children.Add(saveRow);

        var hintText = new TextBlock
        {
            Text = ru
                ? "ЛКМ — рисовать пиксель, ПКМ — быстро стереть. Сохраняется локально на ПК."
                : "Left-click paints pixels, Right-click erases quickly. Saved locally on your PC.",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.TextMuted,
            Margin = new Thickness(0, 8, 0, 0)
        };
        ctrlStack.Children.Add(hintText);

        Grid.SetColumn(ctrlStack, 2);
        editorGrid.Children.Add(ctrlStack);

        rootStack.Children.Add(PopoverUi.MakeSectionCard(editorGrid, new Thickness(0, 4, 0, 14), new Thickness(12, 12, 12, 12)));

        // Gallery of Saved Custom Shapes
        var allStamps = CustomStampStore.GetAll();
        rootStack.Children.Add(MakeGuideSectionTitle(
            ru ? $"Твои сохранённые фигуры ({allStamps.Count})" : $"Your Saved Custom Shapes ({allStamps.Count})"));

        if (allStamps.Count == 0)
        {
            rootStack.Children.Add(new TextBlock
            {
                Text = ru
                    ? "Пока пусто — нарисуй что-нибудь пикселями выше или выбери картинку!"
                    : "No custom shapes yet — paint something above or import an image!",
                FontFamily = PopoverUi.FluentFont,
                FontSize = 12,
                Foreground = PopoverUi.TextMuted,
                Margin = new Thickness(4, 4, 0, 10)
            });
        }
        else
        {
            var galleryWrap = new WrapPanel();
            foreach (var st in allStamps)
            {
                var cardStack = new StackPanel { Width = 126 };

                var thumbBorder = new Border
                {
                    Width = 64,
                    Height = 64,
                    CornerRadius = new CornerRadius(8),
                    Background = PopoverUi.MakeFrozenBrush(_state.IsLightTheme
                        ? Color.FromArgb(24, 0x0F, 0x17, 0x2A)
                        : Color.FromArgb(40, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 6)
                };
                var thumbSrc = CustomStampStore.LoadThumbnailWpf(st.Id);
                if (thumbSrc is not null)
                {
                    var img = new Image { Source = thumbSrc, Width = 54, Height = 54, Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(img, st.IsPixelArt ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
                    thumbBorder.Child = img;
                }
                cardStack.Children.Add(thumbBorder);

                cardStack.Children.Add(new TextBlock
                {
                    Text = st.Name,
                    FontFamily = PopoverUi.FluentFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PopoverUi.TextPrimary,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var btnRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                var useBtn = PopoverUi.CreatePillToggle(ru ? "Взять" : "Use", _state.SelectedCustomStampId == st.Id, () =>
                {
                    _state.SelectedCustomStampId = st.Id;
                    _state.ActiveTool = ToolType.CustomStamp;
                    _state.IsDrawMode = true;
                    _onSelectCustomStamp?.Invoke(st.Id);
                    Close();
                });
                useBtn.Height = 24;
                btnRow.Children.Add(useBtn);

                var delBtn = PopoverUi.CreatePillToggle("×", false, () =>
                {
                    bool wasSelected = string.Equals(_state.SelectedCustomStampId, st.Id, StringComparison.OrdinalIgnoreCase);
                    CustomStampStore.DeleteStamp(st.Id);
                    if (wasSelected)
                    {
                        var remaining = CustomStampStore.GetAll().FirstOrDefault();
                        _state.SelectedCustomStampId = remaining?.Id;
                        if (remaining is null)
                        {
                            if (_state.ActiveTool == ToolType.CustomStamp)
                                _state.ActiveTool = ToolType.Arrow;
                            if (_state.LastShapeTool == ToolType.CustomStamp)
                                _state.LastShapeTool = ToolType.Arrow;
                        }
                        NotifySettingsChangedInternal();
                    }
                }, tooltip: ru ? "Удалить" : "Delete");
                delBtn.Height = 24;
                delBtn.Foreground = PopoverUi.Danger;
                btnRow.Children.Add(delBtn);

                cardStack.Children.Add(btnRow);

                var card = new Border
                {
                    Background = PopoverUi.CardFill,
                    BorderBrush = _state.SelectedCustomStampId == st.Id ? PopoverUi.Accent : PopoverUi.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 8, 8),
                    Child = cardStack
                };
                galleryWrap.Children.Add(card);
            }
            rootStack.Children.Add(galleryWrap);
        }

        scroll.Content = rootStack;
        return scroll;
    }

    private void ResizePixelGrid(int newSize)
    {
        if (newSize == _pixelGridSize) return;
        PushPixelUndo();
        var next = new SKColor[newSize, newSize];
        int copy = Math.Min(newSize, _pixelGridSize);
        for (int y = 0; y < copy; y++)
            for (int x = 0; x < copy; x++)
                next[x, y] = _pixelBuffer[x, y];
        _pixelGridSize = newSize;
        _pixelBuffer = next;
    }

    private void PushPixelUndo()
    {
        var copy = (SKColor[,])_pixelBuffer.Clone();
        _pixelUndo.Push(copy);
        if (_pixelUndo.Count > 25)
        {
            var items = _pixelUndo.Take(20).Reverse().ToArray();
            _pixelUndo.Clear();
            foreach (var it in items) _pixelUndo.Push(it);
        }
    }

    private bool HasAnyPaintedPixels()
    {
        for (int y = 0; y < _pixelGridSize; y++)
            for (int x = 0; x < _pixelGridSize; x++)
                if (_pixelBuffer[x, y].Alpha > 0)
                    return true;
        return false;
    }

    private void OnPixelCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_importedPreviewBitmap is not null || _pixelCanvasImage is null)
            return;

        if (_isPixelPainting || _isPixelRightErasing)
            return;

        if (e.ChangedButton == MouseButton.Right)
        {
            PushPixelUndo();
            _isPixelRightErasing = true;
            _pixelCanvasImage.CaptureMouse();
            ApplyPixelAtPoint(e.GetPosition(_pixelCanvasImage), forceErase: true);
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left)
        {
            if (_pixelTool != "pick")
                PushPixelUndo();
            // Bucket fill and color picker are single-click tools — never drag-flood on MouseMove
            if (_pixelTool is "pen" or "eraser")
            {
                _isPixelPainting = true;
                _pixelCanvasImage.CaptureMouse();
            }
            ApplyPixelAtPoint(e.GetPosition(_pixelCanvasImage), forceErase: false);
            e.Handled = true;
        }
    }

    private void OnPixelCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (_importedPreviewBitmap is not null || _pixelCanvasImage is null)
            return;

        if (_isPixelPainting)
            ApplyPixelAtPoint(e.GetPosition(_pixelCanvasImage), forceErase: false);
        else if (_isPixelRightErasing)
            ApplyPixelAtPoint(e.GetPosition(_pixelCanvasImage), forceErase: true);
    }

    private void OnPixelCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPixelPainting || _isPixelRightErasing)
        {
            _isPixelPainting = false;
            _isPixelRightErasing = false;
            _pixelCanvasImage?.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void ApplyPixelAtPoint(Point pt, bool forceErase)
    {
        if (_pixelCanvasImage is null) return;
        double w = Math.Max(1, _pixelCanvasImage.ActualWidth);
        double h = Math.Max(1, _pixelCanvasImage.ActualHeight);
        int gx = Math.Clamp((int)(pt.X / w * _pixelGridSize), 0, _pixelGridSize - 1);
        int gy = Math.Clamp((int)(pt.Y / h * _pixelGridSize), 0, _pixelGridSize - 1);

        if (forceErase || _pixelTool == "eraser")
        {
            SetPixelWithMirror(gx, gy, SKColors.Transparent);
        }
        else if (_pixelTool == "pick")
        {
            var picked = _pixelBuffer[gx, gy];
            if (picked.Alpha > 0)
            {
                _pixelBrushColor = picked;
                _pixelTool = "pen";
                RenderActiveTab();
            }
            return;
        }
        else if (_pixelTool == "bucket")
        {
            FloodFill(gx, gy, _pixelBuffer[gx, gy], _pixelBrushColor);
        }
        else
        {
            SetPixelWithMirror(gx, gy, _pixelBrushColor);
        }

        RefreshPixelPreviewImage();
    }

    private void SetPixelWithMirror(int x, int y, SKColor color)
    {
        _pixelBuffer[x, y] = color;
        int mx = _pixelGridSize - 1 - x;
        int my = _pixelGridSize - 1 - y;
        if (_mirrorX) _pixelBuffer[mx, y] = color;
        if (_mirrorY) _pixelBuffer[x, my] = color;
        if (_mirrorX && _mirrorY) _pixelBuffer[mx, my] = color;
    }

    private void FloodFill(int startX, int startY, SKColor target, SKColor replacement)
    {
        if (target == replacement) return;
        var q = new Queue<(int X, int Y)>();
        q.Enqueue((startX, startY));
        while (q.Count > 0)
        {
            var (x, y) = q.Dequeue();
            if (x < 0 || y < 0 || x >= _pixelGridSize || y >= _pixelGridSize) continue;
            if (_pixelBuffer[x, y] != target) continue;
            _pixelBuffer[x, y] = replacement;
            q.Enqueue((x + 1, y));
            q.Enqueue((x - 1, y));
            q.Enqueue((x, y + 1));
            q.Enqueue((x, y - 1));
        }
    }

    private void RefreshPixelPreviewImage()
    {
        if (_pixelCanvasImage is null) return;

        // 288 = LCM(16, 24, 32) * 3 -> exact 18px, 12px, and 9px cells with zero sub-pixel grid drift
        const int previewPx = 288;
        using var bmp = new SKBitmap(new SKImageInfo(previewPx, previewPx, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            // Subtle checkerboard background
            const int tile = 12;
            using var darkTile = new SKPaint { Color = new SKColor(0x1D, 0x22, 0x2E) };
            using var lightTile = new SKPaint { Color = new SKColor(0x26, 0x2C, 0x3A) };
            for (int y = 0; y < previewPx; y += tile)
                for (int x = 0; x < previewPx; x += tile)
                    c.DrawRect(x, y, tile, tile, ((x / tile + y / tile) % 2 == 0) ? darkTile : lightTile);

            if (_importedPreviewBitmap is not null)
            {
                using var img = SKImage.FromBitmap(_importedPreviewBitmap);
                float scale = Math.Min((float)previewPx / _importedPreviewBitmap.Width, (float)previewPx / _importedPreviewBitmap.Height);
                float dw = _importedPreviewBitmap.Width * scale;
                float dh = _importedPreviewBitmap.Height * scale;
                float ox = (previewPx - dw) * 0.5f;
                float oy = (previewPx - dh) * 0.5f;
                c.DrawImage(img, new SKRect(ox, oy, ox + dw, oy + dh), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }
            else
            {
                float cell = (float)previewPx / _pixelGridSize;
                using var cellPaint = new SKPaint { IsAntialias = false };
                for (int y = 0; y < _pixelGridSize; y++)
                {
                    for (int x = 0; x < _pixelGridSize; x++)
                    {
                        var col = _pixelBuffer[x, y];
                        if (col.Alpha == 0) continue;
                        cellPaint.Color = col;
                        c.DrawRect(x * cell, y * cell, cell, cell, cellPaint);
                    }
                }

                // Subtle grid lines
                using var gridPaint = new SKPaint { Color = new SKColor(255, 255, 255, 22), StrokeWidth = 1f };
                for (int i = 1; i < _pixelGridSize; i++)
                {
                    float pos = i * cell;
                    c.DrawLine(pos, 0, pos, previewPx, gridPaint);
                    c.DrawLine(0, pos, previewPx, pos, gridPaint);
                }

                // Symmetry guide lines
                using var symPaint = new SKPaint { Color = new SKColor(0x60, 0xCD, 0xFF, 110), StrokeWidth = 1.4f };
                if (_mirrorX) c.DrawLine(previewPx * 0.5f, 0, previewPx * 0.5f, previewPx, symPaint);
                if (_mirrorY) c.DrawLine(0, previewPx * 0.5f, previewPx, previewPx * 0.5f, symPaint);
            }
        }

        int stride = bmp.RowBytes;
        var src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Pbgra32, null, bmp.GetPixels(), stride * bmp.Height, stride);
        src.Freeze();
        _pixelCanvasImage.Source = src;
    }

    private void ImportImageForStamp()
    {
        bool ru = L.IsRussian;
        var dlg = new OpenFileDialog
        {
            Title = ru ? "Выбери картинку для своей фигуры" : "Choose an image for your custom shape",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.ico)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.ico"
        };
        if (dlg.ShowDialog(this) != true)
            return;

        var prepared = CustomStampStore.PrepareImportedImage(dlg.FileName, trimTransparentMargins: true, convertToSilhouetteMask: false);
        if (prepared is null)
        {
            MessageBox.Show(
                this,
                ru ? "Не удалось прочитать картинку. Попробуй PNG, JPG или WebP." : "Could not decode this image file. Try a standard PNG, JPG, or WebP.",
                "KRLZ Pen",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _importedPreviewBitmap?.Dispose();
        _importedPreviewBitmap = prepared;
        _stampTintMode = false; // Default imported image to full-color sticker unless user ticks tint
        if (string.IsNullOrWhiteSpace(_stampNameDraft))
            _stampNameDraft = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        RenderActiveTab();
    }

    private void SaveCurrentStamp()
    {
        bool ru = L.IsRussian;
        SKBitmap? sprite = null;
        bool isPixelArt;

        if (_importedPreviewBitmap is not null)
        {
            isPixelArt = false;
            if (_stampTintMode)
            {
                int w = _importedPreviewBitmap.Width;
                int h = _importedPreviewBitmap.Height;
                ReadOnlySpan<byte> srcBytes = _importedPreviewBitmap.GetPixelSpan();

                // Preserve alpha on transparent PNG icons; strip white background only on fully opaque images
                bool hasTransparentPixels = false;
                for (int i = 3; i < srcBytes.Length; i += 4)
                {
                    if (srcBytes[i] < 220)
                    {
                        hasTransparentPixels = true;
                        break;
                    }
                }

                sprite = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
                Span<byte> dstBytes = sprite.GetPixelSpan();
                dstBytes.Clear();

                for (int i = 0; i + 3 < srcBytes.Length && i + 3 < dstBytes.Length; i += 4)
                {
                    byte b = srcBytes[i];
                    byte g = srcBytes[i + 1];
                    byte r = srcBytes[i + 2];
                    byte a = srcBytes[i + 3];
                    byte maskA;
                    if (hasTransparentPixels)
                    {
                        maskA = a;
                    }
                    else
                    {
                        float lum = (0.299f * r + 0.587f * g + 0.114f * b) / 255f;
                        maskA = lum > 0.92f ? (byte)0 : (byte)255;
                    }

                    if (maskA > 10)
                    {
                        dstBytes[i] = maskA;     // Premul white B
                        dstBytes[i + 1] = maskA; // Premul white G
                        dstBytes[i + 2] = maskA; // Premul white R
                        dstBytes[i + 3] = maskA; // A
                    }
                }
            }
            else
            {
                sprite = _importedPreviewBitmap.Copy();
            }
        }
        else
        {
            isPixelArt = true;
            // Verify at least 1 painted pixel
            bool anyPixel = false;
            sprite = new SKBitmap(new SKImageInfo(_pixelGridSize, _pixelGridSize, SKColorType.Bgra8888, SKAlphaType.Premul));
            for (int y = 0; y < _pixelGridSize; y++)
            {
                for (int x = 0; x < _pixelGridSize; x++)
                {
                    var px = _pixelBuffer[x, y];
                    if (px.Alpha > 0) anyPixel = true;
                    sprite.SetPixel(x, y, px);
                }
            }
            if (!anyPixel)
            {
                sprite.Dispose();
                MessageBox.Show(
                    this,
                    ru ? "Сначала нарисуй хотя бы пару пикселей на сетке (или выбери картинку)." : "Draw at least a few pixels on the grid (or pick an image) first.",
                    "KRLZ Pen",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }
        }

        using (sprite)
        {
            string name = string.IsNullOrWhiteSpace(_stampNameDraft)
                ? (ru ? $"Фигура {CustomStampStore.GetAll().Count + 1}" : $"Shape {CustomStampStore.GetAll().Count + 1}")
                : _stampNameDraft.Trim();

            CustomStampDefinition? saved;
            _suppressStampsChangedRefresh = true;
            try
            {
                saved = CustomStampStore.SaveStamp(sprite, name, isPixelArt, _stampTintMode, _editingStampId);
            }
            finally
            {
                _suppressStampsChangedRefresh = false;
            }

            if (saved is not null)
            {
                _state.SelectedCustomStampId = saved.Id;
                _editingStampId = null;
                _stampNameDraft = string.Empty;
                _importedPreviewBitmap?.Dispose();
                _importedPreviewBitmap = null;
                _pixelBuffer = new SKColor[_pixelGridSize, _pixelGridSize];
                _pixelUndo.Clear();
                NotifySettingsChangedInternal();
                RenderActiveTab();
            }
            else
            {
                MessageBox.Show(
                    this,
                    ru ? "Эта картинка полностью пустая или белая (в режиме штампа белый фон стал прозрачным). Отключи «Красить в цвет кисти» или выбери другую картинку."
                       : "This image became completely transparent (pure white background was stripped in tint mode). Uncheck 'Tint to active brush color' or pick another image.",
                    "KRLZ Pen",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Visual Helper Builders
    // ──────────────────────────────────────────────────────────────────────────

    private static StackPanel MakePageHeader(string title, string subtitle)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        s.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = PopoverUi.TextPrimary
        });
        s.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            Foreground = PopoverUi.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        });
        return s;
    }

    private static TextBlock MakeGuideSectionTitle(string title) =>
        new()
        {
            Text = title,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.Accent,
            Margin = new Thickness(2, 4, 0, 4)
        };

    private static Border MakeHighlightedCard(UIElement child, Brush borderBrush) =>
        new()
        {
            Background = PopoverUi.AccentSoft,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 6),
            Child = child
        };

    private static FrameworkElement MakeSettingToggle(string title, string description, bool isChecked, Action<bool> onChanged)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var cb = new CheckBox
        {
            IsChecked = isChecked,
            Content = title,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary
        };
        cb.Checked += (_, _) => onChanged(true);
        cb.Unchecked += (_, _) => onChanged(false);
        stack.Children.Add(cb);

        stack.Children.Add(new TextBlock
        {
            Text = description,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Foreground = PopoverUi.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(26, 2, 0, 0)
        });
        return stack;
    }

    private static void AddGuideRow(Panel parent, string keyText, string title, string humanDesc)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(155) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var keyPill = new Border
        {
            Background = PopoverUi.SurfaceActive,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 4, 9, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = keyText,
                FontFamily = new FontFamily("Cascadia Code, Consolas, Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PopoverUi.Accent
            }
        };
        Grid.SetColumn(keyPill, 0);
        grid.Children.Add(keyPill);

        var textStack = new StackPanel();
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary
        });
        textStack.Children.Add(new TextBlock
        {
            Text = humanDesc,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Foreground = PopoverUi.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 0)
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        parent.Children.Add(grid);
    }

    private static string GetActionTitle(HotkeyAction action, bool ru) => action switch
    {
        HotkeyAction.ToggleDrawMode => ru ? "Включить / выключить рисование" : "Toggle Draw Mode",
        HotkeyAction.ToggleHideDrawings => ru ? "Спрятать / показать рисунки (глазок)" : "Hide / Show Drawings",
        HotkeyAction.ToggleGamingSafeMode => ru ? "Игровой режим (Защита мыши)" : "Toggle Gaming Safe Mode",
        HotkeyAction.ToolSelect => ru ? "Инструмент: Выбор" : "Tool: Select",
        HotkeyAction.ToolPencil => ru ? "Инструмент: Карандаш" : "Tool: Pencil",
        HotkeyAction.ToolPaintBrush => ru ? "Инструмент: Кисть / Маркер" : "Tool: Paint Brush",
        HotkeyAction.ToolEraser => ru ? "Инструмент: Ластик" : "Tool: Eraser",
        HotkeyAction.ToolShape => ru ? "Инструмент: Фигуры" : "Tool: Shapes",
        HotkeyAction.ToolMarks => ru ? "Инструмент: Штампы и Замазка" : "Tool: Stamps & Blur",
        HotkeyAction.ToolText => ru ? "Инструмент: Текст" : "Tool: Text",
        HotkeyAction.ToolLaser => ru ? "Инструмент: Лазерная указка" : "Tool: Laser Pointer",
        HotkeyAction.ToggleSpotlight => ru ? "Прожектор (подсветка курсора)" : "Toggle Spotlight",
        HotkeyAction.ToggleZoom => ru ? "Лупа (приближение экрана)" : "Toggle Magnifier",
        HotkeyAction.ClearLayer => ru ? "Очистить активный слой" : "Clear Active Layer",
        _ => action.ToString()
    };
}
