using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Layers;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Persistence;
using KRLZPen.Core.Security;
using KRLZPen.Rendering;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Uniform, zero-emoji popovers:
/// - Two-Mode Eraser (Whole-Figure Object Eraser + Precision Area/Partial Eraser)
/// - 68 Vector Shapes (scrollable categorized monochrome geometry grid + Outline & Fill controls)
/// - Presentation & Multi-Layer Panel
/// - Clear Options
/// - Settings / Overflow (including Hold-to-Snap)
/// </summary>
public static class ToolPopovers
{
    private static Brush ShapeIconMono => PopoverUi.TextPrimary;

    private static Border BuildHoldToSnapCard(AppState state, Action onRefreshSelf, Action? onSaveSettings = null)
    {
        var stack = new StackPanel();
        var headerRow = new DockPanel { Margin = new Thickness(0, 0, 0, state.HoldToSnapEnabled ? 4 : 0) };
        var toggle = PopoverUi.CreatePillToggle(
            state.HoldToSnapEnabled ? L.T("common.on") : L.T("common.off"),
            state.HoldToSnapEnabled,
            () =>
            {
                state.HoldToSnapEnabled = !state.HoldToSnapEnabled;
                onRefreshSelf();
            },
            L.T("snap.tip"),
            minWidth: 46);
        toggle.Height = 22;
        DockPanel.SetDock(toggle, Dock.Right);
        headerRow.Children.Add(toggle);

        headerRow.Children.Add(new TextBlock
        {
            Text = L.T("snap.title"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(headerRow);

        if (state.HoldToSnapEnabled)
        {
            stack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("snap.duration"),
                0.5,
                4.0,
                state.HoldToSnapSeconds,
                v => $"{v:0.0}s",
                v => state.HoldToSnapSeconds = (float)Math.Round(v, 1),
                onDragCompleted: onSaveSettings ?? onRefreshSelf));
        }

        return PopoverUi.MakeSectionCard(stack, new Thickness(0, 6, 0, 0), new Thickness(9, 7, 9, 7));
    }

    /// <summary>
    /// Two-Mode Eraser Popover: Whole-Figure Object Eraser + Precision Area/Partial Eraser.
    /// </summary>
    public static UIElement BuildEraserPopover(
        AppState state,
        Action<ToolType> onSelectEraser,
        Action onRefreshSelf)
    {
        var root = new StackPanel { Width = 264 };
        root.Children.Add(PopoverUi.MakeSectionLabel(L.T("eraser.title")));

        bool objActive = state.ActiveTool == ToolType.ObjectEraser;
        root.Children.Add(BuildEraserModeCard(
            IconFactory.CreateToolIcon(ToolType.ObjectEraser, objActive ? PopoverUi.TextPrimary : ShapeIconMono, 16),
            L.T("eraser.object_title"),
            L.T("eraser.object_desc"),
            objActive,
            () =>
            {
                onSelectEraser(ToolType.ObjectEraser);
                onRefreshSelf();
            }));

        bool areaActive = state.ActiveTool == ToolType.AreaEraser;
        root.Children.Add(BuildEraserModeCard(
            IconFactory.CreateToolIcon(ToolType.AreaEraser, areaActive ? PopoverUi.TextPrimary : ShapeIconMono, 16),
            L.T("eraser.area_title"),
            L.T("eraser.area_desc"),
            areaActive,
            () =>
            {
                onSelectEraser(ToolType.AreaEraser);
                onRefreshSelf();
            }));

        if (areaActive)
        {
            root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 6, 0, 4)));
            root.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("eraser.diameter"),
                4,
                60,
                state.AreaEraserProfile.Size,
                v => $"{v:0} px",
                v => state.StrokeWidth = (float)v));
        }

        return root;
    }

    private static Button BuildEraserModeCard(UIElement icon, string title, string subtitle, bool isActive, Action onClick)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconWrap = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = isActive ? PopoverUi.DangerSoft : PopoverUi.CardFill,
            Margin = new Thickness(0, 0, 10, 0),
            Child = icon
        };
        Grid.SetColumn(iconWrap, 0);
        grid.Children.Add(iconWrap);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10.5,
            Foreground = PopoverUi.TextMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 0)
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var btn = new Button
        {
            Padding = new Thickness(8, 7, 8, 7),
            Margin = new Thickness(0, 2, 0, 2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = isActive ? PopoverUi.DangerSoft : PopoverUi.CardFill,
            BorderBrush = isActive ? PopoverUi.Danger : PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            Content = grid,
            Template = PopoverUi.BuildRoundedButtonTemplate(8)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    /// <summary>
    /// Categorized scrollable 68-shape library with direct geometry-driven monochrome vector icons.
    /// </summary>
    public static UIElement BuildFormsPopover(
        AppState state,
        Action<ToolType> onSelectTool,
        Action onShapeSettingsChanged,
        Action onRefreshSelf,
        Action? onOpenCustomShapesStudio = null)
    {
        var root = new StackPanel { Width = 324 };

        // User's Custom Pixel-Art & Image Shapes strip
        var customStamps = CustomStampStore.GetAll();
        var customHeader = new DockPanel { Margin = new Thickness(2, 0, 2, 4) };
        if (onOpenCustomShapesStudio is not null)
        {
            var addCustomBtn = PopoverUi.CreatePillToggle(
                L.IsRussian ? "+ Создать свою" : "+ Create New",
                isActive: false,
                onClick: onOpenCustomShapesStudio);
            addCustomBtn.Height = 22;
            addCustomBtn.FontSize = 10.5;
            DockPanel.SetDock(addCustomBtn, Dock.Right);
            customHeader.Children.Add(addCustomBtn);
        }
        customHeader.Children.Add(new TextBlock
        {
            Text = L.IsRussian ? $"Мои фигуры ({customStamps.Count})" : $"My Custom Shapes ({customStamps.Count})",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.Accent,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(customHeader);

        if (customStamps.Count > 0)
        {
            var customWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var cs in customStamps)
            {
                bool active = state.ActiveTool == ToolType.CustomStamp &&
                              string.Equals(state.SelectedCustomStampId, cs.Id, StringComparison.OrdinalIgnoreCase);
                var thumb = CustomStampStore.LoadThumbnailWpf(cs.Id);
                UIElement content = thumb is not null
                    ? new Image { Source = thumb, Width = 22, Height = 22, Stretch = Stretch.Uniform }
                    : new TextBlock { Text = "★", Foreground = PopoverUi.TextPrimary };
                if (content is Image img)
                    RenderOptions.SetBitmapScalingMode(img, cs.IsPixelArt ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);

                var capturedId = cs.Id;
                var cellBtn = new Button
                {
                    Width = 34,
                    Height = 34,
                    Margin = new Thickness(2),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    ToolTip = cs.Name,
                    Background = active ? PopoverUi.AccentSoft : PopoverUi.CardFill,
                    BorderBrush = active ? PopoverUi.Accent : PopoverUi.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    Content = content,
                    Template = PopoverUi.BuildRoundedButtonTemplate(8)
                };
                cellBtn.Click += (_, _) =>
                {
                    state.SelectedCustomStampId = capturedId;
                    onSelectTool(ToolType.CustomStamp);
                    onRefreshSelf();
                };
                customWrap.Children.Add(cellBtn);
            }
            root.Children.Add(customWrap);
        }

        // Compact category filter tabs
        var tabRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        ShapeCategory[] tabCats =
        [
            ShapeCategory.All,
            ShapeCategory.Lines,
            ShapeCategory.Basic,
            ShapeCategory.Arrows,
            ShapeCategory.Flowchart,
            ShapeCategory.Stars,
            ShapeCategory.Callouts
        ];

        foreach (var cat in tabCats)
        {
            var captured = cat;
            var tabBtn = PopoverUi.CreatePillToggle(L.ShapeCategoryTab(captured), state.ActiveShapeCategory == captured, () =>
            {
                state.ActiveShapeCategory = captured;
                onRefreshSelf();
            });
            tabBtn.Height = 23;
            tabBtn.FontSize = 10.5;
            tabBtn.Padding = new Thickness(7, 0, 7, 0);
            tabBtn.Margin = new Thickness(2);
            tabRow.Children.Add(tabBtn);
        }
        root.Children.Add(tabRow);

        // Scrollable grid of crisp 32x32 uniform cells with 4px spacing & geometry-driven 18x18 monochrome icons
        var listPanel = new StackPanel();
        ShapeCategory[] orderedGroups =
        [
            ShapeCategory.Lines,
            ShapeCategory.Basic,
            ShapeCategory.Arrows,
            ShapeCategory.Flowchart,
            ShapeCategory.Stars,
            ShapeCategory.Callouts
        ];

        foreach (var group in orderedGroups)
        {
            if (state.ActiveShapeCategory != ShapeCategory.All && state.ActiveShapeCategory != group)
                continue;

            listPanel.Children.Add(PopoverUi.MakeSectionLabel(L.ShapeCategoryHeader(group), new Thickness(2, 4, 0, 4)));

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var entry in ShapeGeometryBuilder.Catalog)
            {
                if (entry.Category != group)
                    continue;

                bool active = state.ActiveTool == entry.Tool;
                var captured = entry.Tool;
                var iconBrush = active ? PopoverUi.TextPrimary : ShapeIconMono;

                var cellBtn = new Button
                {
                    Width = 32,
                    Height = 32,
                    Margin = new Thickness(2),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    ToolTip = L.ShapeName(entry.Tool, entry.Name),
                    Background = active ? PopoverUi.AccentSoft : PopoverUi.CardFill,
                    BorderBrush = active ? PopoverUi.Accent : PopoverUi.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    Content = IconFactory.CreateShapeGeometryIcon(captured, iconBrush, 18),
                    Template = PopoverUi.BuildRoundedButtonTemplate(8)
                };
                cellBtn.Click += (_, _) =>
                {
                    onSelectTool(captured);
                    onRefreshSelf();
                };
                wrap.Children.Add(cellBtn);
            }
            listPanel.Children.Add(wrap);
        }

        var scroll = new ScrollViewer
        {
            MaxHeight = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listPanel
        };
        scroll.ScrollChanged += (_, e) => state.FormsScrollOffset = e.VerticalOffset;
        scroll.Loaded += (_, _) =>
        {
            if (state.FormsScrollOffset > 0)
                scroll.ScrollToVerticalOffset(state.FormsScrollOffset);
        };
        root.Children.Add(scroll);

        root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 6, 0, 6)));

        // Arrowhead Style: Open Chevron [default], Filled Triangle, Sharp Barb
        root.Children.Add(PopoverUi.MakeSubLabel(L.T("shapes.arrowhead_style"), new Thickness(2, 0, 0, 4)));
        var arrowRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var style in Enum.GetValues<ArrowheadStyle>())
        {
            var captured = style;
            var btn = PopoverUi.CreatePillToggle(L.ArrowheadName(captured), state.ArrowheadStyle == captured, () =>
            {
                state.ArrowheadStyle = captured;
                onShapeSettingsChanged();
                onRefreshSelf();
            });
            btn.Height = 24;
            btn.Margin = new Thickness(2);
            arrowRow.Children.Add(btn);
        }
        root.Children.Add(arrowRow);

        // Outline Style: Solid, Dashed, Dotted, No Outline
        root.Children.Add(PopoverUi.MakeSubLabel(L.T("shapes.outline_style"), new Thickness(2, 0, 0, 4)));
        var outlineRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        (string Key, ShapeOutlineStyle Style)[] outlines =
        [
            ("shapes.outline.solid", ShapeOutlineStyle.Solid),
            ("shapes.outline.dashed", ShapeOutlineStyle.Dashed),
            ("shapes.outline.dotted", ShapeOutlineStyle.Dotted),
            ("shapes.outline.none", ShapeOutlineStyle.NoOutline)
        ];
        foreach (var (key, st) in outlines)
        {
            var captured = st;
            var btn = PopoverUi.CreatePillToggle(L.T(key), state.ShapeOutlineStyle == captured, () =>
            {
                state.ShapeOutlineStyle = captured;
                onShapeSettingsChanged();
                onRefreshSelf();
            });
            btn.Height = 24;
            btn.Margin = new Thickness(2);
            outlineRow.Children.Add(btn);
        }
        root.Children.Add(outlineRow);

        // Fill Style: No Fill, Solid Fill (Color 2), Semi-Transparent Fill
        root.Children.Add(PopoverUi.MakeSubLabel(L.T("shapes.fill_style"), new Thickness(2, 0, 0, 4)));
        var fillRow = new WrapPanel { Orientation = Orientation.Horizontal };
        (string Key, ShapeFillStyle Style)[] fills =
        [
            ("shapes.fill.none", ShapeFillStyle.NoFill),
            ("shapes.fill.solid", ShapeFillStyle.SolidFill),
            ("shapes.fill.semi", ShapeFillStyle.SemiTransparentFill)
        ];
        foreach (var (key, st) in fills)
        {
            var captured = st;
            var btn = PopoverUi.CreatePillToggle(L.T(key), state.ShapeFillStyle == captured, () =>
            {
                state.ShapeFillStyle = captured;
                onShapeSettingsChanged();
                onRefreshSelf();
            });
            btn.Height = 24;
            btn.Margin = new Thickness(2);
            fillRow.Children.Add(btn);
        }
        root.Children.Add(fillRow);

        return root;
    }

    public static UIElement BuildPresentationPopover(
        AppState state,
        LayerManager layerManager,
        Action<ToolType> onSelectTool,
        Action onClosePopover,
        Action onRefreshSelf)
    {
        var root = new StackPanel { Width = 286 };
        root.Children.Add(PopoverUi.MakeSectionLabel(L.T("pres.title")));

        var grid = new WrapPanel { Orientation = Orientation.Horizontal };

        var kb = state.KeyBindings;
        bool laserActive = state.IsDrawMode && state.ActiveTool == ToolType.Laser;
        grid.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateToolIcon(ToolType.Laser, laserActive ? PopoverUi.TextPrimary : ShapeIconMono, 16),
            $"{(L.IsRussian ? "Лазерная указка" : "Laser Pointer")} [{kb.GetDisplay(HotkeyAction.ToolLaser)}]",
            laserActive,
            () =>
            {
                onSelectTool(ToolType.Laser);
                onClosePopover();
            },
            diameter: 38));

        grid.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateSpotlightIcon(state.IsSpotlightActive ? PopoverUi.TextPrimary : ShapeIconMono, 16),
            $"{(L.IsRussian ? "Прожектор" : "Spotlight")} [{kb.GetDisplay(HotkeyAction.ToggleSpotlight)}]",
            state.IsSpotlightActive,
            () =>
            {
                state.IsSpotlightActive = !state.IsSpotlightActive;
                onRefreshSelf();
            },
            diameter: 38));

        grid.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateZoomIcon(state.IsZoomActive ? PopoverUi.TextPrimary : ShapeIconMono, 16),
            $"{(L.IsRussian ? "Лупа" : "Magnifier")} [{kb.GetDisplay(HotkeyAction.ToggleZoom)}]",
            state.IsZoomActive,
            () =>
            {
                state.IsZoomActive = !state.IsZoomActive;
                onRefreshSelf();
            },
            diameter: 38));

        bool whiteActive = state.BackdropMode == CanvasBackdropMode.Whiteboard;
        grid.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateBoardIcon(whiteActive ? PopoverUi.TextPrimary : ShapeIconMono, filled: true, 15),
            L.T("pres.whiteboard_tip"),
            whiteActive,
            () =>
            {
                state.BackdropMode = whiteActive ? CanvasBackdropMode.Transparent : CanvasBackdropMode.Whiteboard;
                if (state.BackdropMode != CanvasBackdropMode.Transparent)
                    state.IsDrawMode = true;
                onRefreshSelf();
            },
            diameter: 38));

        bool blackActive = state.BackdropMode == CanvasBackdropMode.Blackboard;
        grid.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateBoardIcon(blackActive ? PopoverUi.TextPrimary : ShapeIconMono, filled: false, 15),
            L.T("pres.blackboard_tip"),
            blackActive,
            () =>
            {
                state.BackdropMode = blackActive ? CanvasBackdropMode.Transparent : CanvasBackdropMode.Blackboard;
                if (state.BackdropMode != CanvasBackdropMode.Transparent)
                    state.IsDrawMode = true;
                onRefreshSelf();
            },
            diameter: 38));

        bool shotActive = state.IsDrawMode && state.ActiveTool == ToolType.RegionScreenshot;
        grid.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateToolIcon(ToolType.RegionScreenshot, shotActive ? PopoverUi.TextPrimary : ShapeIconMono, 16),
            L.T("pres.screenshot_tip"),
            shotActive,
            () =>
            {
                onSelectTool(ToolType.RegionScreenshot);
                onClosePopover();
            },
            diameter: 38));

        grid.Children.Add(PopoverUi.CreateCircularToolButton(
            IconFactory.CreateEyeIcon(state.IsDrawingsHidden ? PopoverUi.Accent : ShapeIconMono, !state.IsDrawingsHidden, 16),
            L.IsRussian
                ? $"Скрыть / показать рисунки ({state.KeyBindings.GetDisplay(HotkeyAction.ToggleHideDrawings)})"
                : $"Hide / show drawings ({state.KeyBindings.GetDisplay(HotkeyAction.ToggleHideDrawings)})",
            state.IsDrawingsHidden,
            () =>
            {
                state.IsDrawingsHidden = !state.IsDrawingsHidden;
                onRefreshSelf();
            },
            diameter: 38));

        root.Children.Add(grid);

        root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 8, 0, 6)));

        var layerHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var addLayerBtn = PopoverUi.CreatePillToggle(L.T("pres.add_layer"), false, () =>
        {
            layerManager.AddLayer();
            onRefreshSelf();
        }, L.T("pres.add_layer_tip"));
        addLayerBtn.Height = 22;
        addLayerBtn.FontSize = 10.5;
        DockPanel.SetDock(addLayerBtn, Dock.Right);
        layerHeader.Children.Add(addLayerBtn);

        string ctxLabel = state.IsWindowPinEnabled ? state.PinnedWindowLabel : L.T("common.global");
        layerHeader.Children.Add(new TextBlock
        {
            Text = L.F("pres.layers_header", ctxLabel),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextMuted,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(layerHeader);

        var layerList = new StackPanel();
        var ctx = layerManager.ActiveContext;
        for (int i = ctx.Layers.Count - 1; i >= 0; i--)
        {
            int idx = i;
            var layer = ctx.Layers[i];
            bool isActive = i == ctx.ActiveLayerIndex;

            var rowBorder = new Border
            {
                Background = isActive ? PopoverUi.AccentSoft : PopoverUi.CardFill,
                BorderBrush = isActive ? PopoverUi.Accent : PopoverUi.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 4, 5, 4),
                Margin = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand
            };

            var row = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(MakeTinyLayerBtn(
                IconFactory.CreateEyeIcon(layer.IsVisible ? PopoverUi.TextPrimary : PopoverUi.TextMuted, layer.IsVisible, 12),
                layer.IsVisible ? L.T("pres.layer.hide") : L.T("pres.layer.show"),
                () => { layerManager.ToggleLayerVisibility(idx); onRefreshSelf(); }));

            actions.Children.Add(MakeTinyLayerBtn(
                IconFactory.CreateLockIcon(layer.IsLocked ? new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x00)) : PopoverUi.TextMuted, layer.IsLocked, 11),
                layer.IsLocked ? L.T("pres.layer.unlock") : L.T("pres.layer.lock"),
                () => { layerManager.ToggleLayerLock(idx); onRefreshSelf(); }));

            if (ctx.Layers.Count > 1)
            {
                actions.Children.Add(MakeTinyLayerBtn(
                    IconFactory.MakeStrokePath("M4,11 L9,6 L14,11", PopoverUi.TextSecondary, 10, 1.6),
                    L.T("pres.layer.up"),
                    () => { layerManager.MoveLayer(idx, +1); onRefreshSelf(); }));

                actions.Children.Add(MakeTinyLayerBtn(
                    IconFactory.MakeStrokePath("M4,7 L9,12 L14,7", PopoverUi.TextSecondary, 10, 1.6),
                    L.T("pres.layer.down"),
                    () => { layerManager.MoveLayer(idx, -1); onRefreshSelf(); }));
            }

            actions.Children.Add(MakeTinyLayerBtn(
                IconFactory.MakeStrokePath("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", PopoverUi.Danger, 10, 1.6),
                ctx.Layers.Count == 1 ? L.T("pres.layer.clear") : L.T("pres.layer.delete"),
                () => { layerManager.RemoveOrClearLayer(idx); onRefreshSelf(); }));

            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);

            var nameStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            nameStack.Children.Add(new TextBlock
            {
                Text = layer.Name,
                FontFamily = PopoverUi.FluentFont,
                FontSize = 11.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = PopoverUi.TextPrimary,
                Opacity = layer.IsVisible ? 1.0 : 0.45,
                VerticalAlignment = VerticalAlignment.Center
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = $" ({layer.Items.Count})",
                FontSize = 10.5,
                Foreground = PopoverUi.TextMuted,
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(nameStack);

            rowBorder.Child = row;
            rowBorder.MouseLeftButtonDown += (_, e) =>
            {
                layerManager.SelectLayer(idx);
                onRefreshSelf();
                e.Handled = true;
            };
            layerList.Children.Add(rowBorder);
        }

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = layerList
        });

        return root;
    }

    private static Button MakeTinyLayerBtn(UIElement icon, string tooltip, Action onClick)
    {
        var btn = new Button
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(1, 0, 1, 0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = tooltip,
            Content = icon,
            Template = PopoverUi.BuildRoundedButtonTemplate(5)
        };
        btn.Click += (_, e) => { onClick(); e.Handled = true; };
        return btn;
    }

    public static UIElement BuildSettingsPopover(
        AppState state,
        LayerManager layerManager,
        Action onToggleObsStealth,
        Action onToggleTheme,
        Action onToggleSystemAccent,
        Action<string> onSelectLanguage,
        Action onToggleSmoothAnimations,
        Action onFlipOrientation,
        Action onCollapseToTray,
        Action onExit,
        Action onRefreshSelf,
        Action? onSaveSettings = null,
        Action<SettingsHubWindow.HubTab>? onOpenSettingsHub = null)
    {
        var root = new StackPanel { Width = 276 };
        root.Children.Add(PopoverUi.MakeSectionLabel(L.T("settings.title")));

        // Gaming Safe Mode toggle (Focus & Mouse Protection)
        var gameIcon = IconFactory.MakeStrokePath(
            "M4,6.5 L14,6.5 L15,12.5 C15,14 13.5,14.5 12.2,13.4 L10.6,11.5 L7.4,11.5 L5.8,13.4 C4.5,14.5 3,14 3,12.5 Z M6.5,8.2 L6.5,10.2 M5.5,9.2 L7.5,9.2 M12.2,8.5 A0.6,0.6 0 1 1 12.19,8.5 Z",
            state.IsGamingSafeModeEnabled ? PopoverUi.GreenAccent : ShapeIconMono, 15, 1.35);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.IsRussian ? "Игровой режим (Защита мыши)" : "Gaming Safe Mode (Focus Lock)",
            gameIcon,
            () =>
            {
                state.IsGamingSafeModeEnabled = !state.IsGamingSafeModeEnabled;
                onSaveSettings?.Invoke();
                onRefreshSelf();
            },
            isActive: state.IsGamingSafeModeEnabled,
            trailingText: state.IsGamingSafeModeEnabled ? L.T("common.on") : L.T("common.off")));

        // Studio shortcuts: Human Guide, Key Remapper, Custom Pixel/Image Shapes
        if (onOpenSettingsHub is not null)
        {
            var guideIcon = IconFactory.MakeStrokePath("M3.5,3.5 L8.5,4.2 L8.5,14.5 L3.5,13.8 Z M14.5,3.5 L9.5,4.2 L9.5,14.5 L14.5,13.8 Z", PopoverUi.Accent, 14, 1.35);
            root.Children.Add(PopoverUi.CreateActionRowButton(
                L.IsRussian ? "Справочник клавиш" : "Shortcuts Guide",
                guideIcon,
                () => onOpenSettingsHub(SettingsHubWindow.HubTab.Guide),
                trailingText: "→"));

            var keysIcon = IconFactory.MakeStrokePath("M2.5,5 L15.5,5 L15.5,13 L2.5,13 Z M5,8 L6,8 M8,8 L10,8 M12,8 L13,8 M6,10.5 L12,10.5", PopoverUi.Accent, 14, 1.35);
            root.Children.Add(PopoverUi.CreateActionRowButton(
                L.IsRussian ? "Переназначение клавиш" : "Remap Hotkeys",
                keysIcon,
                () => onOpenSettingsHub(SettingsHubWindow.HubTab.Hotkeys),
                trailingText: "→"));

            var customIcon = IconFactory.MakeStrokePath("M9,2.5 L10.9,6.7 L15.5,7.2 L12,10.3 L13,14.8 L9,12.4 L5,14.8 L6,10.3 L2.5,7.2 L7.1,6.7 Z", PopoverUi.Accent, 14, 1.35);
            root.Children.Add(PopoverUi.CreateActionRowButton(
                L.IsRussian ? "Доп. настройки: Свои фигуры" : "Extra: Custom Pixel & Image Shapes",
                customIcon,
                () => onOpenSettingsHub(SettingsHubWindow.HubTab.CustomShapes),
                trailingText: $"{CustomStampStore.GetAll().Count}"));

            root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 5, 0, 5)));
        }

        var pinIcon = IconFactory.MakeStrokePath("M6,2.5 L12,2.5 L11,7 L13.5,9.5 L13.5,11 L9.5,11 L9.5,15.5 L8.5,15.5 L8.5,11 L4.5,11 L4.5,9.5 L7,7 Z",
            state.IsWindowPinEnabled ? PopoverUi.Accent : ShapeIconMono, 14, 1.35);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("settings.window_pin"),
            pinIcon,
            () => { layerManager.SetWindowPinMode(!state.IsWindowPinEnabled); onSaveSettings?.Invoke(); onRefreshSelf(); },
            isActive: state.IsWindowPinEnabled,
            trailingText: state.IsWindowPinEnabled ? state.PinnedWindowLabel : L.T("common.global")));

        var stealthIcon = IconFactory.MakeStrokePath(
            "M2.5,9 C4.5,5.5 7,4.2 9,4.2 C11,4.2 13.5,5.5 15.5,9 C13.5,12.5 11,13.8 9,13.8 C7,13.8 4.5,12.5 2.5,9 Z M9,6.8 A2.2,2.2 0 1 1 8.99,6.8 Z M3,15 L15,3",
            state.IsObsStealthEnabled ? PopoverUi.GreenAccent : ShapeIconMono, 15, 1.4);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("settings.obs_stealth"),
            stealthIcon,
            () => { onToggleObsStealth(); onRefreshSelf(); },
            isActive: state.IsObsStealthEnabled,
            trailingText: state.IsObsStealthEnabled ? L.T("common.hidden") : L.T("common.off")));

        var compactIcon = IconFactory.MakeStrokePath("M4,4 L14,4 M4,9 L14,9 M4,14 L14,14",
            state.IsCompactDockEnabled ? PopoverUi.Accent : ShapeIconMono, 14, 1.45);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.IsRussian ? "Компактная панель (ноутбуки)" : "Compact Dock (laptops)",
            compactIcon,
            () => { state.IsCompactDockEnabled = !state.IsCompactDockEnabled; onSaveSettings?.Invoke(); onRefreshSelf(); },
            isActive: state.IsCompactDockEnabled,
            trailingText: state.IsCompactDockEnabled ? L.T("common.on") : L.T("common.off")));

        var orientIcon = IconFactory.MakeStrokePath("M3,5 L15,5 M3,9 L15,9 M3,13 L10,13 M13,11 L15,13 L13,15", ShapeIconMono, 14, 1.45);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            state.IsToolbarVertical ? L.T("settings.switch_horiz") : L.T("settings.switch_vert"),
            orientIcon,
            onFlipOrientation));

        root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 6, 0, 6)));

        // Fluent Appearance & Language Section
        root.Children.Add(PopoverUi.MakeSubLabel(L.T("settings.appearance"), new Thickness(2, 0, 0, 4)));

        // Live Language selector: English / Русский
        var langRow = new DockPanel { Margin = new Thickness(2, 2, 2, 5) };
        var langPills = new StackPanel { Orientation = Orientation.Horizontal };
        var enBtn = PopoverUi.CreatePillToggle("English", !L.IsRussian, () => onSelectLanguage("en"), minWidth: 58);
        enBtn.Height = 23;
        var ruBtn = PopoverUi.CreatePillToggle("Русский", L.IsRussian, () => onSelectLanguage("ru"), minWidth: 64);
        ruBtn.Height = 23;
        langPills.Children.Add(enBtn);
        langPills.Children.Add(ruBtn);
        DockPanel.SetDock(langPills, Dock.Right);
        langRow.Children.Add(langPills);
        langRow.Children.Add(new TextBlock
        {
            Text = L.T("settings.language"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Foreground = PopoverUi.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(langRow);

        var themeIcon = state.IsLightTheme
            ? IconFactory.MakeStrokePath("M9,3 L9,4.5 M9,13.5 L9,15 M3,9 L4.5,9 M13.5,9 L15,9 M4.8,4.8 L5.8,5.8 M12.2,12.2 L13.2,13.2 M13.2,4.8 L12.2,5.8 M5.8,12.2 L4.8,13.2 M9,6.2 A2.8,2.8 0 1 1 8.99,6.2 Z", ShapeIconMono, 14, 1.35)
            : IconFactory.MakeStrokePath("M12.5,11.2 A4.6,4.6 0 1 1 7.8,4.2 A3.7,3.7 0 0 0 12.5,11.2 Z", ShapeIconMono, 14, 1.4);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("settings.theme"),
            themeIcon,
            () => { onToggleTheme(); onRefreshSelf(); },
            isActive: state.IsLightTheme,
            trailingText: state.IsLightTheme ? L.T("settings.theme_light") : L.T("settings.theme_dark")));

        var accentIcon = IconFactory.MakeStrokePath("M9,3.2 A5.8,5.8 0 1 1 8.99,3.2 Z M9,6.4 A2.6,2.6 0 1 1 8.99,6.4 Z",
            state.UseSystemAccentColor ? PopoverUi.Accent : ShapeIconMono, 14, 1.4);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("settings.system_accent"),
            accentIcon,
            () => { onToggleSystemAccent(); onRefreshSelf(); },
            isActive: state.UseSystemAccentColor,
            trailingText: state.UseSystemAccentColor ? L.T("settings.accent_synced") : L.T("settings.accent_sky")));

        var animIcon = IconFactory.MakeStrokePath("M3,12 C6,5 12,13 15,6 M12.5,5.5 L15.2,5.8 L14.6,8.5",
            state.SmoothAnimationsEnabled ? PopoverUi.Accent : ShapeIconMono, 14, 1.45);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("settings.animations"),
            animIcon,
            () => { onToggleSmoothAnimations(); onRefreshSelf(); },
            isActive: state.SmoothAnimationsEnabled,
            trailingText: state.SmoothAnimationsEnabled ? L.T("common.on") : L.T("common.off")));

        bool startupEnabled = StartupRegistrationService.IsEnabled();
        var startupIcon = IconFactory.MakeStrokePath("M9,2.8 L9,9.5 M5.8,5.2 A5.5,5.5 0 1 0 12.2,5.2",
            startupEnabled ? PopoverUi.GreenAccent : ShapeIconMono, 14, 1.45);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("settings.startup"),
            startupIcon,
            () =>
            {
                StartupRegistrationService.SetEnabled(!startupEnabled);
                onRefreshSelf();
            },
            isActive: startupEnabled,
            trailingText: startupEnabled ? L.T("common.on") : L.T("common.off")));

        root.Children.Add(BuildHoldToSnapCard(state, onRefreshSelf, onSaveSettings));

        root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 6, 0, 6)));

        // About KRLZ Pen & Tamper-Evident Provenance Card
        root.Children.Add(BuildAboutCard());

        root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 6, 0, 6)));

        var trayIcon = IconFactory.MakeStrokePath("M3.5,12.5 L14.5,12.5 M9,3.5 L9,10 M6,7.2 L9,10.2 L12,7.2", ShapeIconMono, 14, 1.5);
        root.Children.Add(PopoverUi.CreateActionRowButton(L.T("settings.hide_tray"), trayIcon, onCollapseToTray));

        var exitIcon = IconFactory.MakeStrokePath("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", PopoverUi.Danger, 13, 1.6);
        root.Children.Add(PopoverUi.CreateActionRowButton(L.T("settings.exit"), exitIcon, onExit));

        var settingsScroll = new ScrollViewer
        {
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = root
        };
        settingsScroll.ScrollChanged += (_, _) => state.SettingsScrollOffset = settingsScroll.VerticalOffset;
        if (state.SettingsScrollOffset > 0.5)
        {
            double savedOffset = state.SettingsScrollOffset;
            settingsScroll.Loaded += (_, _) => settingsScroll.ScrollToVerticalOffset(savedOffset);
        }
        return settingsScroll;
    }

    private static Border BuildAboutCard()
    {
        var report = BuildIntegrityService.Current;
        var cardStack = new StackPanel();

        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var avatar = AuthorSignatureWindow.LoadAppAvatarImage(34);
        if (avatar is not null)
        {
            avatar.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(avatar, Dock.Left);
            topRow.Children.Add(avatar);
        }

        var metaStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        metaStack.Children.Add(new TextBlock
        {
            Text = $"{report.Product} v{report.Version}",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary
        });
        metaStack.Children.Add(new TextBlock
        {
            Text = $"{L.T("about.created_by")} · {L.T("about.rights")}",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10,
            Foreground = PopoverUi.TextMuted,
            TextWrapping = TextWrapping.Wrap
        });
        topRow.Children.Add(metaStack);
        cardStack.Children.Add(topRow);

        var bottomRow = new DockPanel();
        var badgeFg = report.IsOfficialBuild ? PopoverUi.GreenAccent : PopoverUi.Danger;
        var badgeBg = report.IsOfficialBuild
            ? new SolidColorBrush(Color.FromArgb(36, 0x3D, 0xDC, 0x84))
            : PopoverUi.DangerSoft;

        var badge = new Border
        {
            Background = badgeBg,
            BorderBrush = badgeFg,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = report.IsOfficialBuild ? L.T("about.verified") : L.T("about.modified"),
                FontFamily = PopoverUi.FluentFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = badgeFg
            }
        };
        DockPanel.SetDock(badge, Dock.Right);
        bottomRow.Children.Add(badge);

        var linkBtn = new Button
        {
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = report.RepositoryUrl,
            Content = new TextBlock
            {
                Text = "github.com/Milyka/KRLZPen",
                FontFamily = PopoverUi.FluentFont,
                FontSize = 10.5,
                Foreground = PopoverUi.Accent,
                TextDecorations = TextDecorations.Underline
            },
            Template = PopoverUi.BuildRoundedButtonTemplate(4)
        };
        linkBtn.Click += (_, _) => AuthorSignatureWindow.OpenExternalUrl(report.RepositoryUrl);
        bottomRow.Children.Add(linkBtn);

        cardStack.Children.Add(bottomRow);
        return PopoverUi.MakeSectionCard(cardStack, new Thickness(0, 2, 0, 2), new Thickness(9, 7, 9, 7));
    }

    public static UIElement BuildClearPopover(
        AppState state,
        LayerManager layerManager,
        Action onClosePopover,
        Action onRefreshSelf)
    {
        var root = new StackPanel { Width = 236 };
        root.Children.Add(PopoverUi.MakeSectionLabel(L.T("clear.title")));

        var activeLayer = layerManager.ActiveLayer;
        int totalItems = layerManager.Layers.Sum(l => l.Items.Count);

        var trashIcon = IconFactory.MakeStrokePath("M3.5,5 L14.5,5 M6.5,5 L7,3 L11,3 L11.5,5 M5,5 L5.8,15 L12.2,15 L13,5", ShapeIconMono, 14, 1.45);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.F("clear.active_layer", activeLayer.Name),
            trashIcon,
            () =>
            {
                layerManager.ClearActiveLayer();
                onClosePopover();
            },
            trailingText: $"{activeLayer.Items.Count}"));

        var clearAllIcon = IconFactory.MakeStrokePath("M3,4.5 L15,4.5 M3,9 L15,9 M3,13.5 L15,13.5", PopoverUi.Danger, 14, 1.5);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("clear.all_layers"),
            clearAllIcon,
            () =>
            {
                layerManager.ClearAllLayers();
                onClosePopover();
            },
            trailingText: $"{totalItems}"));

        root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 5, 0, 5)));

        var stepIcon = IconFactory.MakeStepBadgeIcon("1", ShapeIconMono, 14);
        root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("clear.reset_step"),
            stepIcon,
            () =>
            {
                layerManager.ResetStepCounter(1);
                onRefreshSelf();
            },
            trailingText: $"#{state.NextStepNumber}"));

        return root;
    }
}
