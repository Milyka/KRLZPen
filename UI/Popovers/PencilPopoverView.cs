using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Rendering;
using SkiaSharp;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Focused Pencil Options popover (Right-click Pencil dock icon):
/// - Top ~52px real-time SkiaSharp wavy stroke preview strip
/// - 3-pencil selector (Standard, Sketch/Graphite, Ribbon/Tapered)
/// - ONLY the dedicated parameters for the selected pencil (no Size/Opacity/Hold-to-Snap clutter)
/// </summary>
public sealed class PencilPopoverView : StackPanel
{
    private readonly AppState _state;
    private readonly Image _livePreviewImg;

    public PencilPopoverView(
        AppState state,
        Action<BrushKind> onSelectPencil,
        Action onRefreshSelf,
        Action? onSettingChanged = null)
    {
        _state = state;
        Width = 272;

        BrushKind currentPencil = state.ActiveBrush.IsPencil() ? state.ActiveBrush : state.LastPencilKind;

        // 1. Live Real-Time Stroke Preview Strip (~52px)
        _livePreviewImg = new Image
        {
            Width = 246,
            Height = 46,
            Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RefreshLivePreview(currentPencil);

        var previewHeader = new DockPanel { Margin = new Thickness(2, 0, 2, 4) };
        var sizeBadge = new TextBlock
        {
            Text = $"{state.GetProfileFor(ToolType.Brush, currentPencil).Size:0.#} px",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(sizeBadge, Dock.Right);
        previewHeader.Children.Add(sizeBadge);
        previewHeader.Children.Add(new TextBlock
        {
            Text = L.T("preview.live_stroke"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = PopoverUi.TextMuted,
            VerticalAlignment = VerticalAlignment.Center
        });
        Children.Add(previewHeader);

        var previewCard = PopoverUi.MakeSectionCard(_livePreviewImg, new Thickness(0, 0, 0, 8), new Thickness(4, 3, 4, 3));
        previewCard.Height = 52;
        Children.Add(previewCard);

        void OnStatePropChanged(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(AppState.StrokeWidth) or nameof(AppState.StrokeOpacity) or nameof(AppState.PrimaryColor))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    sizeBadge.Text = $"{_state.GetProfileFor(ToolType.Brush, currentPencil).Size:0.#} px";
                    RefreshLivePreview(currentPencil);
                });
            }
        }
        Loaded += (_, _) =>
        {
            _state.PropertyChanged -= OnStatePropChanged;
            _state.PropertyChanged += OnStatePropChanged;
        };
        Unloaded += (_, _) => _state.PropertyChanged -= OnStatePropChanged;

        // 2. Clean 3-Pencil Selector
        Children.Add(PopoverUi.MakeSectionLabel(L.T("brushes.section.pencils")));

        SKColor rowPreviewColor = ResolveRowPreviewColor(state);
        BrushKind[] pencils = [BrushKind.StandardPencil, BrushKind.SketchPencil, BrushKind.RibbonPencil];
        foreach (var pencil in pencils)
        {
            bool active = state.ActiveTool == ToolType.Brush && state.ActiveBrush == pencil;
            Children.Add(BuildBrushRow(pencil, active, rowPreviewColor, () =>
            {
                onSelectPencil(pencil);
                onRefreshSelf();
            }));
        }

        // 3. Dedicated Options Card (ONLY options relevant to selected pencil)
        var optsStack = new StackPanel();
        optsStack.Children.Add(PopoverUi.MakeSubLabel(L.F("brushes.options_suffix", L.BrushName(currentPencil)), new Thickness(0, 0, 0, 5)));

