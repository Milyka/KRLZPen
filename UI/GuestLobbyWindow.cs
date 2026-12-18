using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using KRLZPen.Core.Diagnostics;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Online;
using KRLZPen.Rendering;
using KRLZPen.UI.Popovers;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace KRLZPen.UI;

/// <summary>
/// Dedicated Guest Lobby Viewer & Drawing Studio Window (v1.2.0):
/// Opens automatically when joining a friend's lobby via invite or code (hiding the desktop Overlay & Dock).
/// Layout:
///  - Left side: Vertical Size & Opacity sliders with live diameter preview
///  - Center: Friend's live shared screen (embedded WebView2 WebRTC receiver) + aligned SkiaSharp drawing canvas
///  - Right side: Full drawing tools (Pen, Highlighter, Arrow, Rect, Ellipse, Color Swatches, Undo, Clear)
///    and at the VERY BOTTOM RIGHT — red "Leave Lobby" button that closes this window and restores the Overlay & Dock.
/// </summary>
public sealed class GuestLobbyWindow : Window
{
    private static readonly SKColor[] QuickColors =
    [
        new(0x60, 0xCD, 0xFF), new(0xFF, 0x3B, 0x5C), new(0x3D, 0xDC, 0x84), new(0xFF, 0xC4, 0x00),
        new(0xA7, 0x8B, 0xFA), new(0xFB, 0x92, 0x3C), new(0xFF, 0xFF, 0xFF), new(0x0B, 0x0F, 0x17)
    ];

    private readonly AppState _state;
    private readonly OnlineAuthService _auth;
    private readonly LobbySyncService _lobby;
    private readonly Action<string?> _onExitedGuestMode;

    private string _activeTool = "pen"; // pen | highlighter | arrow | rect | ellipse
    private SKColor _activeColor;
    private float _strokeWidth = 4f;
    private float _strokeOpacity = 1.0f;

    private WebView2? _webView;
    private Border _stageContainer = null!;
    private Border _fallbackTopBanner = null!;
    private Ellipse _videoStatusDot = null!;
    private TextBlock _videoStatusBadge = null!;
    private TextBlock _membersBadge = null!;
    private TextBlock _lockBannerText = null!;
    private Border _lockBanner = null!;
    private TextBlock _sizeReadout = null!;
    private TextBlock _opacityReadout = null!;
    private Ellipse _sizeDotPreview = null!;
    private readonly Dictionary<string, Button> _toolButtons = new();
    private readonly List<(SKColor Color, Button Btn)> _colorButtons = [];

    private GuestCanvasOverlayWindow? _canvasOverlay;
    private double _videoAspect = 16.0 / 9.0;
    private bool _hasVideo;
    private bool _videoIceFailed;
    private bool _isLeaving;
    private bool _webViewReady;
    private (string Type, string Sdp)? _pendingOffer;
    private readonly List<string> _pendingHostIce = [];

    internal static bool IsAppShuttingDown { get; set; }

