using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Office-inspired dark circular multi-row Color Picker flyout:
/// - Top bar: Color 1 (Stroke/Ink) / Color 2 (Fill) target selector + 1-click Swap + Live Screen Eyedropper
/// - 10x6 circular Theme Colors (Row 1 vivid base, Rows 2-6 graduated light-to-dark)
/// - Recent Colors (up to 10 circular swatches)
/// - No Fill, Reset to Default, and expandable inline More Colors (HSV spectrum + Hex + Opacity)
/// </summary>
public sealed class ColorPopoverView : StackPanel
{
    private readonly AppState _state;
    private readonly Action<SKColor> _onColorPicked;
    private readonly Action _onNoFillToggled;
    private readonly Action _onOpacityPreview;
    private readonly Action _onStartEyedropper;
    private readonly Action _onRefreshSelf;
    private readonly Action? _onBeginLiveDrag;
    private readonly Action<SKColor>? _onLiveColorPreview;
    private readonly Action? _onCommitLiveDrag;

    private readonly StackPanel _moreColorsPanel;
    private readonly Border _svCanvasBorder;
    private readonly Ellipse _svThumb;
    private readonly Border _hueBar;
    private readonly Border _hueThumb;
    private readonly TextBox _hexBox;
    private readonly Ellipse _previewDot;
    private readonly Ellipse _primarySlotDot;
    private readonly Ellipse _secondarySlotDot;

    private float _hue;
    private float _sat;
    private float _val;
    private bool _suppressHexChange;
    private bool _isDraggingSv;
    private bool _isDraggingHue;

    public ColorPopoverView(
        AppState state,
        Action<SKColor> onColorPicked,
        Action onNoFillToggled,
        Action onOpacityPreview,
        Action onStartEyedropper,
        Action onRefreshSelf,
        Action? onBeginLiveDrag = null,
        Action<SKColor>? onLiveColorPreview = null,
        Action? onCommitLiveDrag = null)
    {
        _state = state;
        _onColorPicked = onColorPicked;
        _onNoFillToggled = onNoFillToggled;
        _onOpacityPreview = onOpacityPreview;
        _onStartEyedropper = onStartEyedropper;
        _onRefreshSelf = onRefreshSelf;
        _onBeginLiveDrag = onBeginLiveDrag;
        _onLiveColorPreview = onLiveColorPreview;
        _onCommitLiveDrag = onCommitLiveDrag;

        Width = 276;
        (_hue, _sat, _val) = ColorPaletteData.ToHsv(state.ActiveColor);

        // 0. Top Dual-Color Slot Selector (Color 1 / Color 2) + Swap + Eyedropper
        var slotBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };

