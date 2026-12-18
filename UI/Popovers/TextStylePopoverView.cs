using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Rendering;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Full Typography Studio Popover:
/// - Searchable full Windows system font library + pinned Quick Picks
/// - 12 One-Click Text Style Presets
/// - Size (8-160pt), B/I/U/S, Case (Normal/ALL CAPS/Title), Alignment (vector bar icons)
/// - Outline Stroke toggle + width, Drop Shadow toggle, Letter Spacing, Line Height, Background Opacity, Corner Radius
/// </summary>
public sealed class TextStylePopoverView : StackPanel
{
    private readonly AppState _state;
    private readonly Action _onStyleChanged;
    private readonly Action _onRefreshSelf;
    private readonly Action? _onBeginSliderDrag;
    private readonly Action? _onLiveSliderPreview;
    private readonly Action? _onCommitSliderDrag;
    private readonly StackPanel _fontListPanel;

    public TextStylePopoverView(
        AppState state,
        Action onStyleChanged,
        Action onRefreshSelf,
        Action? onBeginSliderDrag = null,
        Action? onLiveSliderPreview = null,
        Action? onCommitSliderDrag = null)
    {
        _state = state;
        _onStyleChanged = onStyleChanged;
        _onRefreshSelf = onRefreshSelf;
        _onBeginSliderDrag = onBeginSliderDrag;
        _onLiveSliderPreview = onLiveSliderPreview;
        _onCommitSliderDrag = onCommitSliderDrag;

        Width = 316;

        // Scrollable body so the rich Typography Studio stays compact inside any 1080p/laptop monitor
        var body = new StackPanel();

        // 1. 12 One-Click Text Style Presets
        body.Children.Add(PopoverUi.MakeSectionLabel(L.T("text.presets")));
        var presetGrid = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var preset in Enum.GetValues<TextStylePreset>())
        {
            var captured = preset;
            bool active = state.TextPreset == captured;
            var btn = PopoverUi.CreatePillToggle(L.TextPresetName(captured), active, () =>
            {
                state.ApplyTextPreset(captured);
                onStyleChanged();
                onRefreshSelf();
            }, minWidth: 94);
            btn.Height = 24;
            btn.FontSize = 10.5;
            btn.Margin = new Thickness(2);
            presetGrid.Children.Add(btn);
        }
        body.Children.Add(presetGrid);

