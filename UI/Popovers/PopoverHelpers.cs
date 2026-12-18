using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SkiaSharp;

namespace KRLZPen.UI.Popovers;

internal static class PopoverUi
{
    public static readonly FontFamily FluentFont = new("Segoe UI Variable Text, Segoe UI");

    private static readonly ConcurrentDictionary<double, ControlTemplate> CircleButtonTemplateCache = new();
    private static readonly ConcurrentDictionary<double, ControlTemplate> SwatchTemplateCache = new();
    private static readonly ConcurrentDictionary<double, ControlTemplate> RoundedButtonTemplateCache = new();

    public static SolidColorBrush MakeFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    // Pre-frozen fallback brushes so property getters allocate ZERO throwaway SolidColorBrushes
    private static readonly SolidColorBrush FallbackAccent = MakeFrozenBrush(Color.FromRgb(0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush FallbackAccentSoft = MakeFrozenBrush(Color.FromArgb(50, 0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush FallbackAccentBorder = MakeFrozenBrush(Color.FromArgb(170, 0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush FallbackCardFill = MakeFrozenBrush(Color.FromArgb(18, 255, 255, 255));
    private static readonly SolidColorBrush FallbackHover = MakeFrozenBrush(Color.FromArgb(20, 255, 255, 255));
    private static readonly SolidColorBrush FallbackPressed = MakeFrozenBrush(Color.FromArgb(12, 255, 255, 255));
    private static readonly SolidColorBrush FallbackActive = MakeFrozenBrush(Color.FromArgb(30, 255, 255, 255));
    private static readonly SolidColorBrush FallbackBorderSubtle = MakeFrozenBrush(Color.FromArgb(28, 255, 255, 255));
    private static readonly SolidColorBrush FallbackDivider = MakeFrozenBrush(Color.FromArgb(24, 255, 255, 255));
    private static readonly SolidColorBrush FallbackGreen = MakeFrozenBrush(Color.FromRgb(0x4C, 0xE0, 0x9B));
    private static readonly SolidColorBrush FallbackDanger = MakeFrozenBrush(Color.FromRgb(0xFF, 0x5F, 0x6D));
    private static readonly SolidColorBrush FallbackDangerSoft = MakeFrozenBrush(Color.FromArgb(50, 0xFF, 0x5F, 0x6D));
    private static readonly SolidColorBrush FallbackSwatchGap = MakeFrozenBrush(Color.FromRgb(0x1C, 0x1D, 0x21));
    private static readonly SolidColorBrush FallbackSwatchRing = MakeFrozenBrush(Color.FromArgb(80, 255, 255, 255));

    // Live theme-aware Fluent tokens (automatically adapt to Dark / Light Frosted Glass + System Accent)
    public static Brush TextPrimary => FluentThemeManager.GetBrush("FluentTextPrimary", Brushes.White);
    public static Brush TextSecondary => FluentThemeManager.GetBrush("FluentTextSecondary", Brushes.LightGray);
    public static Brush TextMuted => FluentThemeManager.GetBrush("FluentTextMuted", Brushes.Gray);
    public static Brush Accent => FluentThemeManager.GetBrush("FluentAccent", FallbackAccent);
    public static Brush AccentSoft => FluentThemeManager.GetBrush("FluentAccentSoft", FallbackAccentSoft);
    public static Brush AccentBorder => FluentThemeManager.GetBrush("FluentAccentBorder", FallbackAccentBorder);
    public static Brush CardFill => FluentThemeManager.GetBrush("FluentCardFill", FallbackCardFill);
    public static Brush SurfaceSubtle => FluentThemeManager.GetBrush("FluentCardFill", FallbackCardFill);
    public static Brush SurfaceHover => FluentThemeManager.GetBrush("FluentControlHover", FallbackHover);
    public static Brush SurfacePressed => FluentThemeManager.GetBrush("FluentControlPressed", FallbackPressed);
    public static Brush SurfaceActive => FluentThemeManager.GetBrush("FluentControlActive", FallbackActive);
    public static Brush BorderSubtle => FluentThemeManager.GetBrush("FluentSubtleBorder", FallbackBorderSubtle);
    public static Brush DividerBrush => FluentThemeManager.GetBrush("FluentDivider", FallbackDivider);
    public static Brush GreenAccent => FluentThemeManager.GetBrush("FluentGreen", FallbackGreen);
    public static Brush Danger => FluentThemeManager.GetBrush("FluentDanger", FallbackDanger);
    public static Brush DangerSoft => FluentThemeManager.GetBrush("FluentDangerSoft", FallbackDangerSoft);
    public static Brush SwatchGap => FluentThemeManager.GetBrush("FluentSwatchGap", FallbackSwatchGap);
    public static Brush SwatchRing => FluentThemeManager.GetBrush("FluentSwatchRing", FallbackSwatchRing);

    public static Color ToWpf(SKColor c) => Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);

    public static TextBlock MakeSectionLabel(string text, Thickness? margin = null) =>
        new()
        {
            Text = text,
            FontFamily = FluentFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            Margin = margin ?? new Thickness(2, 0, 0, 6)
        };

    public static TextBlock MakeSubLabel(string text, Thickness? margin = null) =>
        new()
        {
            Text = text,
            FontFamily = FluentFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = TextMuted,
            Margin = margin ?? new Thickness(2, 2, 0, 4)
        };

    public static Border MakeDivider(Thickness? margin = null) =>
        new()
        {
            Height = 1,
            Background = DividerBrush,
            Margin = margin ?? new Thickness(0, 8, 0, 8)
        };

    public static Border MakeSectionCard(UIElement child, Thickness? margin = null, Thickness? padding = null) =>
        new()
        {
            Background = CardFill,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = padding ?? new Thickness(10, 8, 10, 8),
            Margin = margin ?? new Thickness(0, 6, 0, 2),
            Child = child
        };

    public static Button CreateCircularToolButton(
        UIElement icon,
        string tooltip,
        bool isActive,
        Action onClick,
        double diameter = 36,
        Brush? activeFill = null,
        Brush? activeStroke = null)
    {
        var btn = new Button
        {
            Width = diameter,
            Height = diameter,
            Margin = new Thickness(3),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = tooltip,
            Background = isActive ? (activeFill ?? AccentSoft) : CardFill,
            BorderBrush = isActive ? (activeStroke ?? Accent) : BorderSubtle,
            BorderThickness = new Thickness(1),
            Foreground = isActive ? TextPrimary : TextSecondary,
            Content = icon,
            Template = BuildCircleButtonTemplate(diameter * 0.5)
        };

        FluentDockProps.SetIsActiveTool(btn, isActive);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    /// <summary>
    /// Circular color swatch with a clean double-ring active state (2px dark/light gap + 2px Fluent Accent outer ring)
    /// and smooth 1.08 hover scale animation.
    /// </summary>
    public static Button CreateCircularSwatchButton(
        SKColor color,
        string tooltip,
        bool isSelected,
        Action onClick,
        double diameter = 24)
    {
        var fill = MakeFrozenBrush(Color.FromRgb(color.Red, color.Green, color.Blue));

        var innerCircle = new Ellipse
        {
            Width = diameter - 8,
            Height = diameter - 8,
            Fill = fill,
            Stroke = SwatchRing,
            StrokeThickness = 0.75
        };

        var gapRing = new Border
        {
            Width = diameter - 4,
            Height = diameter - 4,
            CornerRadius = new CornerRadius((diameter - 4) * 0.5),
            Background = isSelected ? SwatchGap : Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = innerCircle
        };

        var btn = new Button
        {
            Width = diameter,
            Height = diameter,
            Margin = new Thickness(1.5),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = tooltip,
            Background = Brushes.Transparent,
            BorderBrush = isSelected ? Accent : Brushes.Transparent,
            BorderThickness = new Thickness(isSelected ? 2.0 : 1.5),
            Content = gapRing,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1.0, 1.0),
            Template = BuildSwatchTemplate(diameter * 0.5)
        };

        btn.MouseEnter += (_, _) => AnimateScale(btn, 1.08);
        btn.MouseLeave += (_, _) => AnimateScale(btn, 1.0);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static void AnimateScale(FrameworkElement el, double target)
    {
        if (el.RenderTransform is not ScaleTransform st)
            return;

        if (!PopoverAnimator.CanAnimateNow())
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleX = 1.0;
            st.ScaleY = 1.0;
            return;
        }

        var dur = new Duration(TimeSpan.FromMilliseconds(110));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(target, dur) { EasingFunction = ease });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(target, dur) { EasingFunction = ease });
    }

    public static Button CreatePillToggle(string text, bool isActive, Action onClick, string? tooltip = null, double minWidth = 0)
    {
        var btn = new Button
        {
            Content = text,
            MinWidth = minWidth,
            Height = 26,
            Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(2, 0, 2, 0),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = tooltip,
            FontFamily = FluentFont,
            FontSize = 11,
            FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
            Background = isActive ? AccentSoft : CardFill,
            BorderBrush = isActive ? AccentBorder : BorderSubtle,
            BorderThickness = new Thickness(1),
            Foreground = isActive ? TextPrimary : TextSecondary,
            Template = BuildRoundedButtonTemplate(7)
        };
        FluentDockProps.SetIsActiveTool(btn, isActive);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Button CreateActionRowButton(string label, UIElement? leadingIcon, Action onClick, bool isActive = false, string? trailingText = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (leadingIcon is not null)
        {
            var iconHolder = new Border { Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), Child = leadingIcon };
            Grid.SetColumn(iconHolder, 0);
            grid.Children.Add(iconHolder);
        }

        var tb = new TextBlock
        {
            Text = label,
            FontFamily = FluentFont,
            FontSize = 12,
            FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(tb, 1);
        grid.Children.Add(tb);

        if (!string.IsNullOrEmpty(trailingText))
        {
            var tr = new TextBlock
            {
                Text = trailingText,
                FontFamily = FluentFont,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = isActive ? Accent : TextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 126,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Typography.SetNumeralAlignment(tr, FontNumeralAlignment.Tabular);
            Grid.SetColumn(tr, 2);
            grid.Children.Add(tr);
        }

        var btn = new Button
        {
            Height = 31,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(0, 1.5, 0, 1.5),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = isActive ? SurfaceActive : Brushes.Transparent,
            BorderBrush = isActive ? AccentBorder : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Content = grid,
            Template = BuildRoundedButtonTemplate(7)
        };
        FluentDockProps.SetIsActiveTool(btn, isActive);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static StackPanel CreateLabeledSlider(
        string title,
        double min,
        double max,
        double value,
        Func<double, string> formatValue,
        Action<double> onValueChanged,
        Action? onDragStarted = null,
        Action? onDragCompleted = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 2) };

        TextBlock? valText = null;
        if (!string.IsNullOrWhiteSpace(title))
        {
            var header = new DockPanel { Margin = new Thickness(2, 0, 2, 2) };
            var lbl = new TextBlock
            {
                Text = title,
                FontFamily = FluentFont,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = TextSecondary
            };
            valText = new TextBlock
            {
                Text = formatValue(value),
                FontFamily = FluentFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Typography.SetNumeralAlignment(valText, FontNumeralAlignment.Tabular);
            DockPanel.SetDock(valText, Dock.Right);
            header.Children.Add(valText);
            header.Children.Add(lbl);
            panel.Children.Add(header);
        }

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Clamp(value, min, max),
            IsMoveToPointEnabled = true,
            Focusable = false,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center
        };

        bool isDragging = false;
        void FinishDrag()
        {
            if (!isDragging)
                return;
            isDragging = false;
            onDragCompleted?.Invoke();
        }

        slider.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!isDragging)
            {
                isDragging = true;
                onDragStarted?.Invoke();
            }
            slider.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (isDragging && Mouse.LeftButton == MouseButtonState.Released)
                    FinishDrag();
            });
        };
        slider.PreviewMouseLeftButtonUp += (_, _) => FinishDrag();
        slider.LostMouseCapture += (_, _) => FinishDrag();
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => FinishDrag()));
        slider.Unloaded += (_, _) => FinishDrag();
        slider.ValueChanged += (_, e) =>
        {
            if (valText is not null)
                valText.Text = formatValue(e.NewValue);
            onValueChanged(e.NewValue);
            if (isDragging && Mouse.Captured is null && Mouse.LeftButton == MouseButtonState.Released)
                FinishDrag();
        };
        panel.Children.Add(slider);

        return panel;
    }

    public static ControlTemplate BuildCircleButtonTemplate(double radius) =>
        CircleButtonTemplateCache.GetOrAdd(Math.Round(radius, 2), static r =>
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "Bd";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(r));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Button.Background))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(nameof(Button.BorderBrush))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding(nameof(Button.BorderThickness))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };

            var inactiveHover = new MultiTrigger();
            inactiveHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            inactiveHover.Conditions.Add(new Condition(FluentDockProps.IsActiveToolProperty, false));
            inactiveHover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("FluentControlHover"), "Bd"));
            inactiveHover.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("FluentAccentBorder"), "Bd"));
            template.Triggers.Add(inactiveHover);

            var activeHover = new MultiTrigger();
            activeHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            activeHover.Conditions.Add(new Condition(FluentDockProps.IsActiveToolProperty, true));
            activeHover.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("FluentAccent"), "Bd"));
            template.Triggers.Add(activeHover);

            var pressTrigger = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("FluentControlPressed"), "Bd"));
            template.Triggers.Add(pressTrigger);

            template.Seal();
            return template;
        });

    public static ControlTemplate BuildSwatchTemplate(double radius) =>
        SwatchTemplateCache.GetOrAdd(Math.Round(radius, 2), static r =>
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "Ring";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(r));
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(nameof(Button.BorderBrush))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding(nameof(Button.BorderThickness))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("FluentAccent"), "Ring"));
            template.Triggers.Add(hoverTrigger);

            template.Seal();
            return template;
        });

    public static ControlTemplate BuildRoundedButtonTemplate(double radius) =>
        RoundedButtonTemplateCache.GetOrAdd(Math.Round(radius, 2), static r =>
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "Bd";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(r));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Button.Background))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(nameof(Button.BorderBrush))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding(nameof(Button.BorderThickness))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding(nameof(Button.Padding))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty, new System.Windows.Data.Binding(nameof(Button.HorizontalContentAlignment))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var inactiveHover = new MultiTrigger();
            inactiveHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            inactiveHover.Conditions.Add(new Condition(FluentDockProps.IsActiveToolProperty, false));
            inactiveHover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("FluentControlHover"), "Bd"));
            template.Triggers.Add(inactiveHover);

            var activeHover = new MultiTrigger();
            activeHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            activeHover.Conditions.Add(new Condition(FluentDockProps.IsActiveToolProperty, true));
            activeHover.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("FluentAccent"), "Bd"));
            template.Triggers.Add(activeHover);

            var pressTrigger = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("FluentControlPressed"), "Bd"));
            template.Triggers.Add(pressTrigger);

            template.Seal();
            return template;
        });
}
