using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KRLZPen.Core.Layers;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Rendering;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Tabbed Fluent Marks, Stamps & Redact Studio (Stamps | Marks | Redact):
/// - Tab 1 (Stamps): Smart Counters (1,2,3 / A,B,C / I,II,III) + 6 Container Shapes + Quick Review & Custom Rubber Stamps + Tilt & Style
/// - Tab 2 (Marks): 24 crisp monochrome vector marks (zero emojis) + 4 Badge Frames + Scale
/// - Tab 3 (Redact): 4 Redact Modes (Pixelate, Frosted Blur, Solid Bar, Freehand Brush) + 4 Shapes + live Strength/Radius/Border/Capture controls
/// </summary>
public sealed class MarksPopoverView : StackPanel
{
    private readonly AppState _state;
    private readonly LayerManager _layerManager;
    private readonly Action<ToolType> _onSelectTool;
    private readonly Action _onLiveStyleChanged;
    private readonly Action _onRefreshSelf;
    private readonly Action? _onBeginSliderDrag;
    private readonly Action? _onLiveSliderPreview;
    private readonly Action? _onCommitSliderDrag;

    public MarksPopoverView(
        AppState state,
        LayerManager layerManager,
        Action<ToolType> onSelectTool,
        Action onLiveStyleChanged,
        Action onRefreshSelf,
        Action? onBeginSliderDrag = null,
        Action? onLiveSliderPreview = null,
        Action? onCommitSliderDrag = null)
    {
        _state = state;
        _layerManager = layerManager;
        _onSelectTool = onSelectTool;
        _onLiveStyleChanged = onLiveStyleChanged;
        _onRefreshSelf = onRefreshSelf;
        _onBeginSliderDrag = onBeginSliderDrag;
        _onLiveSliderPreview = onLiveSliderPreview;
        _onCommitSliderDrag = onCommitSliderDrag;

        Width = 316;

        // Top 3 compact Fluent segmented tabs: Stamps | Marks | Redact
        var tabGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        AddTabButton(tabGrid, 0, MarksPopoverTab.Stamps, L.T("msr.tab.stamps"));
        AddTabButton(tabGrid, 1, MarksPopoverTab.Marks, L.T("msr.tab.marks"));
        AddTabButton(tabGrid, 2, MarksPopoverTab.Redact, L.T("msr.tab.redact"));

        Children.Add(PopoverUi.MakeSectionCard(tabGrid, new Thickness(0, 0, 0, 8), new Thickness(3, 3, 3, 3)));

        UIElement body = _state.ActiveMarksTab switch
        {
            MarksPopoverTab.Marks => BuildMarksTab(),
            MarksPopoverTab.Redact => BuildRedactTab(),
            _ => BuildStampsTab()
        };

        Children.Add(body);
    }

    private void SelectToolIfNotEditingSelection(ToolType tool)
    {
        if (_state.ActiveTool != ToolType.Select || !_state.HasSelection)
            _onSelectTool(tool);
    }

    private void AddTabButton(Grid grid, int col, MarksPopoverTab tab, string label)
    {
        bool active = _state.ActiveMarksTab == tab;
        var btn = PopoverUi.CreatePillToggle(label, active, () =>
        {
            _state.ActiveMarksTab = tab;
            if (tab == MarksPopoverTab.Redact)
                SelectToolIfNotEditingSelection(ToolType.BlurRedact);
            else if (tab == MarksPopoverTab.Marks)
                SelectToolIfNotEditingSelection(ToolType.Checkmark);
            else
                SelectToolIfNotEditingSelection(ToolType.Stamp);
            _onRefreshSelf();
        });
        btn.Height = 26;
        btn.Margin = new Thickness(1.5, 0, 1.5, 0);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(btn, col);
        grid.Children.Add(btn);
    }

    // ==================== TAB 1: SMART COUNTERS & RUBBER STAMPS ====================