        body.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 4, 0, 6)));

        // 2. Full Windows Font Library (Search box + Pinned Quick Picks + All Installed Fonts)
        body.Children.Add(PopoverUi.MakeSectionLabel(L.F("text.font_family", state.TextFontFamily)));

        var searchBox = new TextBox
        {
            Text = state.TextFontSearchQuery,
            Height = 27,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 5),
            ToolTip = L.T("text.font_search_tip")
        };
        body.Children.Add(searchBox);

        _fontListPanel = new StackPanel();
        PopulateFonts(state.TextFontSearchQuery);
        searchBox.TextChanged += (_, _) =>
        {
            state.TextFontSearchQuery = searchBox.Text;
            PopulateFonts(searchBox.Text);
        };

        double savedFontScroll = state.TextFontScrollOffset;
        var fontScroll = new ScrollViewer
        {
            MaxHeight = 114,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            Content = _fontListPanel
        };
        fontScroll.ScrollChanged += (_, e) =>
        {
            if (fontScroll.IsLoaded)
                state.TextFontScrollOffset = e.VerticalOffset;
        };
        fontScroll.Loaded += (_, _) =>
        {
            if (savedFontScroll > 0)
                fontScroll.ScrollToVerticalOffset(savedFontScroll);
        };
        body.Children.Add(PopoverUi.MakeSectionCard(fontScroll, new Thickness(0, 0, 0, 6), new Thickness(2, 2, 2, 2)));

        // 3. Size (8-160pt) + Quick Preset Dropdown
        var sizeRow = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
        var sizeLabel = new TextBlock
        {
            Text = L.T("text.size"),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = PopoverUi.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 8, 0)
        };
        DockPanel.SetDock(sizeLabel, Dock.Left);
        sizeRow.Children.Add(sizeLabel);

        var sizeControls = new StackPanel { Orientation = Orientation.Horizontal };
        sizeControls.Children.Add(PopoverUi.CreatePillToggle("-", false, () =>
        {
            state.TextFontSize = Math.Max(8f, state.TextFontSize - 2f);
            onStyleChanged();
            onRefreshSelf();
        }, L.T("text.size_dec"), minWidth: 28));

        sizeControls.Children.Add(new Border
        {
            Background = PopoverUi.SurfaceSubtle,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 0, 10, 0),
            Height = 26,
            Margin = new Thickness(2, 0, 2, 0),
            Child = new TextBlock
            {
                Text = $"{(int)MathF.Round(state.TextFontSize)} pt",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PopoverUi.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        sizeControls.Children.Add(PopoverUi.CreatePillToggle("+", false, () =>
        {
            state.TextFontSize = Math.Min(160f, state.TextFontSize + 2f);
            onStyleChanged();
            onRefreshSelf();
        }, L.T("text.size_inc"), minWidth: 28));

        var presetCombo = new ComboBox
        {
            Width = 68,
            Height = 26,
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 11.5,
            ToolTip = L.T("text.size_presets_tip")
        };
        foreach (float sz in AppState.FontSizePresets)
            presetCombo.Items.Add((int)sz);
        float exactPreset = AppState.FontSizePresets.FirstOrDefault(p => Math.Abs(p - state.TextFontSize) < 0.25f);
        if (exactPreset > 0f)
            presetCombo.SelectedItem = (int)exactPreset;
        presetCombo.SelectionChanged += (_, _) =>
        {
            if (presetCombo.SelectedItem is int chosen)
            {
                state.TextFontSize = chosen;
                onStyleChanged();
                onRefreshSelf();
            }
        };
        sizeControls.Children.Add(presetCombo);

        sizeRow.Children.Add(sizeControls);
        body.Children.Add(sizeRow);

        // 4. B / I / U / S + Case + Crisp Vector Alignment Bars
        var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };

        var btnB = PopoverUi.CreatePillToggle("B", state.TextBold, () => { state.TextBold = !state.TextBold; onStyleChanged(); onRefreshSelf(); }, L.T("text.bold"), 28);
        btnB.FontWeight = FontWeights.ExtraBold;
        styleRow.Children.Add(btnB);

        var btnI = PopoverUi.CreatePillToggle("I", state.TextItalic, () => { state.TextItalic = !state.TextItalic; onStyleChanged(); onRefreshSelf(); }, L.T("text.italic"), 28);
        btnI.FontStyle = FontStyles.Italic;
        styleRow.Children.Add(btnI);

        styleRow.Children.Add(PopoverUi.CreatePillToggle("U", state.TextUnderline, () => { state.TextUnderline = !state.TextUnderline; onStyleChanged(); onRefreshSelf(); }, L.T("text.underline"), 28));
        styleRow.Children.Add(PopoverUi.CreatePillToggle("S", state.TextStrikethrough, () => { state.TextStrikethrough = !state.TextStrikethrough; onStyleChanged(); onRefreshSelf(); }, L.T("text.strike"), 28));

        styleRow.Children.Add(new Border { Width = 1, Height = 18, Background = PopoverUi.BorderSubtle, Margin = new Thickness(5, 0, 5, 0) });

        string caseLabel = state.TextCase switch
        {
            TextCaseMode.AllCaps => "AA",
            TextCaseMode.TitleCase => "Tt",
            _ => "Aa"
        };
        styleRow.Children.Add(PopoverUi.CreatePillToggle(caseLabel, state.TextCase != TextCaseMode.Normal, () =>
        {
            state.TextCase = (TextCaseMode)(((int)state.TextCase + 1) % 3);
            onStyleChanged();
            onRefreshSelf();
        }, L.T("text.case_tip"), 32));

        styleRow.Children.Add(new Border { Width = 1, Height = 18, Background = PopoverUi.BorderSubtle, Margin = new Thickness(5, 0, 5, 0) });

        foreach (var align in Enum.GetValues<TextAlignMode>())
        {
            var captured = align;
            bool isAlign = state.TextAlign == captured;
            string alignTip = captured switch
            {
                TextAlignMode.Center => L.T("text.align_center"),
                TextAlignMode.Right => L.T("text.align_right"),
                _ => L.T("text.align_left")
            };
            var aBtn = new Button
            {
                Width = 28,
                Height = 26,
                Margin = new Thickness(1.5, 0, 1.5, 0),
                Cursor = Cursors.Hand,
                Focusable = false,
                ToolTip = alignTip,
                Background = isAlign ? PopoverUi.AccentSoft : PopoverUi.CardFill,
                BorderBrush = isAlign ? PopoverUi.Accent : PopoverUi.BorderSubtle,
                BorderThickness = new Thickness(1),
                Content = IconFactory.CreateAlignIcon(captured, isAlign ? PopoverUi.TextPrimary : PopoverUi.TextSecondary, 13),
                Template = PopoverUi.BuildRoundedButtonTemplate(6)
            };
            FluentDockProps.SetIsActiveTool(aBtn, isAlign);
            aBtn.Click += (_, _) => { state.TextAlign = captured; onStyleChanged(); onRefreshSelf(); };
            styleRow.Children.Add(aBtn);
        }
        body.Children.Add(styleRow);

        // 5. Text Outline & Drop Shadow Toggles
        var fxRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        fxRow.Children.Add(PopoverUi.CreatePillToggle(L.T("text.outline"), state.TextOutlineEnabled, () =>
        {
            state.TextOutlineEnabled = !state.TextOutlineEnabled;
            onStyleChanged();
            onRefreshSelf();
        }, L.T("text.outline_tip"), 92));
        fxRow.Children.Add(PopoverUi.CreatePillToggle(L.T("text.shadow"), state.TextDropShadow, () =>
        {
            state.TextDropShadow = !state.TextDropShadow;
            onStyleChanged();
            onRefreshSelf();
        }, L.T("text.shadow_tip"), 92));
        body.Children.Add(fxRow);

        if (state.TextOutlineEnabled)
        {
            body.Children.Add(PopoverUi.CreateLabeledSlider(
                L.T("text.outline_width"),
                0.5,
                10,
                state.TextOutlineWidth,
                v => $"{v:0.0} px",
                v => { state.TextOutlineWidth = (float)v; PreviewSliderChange(); },
                onDragStarted: () => _onBeginSliderDrag?.Invoke(),
                onDragCompleted: () => _onCommitSliderDrag?.Invoke()));
        }

        // 6. Typography & Box Polish Sliders
        body.Children.Add(PopoverUi.CreateLabeledSlider(
            L.T("text.letter_spacing"),
            0,
            12,
            state.TextLetterSpacing,
            v => $"{v:0.0} px",
            v => { state.TextLetterSpacing = (float)v; PreviewSliderChange(); },
            onDragStarted: () => _onBeginSliderDrag?.Invoke(),
            onDragCompleted: () => _onCommitSliderDrag?.Invoke()));

        body.Children.Add(PopoverUi.CreateLabeledSlider(
            L.T("text.line_height"),
            1.0,
            2.0,
            state.TextLineHeight,
            v => $"{v:0.00}x",
            v => { state.TextLineHeight = (float)v; PreviewSliderChange(); },
            onDragStarted: () => _onBeginSliderDrag?.Invoke(),
            onDragCompleted: () => _onCommitSliderDrag?.Invoke()));

        body.Children.Add(PopoverUi.CreateLabeledSlider(
            L.T("text.bg_opacity"),
            0,
            100,
            state.TextBackgroundOpacity * 100.0,
            v => $"{(int)Math.Round(v)}%",
            v => { state.TextBackgroundOpacity = (float)(v / 100.0); PreviewSliderChange(); },
            onDragStarted: () => _onBeginSliderDrag?.Invoke(),
            onDragCompleted: () => _onCommitSliderDrag?.Invoke()));

        body.Children.Add(PopoverUi.CreateLabeledSlider(
            L.T("text.corner_radius"),
            0,
            24,
            state.TextCornerRadius,
            v => $"{v:0} px",
            v => { state.TextCornerRadius = (float)v; PreviewSliderChange(); },
            onDragStarted: () => _onBeginSliderDrag?.Invoke(),
            onDragCompleted: () => _onCommitSliderDrag?.Invoke()));

        Children.Add(body);
    }

    private void PreviewSliderChange()
    {
        if (_onLiveSliderPreview is not null)
            _onLiveSliderPreview();
        else
            _onStyleChanged();
    }

    private void PopulateFonts(string query)
    {
        _fontListPanel.Children.Clear();
        string q = query.Trim();

        if (string.IsNullOrEmpty(q))
        {
            _fontListPanel.Children.Add(PopoverUi.MakeSectionLabel(L.T("text.quick_picks"), new Thickness(7, 4, 0, 2)));
            foreach (string quick in AppState.QuickPickFonts)
                _fontListPanel.Children.Add(CreateFontRow(quick));

            _fontListPanel.Children.Add(PopoverUi.MakeSectionLabel(L.T("text.all_fonts"), new Thickness(7, 6, 0, 2)));
        }

        int shown = 0;
        foreach (string sysFont in FontCache.InstalledSystemFonts)
        {
            if (!string.IsNullOrEmpty(q) && !sysFont.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;

            _fontListPanel.Children.Add(CreateFontRow(sysFont));
            shown++;
            if (shown >= 80 && string.IsNullOrEmpty(q))
                break; // Keeps initial scroll snappy while search queries all 100% of installed fonts
        }
    }

    private Button CreateFontRow(string familyName)
    {
        bool active = string.Equals(_state.TextFontFamily, familyName, StringComparison.OrdinalIgnoreCase);
        FontFamily sampleFont;
        try
        {
            sampleFont = new FontFamily(familyName);
        }
        catch
        {
            sampleFont = PopoverUi.FluentFont;
        }

        var btn = new Button
        {
            Height = 25,
            Padding = new Thickness(8, 0, 8, 0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = active ? PopoverUi.AccentSoft : Brushes.Transparent,
            BorderBrush = active ? PopoverUi.AccentBorder : Brushes.Transparent,
            BorderThickness = new Thickness(active ? 1 : 0),
            Content = new TextBlock
            {
                Text = familyName,
                FontFamily = sampleFont,
                FontSize = 12,
                Foreground = PopoverUi.TextPrimary,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            },
            Template = PopoverUi.BuildRoundedButtonTemplate(5)
        };
        FluentDockProps.SetIsActiveTool(btn, active);
        btn.Click += (_, _) =>
        {
            _state.TextFontFamily = familyName;
            _onStyleChanged();
            _onRefreshSelf();
        };
        return btn;
    }
}