    public GuestLobbyWindow(
        AppState state,
        OnlineAuthService auth,
        LobbySyncService lobby,
        Action<string?> onExitedGuestMode)
    {
        _state = state;
        _auth = auth;
        _lobby = lobby;
        _onExitedGuestMode = onExitedGuestMode;
        _activeColor = state.PrimaryColor;
        _strokeWidth = Math.Clamp(state.StrokeWidth, 1f, 40f);
        _strokeOpacity = Math.Clamp(state.StrokeOpacity, 0.1f, 1f);
        if (lobby.Meta?.AspectRatio is > 0.25f and < 6.0f)
            _videoAspect = lobby.Meta.AspectRatio;

        bool ru = L.IsRussian;
        string lobbyTitle = lobby.Meta?.Title ?? lobby.ActiveLobbyCode ?? "Lobby";
        Title = ru ? $"KRLZ Pen — Лобби: {lobbyTitle}" : $"KRLZ Pen — Lobby: {lobbyTitle}";
        Width = 1140;
        Height = 700;
        MinWidth = 820;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x0D, 0x10, 0x18));

        try
        {
            Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/KRLZPen.ico", UriKind.Absolute));
        }
        catch { }

        BuildLayout();

        Loaded += OnLoaded;
        LocationChanged += (_, _) => SyncCanvasOverlayBounds();
        SizeChanged += (_, _) => SyncCanvasOverlayBounds();
        StateChanged += (_, _) => SyncCanvasOverlayBounds();
        Closed += OnWindowClosed;

        _lobby.LobbyStateChanged += OnLobbyStateChanged;
        _lobby.LobbyEndedWithNotice += OnLobbyEndedRemotely;
        _lobby.SignalOfferReceived += OnSignalOfferReceived;
        _lobby.SignalHostIceReceived += OnSignalHostIceReceived;
        _lobby.SignalCleared += OnSignalCleared;
    }

    private void BuildLayout()
    {
        bool ru = L.IsRussian;
        var panelBg = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x13, 0x17, 0x22));
        var borderCol = PopoverUi.MakeFrozenBrush(Color.FromArgb(40, 255, 255, 255));

        var outerDock = new DockPanel();

        // ── TOP BAR ────────────────────────────────────────────────────────────
        var topBar = new Border
        {
            Height = 42,
            Background = panelBg,
            BorderBrush = borderCol,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 0, 14, 0)
        };
        var topDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };

        var rightPills = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _videoStatusDot = new Ellipse
        {
            Width = 7.5,
            Height = 7.5,
            Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x9A, 0xA8, 0xBE)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        rightPills.Children.Add(_videoStatusDot);

        _videoStatusBadge = new TextBlock
        {
            Text = ru ? "Ожидание трансляции экрана хоста…" : "Waiting for host screen share…",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Foreground = PopoverUi.MakeFrozenBrush(Color.FromRgb(0xB6, 0xC2, 0xD6)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        rightPills.Children.Add(_videoStatusBadge);

        var openBrowserBtn = PopoverUi.CreatePillToggle(
            ru ? "Браузер" : "Browser",
            isActive: false,
            onClick: OpenLobbyInBrowser,
            tooltip: ru ? "Открыть видео трансляцию в браузере" : "Open live video stream in browser");
        openBrowserBtn.Height = 23;
        openBrowserBtn.FontSize = 10.5;
        openBrowserBtn.Margin = new Thickness(0, 0, 10, 0);
        rightPills.Children.Add(openBrowserBtn);

        var membersIcon = IconFactory.MakeStrokePath(
            "M6.5,7.5 A2.3,2.3 0 1 1 6.49,7.5 Z M2.5,14 C2.5,11.5 4.3,10 6.5,10 C8.7,10 10.5,11.5 10.5,14 M12,7.8 A1.9,1.9 0 1 1 11.99,7.8 Z M11.5,10.3 C13.3,10.5 14.8,11.8 14.8,14",
            PopoverUi.Accent, 14, 1.35);
        rightPills.Children.Add(new Border
        {
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = membersIcon
        });

        _membersBadge = new TextBlock
        {
            Text = $"{_lobby.Members.Count}",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightPills.Children.Add(_membersBadge);
        DockPanel.SetDock(rightPills, Dock.Right);
        topDock.Children.Add(rightPills);

        var leftInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftInfo.Children.Add(new TextBlock
        {
            Text = _lobby.Meta?.Title ?? "Friend's Screen",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        leftInfo.Children.Add(new Border
        {
            Background = PopoverUi.AccentSoft,
            BorderBrush = PopoverUi.AccentBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            Child = new TextBlock
            {
                Text = _lobby.ActiveLobbyCode ?? "",
                FontFamily = new FontFamily("Cascadia Code, Consolas"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = PopoverUi.Accent
            }
        });
        topDock.Children.Add(leftInfo);
        topBar.Child = topDock;
        DockPanel.SetDock(topBar, Dock.Top);
        outerDock.Children.Add(topBar);

        // ── MAIN 3-COLUMN WORKSPACE: [LEFT SLIDERS] [CENTER SCREEN] [RIGHT TOOLS + LEAVE] ──
        var mainGrid = new Grid();
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });

        // 1. LEFT SIDE: Size & Opacity vertical sliders
        var leftRail = new Border
        {
            Background = panelBg,
            BorderBrush = borderCol,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(6, 14, 6, 14)
        };
        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Live size circle preview
        var previewHolder = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = PopoverUi.MakeFrozenBrush(Color.FromArgb(24, 255, 255, 255)),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _sizeDotPreview = new Ellipse
        {
            Width = Math.Clamp(_strokeWidth, 4, 28),
            Height = Math.Clamp(_strokeWidth, 4, 28),
            Opacity = _strokeOpacity,
            Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(_activeColor.Red, _activeColor.Green, _activeColor.Blue))
        };
        previewHolder.Child = _sizeDotPreview;
        Grid.SetRow(previewHolder, 0);
        leftGrid.Children.Add(previewHolder);

        // Size Slider
        var sizeStack = new Grid();
        sizeStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sizeStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sizeStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var sizeTitle = new TextBlock
        {
            Text = ru ? "Размер" : "Size",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10.5,
            Foreground = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x9A, 0xA8, 0xBE)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        };
        Grid.SetRow(sizeTitle, 0);
        sizeStack.Children.Add(sizeTitle);

        var slimVerticalStyle = Application.Current?.TryFindResource("VerticalSlimSlider") as Style;
        var sizeSlider = new Slider
        {
            Orientation = Orientation.Vertical,
            Minimum = 1,
            Maximum = 40,
            Value = _strokeWidth,
            IsMoveToPointEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
            Style = slimVerticalStyle
        };
        sizeSlider.ValueChanged += (_, e) =>
        {
            _strokeWidth = (float)Math.Round(e.NewValue);
            _sizeReadout.Text = $"{_strokeWidth:0} px";
            double d = Math.Clamp(_strokeWidth, 4, 28);
            _sizeDotPreview.Width = d;
            _sizeDotPreview.Height = d;
        };
        Grid.SetRow(sizeSlider, 1);
        sizeStack.Children.Add(sizeSlider);

        _sizeReadout = new TextBlock
        {
            Text = $"{_strokeWidth:0} px",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 8)
        };
        Grid.SetRow(_sizeReadout, 2);
        sizeStack.Children.Add(_sizeReadout);
        Grid.SetRow(sizeStack, 1);
        leftGrid.Children.Add(sizeStack);

        var leftDiv = new Border
        {
            Height = 1,
            Background = borderCol,
            Margin = new Thickness(6, 4, 6, 8)
        };
        Grid.SetRow(leftDiv, 2);
        leftGrid.Children.Add(leftDiv);

        // Opacity Slider
        var opStack = new Grid();
        opStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        opStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        opStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var opTitle = new TextBlock
        {
            Text = ru ? "Прозр." : "Opacity",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10.5,
            Foreground = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x9A, 0xA8, 0xBE)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        };
        Grid.SetRow(opTitle, 0);
        opStack.Children.Add(opTitle);

        var opSlider = new Slider
        {
            Orientation = Orientation.Vertical,
            Minimum = 10,
            Maximum = 100,
            Value = Math.Round(_strokeOpacity * 100),
            IsMoveToPointEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
            Style = slimVerticalStyle
        };
        opSlider.ValueChanged += (_, e) =>
        {
            _strokeOpacity = (float)(e.NewValue / 100.0);
            _opacityReadout.Text = $"{(int)Math.Round(e.NewValue)}%";
            _sizeDotPreview.Opacity = _strokeOpacity;
        };
        Grid.SetRow(opSlider, 1);
        opStack.Children.Add(opSlider);

        _opacityReadout = new TextBlock
        {
            Text = $"{(int)Math.Round(_strokeOpacity * 100)}%",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        };
        Grid.SetRow(_opacityReadout, 2);
        opStack.Children.Add(_opacityReadout);
        Grid.SetRow(opStack, 3);
        leftGrid.Children.Add(opStack);

        leftRail.Child = leftGrid;
        Grid.SetColumn(leftRail, 0);
        mainGrid.Children.Add(leftRail);

        // 2. CENTER: Live Shared Screen (WebView2 WebRTC Video) + Non-blocking Fallback Banner
        var centerGrid = new Grid
        {
            Background = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x07, 0x0A, 0x10))
        };
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _fallbackTopBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(10, 10, 10, 0),
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            Background = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x15, 0x1B, 0x28)),
            BorderBrush = PopoverUi.AccentBorder,
            BorderThickness = new Thickness(1)
        };
        var fbDock = new DockPanel();
        var fbBtn = PopoverUi.CreatePillToggle(
            ru ? "Открыть видео в браузере" : "Open Video in Browser",
            isActive: true,
            onClick: OpenLobbyInBrowser);
        fbBtn.Height = 26;
        fbBtn.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(fbBtn, Dock.Right);
        fbDock.Children.Add(fbBtn);
        fbDock.Children.Add(new TextBlock
        {
            Text = ru
                ? "WebView2 Runtime не найден — встроенное видео недоступно, но холст ниже полностью синхронизирует рисунки в реальном времени!"
                : "WebView2 Runtime not found — embedded video is unavailable, but the live drawing canvas below syncs strokes in real time!",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        _fallbackTopBanner.Child = fbDock;
        Grid.SetRow(_fallbackTopBanner, 0);
        centerGrid.Children.Add(_fallbackTopBanner);

        _stageContainer = new Border
        {
            Margin = new Thickness(10),
            CornerRadius = new CornerRadius(10),
            BorderBrush = borderCol,
            BorderThickness = new Thickness(1),
            Background = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x09, 0x0D, 0x16)),
            ClipToBounds = true
        };
        _stageContainer.SizeChanged += (_, _) => SyncCanvasOverlayBounds();

        _webView = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 9, 13, 22)
        };
        _stageContainer.Child = _webView;
        Grid.SetRow(_stageContainer, 1);
        centerGrid.Children.Add(_stageContainer);

        // Lock notice banner
        _lockBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0),
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = new CornerRadius(14),
            Background = PopoverUi.MakeFrozenBrush(Color.FromArgb(220, 0x99, 0x1B, 0x2F)),
            BorderBrush = PopoverUi.Danger,
            BorderThickness = new Thickness(1)
        };
        _lockBannerText = new TextBlock
        {
            Text = ru ? "Рисование временно отключено хостом" : "Drawing temporarily locked by host",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        };
        _lockBanner.Child = _lockBannerText;
        Grid.SetRow(_lockBanner, 1);
        centerGrid.Children.Add(_lockBanner);

        Grid.SetColumn(centerGrid, 1);
        mainGrid.Children.Add(centerGrid);

        // 3. RIGHT SIDE: Full Drawing Tools + AT THE VERY BOTTOM RIGHT -> Red "Покинуть лобби" button!
        var rightRail = new Border
        {
            Background = panelBg,
            BorderBrush = borderCol,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(7, 10, 7, 10)
        };
        var rightDock = new DockPanel();

        // VERY BOTTOM RIGHT: Red Leave Lobby button
        var leaveBtn = new Button
        {
            Height = 46,
            Margin = new Thickness(0, 8, 0, 0),
            Cursor = Cursors.Hand,
            Background = PopoverUi.MakeFrozenBrush(Color.FromArgb(55, 0xFF, 0x4D, 0x5E)),
            BorderBrush = PopoverUi.Danger,
            BorderThickness = new Thickness(1.2),
            ToolTip = ru ? "Покинуть лобби и вернуть обычный оверлей" : "Leave lobby and restore desktop overlay",
            Template = PopoverUi.BuildRoundedButtonTemplate(9),
            Content = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    IconFactory.MakeStrokePath("M10,3.5 L5,3.5 C4.2,3.5 3.5,4.2 3.5,5 L3.5,13 C3.5,13.8 4.2,14.5 5,14.5 L10,14.5 M7.5,9 L15,9 M12,6 L15,9 L12,12", PopoverUi.Danger, 15, 1.55),
                    new TextBlock
                    {
                        Text = ru ? "Выйти" : "Leave",
                        FontFamily = PopoverUi.FluentFont,
                        FontSize = 10.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = PopoverUi.Danger,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 2, 0, 0)
                    }
                }
            }
        };
        leaveBtn.Click += async (_, _) => await LeaveLobbyAndCloseAsync(notice: null);
        DockPanel.SetDock(leaveBtn, Dock.Bottom);
        rightDock.Children.Add(leaveBtn);

        // Scrollable drawing tools column
        var toolsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var toolsStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

        AddToolButton(toolsStack, "pen", IconFactory.CreatePencilIcon(Brushes.White, 17), ru ? "Карандаш / Перо" : "Pen");
        AddToolButton(toolsStack, "highlighter", IconFactory.CreatePaintBrushIcon(Brushes.White, 17), ru ? "Маркер-выделитель" : "Highlighter");
        AddToolButton(toolsStack, "arrow", IconFactory.CreateShapeGeometryIcon(ToolType.Arrow, Brushes.White, 17), ru ? "Стрелка" : "Arrow");
        AddToolButton(toolsStack, "rect", IconFactory.CreateShapeGeometryIcon(ToolType.Rectangle, Brushes.White, 17), ru ? "Прямоугольник" : "Rectangle");
        AddToolButton(toolsStack, "ellipse", IconFactory.CreateShapeGeometryIcon(ToolType.Ellipse, Brushes.White, 17), ru ? "Круг / Овал" : "Ellipse");

        toolsStack.Children.Add(new Border { Height = 1, Background = borderCol, Margin = new Thickness(4, 8, 4, 8) });

        // 2-column vibrant color palette
        var colorGrid = new WrapPanel { Width = 60, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var col in QuickColors)
        {
            var captured = col;
            var btn = PopoverUi.CreateCircularSwatchButton(
                col,
                $"#{col.Red:X2}{col.Green:X2}{col.Blue:X2}",
                col == _activeColor,
                () => SelectColor(captured),
                diameter: 26);
            _colorButtons.Add((col, btn));
            colorGrid.Children.Add(btn);
        }
        toolsStack.Children.Add(colorGrid);

        toolsStack.Children.Add(new Border { Height = 1, Background = borderCol, Margin = new Thickness(4, 8, 4, 8) });

        // Undo last stroke & Clear my strokes
        var undoBtn = MakeRightActionBtn(
            IconFactory.MakeStrokePath("M6,7 L2.5,10.5 L6,14 M3,10.5 L12,10.5 C14.5,10.5 15.5,8.8 15.5,7 C15.5,5.2 14,4 12,4 L8,4", Brushes.White, 16, 1.5),
            ru ? "Отменить свой последний штрих (Ctrl+Z)" : "Undo my last stroke (Ctrl+Z)",
            () =>
            {
                _canvasOverlay?.ClearPendingEchoes();
                _ = _lobby.UndoLastMyStrokeAsync();
            });
        toolsStack.Children.Add(undoBtn);

        var clearMineBtn = MakeRightActionBtn(
            IconFactory.MakeStrokePath("M3.5,5 L14.5,5 M6.5,5 L7,3 L11,3 L11.5,5 M5,5 L5.8,15 L12.2,15 L13,5", PopoverUi.Danger, 16, 1.45),
            ru ? "Очистить все мои рисунки" : "Clear all my drawings",
            () =>
            {
                _canvasOverlay?.ClearPendingEchoes();
                if (_auth.CurrentSession is not null)
                    _ = _lobby.ClearStrokesByAuthorAsync(_auth.CurrentSession.Uid);
            });
        toolsStack.Children.Add(clearMineBtn);

        toolsScroll.Content = toolsStack;
        rightDock.Children.Add(toolsScroll);
        rightRail.Child = rightDock;
        Grid.SetColumn(rightRail, 2);
        mainGrid.Children.Add(rightRail);

        outerDock.Children.Add(mainGrid);
        Content = outerDock;

        RefreshToolButtons();
        RefreshLobbyStatusUi();
    }

    private void AddToolButton(Panel parent, string id, UIElement icon, string tooltip)
    {
        var btn = new Button
        {
            Width = 46,
            Height = 42,
            Margin = new Thickness(0, 3, 0, 3),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            BorderThickness = new Thickness(1.2),
            Content = icon,
            Template = PopoverUi.BuildRoundedButtonTemplate(9)
        };
        btn.Click += (_, _) =>
        {
            _activeTool = id;
            RefreshToolButtons();
        };
        _toolButtons[id] = btn;
        parent.Children.Add(btn);
    }

    private static Button MakeRightActionBtn(UIElement icon, string tooltip, Action onClick)
    {
        var btn = new Button
        {
            Width = 46,
            Height = 38,
            Margin = new Thickness(0, 3, 0, 3),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Background = PopoverUi.CardFill,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            Content = icon,
            Template = PopoverUi.BuildRoundedButtonTemplate(9)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void RefreshToolButtons()
    {
        foreach (var kv in _toolButtons)
        {
            bool active = kv.Key == _activeTool;
            FluentDockProps.SetIsActiveTool(kv.Value, active);
            kv.Value.Background = active ? PopoverUi.AccentSoft : PopoverUi.CardFill;
            kv.Value.BorderBrush = active ? PopoverUi.Accent : PopoverUi.BorderSubtle;
        }
    }

    private void OpenLobbyInBrowser()
    {
        string code = _lobby.ActiveLobbyCode ?? string.Empty;
        if (!OnlineIdValidator.IsSafeKey(code))
            return;
        AuthorSignatureWindow.OpenExternalUrl($"{OnlineConfig.WebAppUrl}/join/{Uri.EscapeDataString(code)}");
    }

    private void SelectColor(SKColor col)
    {
        _activeColor = col;
        _sizeDotPreview.Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(col.Red, col.Green, col.Blue));
        foreach (var (c, btn) in _colorButtons)
        {
            bool sel = c == col;
            btn.BorderBrush = sel ? PopoverUi.Accent : Brushes.Transparent;
            btn.BorderThickness = new Thickness(sel ? 2.0 : 1.5);
        }
    }

    private bool _isFallbackMode;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        DpiChanged += (_, _) => SyncCanvasOverlayBounds();
        Closing += OnWindowClosing;
        PreviewKeyDown += OnGuestPreviewKeyDown;

        // Create transparent owned SkiaSharp overlay perfectly tracking the live video rect (zero WebView2 airspace conflict!)
        _canvasOverlay = new GuestCanvasOverlayWindow(this);
        _canvasOverlay.Show();
        SyncCanvasOverlayBounds();
        RefreshLobbyStatusUi();

        // Start WebRTC RTDB signaling listener immediately
        _lobby.StartGuestSignalListener();

        // Initialize embedded WebView2 WebRTC video player
        await InitWebViewReceiverAsync();
    }

    private void OnGuestPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl);
        if (ctrl && e.Key == Key.Z)
        {
            _canvasOverlay?.ClearPendingEchoes();
            _ = _lobby.UndoLastMyStrokeAsync();
            e.Handled = true;
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!IsAppShuttingDown && Application.Current is not null && !_isLeaving && _lobby.IsConnected)
        {
            // Run graceful async disconnect (capped at 2.5s) BEFORE restoring desktop overlay/toolbar
            e.Cancel = true;
            _ = LeaveLobbyAndCloseAsync(null);
        }
    }

    private async Task InitWebViewReceiverAsync()
    {
        if (_webView is null || _isLeaving) return;
        try
        {
            string assetsDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KRLZPen",
                "webview-assets");
            string userDataDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KRLZPen",
                "webview-data");
            Directory.CreateDirectory(assetsDir);
            Directory.CreateDirectory(userDataDir);

            File.WriteAllText(System.IO.Path.Combine(assetsDir, "receiver.html"), BuildReceiverHtml(L.IsRussian));

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataDir);
            if (_isLeaving || _webView is null) return;
            await _webView.EnsureCoreWebView2Async(env);
            if (_isLeaving || _webView is null) return;

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            core.SetVirtualHostNameToFolderMapping(
                "krlzpen.local",
                assetsDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnWebViewMessageReceived;
            core.NavigationCompleted += (_, navArgs) =>
            {
                if (!navArgs.IsSuccess) return;
                _webViewReady = true;
                FlushPendingSignalsToWebView();
            };

            core.Navigate("https://krlzpen.local/receiver.html");
        }
        catch (Exception ex)
        {
            if (_isLeaving) return;
            CrashLogger.LogException("GuestLobbyWindow.InitWebViewReceiverAsync", ex);
            ShowWebViewFallbackUi();
        }
    }

    private void ShowWebViewFallbackUi()
    {
        _isFallbackMode = true;
        _fallbackTopBanner.Visibility = Visibility.Visible;
        try { _webView?.Dispose(); } catch { }
        _webView = null;

        bool ru = L.IsRussian;
        _stageContainer.Child = new Border
        {
            Background = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x0B, 0x0F, 0x18)),
            Child = new TextBlock
            {
                Text = ru
                    ? "Интерактивный холст синхронизации — рисуйте прямо здесь, ваши штрихи мгновенно отображаются на экране хоста"
                    : "Live Collaborative Drawing Stage — draw right here, your strokes appear on the host's screen in real time",
                FontFamily = PopoverUi.FluentFont,
                FontSize = 12,
                Foreground = PopoverUi.MakeFrozenBrush(Color.FromArgb(110, 0xB6, 0xC2, 0xD6)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 420,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false
            }
        };
        Dispatcher.BeginInvoke(SyncCanvasOverlayBounds);
    }

    private void OnSignalOfferReceived(string type, string sdp)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _videoIceFailed = false;
            _pendingOffer = (type, sdp);
            _pendingHostIce.Clear();
            RefreshLobbyStatusUi();
            if (_webViewReady)
                FlushPendingSignalsToWebView();
        });
    }

    private void OnSignalHostIceReceived(string candidateJson)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_webViewReady && _webView?.CoreWebView2 is not null && _pendingOffer is null)
            {
                PostJsonToWebView(new { kind = "hostIce", candidateJson });
            }
            else
            {
                _pendingHostIce.Add(candidateJson);
            }
        });
    }

    private void OnSignalCleared()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _pendingOffer = null;
            _pendingHostIce.Clear();
            _hasVideo = false;
            _videoIceFailed = false;
            RefreshLobbyStatusUi();
            if (_webViewReady)
                PostJsonToWebView(new { kind = "clear" });
        });
    }

    private void FlushPendingSignalsToWebView()
    {
        if (!_webViewReady || _webView?.CoreWebView2 is null)
            return;

        if (_pendingOffer.HasValue)
        {
            var (type, sdp) = _pendingOffer.Value;
            _pendingOffer = null;
            PostJsonToWebView(new { kind = "offer", type, sdp });
        }

        if (_pendingHostIce.Count > 0)
        {
            foreach (string ice in _pendingHostIce)
                PostJsonToWebView(new { kind = "hostIce", candidateJson = ice });
            _pendingHostIce.Clear();
        }
    }

    private void PostJsonToWebView(object payload)
    {
        try
        {
            _webView?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
        }
        catch { }
    }

    private void OnWebViewMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string kind = root.TryGetProperty("kind", out var k) ? (k.GetString() ?? "") : "";

            if (kind == "answer")
            {
                string sdp = root.GetProperty("sdp").GetString() ?? "";
                if (!string.IsNullOrEmpty(sdp))
                    _ = _lobby.SendGuestAnswerAsync(sdp);
            }
            else if (kind == "guestIce")
            {
                string cand = root.GetProperty("candidateJson").GetString() ?? "";
                if (!string.IsNullOrEmpty(cand))
                    _ = _lobby.SendGuestIceAsync(cand);
            }
            else if (kind == "videoState")
            {
                bool active = root.TryGetProperty("active", out var a) && a.GetBoolean();
                int vw = root.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                int vh = root.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                _hasVideo = active;
                if (active)
                    _videoIceFailed = false;
                if (vw > 0 && vh > 0)
                    _videoAspect = Math.Clamp((double)vw / vh, 0.25, 6.0);
                RefreshLobbyStatusUi();
                SyncCanvasOverlayBounds();
            }
            else if (kind == "videoFailed")
            {
                _hasVideo = false;
                _videoIceFailed = true;
                RefreshLobbyStatusUi();
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("GuestLobbyWindow.OnWebViewMessageReceived", ex);
        }
    }

    private void OnLobbyStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnLobbyStateChanged);
            return;
        }

        if (!_hasVideo && _lobby.Meta?.AspectRatio is > 0.25f and < 6.0f &&
            Math.Abs(_videoAspect - _lobby.Meta.AspectRatio) > 0.01)
        {
            _videoAspect = _lobby.Meta.AspectRatio;
            SyncCanvasOverlayBounds();
        }

        RefreshLobbyStatusUi();
        _canvasOverlay?.InvalidateCanvas();
    }

    private void OnLobbyEndedRemotely(string reason)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnLobbyEndedRemotely(reason));
            return;
        }
        _ = LeaveLobbyAndCloseAsync(reason);
    }

    private void RefreshLobbyStatusUi()
    {
        bool ru = L.IsRussian;
        _membersBadge.Text = $"{_lobby.Members.Count}";
        if (_hasVideo)
        {
            _videoStatusDot.Fill = PopoverUi.GreenAccent;
            _videoStatusBadge.Text = ru ? "Экран хоста в эфире" : "Live Host Screen";
            _videoStatusBadge.Foreground = PopoverUi.GreenAccent;
        }
        else if (_isFallbackMode)
        {
            _videoStatusDot.Fill = PopoverUi.Accent;
            _videoStatusBadge.Text = ru ? "Синхронизация холста активна (видео в браузере)" : "Canvas sync active (video in browser)";
            _videoStatusBadge.Foreground = PopoverUi.Accent;
        }
        else if (_videoIceFailed)
        {
            var warnBrush = PopoverUi.MakeFrozenBrush(Color.FromRgb(0xFF, 0xB0, 0x20));
            _videoStatusDot.Fill = warnBrush;
            _videoStatusBadge.Text = ru
                ? "P2P-видео ограничено NAT — нажмите «Браузер» или рисуйте прямо на холсте"
                : "P2P video blocked by NAT — click Browser or draw directly on canvas";
            _videoStatusBadge.Foreground = warnBrush;
        }
        else
        {
            var idleBrush = PopoverUi.MakeFrozenBrush(Color.FromRgb(0xB6, 0xC2, 0xD6));
            _videoStatusDot.Fill = idleBrush;
            _videoStatusBadge.Text = ru ? "Ожидание трансляции экрана хоста…" : "Waiting for host screen share…";
            _videoStatusBadge.Foreground = idleBrush;
        }

        bool canDraw = _lobby.CanCurrentUserDraw;
        string lockText = string.Empty;
        if (!canDraw)
        {
            bool lockedAll = _lobby.Meta?.GlobalDrawLocked == true;
            lockText = lockedAll
                ? (ru ? "Хост временно заблокировал рисование всем" : "Host locked drawing for everyone")
                : (ru ? "Хост временно отключил твоё рисование" : "Host muted your drawing");
        }
        _lockBanner.Visibility = Visibility.Collapsed;
        _lockBannerText.Text = lockText;
        _canvasOverlay?.UpdateLockBanner(!canDraw, lockText);
    }

    internal void SyncCanvasOverlayBounds()
    {
        if (_canvasOverlay is null || !_canvasOverlay.IsLoaded || !IsLoaded || WindowState == WindowState.Minimized)
        {
            if (_canvasOverlay is not null && WindowState == WindowState.Minimized)
                _canvasOverlay.Hide();
            return;
        }

        if (!_canvasOverlay.IsVisible && IsVisible)
            _canvasOverlay.Show();

        if (_stageContainer.ActualWidth < 10 || _stageContainer.ActualHeight < 10 || PresentationSource.FromVisual(this) is null)
            return;

        try
        {
            var hostSource = PresentationSource.FromVisual(this);
            var overlaySource = PresentationSource.FromVisual(_canvasOverlay) ?? hostSource;
            var hostToDevice = hostSource?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            var overlayFromDevice = overlaySource?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

            Point topLeftPhys = _stageContainer.PointToScreen(new Point(1, 1));
            double availWPhys = Math.Max(10, (_stageContainer.ActualWidth - 2) * hostToDevice.M11);
            double availHPhys = Math.Max(10, (_stageContainer.ActualHeight - 2) * hostToDevice.M22);

            // Fit exact video aspect ratio (letterbox/pillarbox) in physical pixels so mixed-DPI monitors align 1:1!
            double targetWPhys = availWPhys;
            double targetHPhys = targetWPhys / _videoAspect;
            if (targetHPhys > availHPhys)
            {
                targetHPhys = availHPhys;
                targetWPhys = targetHPhys * _videoAspect;
            }

            double oxPhys = topLeftPhys.X + (availWPhys - targetWPhys) * 0.5;
            double oyPhys = topLeftPhys.Y + (availHPhys - targetHPhys) * 0.5;

            Point topLeftDip = overlayFromDevice.Transform(new Point(oxPhys, oyPhys));
            Point botRightDip = overlayFromDevice.Transform(new Point(oxPhys + targetWPhys, oyPhys + targetHPhys));

            _canvasOverlay.Left = topLeftDip.X;
            _canvasOverlay.Top = topLeftDip.Y;
            _canvasOverlay.Width = Math.Max(10, botRightDip.X - topLeftDip.X);
            _canvasOverlay.Height = Math.Max(10, botRightDip.Y - topLeftDip.Y);
            _canvasOverlay.InvalidateCanvas();
        }
        catch { }
    }

    public async Task LeaveLobbyAndCloseAsync(string? notice)
    {
        if (_isLeaving) return;
        _isLeaving = true;

        try
        {
            _lobby.StopGuestSignalListener();
            if (_lobby.IsConnected)
                await _lobby.DisconnectAsync(deleteIfHost: false).WaitAsync(TimeSpan.FromSeconds(2.5));
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("GuestLobbyWindow.LeaveLobbyAndCloseAsync", ex);
        }
        finally
        {
            try { Close(); } catch { }
            _onExitedGuestMode(notice);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _lobby.LobbyStateChanged -= OnLobbyStateChanged;
        _lobby.LobbyEndedWithNotice -= OnLobbyEndedRemotely;
        _lobby.SignalOfferReceived -= OnSignalOfferReceived;
        _lobby.SignalHostIceReceived -= OnSignalHostIceReceived;
        _lobby.SignalCleared -= OnSignalCleared;

        _lobby.StopGuestSignalListener();

        if (_canvasOverlay is not null)
        {
            try { _canvasOverlay.Close(); } catch { }
            _canvasOverlay = null;
        }

        try { _webView?.Dispose(); } catch { }
        _webView = null;

        if (!_isLeaving)
        {
            _isLeaving = true;
            if (_lobby.IsConnected)
                _ = _lobby.DisconnectAsync(deleteIfHost: false);
            _onExitedGuestMode(null);
        }
    }

    private static string BuildReceiverHtml(bool isRussian)
    {
        string waitText = isRussian ? "Ожидание трансляции экрана хоста…" : "Waiting for host to share their screen…";
        return """
<!DOCTYPE html>
<html>
<head>
<meta charset="utf-8" />
<style>
  html, body {
    margin: 0; padding: 0; width: 100%; height: 100%;
    background: #090d16; overflow: hidden;
    display: flex; align-items: center; justify-content: center;
    font-family: 'Segoe UI', system-ui, sans-serif; color: #8fa0ba;
  }
  video {
    width: 100%; height: 100%; object-fit: contain;
    background: #060910; display: none;
  }
  #placeholder {
    text-align: center; padding: 24px; max-width: 420px; line-height: 1.5; font-size: 14px;
  }
</style>
</head>
<body>
  <video id="v" autoplay playsinline muted></video>
  <div id="placeholder">__WAIT_TEXT__</div>
  <script>
""".Replace("__WAIT_TEXT__", waitText) + """
    const video = document.getElementById('v');
    const ph = document.getElementById('placeholder');
    const RTC_CFG = {
      iceServers: [
        { urls: 'stun:stun.l.google.com:19302' },
        { urls: 'stun:stun1.l.google.com:19302' },
        { urls: 'stun:stun2.l.google.com:19302' }
      ]
    };
    let pc = null;
    let remoteDescSet = false;
    let pendingIce = [];
    let disconnectTimer = null;

    function notifyVideo(active) {
      video.style.display = active ? 'block' : 'none';
      ph.style.display = active ? 'none' : 'block';
      window.chrome?.webview?.postMessage({
        kind: 'videoState',
        active,
        width: video.videoWidth || 0,
        height: video.videoHeight || 0
      });
    }

    video.addEventListener('loadedmetadata', () => notifyVideo(true));
    video.addEventListener('resize', () => notifyVideo(video.srcObject != null));

    function cleanup() {
      if (disconnectTimer) { clearTimeout(disconnectTimer); disconnectTimer = null; }
      if (pc) { try { pc.close(); } catch {} pc = null; }
      remoteDescSet = false;
      pendingIce = [];
      video.srcObject = null;
      notifyVideo(false);
    }

    function sanitizeCand(c) {
      const o = { candidate: c.candidate || '' };
      if (c.sdpMid != null) o.sdpMid = c.sdpMid;
      if (c.sdpMLineIndex != null) o.sdpMLineIndex = c.sdpMLineIndex;
      if (c.usernameFragment != null) o.usernameFragment = c.usernameFragment;
      return o;
    }

    window.chrome?.webview?.addEventListener('message', async (ev) => {
      const msg = ev.data;
      if (!msg || !msg.kind) return;

      if (msg.kind === 'clear') {
        cleanup();
        return;
      }

      if (msg.kind === 'offer') {
        cleanup();
        pc = new RTCPeerConnection(RTC_CFG);
        const myPc = pc;
        const remoteStream = new MediaStream();

        myPc.ontrack = (e) => {
          if (pc !== myPc) return;
          if (e.streams && e.streams[0]) {
            e.streams[0].getTracks().forEach(t => remoteStream.addTrack(t));
          } else if (e.track) {
            remoteStream.addTrack(e.track);
          }
          video.srcObject = remoteStream;
          video.play().catch(() => {});
          notifyVideo(true);
        };

        myPc.onconnectionstatechange = () => {
          if (pc !== myPc) return;
          if (myPc.connectionState === 'connected') {
            if (disconnectTimer) { clearTimeout(disconnectTimer); disconnectTimer = null; }
            if (video.srcObject) notifyVideo(true);
          } else if (myPc.connectionState === 'disconnected') {
            if (!disconnectTimer) {
              disconnectTimer = setTimeout(() => {
                disconnectTimer = null;
                if (pc === myPc && myPc.connectionState !== 'connected') {
                  notifyVideo(false);
                }
              }, 4000);
            }
          } else if (myPc.connectionState === 'failed') {
            if (disconnectTimer) { clearTimeout(disconnectTimer); disconnectTimer = null; }
            notifyVideo(false);
            window.chrome?.webview?.postMessage({ kind: 'videoFailed' });
          } else if (myPc.connectionState === 'closed') {
            if (disconnectTimer) { clearTimeout(disconnectTimer); disconnectTimer = null; }
            notifyVideo(false);
          }
        };

        myPc.oniceconnectionstatechange = () => {
          if (pc !== myPc) return;
          if (myPc.iceConnectionState === 'failed') {
            window.chrome?.webview?.postMessage({ kind: 'videoFailed' });
          }
        };

        myPc.onicecandidate = (e) => {
          if (pc !== myPc) return;
          if (e.candidate && e.candidate.candidate) {
            window.chrome?.webview?.postMessage({
              kind: 'guestIce',
              candidateJson: JSON.stringify(sanitizeCand(e.candidate.toJSON()))
            });
          }
        };

        try {
          await myPc.setRemoteDescription(new RTCSessionDescription({ type: msg.type || 'offer', sdp: msg.sdp }));
          if (pc !== myPc) return;
          remoteDescSet = true;
          while (pendingIce.length > 0 && pc === myPc) {
            const c = pendingIce.shift();
            await myPc.addIceCandidate(new RTCIceCandidate(c)).catch(() => {});
          }
          if (pc !== myPc) return;
          const ans = await myPc.createAnswer();
          if (pc !== myPc) return;
          await myPc.setLocalDescription(ans);
          if (pc !== myPc) return;
          window.chrome?.webview?.postMessage({ kind: 'answer', sdp: ans.sdp });
        } catch {}
        return;
      }

      if (msg.kind === 'hostIce' && msg.candidateJson) {
        try {
          const cand = JSON.parse(msg.candidateJson);
          if (!cand || !cand.candidate) return;
          const targetPc = pc;
          if (targetPc && remoteDescSet) {
            await targetPc.addIceCandidate(new RTCIceCandidate(cand)).catch(() => {});
          } else {
            pendingIce.push(cand);
          }
        } catch {}
      }
    });
  </script>
</body>
</html>
""";
    }

    /// <summary>
    /// Transparent owned SkiaSharp drawing surface perfectly aligned over the WebView2 video stage,
    /// rendering all remote lobby strokes, live friend cursors, and streaming the guest's strokes live!
    /// </summary>
    private sealed class GuestCanvasOverlayWindow : Window
    {
        private readonly GuestLobbyWindow _host;
        private readonly SKElement _skia;
        private readonly Border _overlayLockBanner;
        private readonly TextBlock _overlayLockText;
        private readonly CanvasRenderer _renderer = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private bool _isDrawing;
        private string? _draftStrokeId;
        private readonly List<SKPoint> _draftNormPoints = [];
        private readonly Dictionary<string, (OnlineStroke Stroke, double ExpiresAt)> _pendingEchoStrokes = new();
        private double _lastCursorSent;
        private double _lastStrokeSent;

        public GuestCanvasOverlayWindow(GuestLobbyWindow host)
        {
            _host = host;
            Owner = host;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // Captures pointer over WebView2 cleanly
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            Width = 10;
            Height = 10;
            Cursor = Cursors.Cross;

            _skia = new SKElement { IsHitTestVisible = false };
            _skia.PaintSurface += OnPaintSurface;

            _overlayLockText = new TextBlock
            {
                FontFamily = PopoverUi.FluentFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            _overlayLockBanner = new Border
            {
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 0),
                Padding = new Thickness(14, 6, 14, 6),
                CornerRadius = new CornerRadius(14),
                Background = PopoverUi.MakeFrozenBrush(Color.FromArgb(230, 0x99, 0x1B, 0x2F)),
                BorderBrush = PopoverUi.Danger,
                BorderThickness = new Thickness(1),
                Child = _overlayLockText
            };

            var rootGrid = new Grid();
            rootGrid.Children.Add(_skia);
            rootGrid.Children.Add(_overlayLockBanner);
            Content = rootGrid;

            // HIGH-01 fix: Do NOT apply HWND_TOPMOST (ApplyToolWindowStyle) here!
            // Owner = host keeps GuestCanvasOverlayWindow directly above GuestLobbyWindow in normal Z-order
            // so Alt-Tabbing to any overlapping app never blocks foreground clicks or hijacks the cursor.
            Loaded += (_, _) => _host.SyncCanvasOverlayBounds();

            MouseLeftButtonDown += OnCanvasMouseDown;
            MouseMove += OnCanvasMouseMove;
            MouseLeftButtonUp += OnCanvasMouseUp;
            LostMouseCapture += (_, _) => FinishStroke();
            PreviewKeyDown += (s, e) => _host.OnGuestPreviewKeyDown(s, e);
        }

        public void ClearPendingEchoes()
        {
            _pendingEchoStrokes.Clear();
            _skia.InvalidateVisual();
        }

        public void UpdateLockBanner(bool visible, string text)
        {
            _overlayLockBanner.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            _overlayLockText.Text = text;
            Cursor = visible ? Cursors.No : Cursors.Cross;
            if (visible && _isDrawing)
                AbortDraftStroke();
        }

        private void AbortDraftStroke()
        {
            string? abortedId = _draftStrokeId;
            _isDrawing = false;
            _draftStrokeId = null;
            _draftNormPoints.Clear();
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            if (!string.IsNullOrEmpty(abortedId))
                _ = _host._lobby.DeleteStrokeAsync(abortedId);
            _skia.InvalidateVisual();
        }

        public void InvalidateCanvas() => _skia.InvalidateVisual();

        private SKPoint GetNorm(Point p)
        {
            double w = Math.Max(1.0, ActualWidth);
            double h = Math.Max(1.0, ActualHeight);
            return new SKPoint(
                (float)Math.Clamp(p.X / w, 0.0, 1.0),
                (float)Math.Clamp(p.Y / h, 0.0, 1.0));
        }

        private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_host._lobby.CanCurrentUserDraw)
                return;

            var pt = GetNorm(e.GetPosition(this));
            _isDrawing = true;
            _draftStrokeId = LobbySyncService.GenerateStrokeId();
            _draftNormPoints.Clear();
            _draftNormPoints.Add(pt);
            _draftNormPoints.Add(pt);
            CaptureMouse();
            _skia.InvalidateVisual();
            e.Handled = true;
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            var pt = GetNorm(e.GetPosition(this));
            double now = _clock.Elapsed.TotalSeconds;

            if (now - _lastCursorSent >= 0.045)
            {
                _lastCursorSent = now;
                _ = _host._lobby.PublishCursorAsync(pt.X, pt.Y);
            }

            if (!_isDrawing || _draftStrokeId is null)
                return;

            if (!_host._lobby.CanCurrentUserDraw)
            {
                AbortDraftStroke();
                return;
            }

            if (_host._activeTool is "pen" or "highlighter")
            {
                if (_draftNormPoints.Count < 850)
                {
                    var last = _draftNormPoints[^1];
                    float dx = pt.X - last.X;
                    float dy = pt.Y - last.Y;
                    if (dx * dx + dy * dy >= 0.000010f)
                        _draftNormPoints.Add(pt);
                }
            }
            else
            {
                _draftNormPoints[1] = pt;
            }

            // Live mid-stroke streaming every ~65ms so the host sees it in real time on their desktop!
            if (now - _lastStrokeSent >= 0.065 && _draftNormPoints.Count >= 2)
            {
                _lastStrokeSent = now;
                float effectiveW = _host._activeTool == "highlighter"
                    ? Math.Clamp(_host._strokeWidth * 2.5f, 12f, 64f)
                    : _host._strokeWidth;
                float effectiveOpacity = _host._activeTool == "highlighter"
                    ? MathF.Min(_host._strokeOpacity, 0.42f)
                    : _host._strokeOpacity;
                _ = _host._lobby.PublishLiveStrokeAsync(
                    _draftStrokeId,
                    _host._activeTool,
                    _host._activeColor,
                    effectiveW,
                    [.. _draftNormPoints],
                    effectiveOpacity,
                    bypassSyncFlag: true);
            }

            _skia.InvalidateVisual();
        }

        private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDrawing) return;
            ReleaseMouseCapture();
            FinishStroke();
            e.Handled = true;
        }

        private void FinishStroke()
        {
            if (!_isDrawing || _draftStrokeId is null)
                return;

            if (!_host._lobby.CanCurrentUserDraw)
            {
                AbortDraftStroke();
                return;
            }

            string id = _draftStrokeId;
            var pts = _draftNormPoints.ToList();
            _isDrawing = false;
            _draftStrokeId = null;
            _draftNormPoints.Clear();

            if (pts.Count >= 2 && _host._lobby.CanCurrentUserDraw)
            {
                float effectiveW = _host._activeTool == "highlighter"
                    ? Math.Clamp(_host._strokeWidth * 2.5f, 12f, 64f)
                    : _host._strokeWidth;
                float effectiveOpacity = _host._activeTool == "highlighter"
                    ? MathF.Min(_host._strokeOpacity, 0.42f)
                    : _host._strokeOpacity;

                _pendingEchoStrokes[id] = (new OnlineStroke
                {
                    Id = id,
                    AuthorUid = _host._auth.CurrentSession?.Uid ?? "",
                    AuthorName = _host._auth.CurrentSession?.DisplayName ?? "",
                    Tool = _host._activeTool,
                    Color = _host._activeColor,
                    Width = effectiveW,
                    Opacity = effectiveOpacity,
                    Points = pts
                }, _clock.Elapsed.TotalSeconds + 6.0);

                _ = _host._lobby.PublishLiveStrokeAsync(
                    id,
                    _host._activeTool,
                    _host._activeColor,
                    effectiveW,
                    pts,
                    effectiveOpacity,
                    bypassSyncFlag: true);
            }

            _skia.InvalidateVisual();
        }

        private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            if (e.Info.Width <= 0 || e.Info.Height <= 0 || ActualWidth <= 0 || ActualHeight <= 0)
                return;

            float sx = (float)(e.Info.Width / ActualWidth);
            float sy = (float)(e.Info.Height / ActualHeight);
            canvas.Save();
            canvas.Scale(sx, sy);

            var bounds = new SKRect(0, 0, (float)ActualWidth, (float)ActualHeight);

            // Render ALL lobby strokes (pass localUid: null so our own guest strokes render right here!)
            var strokes = _host._lobby.RemoteStrokes.ToList();
            double now = _clock.Elapsed.TotalSeconds;

            if (_pendingEchoStrokes.Count > 0)
            {
                List<string>? resolvedIds = null;
                foreach (var kv in _pendingEchoStrokes)
                {
                    var echoed = strokes.FirstOrDefault(s => s.Id == kv.Key);
                    if (now >= kv.Value.ExpiresAt || (echoed is not null && echoed.Points.Count >= kv.Value.Stroke.Points.Count))
                    {
                        resolvedIds ??= [];
                        resolvedIds.Add(kv.Key);
                    }
                    else
                    {
                        strokes.RemoveAll(s => s.Id == kv.Key);
                        strokes.Add(kv.Value.Stroke);
                    }
                }
                if (resolvedIds is not null)
                {
                    foreach (var rid in resolvedIds)
                        _pendingEchoStrokes.Remove(rid);
                }
            }

            if (_isDrawing && _draftStrokeId is not null && _draftNormPoints.Count >= 2)
            {
                strokes.RemoveAll(s => s.Id == _draftStrokeId);
                strokes.Add(new OnlineStroke
                {
                    Id = _draftStrokeId,
                    AuthorUid = _host._auth.CurrentSession?.Uid ?? "",
                    AuthorName = _host._auth.CurrentSession?.DisplayName ?? "",
                    Tool = _host._activeTool,
                    Color = _host._activeColor,
                    Width = _host._activeTool == "highlighter"
                        ? Math.Clamp(_host._strokeWidth * 2.5f, 12f, 64f)
                        : _host._strokeWidth,
                    Opacity = _host._activeTool == "highlighter"
                        ? MathF.Min(_host._strokeOpacity, 0.42f)
                        : _host._strokeOpacity,
                    Points = [.. _draftNormPoints]
                });
            }

            _renderer.DrawRemoteLobbyLayer(canvas, bounds, strokes, _host._lobby.RemoteCursors, localUid: null);
            canvas.Restore();
        }
    }
}