    private UIElement BuildStampsTab()
    {
        var panel = new StackPanel();

        // A. Smart Counters
        var counterStack = new StackPanel();
        counterStack.Children.Add(PopoverUi.MakeSectionLabel(L.T("msr.stamps.counters"), new Thickness(0, 0, 0, 5)));

        // Format row: 1,2,3 | A,B,C | I,II,III
        var fmtRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        (CounterFormat Fmt, string Key)[] formats =
        [
            (CounterFormat.Numbers, "msr.stamps.format.num"),
            (CounterFormat.Letters, "msr.stamps.format.abc"),
            (CounterFormat.Roman, "msr.stamps.format.roman")
        ];
        foreach (var (fmt, key) in formats)
        {
            var captured = fmt;
            bool active = _state.ActiveTool == ToolType.Stamp && _state.StampMode == StampCategoryMode.Counter && _state.CounterFormat == captured;
            var btn = PopoverUi.CreatePillToggle(L.T(key), active, () =>
            {
                _state.StampMode = StampCategoryMode.Counter;
                _state.CounterFormat = captured;
                SelectToolIfNotEditingSelection(ToolType.Stamp);
                _onLiveStyleChanged();
                _onRefreshSelf();
            }, minWidth: 74);
            btn.Height = 24;
            btn.Margin = new Thickness(2);
            fmtRow.Children.Add(btn);
        }
        counterStack.Children.Add(fmtRow);

        // Next Value stepper (- / editable / +) + Reset + Auto-Increment
        var stepRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var autoBtn = PopoverUi.CreatePillToggle(
            $"{L.T("msr.stamps.auto_inc")}: {(_state.CounterAutoIncrement ? L.T("common.on") : L.T("common.off"))}",
            _state.CounterAutoIncrement,
            () =>
            {
                _state.CounterAutoIncrement = !_state.CounterAutoIncrement;
                _onLiveStyleChanged();
                _onRefreshSelf();
            });
        autoBtn.Height = 23;
        autoBtn.FontSize = 10.5;
        DockPanel.SetDock(autoBtn, Dock.Right);
        stepRow.Children.Add(autoBtn);

        var stepper = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stepper.Children.Add(PopoverUi.CreatePillToggle("-", false, () =>
        {
            _layerManager.ResetStepCounter(Math.Max(1, _state.NextStepNumber - 1));
            _onRefreshSelf();
        }, minWidth: 24));

        var numBox = new TextBox
        {
            Text = _state.NextStepNumber.ToString(),
            Width = 36,
            Height = 24,
            Margin = new Thickness(2, 0, 2, 0),
            Padding = new Thickness(2, 1, 2, 1),
            FontSize = 11.5,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            ToolTip = $"{L.T("msr.stamps.next_val")}: {MarkStampItem.FormatCounterValue(_state.NextStepNumber, _state.CounterFormat)}"
        };
        numBox.LostFocus += (_, _) =>
        {
            if (int.TryParse(numBox.Text.Trim(), out int parsed) && parsed >= 1)
            {
                int clamped = Math.Min(999, parsed);
                _layerManager.ResetStepCounter(clamped);
                numBox.Text = clamped.ToString();
            }
            else
            {
                numBox.Text = _state.NextStepNumber.ToString();
            }
        };
        numBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                if (int.TryParse(numBox.Text.Trim(), out int parsed) && parsed >= 1)
                {
                    int clamped = Math.Min(999, parsed);
                    _layerManager.ResetStepCounter(clamped);
                    numBox.Text = clamped.ToString();
                    _onRefreshSelf();
                }
                else
                {
                    numBox.Text = _state.NextStepNumber.ToString();
                }
                e.Handled = true;
            }
        };
        stepper.Children.Add(numBox);

        stepper.Children.Add(PopoverUi.CreatePillToggle("+", false, () =>
        {
            _layerManager.ResetStepCounter(Math.Min(999, _state.NextStepNumber + 1));
            _onRefreshSelf();
        }, minWidth: 24));

        var rstBtn = PopoverUi.CreatePillToggle(L.T("msr.stamps.reset"), false, () =>
        {
            _layerManager.ResetStepCounter(1);
            _onRefreshSelf();
        });
        rstBtn.Height = 24;
        rstBtn.FontSize = 10.5;
        stepper.Children.Add(rstBtn);

        stepRow.Children.Add(stepper);
        counterStack.Children.Add(stepRow);

        // Container Shape (6 shapes)
        counterStack.Children.Add(PopoverUi.MakeSubLabel(L.T("msr.stamps.container"), new Thickness(0, 2, 0, 4)));
        var shapeRow = new WrapPanel { Orientation = Orientation.Horizontal };
        (CounterContainerShape Shape, string Key)[] shapes =
        [
            (CounterContainerShape.Circle, "msr.shape.circle"),
            (CounterContainerShape.RoundedSquare, "msr.shape.rounded"),
            (CounterContainerShape.Diamond, "msr.shape.diamond"),
            (CounterContainerShape.Hexagon, "msr.shape.hexagon"),
            (CounterContainerShape.RingOutline, "msr.shape.ring"),
            (CounterContainerShape.Plain, "msr.shape.plain")
        ];
        foreach (var (sh, key) in shapes)
        {
            var captured = sh;
            var btn = PopoverUi.CreatePillToggle(L.T(key), _state.CounterContainerShape == captured, () =>
            {
                _state.StampMode = StampCategoryMode.Counter;
                _state.CounterContainerShape = captured;
                SelectToolIfNotEditingSelection(ToolType.Stamp);
                _onLiveStyleChanged();
                _onRefreshSelf();
            });
            btn.Height = 23;
            btn.FontSize = 10.5;
            btn.Margin = new Thickness(2);
            shapeRow.Children.Add(btn);
        }
        counterStack.Children.Add(shapeRow);

        panel.Children.Add(PopoverUi.MakeSectionCard(counterStack, new Thickness(0, 0, 0, 6)));

        // B. Quick Review & Custom Rubber Stamps
        var reviewStack = new StackPanel();
        reviewStack.Children.Add(PopoverUi.MakeSectionLabel(L.T("msr.stamps.quick_review"), new Thickness(0, 0, 0, 5)));

        var quickWrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (string tag in VectorMarksRenderer.QuickReviewStamps)
        {
            string captured = tag;
            bool active = _state.ActiveTool == ToolType.Stamp &&
                          _state.StampMode == StampCategoryMode.TextStamp &&
                          string.Equals(_state.ActiveStampText, captured, StringComparison.OrdinalIgnoreCase);
            var btn = PopoverUi.CreatePillToggle(captured, active, () =>
            {
                _state.StampMode = StampCategoryMode.TextStamp;
                _state.ActiveStampText = captured;
                SelectToolIfNotEditingSelection(ToolType.Stamp);
                _onLiveStyleChanged();
                _onRefreshSelf();
            });
            btn.Height = 23;
            btn.FontSize = 10.5;
            btn.Margin = new Thickness(2);
            quickWrap.Children.Add(btn);
        }
        reviewStack.Children.Add(quickWrap);

        // Custom Rubber Stamp text input
        reviewStack.Children.Add(PopoverUi.MakeSubLabel(L.T("msr.stamps.custom_label"), new Thickness(0, 2, 0, 4)));
        var customRow = new DockPanel();
        var customBox = new TextBox
        {
            Text = _state.CustomStampText,
            Height = 26,
            FontSize = 11.5,
            ToolTip = L.T("msr.stamps.custom_tip")
        };
        customBox.TextChanged += (_, _) => _state.CustomStampText = customBox.Text;

        var useCustomBtn = PopoverUi.CreatePillToggle(
            L.T("msr.stamps.use_custom"),
            _state.StampMode == StampCategoryMode.TextStamp &&
            string.Equals(_state.ActiveStampText, _state.CustomStampText.Trim(), StringComparison.Ordinal),
            () =>
            {
                string txt = string.IsNullOrWhiteSpace(customBox.Text) ? "NOTE" : customBox.Text.Trim();
                _state.CustomStampText = txt;
                _state.ActiveStampText = txt;
                _state.StampMode = StampCategoryMode.TextStamp;
                SelectToolIfNotEditingSelection(ToolType.Stamp);
                _onLiveStyleChanged();
                _onRefreshSelf();
            }, minWidth: 52);
        useCustomBtn.Height = 26;
        useCustomBtn.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(useCustomBtn, Dock.Right);
        customRow.Children.Add(useCustomBtn);
        customRow.Children.Add(customBox);
        reviewStack.Children.Add(customRow);

        panel.Children.Add(PopoverUi.MakeSectionCard(reviewStack, new Thickness(0, 0, 0, 6)));

        // C. Visual Style, Default Tilt Angle & Scale
        var styleStack = new StackPanel();
        styleStack.Children.Add(PopoverUi.MakeSubLabel(L.T("msr.stamps.visual_style"), new Thickness(0, 0, 0, 4)));
        var vRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        (StampVisualStyle Style, string Key)[] styles =
        [
            (StampVisualStyle.SolidBadge, "msr.style.solid"),
            (StampVisualStyle.OutlineRubber, "msr.style.rubber"),
            (StampVisualStyle.TintedFrosted, "msr.style.frosted"),
            (StampVisualStyle.Minimal, "msr.style.minimal")
        ];
        foreach (var (st, key) in styles)
        {
            var captured = st;
            var btn = PopoverUi.CreatePillToggle(L.T(key), _state.StampVisualStyle == captured, () =>
            {
                _state.StampVisualStyle = captured;
                _onLiveStyleChanged();
                _onRefreshSelf();
            });
            btn.Height = 23;
            btn.FontSize = 10.5;
            btn.Margin = new Thickness(2);
            vRow.Children.Add(btn);
        }
        styleStack.Children.Add(vRow);

        // Tilt quick presets + slider (-45 to +45)
        var tiltHeader = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var tiltPresets = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (float presetDeg in new[] { 0f, -12f })
        {
            float deg = presetDeg;
            var pBtn = PopoverUi.CreatePillToggle($"{deg:0}°", Math.Abs(_state.StampDefaultTiltDegrees - deg) < 0.5f, () =>
            {
                _state.StampDefaultTiltDegrees = deg;
                _onLiveStyleChanged();
                _onRefreshSelf();
            }, minWidth: 36);
            pBtn.Height = 20;
            pBtn.FontSize = 10;
            tiltPresets.Children.Add(pBtn);
        }
            var tiltValueBadge = new TextBlock
            {
                Text = $"{(int)Math.Round(_state.StampDefaultTiltDegrees)}°",
                FontFamily = PopoverUi.FluentFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PopoverUi.Accent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            tiltPresets.Children.Insert(0, tiltValueBadge);

            DockPanel.SetDock(tiltPresets, Dock.Right);
            tiltHeader.Children.Add(tiltPresets);
            tiltHeader.Children.Add(new TextBlock
            {
                Text = L.T("msr.stamps.tilt"),
                FontFamily = PopoverUi.FluentFont,
                FontSize = 11,
                Foreground = PopoverUi.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            });
            styleStack.Children.Add(tiltHeader);

            styleStack.Children.Add(PopoverUi.CreateLabeledSlider(
                "",
                -45,
                45,
                _state.StampDefaultTiltDegrees,
                v => $"{(int)Math.Round(v)}°",
                v =>
                {
                    _state.StampDefaultTiltDegrees = (float)Math.Round(v);
                    tiltValueBadge.Text = $"{(int)Math.Round(v)}°";
                    if (_onLiveSliderPreview is not null) _onLiveSliderPreview();
                    else _onLiveStyleChanged();
                },
                onDragStarted: () => _onBeginSliderDrag?.Invoke(),
                onDragCompleted: () => _onCommitSliderDrag?.Invoke()));

        styleStack.Children.Add(BuildScalePresetRow(_state.StampScale, sc =>
        {
            _state.StampScale = sc;
            _onLiveStyleChanged();
            _onRefreshSelf();
        }));

        panel.Children.Add(PopoverUi.MakeSectionCard(styleStack, new Thickness(0, 0, 0, 2)));
        return panel;
    }

    // ==================== TAB 2: 24 CRISP MONOCHROME VECTOR MARKS ====================

    private UIElement BuildMarksTab()
    {
        var panel = new StackPanel();

        AddMarkGroup(panel, L.T("msr.marks.review"), VectorMarksRenderer.ReviewMarks);
        AddMarkGroup(panel, L.T("msr.marks.focus"), VectorMarksRenderer.FocusMarks);
        AddMarkGroup(panel, L.T("msr.marks.dev"), VectorMarksRenderer.DevTeachingMarks);

        // Badge Frame & Scale card
        var optsStack = new StackPanel();
        optsStack.Children.Add(PopoverUi.MakeSubLabel(L.T("msr.marks.frame"), new Thickness(0, 0, 0, 4)));

        var frameRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        (MarkFrameStyle Frame, string Key)[] frames =
        [
            (MarkFrameStyle.IconOnly, "msr.frame.icon"),
            (MarkFrameStyle.SolidCircle, "msr.frame.solid_circle"),
            (MarkFrameStyle.OutlineCircle, "msr.frame.outline_circle"),
            (MarkFrameStyle.RoundedBadge, "msr.frame.rounded")
        ];
        foreach (var (fr, key) in frames)
        {
            var captured = fr;
            var btn = PopoverUi.CreatePillToggle(L.T(key), _state.MarkFrameStyle == captured, () =>
            {
                _state.MarkFrameStyle = captured;
                _onLiveStyleChanged();
                _onRefreshSelf();
            });
            btn.Height = 23;
            btn.FontSize = 10.5;
            btn.Margin = new Thickness(2);
            frameRow.Children.Add(btn);
        }
        optsStack.Children.Add(frameRow);

        optsStack.Children.Add(BuildScalePresetRow(_state.MarkScale, sc =>
        {
            _state.MarkScale = sc;
            _onLiveStyleChanged();
            _onRefreshSelf();
        }));

        panel.Children.Add(PopoverUi.MakeSectionCard(optsStack, new Thickness(0, 6, 0, 2)));
        return panel;
    }

    private void AddMarkGroup(StackPanel host, string title, IReadOnlyList<VectorMarkKind> kinds)
    {
        host.Children.Add(PopoverUi.MakeSubLabel(title, new Thickness(2, 2, 0, 4)));
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var kind in kinds)
        {
            var captured = kind;
            bool active = _state.ActiveTool == ToolType.Checkmark && _state.ActiveVectorMark == captured;
            var btn = new Button
            {
                Width = 33,
                Height = 33,
                Margin = new Thickness(2),
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = L.VectorMarkName(captured),
                Background = active ? PopoverUi.AccentSoft : PopoverUi.CardFill,
                BorderBrush = active ? PopoverUi.Accent : PopoverUi.BorderSubtle,
                BorderThickness = new Thickness(1),
                Content = IconFactory.CreateVectorMarkIcon(captured, PopoverUi.TextPrimary, 16),
                Template = PopoverUi.BuildRoundedButtonTemplate(8)
            };
            FluentDockProps.SetIsActiveTool(btn, active);
            btn.Click += (_, _) =>
            {
                _state.ActiveVectorMark = captured;
                SelectToolIfNotEditingSelection(ToolType.Checkmark);
                _onLiveStyleChanged();
                _onRefreshSelf();
            };
            wrap.Children.Add(btn);
        }
        host.Children.Add(wrap);
    }

    // ==================== TAB 3: FLEXIBLE PRIVACY & REDACT STUDIO ====================

    private UIElement BuildRedactTab()
    {
        var panel = new StackPanel();

        // 1. 4 Redact Modes
        var modeStack = new StackPanel();
        modeStack.Children.Add(PopoverUi.MakeSectionLabel(L.T("msr.redact.mode"), new Thickness(0, 0, 0, 5)));
        var modeRow = new WrapPanel { Orientation = Orientation.Horizontal };
        (RedactMode Mode, string Key)[] modes =
        [
            (RedactMode.Pixelate, "msr.redact.pixelate"),
            (RedactMode.FrostedBlur, "msr.redact.blur"),
            (RedactMode.SolidBar, "msr.redact.solid"),
            (RedactMode.FreehandBrush, "msr.redact.freehand")
        ];
        foreach (var (m, key) in modes)
        {
            var captured = m;
            var btn = PopoverUi.CreatePillToggle(L.T(key), _state.RedactMode == captured, () =>
            {
                _state.RedactMode = captured;
                SelectToolIfNotEditingSelection(ToolType.BlurRedact);
                _onLiveStyleChanged();
                _onRefreshSelf();
            });
            btn.Height = 25;
            btn.Margin = new Thickness(2);
            modeRow.Children.Add(btn);
        }
        modeStack.Children.Add(modeRow);

        // 2. 4 Redact Shapes
        modeStack.Children.Add(PopoverUi.MakeSubLabel(L.T("msr.redact.shape"), new Thickness(0, 7, 0, 4)));
        var shapeRow = new WrapPanel { Orientation = Orientation.Horizontal };
        (RedactShapeKind Sh, string Key)[] shapes =
        [
            (RedactShapeKind.Rectangle, "msr.redact.shape_rect"),
            (RedactShapeKind.RoundedRectangle, "msr.redact.shape_rounded"),
            (RedactShapeKind.Ellipse, "msr.redact.shape_oval"),
            (RedactShapeKind.Freehand, "msr.redact.shape_freehand")
        ];
        foreach (var (sh, key) in shapes)
        {
            var captured = sh;
            var btn = PopoverUi.CreatePillToggle(L.T(key), _state.RedactShape == captured, () =>
            {
                _state.RedactShape = captured;
                SelectToolIfNotEditingSelection(ToolType.BlurRedact);
                _onLiveStyleChanged();
                _onRefreshSelf();
            });
            btn.Height = 24;
            btn.FontSize = 10.5;
            btn.Margin = new Thickness(2);
            shapeRow.Children.Add(btn);
        }
        modeStack.Children.Add(shapeRow);

        panel.Children.Add(PopoverUi.MakeSectionCard(modeStack, new Thickness(0, 0, 0, 6)));

        // 3. Dynamic Redact Options (live editable on selected redact items too!)
        var optStack = new StackPanel();

        if (_state.RedactMode == RedactMode.FreehandBrush)
        {
            optStack.Children.Add(PopoverUi.MakeSubLabel(L.T("msr.redact.brush_effect"), new Thickness(0, 0, 0, 4)));
            var effRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            effRow.Children.Add(PopoverUi.CreatePillToggle(L.T("msr.redact.pixelate"), _state.RedactFreehandEffect == RedactFreehandEffect.Pixelate, () =>
            {
                _state.RedactFreehandEffect = RedactFreehandEffect.Pixelate;
                _onLiveStyleChanged();
                _onRefreshSelf();
            }));
            effRow.Children.Add(PopoverUi.CreatePillToggle(L.T("msr.redact.blur"), _state.RedactFreehandEffect == RedactFreehandEffect.FrostedBlur, () =>
            {
                _state.RedactFreehandEffect = RedactFreehandEffect.FrostedBlur;
                _onLiveStyleChanged();
                _onRefreshSelf();
            }));
            optStack.Children.Add(effRow);
        }

        if (_state.RedactMode == RedactMode.SolidBar)
        {
            optStack.Children.Add(PopoverUi.MakeSubLabel(L.T("msr.redact.solid_style"), new Thickness(0, 0, 0, 4)));
            var ovRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            (RedactSolidOverlay Ov, string Key)[] overlays =
            [
                (RedactSolidOverlay.None, "msr.redact.overlay_none"),
                (RedactSolidOverlay.Striped, "msr.redact.overlay_striped"),
                (RedactSolidOverlay.RedactedLabel, "msr.redact.overlay_label")
            ];
            foreach (var (ov, key) in overlays)
            {
                var captured = ov;
                var btn = PopoverUi.CreatePillToggle(L.T(key), _state.RedactSolidOverlay == captured, () =>
                {
                    _state.RedactSolidOverlay = captured;
                    _onLiveStyleChanged();
                    _onRefreshSelf();
                });
                btn.Height = 23;
                btn.FontSize = 10.5;
                btn.Margin = new Thickness(2);
                ovRow.Children.Add(btn);
            }
            optStack.Children.Add(ovRow);
        }
        else
        {
            double maxStr = _state.RedactMode == RedactMode.FrostedBlur ||
                            (_state.RedactMode == RedactMode.FreehandBrush && _state.RedactFreehandEffect == RedactFreehandEffect.FrostedBlur)
                ? 40.0
                : 32.0;

            optStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("msr.redact.strength"),
                4,
                maxStr,
                Math.Clamp(_state.RedactStrength, 4f, (float)maxStr),
                v => $"{(int)Math.Round(v)} px",
                v =>
                {
                    _state.RedactStrength = (float)Math.Round(v);
                    if (_onLiveSliderPreview is not null) _onLiveSliderPreview();
                    else _onLiveStyleChanged();
                },
                onDragStarted: () => _onBeginSliderDrag?.Invoke(),
                onDragCompleted: () => _onCommitSliderDrag?.Invoke()));
        }

        if (_state.RedactShape == RedactShapeKind.RoundedRectangle)
        {
            optStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("msr.redact.corner"),
                0,
                32,
                _state.RedactCornerRadius,
                v => $"{(int)Math.Round(v)} px",
                v =>
                {
                    _state.RedactCornerRadius = (float)Math.Round(v);
                    if (_onLiveSliderPreview is not null) _onLiveSliderPreview();
                    else _onLiveStyleChanged();
                },
                onDragStarted: () => _onBeginSliderDrag?.Invoke(),
                onDragCompleted: () => _onCommitSliderDrag?.Invoke()));
        }

        // Frame Border toggle (Seamless vs Hairline)
        var borderRow = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
        var borderPills = new StackPanel { Orientation = Orientation.Horizontal };
        var seamlessBtn = PopoverUi.CreatePillToggle(L.T("msr.redact.border_seamless"), !_state.RedactShowBorder, () =>
        {
            _state.RedactShowBorder = false;
            _onLiveStyleChanged();
            _onRefreshSelf();
        });
        seamlessBtn.Height = 22;
        seamlessBtn.FontSize = 10.5;
        var hairlineBtn = PopoverUi.CreatePillToggle(L.T("msr.redact.border_hairline"), _state.RedactShowBorder, () =>
        {
            _state.RedactShowBorder = true;
            _onLiveStyleChanged();
            _onRefreshSelf();
        });
        hairlineBtn.Height = 22;
        hairlineBtn.FontSize = 10.5;
        borderPills.Children.Add(seamlessBtn);
        borderPills.Children.Add(hairlineBtn);
        DockPanel.SetDock(borderPills, Dock.Right);
        borderRow.Children.Add(borderPills);
        borderRow.Children.Add(new TextBlock
        {
            Text = L.T("msr.redact.border"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center
        });
        optStack.Children.Add(borderRow);

        // Stream-Safe Capture Info Pill (CRIT-02 fix: Freeze Snapshot & Solid Bar are 100% visible in OBS/Zoom/Discord)
        if (_state.RedactMode != RedactMode.SolidBar)
        {
            _state.RedactLiveCapture = false;
            var streamSafeNote = new TextBlock
            {
                Text = L.IsRussian
                    ? "Снимок защищён для OBS / Zoom / Discord (для видео используйте Сплошную плашку)."
                    : "Stream-safe snapshot for OBS / Zoom / Discord (use Solid Bar over moving video).",
                FontFamily = PopoverUi.FluentFont,
                FontSize = 10.5,
                Foreground = PopoverUi.GreenAccent,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            optStack.Children.Add(streamSafeNote);
        }

        panel.Children.Add(PopoverUi.MakeSectionCard(optStack, new Thickness(0, 0, 0, 2)));
        return panel;
    }

    private static StackPanel BuildScalePresetRow(float currentScale, Action<float> onPick)
    {
        var wrap = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var row = new DockPanel();
        var pills = new StackPanel { Orientation = Orientation.Horizontal };
        (string Label, float Scale)[] presets = [("S", 0.75f), ("M", 1.0f), ("L", 1.35f), ("XL", 1.75f)];
        foreach (var (lbl, sc) in presets)
        {
            float captured = sc;
            var b = PopoverUi.CreatePillToggle(lbl, Math.Abs(currentScale - captured) < 0.12f, () => onPick(captured), minWidth: 30);
            b.Height = 22;
            b.FontSize = 10.5;
            pills.Children.Add(b);
        }
        DockPanel.SetDock(pills, Dock.Right);
        row.Children.Add(pills);
        row.Children.Add(new TextBlock
        {
            Text = L.T("msr.scale"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center
        });
        wrap.Children.Add(row);
        return wrap;
    }
}
