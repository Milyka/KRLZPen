using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Rendering;
using SkiaSharp;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Focused Paint Brush Options popover (Right-click Paint Brush dock icon):
/// - Top ~52px real-time SkiaSharp wavy stroke preview strip
/// - 7 artistic Paint Brushes with crisp wavy stroke previews
/// - ONLY the 2-3 dynamic parameters relevant to the selected brush (no Size/Opacity/Hold-to-Snap clutter)
/// </summary>
public sealed class BrushPopoverView : StackPanel
{
    private readonly AppState _state;
    private readonly Image _livePreviewImg;

    public BrushPopoverView(
        AppState state,
        Action<BrushKind> onSelectBrush,
        Action onRefreshSelf,
        Action? onSettingChanged = null)
    {
        _state = state;
        Width = 278;

        BrushKind currentBrush = !state.ActiveBrush.IsPencil() ? state.ActiveBrush : state.LastPaintBrushKind;

        // 1. Live Real-Time Stroke Preview Strip (~52px)
        _livePreviewImg = new Image
        {
            Width = 252,
            Height = 46,
            Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RefreshLivePreview(currentBrush);

        var previewHeader = new DockPanel { Margin = new Thickness(2, 0, 2, 4) };
        var sizeBadge = new TextBlock
        {
            Text = $"{state.PaintBrushProfile.Size:0.#} px",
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
                    sizeBadge.Text = $"{_state.PaintBrushProfile.Size:0.#} px";
                    RefreshLivePreview(currentBrush);
                });
            }
        }
        Loaded += (_, _) =>
        {
            _state.PropertyChanged -= OnStatePropChanged;
            _state.PropertyChanged += OnStatePropChanged;
        };
        Unloaded += (_, _) => _state.PropertyChanged -= OnStatePropChanged;

        // 2. Vertical list of the 7 Artistic Paint Brushes
        Children.Add(PopoverUi.MakeSectionLabel(L.T("brushes.section.paint")));

        SKColor rowPreviewColor = PencilPopoverView.ResolveRowPreviewColor(state);
        BrushKind[] paintBrushes =
        [
            BrushKind.CalligraphyBrush,
            BrushKind.CalligraphyPen,
            BrushKind.Airbrush,
            BrushKind.OilBrush,
            BrushKind.Crayon,
            BrushKind.Marker,
            BrushKind.WatercolorBrush
        ];

        var brushList = new StackPanel();
        foreach (var brush in paintBrushes)
        {
            var captured = brush;
            bool active = state.ActiveTool == ToolType.Brush && state.ActiveBrush == captured;
            brushList.Children.Add(PencilPopoverView.BuildBrushRow(captured, active, rowPreviewColor, () =>
            {
                onSelectBrush(captured);
                onRefreshSelf();
            }));
        }
        Children.Add(new ScrollViewer
        {
            MaxHeight = 228,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = brushList
        });

        // 3. Dynamic 2-3 parameters strictly relevant to the selected Paint Brush
        var optsStack = new StackPanel();
        optsStack.Children.Add(PopoverUi.MakeSubLabel(L.F("brushes.options_suffix", L.BrushName(currentBrush)), new Thickness(0, 0, 0, 4)));

        if (currentBrush is BrushKind.CalligraphyBrush or BrushKind.CalligraphyPen)
        {
            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.nib_angle"),
                0,
                90,
                state.BrushNibAngleDegrees,
                v => $"{(int)Math.Round(v)}°",
                v =>
                {
                    state.BrushNibAngleDegrees = (float)Math.Round(v);
                    RefreshLivePreview(currentBrush);
                },
                onDragCompleted: () => onSettingChanged?.Invoke()));
        }

        if (currentBrush is BrushKind.Airbrush or BrushKind.WatercolorBrush)
        {
            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.softness"),
                15,
                100,
                state.BrushSoftness * 100.0,
                v => $"{(int)Math.Round(v)}%",
                v =>
                {
                    state.BrushSoftness = (float)(v / 100.0);
                    RefreshLivePreview(currentBrush);
                },
                onDragCompleted: () => onSettingChanged?.Invoke()));
        }

        if (currentBrush is BrushKind.OilBrush or BrushKind.Crayon)
        {
            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.texture"),
                15,
                100,
                state.BrushTexture * 100.0,
                v => $"{(int)Math.Round(v)}%",
                v =>
                {
                    state.BrushTexture = (float)(v / 100.0);
                    RefreshLivePreview(currentBrush);
                },
                onDragCompleted: () => onSettingChanged?.Invoke()));
        }

        if (currentBrush is BrushKind.Airbrush or BrushKind.OilBrush or BrushKind.Marker or BrushKind.WatercolorBrush)
        {
            optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("brushes.flow"),
                15,
                100,
                state.PaintBrushFlow * 100.0,
                v => $"{(int)Math.Round(v)}%",
                v =>
                {
                    state.PaintBrushFlow = (float)(v / 100.0);
                    RefreshLivePreview(currentBrush);
                },
                onDragCompleted: () => onSettingChanged?.Invoke()));
        }

        optsStack.Children.Add(PopoverUi.CreateLabeledSlider(
            L.T("brushes.stabilizer"),
            0,
            100,
            state.PaintBrushProfile.Smoothing * 100.0,
            v => $"{(int)Math.Round(v)}%",
            v => state.PaintBrushProfile.Smoothing = (float)(v / 100.0),
            onDragCompleted: () => onSettingChanged?.Invoke()));

        Children.Add(PopoverUi.MakeSectionCard(optsStack, new Thickness(0, 6, 0, 0), new Thickness(9, 7, 9, 7)));
    }

    private void RefreshLivePreview(BrushKind brush)
    {
        using var skBmp = CanvasRenderer.RenderLiveStrokePreviewBitmap(_state, brush, 252, 46);
        _livePreviewImg.Source = PencilPopoverView.ToBitmapSource(skBmp);
    }
}