        if (currentPencil == BrushKind.StandardPencil)
        {
            var snapRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var snapToggle = PopoverUi.CreatePillToggle(
                state.StandardPencilPixelSnap ? L.T("common.on") : L.T("common.off"),
                state.StandardPencilPixelSnap,
                () =>
                {
                    state.StandardPencilPixelSnap = !state.StandardPencilPixelSnap;
                    RefreshLivePreview(currentPencil);
                    onSettingChanged?.Invoke();
                    onRefreshSelf();
                },
                L.T("brushes.pixel_snap_tip"),
                minWidth: 46);
            snapToggle.Height = 22;
            DockPanel.SetDock(snapToggle, Dock.Right);
            snapRow.Children.Add(snapToggle);
            snapRow.Children.Add(new TextBlock
            {
                Text = L.T("brushes.pixel_snap"),
                FontFamily = PopoverUi.FluentFont,
                FontSize = 11.5,
                Foreground = PopoverUi.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            });
            optsStack.Children.Add(snapRow);

            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.stabilizer"),
                0,
                100,
                state.StandardPencilProfile.Smoothing * 100.0,
                v => $"{(int)Math.Round(v)}%",
                v => state.StandardPencilProfile.Smoothing = (float)(v / 100.0),
                onDragCompleted: () => onSettingChanged?.Invoke()));
        }
        else if (currentPencil == BrushKind.SketchPencil)
        {
            var leadRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            leadRow.Children.Add(new TextBlock
            {
                Text = L.T("brushes.lead"),
                FontFamily = PopoverUi.FluentFont,
                FontSize = 11,
                Foreground = PopoverUi.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            foreach (var lead in Enum.GetValues<PencilLeadHardness>())
            {
                var captured = lead;
                var b = PopoverUi.CreatePillToggle(captured.GetLeadLabel(), state.SketchLeadHardness == captured, () =>
                {
                    state.SketchLeadHardness = captured;
                    RefreshLivePreview(currentPencil);
                    onSettingChanged?.Invoke();
                    onRefreshSelf();
                }, minWidth: 38);
                b.Height = 22;
                leadRow.Children.Add(b);
            }
            optsStack.Children.Add(leadRow);

            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.paper_grain"),
                10,
                100,
                state.SketchGrainIntensity * 100.0,
                v => $"{(int)Math.Round(v)}%",
                v =>
                {
                    state.SketchGrainIntensity = (float)(v / 100.0);
                    RefreshLivePreview(currentPencil);
                },
                onDragCompleted: () => onSettingChanged?.Invoke()));
        }
        else
        {
            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.taper"),
                0,
                100,
                state.RibbonTaperStrength * 100.0,
                v => $"{(int)Math.Round(v)}%",
                v =>
                {
                    state.RibbonTaperStrength = (float)(v / 100.0);
                    RefreshLivePreview(currentPencil);
                },
                onDragCompleted: () => onSettingChanged?.Invoke()));

            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.velocity"),
                10,
                100,
                state.RibbonVelocitySensitivity * 100.0,
                v => $"{(int)Math.Round(v)}%",
                v =>
                {
                    state.RibbonVelocitySensitivity = (float)(v / 100.0);
                    RefreshLivePreview(currentPencil);
                },
                onDragCompleted: () => onSettingChanged?.Invoke()));
        }

        Children.Add(PopoverUi.MakeSectionCard(optsStack, new Thickness(0, 6, 0, 0), new Thickness(9, 7, 9, 7)));
    }

    private void RefreshLivePreview(BrushKind brush)
    {
        using var skBmp = CanvasRenderer.RenderLiveStrokePreviewBitmap(_state, brush, 246, 46);
        _livePreviewImg.Source = ToBitmapSource(skBmp);
    }

    internal static SKColor ResolveRowPreviewColor(AppState state)
    {
        var c = state.PrimaryColor;
        float lum = (0.299f * c.Red + 0.587f * c.Green + 0.114f * c.Blue) / 255f;
        if (!state.IsLightTheme && lum < 0.16f)
            return new SKColor(0xE6, 0xEC, 0xF5);
        if (state.IsLightTheme && lum > 0.85f)
            return new SKColor(0x28, 0x2C, 0x34);
        return c;
    }

    internal static Button BuildBrushRow(BrushKind brush, bool active, SKColor previewColor, Action onClick)
    {
        var rowGrid = new Grid();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = L.BrushName(brush),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = PopoverUi.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(nameText, 0);
        rowGrid.Children.Add(nameText);

        using var skBmp = CanvasRenderer.RenderBrushPreviewBitmap(brush, previewColor, 88, 22);
        var previewImg = new Image
        {
            Source = ToBitmapSource(skBmp),
            Width = 88,
            Height = 22,
            Stretch = Stretch.None,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(previewImg, 1);
        rowGrid.Children.Add(previewImg);

        var btn = new Button
        {
            Height = 30,
            Padding = new Thickness(8, 2, 6, 2),
            Margin = new Thickness(0, 1.5, 0, 1.5),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = active ? PopoverUi.AccentSoft : Brushes.Transparent,
            BorderBrush = active ? PopoverUi.Accent : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Content = rowGrid,
            Template = PopoverUi.BuildRoundedButtonTemplate(8)
        };
        FluentDockProps.SetIsActiveTool(btn, active);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    internal static BitmapSource ToBitmapSource(SKBitmap skBmp)
    {
        var source = BitmapSource.Create(
            skBmp.Width, skBmp.Height, 96, 96,
            PixelFormats.Pbgra32, null,
            skBmp.GetPixels(), skBmp.RowBytes * skBmp.Height, skBmp.RowBytes);
        source.Freeze();
        return source;
    }
}