        var rightTools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        rightTools.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.MakeStrokePath("M4,6 L14,6 M11,3.5 L14,6 L11,8.5 M14,12 L4,12 M7,9.5 L4,12 L7,14.5", PopoverUi.TextPrimary, 13, 1.45),
            L.T("color.swap_tip"),
            false,
            () =>
            {
                _state.SwapColors();
                _onColorPicked(_state.ActiveColor);
                _onRefreshSelf();
            },
            diameter: 28));

        rightTools.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateEyedropperIcon(PopoverUi.TextPrimary, 14),
            L.T("color.eyedropper_tip"),
            _state.ActiveTool == ToolType.Eyedropper,
            () => _onStartEyedropper(),
            diameter: 28));

        DockPanel.SetDock(rightTools, Dock.Right);
        slotBar.Children.Add(rightTools);

        var slotButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var (c1Btn, c1Dot) = BuildColorSlotChip(L.T("color.c1"), _state.PrimaryColor, _state.ActiveColorSlot == ColorSlot.Primary, () =>
        {
            _state.ActiveColorSlot = ColorSlot.Primary;
            _onRefreshSelf();
        });
        var (c2Btn, c2Dot) = BuildColorSlotChip(L.T("color.c2"), _state.SecondaryColor, _state.ActiveColorSlot == ColorSlot.Secondary, () =>
        {
            _state.ActiveColorSlot = ColorSlot.Secondary;
            _onRefreshSelf();
        });
        _primarySlotDot = c1Dot;
        _secondarySlotDot = c2Dot;
        slotButtons.Children.Add(c1Btn);
        slotButtons.Children.Add(c2Btn);
        slotBar.Children.Add(slotButtons);
        Children.Add(slotBar);

        Children.Add(PopoverUi.MakeDivider(new Thickness(0, 0, 0, 6)));

        // 1. Theme Colors (10 columns x 6 rows of circular swatches)
        Children.Add(PopoverUi.MakeSectionLabel(_state.ActiveColorSlot == ColorSlot.Primary ? L.T("color.theme_stroke") : L.T("color.theme_fill")));
        var grid = new UniformGrid { Columns = ColorPaletteData.Columns, Rows = ColorPaletteData.Rows };
        for (int r = 0; r < ColorPaletteData.Rows; r++)
        {
            for (int c = 0; c < ColorPaletteData.Columns; c++)
            {
                var entry = ColorPaletteData.ThemeGrid[r, c];
                bool isSecondaryNoFill = _state.ActiveColorSlot == ColorSlot.Secondary && _state.IsNoFill;
                bool selected = !isSecondaryNoFill && SameRgb(entry.Color, _state.ActiveColor);
                var btn = PopoverUi.CreateCircularSwatchButton(
                    entry.Color,
                    $"{entry.GetLocalizedName(L.IsRussian)} ({entry.Hex})",
                    selected,
                    () => SelectColor(entry.Color),
                    diameter: 24);
                if (r == 0)
                    btn.Margin = new Thickness(1.5, 1.5, 1.5, 5);
                grid.Children.Add(btn);
            }
        }
        Children.Add(PopoverUi.MakeSectionCard(grid, new Thickness(0, 0, 0, 2), new Thickness(6, 6, 6, 6)));

        // 2. Recent Colors row (up to 10 circular swatches)
        Children.Add(PopoverUi.MakeDivider(new Thickness(0, 6, 0, 6)));
        Children.Add(PopoverUi.MakeSectionLabel(L.T("color.recent")));
        var recentRow = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var col in _state.RecentColors)
        {
            bool isSecondaryNoFill = _state.ActiveColorSlot == ColorSlot.Secondary && _state.IsNoFill;
            bool selected = !isSecondaryNoFill && SameRgb(col, _state.ActiveColor);
            var captured = col;
            recentRow.Children.Add(PopoverUi.CreateCircularSwatchButton(
                captured,
                ColorPaletteData.ToHex(captured),
                selected,
                () => SelectColor(captured),
                diameter: 24));
        }
        Children.Add(recentRow);

        Children.Add(PopoverUi.MakeDivider(new Thickness(0, 8, 0, 6)));

        // 3. Bottom Action Rows: No Fill, Reset to Default, More Colors...
        var noFillIcon = new Grid { Width = 16, Height = 16 };
        noFillIcon.Children.Add(new Ellipse { Width = 14, Height = 14, Stroke = PopoverUi.TextSecondary, StrokeThickness = 1.4 });
        noFillIcon.Children.Add(new Line { X1 = 3, Y1 = 13, X2 = 13, Y2 = 3, Stroke = PopoverUi.MakeFrozenBrush(Color.FromRgb(0xFF, 0x3B, 0x5C)), StrokeThickness = 1.6 });

        Children.Add(PopoverUi.CreateActionRowButton(
            L.T("color.no_fill"),
            noFillIcon,
            () =>
            {
                // AppState.IsNoFill automatically syncs ShapeFillStyle and TextBackgroundOpacity in both directions
                _state.IsNoFill = !_state.IsNoFill;
                _onNoFillToggled();
            },
            isActive: _state.IsNoFill,
            trailingText: _state.IsNoFill ? L.T("common.active") : null));

        var resetIcon = IconFactory.MakeStrokePath("M4,9 A5,5 0 1 1 6,13 M4,5 L4,9 L8,9", PopoverUi.TextSecondary, 14, 1.5);
        Children.Add(PopoverUi.CreateActionRowButton(
            L.T("color.reset"),
            resetIcon,
            () =>
            {
                _state.ResetColorToDefault();
                _onColorPicked(_state.ActiveColor);
                _onRefreshSelf();
            }));

        // Expandable inline More Colors... section (persists expanded state across in-place refreshes)
        _moreColorsPanel = new StackPanel
        {
            Visibility = _state.IsMoreColorsExpanded ? Visibility.Visible : Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 2)
        };

        var spectrumIcon = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(0xFF, 0x3B, 0x5C), 0.0),
                    new(Color.FromRgb(0xFF, 0xC4, 0x00), 0.35),
                    new(Color.FromRgb(0x00, 0xD8, 0xFF), 0.70),
                    new(Color.FromRgb(0x8B, 0x5C, 0xF6), 1.0)
                },
                0)
        };

        Children.Add(PopoverUi.CreateActionRowButton(
            L.T("color.more"),
            spectrumIcon,
            () =>
            {
                _state.IsMoreColorsExpanded = !_state.IsMoreColorsExpanded;
                _moreColorsPanel.Visibility = _state.IsMoreColorsExpanded
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            },
            trailingText: "HSV / Hex"));

        (_svCanvasBorder, _svThumb) = BuildSvSpectrum();
        (_hueBar, _hueThumb) = BuildHueBar();

        var hexRow = new DockPanel { Margin = new Thickness(0, 8, 0, 4) };
        _previewDot = new Ellipse
        {
            Width = 22,
            Height = 22,
            Stroke = PopoverUi.BorderSubtle,
            StrokeThickness = 1.2,
            Margin = new Thickness(0, 0, 8, 0),
            Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(_state.ActiveColor.Red, _state.ActiveColor.Green, _state.ActiveColor.Blue))
        };
        DockPanel.SetDock(_previewDot, Dock.Left);
        hexRow.Children.Add(_previewDot);

        var hexLabel = new TextBlock
        {
            Text = "HEX",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        DockPanel.SetDock(hexLabel, Dock.Left);
        hexRow.Children.Add(hexLabel);

        _hexBox = new TextBox
        {
            Text = _state.ActiveColorHex,
            Height = 26,
            FontFamily = new FontFamily("Cascadia Code, Consolas, Segoe UI"),
            FontSize = 12
        };
        _hexBox.TextChanged += OnHexTextChanged;
        _hexBox.LostFocus += (_, _) => CommitHexInput(revertIfInvalid: true);
        _hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitHexInput(revertIfInvalid: true);
                e.Handled = true;
            }
        };
        hexRow.Children.Add(_hexBox);

        _moreColorsPanel.Children.Add(_svCanvasBorder);
        _moreColorsPanel.Children.Add(_hueBar);
        _moreColorsPanel.Children.Add(hexRow);
        _moreColorsPanel.Children.Add(PopoverUi.CreateLabeledSlider(
            L.T("color.opacity"),
            10,
            100,
            _state.StrokeOpacity * 100.0,
            v => $"{(int)Math.Round(v)}%",
            v =>
            {
                _state.StrokeOpacity = (float)(v / 100.0);
                _onOpacityPreview();
            },
            onDragStarted: () => _onBeginLiveDrag?.Invoke(),
            onDragCompleted: () => _onCommitLiveDrag?.Invoke()));

        Children.Add(_moreColorsPanel);
        UpdateSpectrumVisuals();
    }

    private static (Button Button, Ellipse Dot) BuildColorSlotChip(string label, SKColor color, bool isActive, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var dot = new Ellipse
        {
            Width = 13,
            Height = 13,
            Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(color.Red, color.Green, color.Blue)),
            Stroke = PopoverUi.BorderSubtle,
            StrokeThickness = 1,
            Margin = new Thickness(0, 0, 6, 0)
        };
        content.Children.Add(dot);
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = isActive ? PopoverUi.TextPrimary : PopoverUi.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Height = 28,
            Padding = new Thickness(8, 0, 9, 0),
            Margin = new Thickness(0, 0, 5, 0),
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = isActive ? PopoverUi.AccentSoft : PopoverUi.SurfaceSubtle,
            BorderBrush = isActive ? PopoverUi.Accent : PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            Content = content,
            Template = PopoverUi.BuildRoundedButtonTemplate(14)
        };
        FluentDockProps.SetIsActiveTool(btn, isActive);
        btn.Click += (_, _) => onClick();
        return (btn, dot);
    }

    private (Border, Ellipse) BuildSvSpectrum()
    {
        var canvas = new Canvas { Width = 242, Height = 116, ClipToBounds = true };

        var hueBg = new Rectangle { Name = "HueBg", Width = 242, Height = 116 };
        var whiteGrad = new Rectangle
        {
            Width = 242,
            Height = 116,
            Fill = new LinearGradientBrush(Colors.White, Colors.Transparent, new Point(0, 0.5), new Point(1, 0.5))
        };
        var blackGrad = new Rectangle
        {
            Width = 242,
            Height = 116,
            Fill = new LinearGradientBrush(Colors.Transparent, Colors.Black, new Point(0.5, 0), new Point(0.5, 1))
        };

        var thumb = new Ellipse
        {
            Width = 12,
            Height = 12,
            Stroke = Brushes.White,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };

        canvas.Children.Add(hueBg);
        canvas.Children.Add(whiteGrad);
        canvas.Children.Add(blackGrad);
        canvas.Children.Add(thumb);

        var border = new Border
        {
            Width = 244,
            Height = 118,
            CornerRadius = new CornerRadius(8),
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = Cursors.Cross,
            Tag = hueBg,
            Child = canvas
        };

        border.MouseLeftButtonDown += (_, e) =>
        {
            _isDraggingSv = true;
            _onBeginLiveDrag?.Invoke();
            border.CaptureMouse();
            UpdateSvFromPoint(e.GetPosition(canvas));
            e.Handled = true;
        };
        border.MouseMove += (_, e) =>
        {
            if (_isDraggingSv)
                UpdateSvFromPoint(e.GetPosition(canvas));
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            if (_isDraggingSv)
            {
                _isDraggingSv = false;
                border.ReleaseMouseCapture();
                CommitHsvSelection();
                e.Handled = true;
            }
        };
        border.LostMouseCapture += (_, _) =>
        {
            if (_isDraggingSv)
            {
                _isDraggingSv = false;
                CommitHsvSelection();
            }
        };

        return (border, thumb);
    }

    private (Border, Border) BuildHueBar()
    {
        var hueBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            [
                new GradientStop(Color.FromRgb(255, 0, 0), 0.00),
                new GradientStop(Color.FromRgb(255, 255, 0), 0.17),
                new GradientStop(Color.FromRgb(0, 255, 0), 0.33),
                new GradientStop(Color.FromRgb(0, 255, 255), 0.50),
                new GradientStop(Color.FromRgb(0, 0, 255), 0.67),
                new GradientStop(Color.FromRgb(255, 0, 255), 0.83),
                new GradientStop(Color.FromRgb(255, 0, 0), 1.00)
            ]
        };

        var canvas = new Canvas { Width = 242, Height = 14 };
        var thumb = new Border
        {
            Width = 8,
            Height = 16,
            CornerRadius = new CornerRadius(4),
            Background = Brushes.White,
            BorderBrush = PopoverUi.MakeFrozenBrush(Color.FromRgb(0x11, 0x12, 0x15)),
            BorderThickness = new Thickness(1.2),
            IsHitTestVisible = false
        };
        Canvas.SetTop(thumb, -1);
        canvas.Children.Add(thumb);

        var border = new Border
        {
            Width = 244,
            Height = 16,
            Margin = new Thickness(0, 8, 0, 0),
            CornerRadius = new CornerRadius(8),
            Background = hueBrush,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = canvas
        };

        border.MouseLeftButtonDown += (_, e) =>
        {
            _isDraggingHue = true;
            _onBeginLiveDrag?.Invoke();
            border.CaptureMouse();
            UpdateHueFromX(e.GetPosition(canvas).X);
            e.Handled = true;
        };
        border.MouseMove += (_, e) =>
        {
            if (_isDraggingHue)
                UpdateHueFromX(e.GetPosition(canvas).X);
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            if (_isDraggingHue)
            {
                _isDraggingHue = false;
                border.ReleaseMouseCapture();
                CommitHsvSelection();
                e.Handled = true;
            }
        };
        border.LostMouseCapture += (_, _) =>
        {
            if (_isDraggingHue)
            {
                _isDraggingHue = false;
                CommitHsvSelection();
            }
        };

        return (border, thumb);
    }

    private void UpdateSvFromPoint(Point pt)
    {
        _sat = (float)Math.Clamp(pt.X / 242.0, 0.0, 1.0);
        _val = (float)Math.Clamp(1.0 - pt.Y / 116.0, 0.0, 1.0);
        ApplyHsvPreview();
    }

    private void UpdateHueFromX(double x)
    {
        _hue = (float)Math.Clamp(x / 242.0 * 360.0, 0.0, 359.9);
        ApplyHsvPreview();
    }

    private void ApplyHsvPreview()
    {
        var col = ColorPaletteData.FromHsv(_hue, _sat, _val);
        if (_state.ActiveColorSlot == ColorSlot.Secondary)
            _state.IsNoFill = false;
        _state.SetActiveColorLive(col);
        if (_onLiveColorPreview is not null)
            _onLiveColorPreview(col);
        else
            _onColorPicked(col);
        UpdateSpectrumVisuals();
    }

    private void CommitHsvSelection()
    {
        var col = ColorPaletteData.FromHsv(_hue, _sat, _val);
        _state.PushRecentColor(col);
        _onCommitLiveDrag?.Invoke();
        _onRefreshSelf();
    }

    private void UpdateSpectrumVisuals()
    {
        if (_svCanvasBorder.Tag is Rectangle hueBg)
        {
            var pureHue = ColorPaletteData.FromHsv(_hue, 1f, 1f);
            hueBg.Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(pureHue.Red, pureHue.Green, pureHue.Blue));
        }

        Canvas.SetLeft(_svThumb, Math.Clamp(_sat * 242.0 - 6.0, 0, 230));
        Canvas.SetTop(_svThumb, Math.Clamp((1.0 - _val) * 116.0 - 6.0, 0, 104));
        Canvas.SetLeft(_hueThumb, Math.Clamp(_hue / 360.0 * 242.0 - 4.0, 0, 234));

        var col = _state.ActiveColor;
        var brush = PopoverUi.MakeFrozenBrush(Color.FromRgb(col.Red, col.Green, col.Blue));
        _previewDot.Fill = brush;
        if (_state.ActiveColorSlot == ColorSlot.Primary)
            _primarySlotDot.Fill = brush;
        else
            _secondarySlotDot.Fill = brush;

        _suppressHexChange = true;
        _hexBox.Text = ColorPaletteData.ToHex(col);
        _suppressHexChange = false;
    }

    private void OnHexTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressHexChange)
            return;

        // Live-preview full 6/8-digit hex without pushing intermediate keystrokes into RecentColors or Undo stack
        string trimmed = (_hexBox.Text ?? string.Empty).Trim().TrimStart('#');
        if (trimmed.Length is 6 or 8 && ColorPaletteData.TryParseHex(_hexBox.Text ?? string.Empty, out var parsed))
        {
            (_hue, _sat, _val) = ColorPaletteData.ToHsv(parsed);
            if (_state.ActiveColorSlot == ColorSlot.Secondary)
                _state.IsNoFill = false;
            _state.SetActiveColorLive(parsed);
            if (_onLiveColorPreview is not null)
                _onLiveColorPreview(parsed);

            if (_svCanvasBorder.Tag is Rectangle hueBg)
            {
                var pureHue = ColorPaletteData.FromHsv(_hue, 1f, 1f);
                hueBg.Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(pureHue.Red, pureHue.Green, pureHue.Blue));
            }
            Canvas.SetLeft(_svThumb, Math.Clamp(_sat * 242.0 - 6.0, 0, 230));
            Canvas.SetTop(_svThumb, Math.Clamp((1.0 - _val) * 116.0 - 6.0, 0, 104));
            Canvas.SetLeft(_hueThumb, Math.Clamp(_hue / 360.0 * 242.0 - 4.0, 0, 234));
            var brush = PopoverUi.MakeFrozenBrush(Color.FromRgb(parsed.Red, parsed.Green, parsed.Blue));
            _previewDot.Fill = brush;
            if (_state.ActiveColorSlot == ColorSlot.Primary)
                _primarySlotDot.Fill = brush;
            else
                _secondarySlotDot.Fill = brush;
        }
    }

    private void CommitHexInput(bool revertIfInvalid)
    {
        if (ColorPaletteData.TryParseHex(_hexBox.Text ?? string.Empty, out var parsed))
        {
            (_hue, _sat, _val) = ColorPaletteData.ToHsv(parsed);
            if (_state.ActiveColorSlot == ColorSlot.Secondary)
                _state.IsNoFill = false;
            _state.ActiveColor = parsed;
            _onColorPicked(parsed);
            _onRefreshSelf();
        }
        else if (revertIfInvalid)
        {
            _suppressHexChange = true;
            _hexBox.Text = ColorPaletteData.ToHex(_state.ActiveColor);
            _suppressHexChange = false;
        }
    }

    private void SelectColor(SKColor col)
    {
        if (_state.ActiveColorSlot == ColorSlot.Secondary)
            _state.IsNoFill = false;
        _state.ActiveColor = col;
        (_hue, _sat, _val) = ColorPaletteData.ToHsv(col);
        _onColorPicked(col);
        _onRefreshSelf();
    }

    private static bool SameRgb(SKColor a, SKColor b) =>
        a.Red == b.Red && a.Green == b.Green && a.Blue == b.Blue;
}
