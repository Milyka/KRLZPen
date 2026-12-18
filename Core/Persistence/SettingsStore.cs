using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Core.Persistence;

public sealed class UserSettingsData
{
    public string Language { get; set; } = "en";
    public bool HoldToSnapEnabled { get; set; } = true;
    public float HoldToSnapSeconds { get; set; } = 1.5f;
    public bool IsLightTheme { get; set; }
    public bool UseSystemAccentColor { get; set; }
    public bool IsObsStealthEnabled { get; set; }
    public bool IsWindowPinEnabled { get; set; }
    public bool IsGamingSafeModeEnabled { get; set; }
    public bool IsCompactDockEnabled { get; set; }
    public bool SmoothAnimationsEnabled { get; set; } = true;
    public ArrowheadStyle ArrowheadStyle { get; set; } = ArrowheadStyle.OpenChevron;
    public bool IsToolbarVertical { get; set; } = true;
    public double? ToolbarLeft { get; set; }
    public double? ToolbarTop { get; set; }
    public Dictionary<string, string>? CustomKeyBindings { get; set; }

    // Colors, Shapes & Last Sub-Tools
    public string PrimaryColorHex { get; set; } = "#FF3B5C";
    public string SecondaryColorHex { get; set; } = "#00D8FF";
    public bool IsNoFill { get; set; } = true;
    public ShapeOutlineStyle ShapeOutlineStyle { get; set; } = ShapeOutlineStyle.Solid;
    public ShapeFillStyle ShapeFillStyle { get; set; } = ShapeFillStyle.NoFill;
    public ToolType LastShapeTool { get; set; } = ToolType.Arrow;
    public ToolType LastEraserTool { get; set; } = ToolType.ObjectEraser;
    public ToolType LastMarkTool { get; set; } = ToolType.Stamp;
    public string? SelectedCustomStampId { get; set; }

    // Typography defaults
    public TextStylePreset TextPreset { get; set; } = TextStylePreset.DarkGlassPill;
    public string TextFontFamily { get; set; } = "Segoe UI";
    public float TextFontSize { get; set; } = 22f;
    public bool TextBold { get; set; } = true;
    public bool TextItalic { get; set; }
    public bool TextOutlineEnabled { get; set; }
    public bool TextDropShadow { get; set; } = true;

    // Independent Pencil & Paint Brush profiles
    public BrushKind LastPencilKind { get; set; } = BrushKind.StandardPencil;
    public BrushKind LastPaintBrushKind { get; set; } = BrushKind.CalligraphyBrush;
    public float StandardPencilSize { get; set; } = 2.0f;
    public float StandardPencilOpacity { get; set; } = 1.0f;
    public float StandardPencilSmoothing { get; set; } = 0.35f;
    public bool StandardPencilPixelSnap { get; set; } = true;
    public float SketchPencilSize { get; set; } = 2.5f;
    public float SketchPencilOpacity { get; set; } = 0.92f;
    public float SketchPencilSmoothing { get; set; } = 0.30f;
    public PencilLeadHardness SketchLeadHardness { get; set; } = PencilLeadHardness.HB;
    public float SketchGrainIntensity { get; set; } = 0.55f;
    public float RibbonPencilSize { get; set; } = 4.0f;
    public float RibbonPencilOpacity { get; set; } = 1.0f;
    public float RibbonPencilSmoothing { get; set; } = 0.55f;
    public float RibbonTaperStrength { get; set; } = 0.65f;
    public float RibbonVelocitySensitivity { get; set; } = 0.55f;
    public float PaintBrushSize { get; set; } = 12.0f;
    public float PaintBrushOpacity { get; set; } = 0.90f;
    public float PaintBrushSmoothing { get; set; } = 0.55f;
    public float BrushNibAngleDegrees { get; set; } = 45f;
    public float BrushSoftness { get; set; } = 0.65f;
    public float BrushTexture { get; set; } = 0.65f;
    public float PaintBrushFlow { get; set; } = 0.80f;
    public float ShapeSize { get; set; } = 3.0f;
    public float ShapeOpacity { get; set; } = 1.0f;
    public float AreaEraserSize { get; set; } = 28.0f;

    // Marks, Stamps & Redact defaults
    public CounterFormat CounterFormat { get; set; } = CounterFormat.Numbers;
    public bool CounterAutoIncrement { get; set; } = true;
    public CounterContainerShape CounterContainerShape { get; set; } = CounterContainerShape.Circle;
    public StampVisualStyle StampVisualStyle { get; set; } = StampVisualStyle.SolidBadge;
    public string CustomStampText { get; set; } = "NOTE";
    public float StampDefaultTiltDegrees { get; set; }
    public float StampScale { get; set; } = 1.0f;
    public VectorMarkKind ActiveVectorMark { get; set; } = VectorMarkKind.Checkmark;
    public MarkFrameStyle MarkFrameStyle { get; set; } = MarkFrameStyle.SolidCircle;
    public float MarkScale { get; set; } = 1.0f;
    public RedactMode RedactMode { get; set; } = RedactMode.Pixelate;
    public RedactShapeKind RedactShape { get; set; } = RedactShapeKind.RoundedRectangle;
    public float RedactStrength { get; set; } = 14f;
    public float RedactCornerRadius { get; set; } = 8f;
    public bool RedactShowBorder { get; set; } = true;
    public RedactSolidOverlay RedactSolidOverlay { get; set; } = RedactSolidOverlay.None;
    public bool RedactLiveCapture { get; set; }
    public RedactFreehandEffect RedactFreehandEffect { get; set; } = RedactFreehandEffect.Pixelate;
}

/// <summary>
/// Persists user preferences atomically as clean JSON at %LocalAppData%\KRLZPen\settings.json
/// with finite-value guards, Enum.IsDefined validation, and serialized atomic file writes.
/// </summary>
public static class SettingsStore
{
    private static readonly object SaveLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };

    public static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KRLZPen",
        "settings.json");

    private static float SafeClamp(float val, float min, float max, float fallback) =>
        float.IsFinite(val) ? Math.Clamp(val, min, max) : fallback;

    private static TEnum SafeEnum<TEnum>(TEnum val, TEnum fallback) where TEnum : struct, Enum =>
        Enum.IsDefined(val) ? val : fallback;

    public static UserSettingsData Load(string? customPath = null)
    {
        string path = customPath ?? SettingsFilePath;
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<UserSettingsData>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Language = string.Equals(loaded.Language, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
                    loaded.HoldToSnapSeconds = SafeClamp(loaded.HoldToSnapSeconds, 0.5f, 4.0f, 1.5f);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back cleanly to defaults if file is missing or unreadable
        }

        return new UserSettingsData();
    }

    public static void Save(UserSettingsData settings, string? customPath = null)
    {
        string path = customPath ?? SettingsFilePath;
        try
        {
            lock (SaveLock)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(settings, JsonOptions);
                string tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, path, overwrite: true);
            }
        }
        catch
        {
            // Never crash the app on transient disk write failure
        }
    }

    public static void ApplyToState(UserSettingsData s, AppState state)
    {
        state.LanguageCode = s.Language;
        state.HoldToSnapEnabled = s.HoldToSnapEnabled;
        state.HoldToSnapSeconds = SafeClamp(s.HoldToSnapSeconds, 0.5f, 4.0f, 1.5f);
        state.IsLightTheme = s.IsLightTheme;
        state.UseSystemAccentColor = s.UseSystemAccentColor;
        state.IsObsStealthEnabled = s.IsObsStealthEnabled;
        state.IsWindowPinEnabled = s.IsWindowPinEnabled;
        state.IsGamingSafeModeEnabled = s.IsGamingSafeModeEnabled;
        state.IsCompactDockEnabled = s.IsCompactDockEnabled;
        state.SmoothAnimationsEnabled = s.SmoothAnimationsEnabled;
        state.ArrowheadStyle = SafeEnum(s.ArrowheadStyle, ArrowheadStyle.OpenChevron);
        state.IsToolbarVertical = s.IsToolbarVertical;
        state.KeyBindings.ImportFromMap(s.CustomKeyBindings, notify: false);

        SKColor prim = ColorPaletteData.TryParseHex(s.PrimaryColorHex, out var pCol) ? pCol : ColorPaletteData.DefaultColor.Color;
        SKColor sec = ColorPaletteData.TryParseHex(s.SecondaryColorHex, out var sCol) ? sCol : new SKColor(0x00, 0xD8, 0xFF);
        state.ShapeOutlineStyle = SafeEnum(s.ShapeOutlineStyle, ShapeOutlineStyle.Solid);
        state.ShapeFillStyle = SafeEnum(s.ShapeFillStyle, ShapeFillStyle.NoFill);
        state.SetColorsWithoutRecentPush(prim, sec, s.IsNoFill);

        state.LastShapeTool = SafeEnum(s.LastShapeTool, ToolType.Arrow);
        state.LastEraserTool = SafeEnum(s.LastEraserTool, ToolType.ObjectEraser);
        state.LastMarkTool = SafeEnum(s.LastMarkTool, ToolType.Stamp);
        state.SelectedCustomStampId = s.SelectedCustomStampId;
        if (state.LastShapeTool == ToolType.CustomStamp && CustomStampStore.GetById(state.SelectedCustomStampId) is null)
        {
            var firstStamp = CustomStampStore.GetAll().FirstOrDefault();
            if (firstStamp is not null)
                state.SelectedCustomStampId = firstStamp.Id;
            else
                state.LastShapeTool = ToolType.Arrow;
        }

        state.ApplyTextPreset(SafeEnum(s.TextPreset, TextStylePreset.DarkGlassPill));
        if (!string.IsNullOrWhiteSpace(s.TextFontFamily))
            state.TextFontFamily = s.TextFontFamily;
        state.TextFontSize = SafeClamp(s.TextFontSize, 8f, 160f, 22f);
        state.TextBold = s.TextBold;
        state.TextItalic = s.TextItalic;
        state.TextOutlineEnabled = s.TextOutlineEnabled;
        state.TextDropShadow = s.TextDropShadow;

        state.StandardPencilProfile.Size = SafeClamp(s.StandardPencilSize, 1f, 60f, 2.0f);
        state.StandardPencilProfile.Opacity = SafeClamp(s.StandardPencilOpacity, 0.1f, 1f, 1.0f);
        state.StandardPencilProfile.Smoothing = SafeClamp(s.StandardPencilSmoothing, 0f, 1f, 0.35f);
        state.StandardPencilPixelSnap = s.StandardPencilPixelSnap;
        state.SketchPencilProfile.Size = SafeClamp(s.SketchPencilSize, 1f, 60f, 2.5f);
        state.SketchPencilProfile.Opacity = SafeClamp(s.SketchPencilOpacity, 0.1f, 1f, 0.92f);
        state.SketchPencilProfile.Smoothing = SafeClamp(s.SketchPencilSmoothing, 0f, 1f, 0.30f);
        state.SketchLeadHardness = SafeEnum(s.SketchLeadHardness, PencilLeadHardness.HB);
        state.SketchGrainIntensity = SafeClamp(s.SketchGrainIntensity, 0.1f, 1f, 0.55f);
        state.RibbonPencilProfile.Size = SafeClamp(s.RibbonPencilSize, 1f, 60f, 4.0f);
        state.RibbonPencilProfile.Opacity = SafeClamp(s.RibbonPencilOpacity, 0.1f, 1f, 1.0f);
        state.RibbonPencilProfile.Smoothing = SafeClamp(s.RibbonPencilSmoothing, 0f, 1f, 0.55f);
        state.RibbonTaperStrength = SafeClamp(s.RibbonTaperStrength, 0f, 1f, 0.65f);
        state.RibbonVelocitySensitivity = SafeClamp(s.RibbonVelocitySensitivity, 0.1f, 1f, 0.55f);
        state.PaintBrushProfile.Size = SafeClamp(s.PaintBrushSize, 1f, 60f, 12.0f);
        state.PaintBrushProfile.Opacity = SafeClamp(s.PaintBrushOpacity, 0.1f, 1f, 0.90f);
        state.PaintBrushProfile.Smoothing = SafeClamp(s.PaintBrushSmoothing, 0f, 1f, 0.55f);

        var loadedPencil = SafeEnum(s.LastPencilKind, BrushKind.StandardPencil);
        state.LastPencilKind = loadedPencil.IsPencil() ? loadedPencil : BrushKind.StandardPencil;
        var loadedBrush = SafeEnum(s.LastPaintBrushKind, BrushKind.CalligraphyBrush);
        state.LastPaintBrushKind = !loadedBrush.IsPencil() ? loadedBrush : BrushKind.CalligraphyBrush;
        state.ActiveBrush = state.LastPencilKind;

        state.BrushNibAngleDegrees = SafeClamp(s.BrushNibAngleDegrees, 0f, 90f, 45f);
        state.BrushSoftness = SafeClamp(s.BrushSoftness, 0.1f, 1f, 0.65f);
        state.BrushTexture = SafeClamp(s.BrushTexture, 0.1f, 1f, 0.65f);
        state.PaintBrushFlow = SafeClamp(s.PaintBrushFlow, 0.15f, 1f, 0.80f);
        state.ShapeProfile.Size = SafeClamp(s.ShapeSize, 1f, 60f, 3.0f);
        state.ShapeProfile.Opacity = SafeClamp(s.ShapeOpacity, 0.1f, 1f, 1.0f);
        state.AreaEraserProfile.Size = SafeClamp(s.AreaEraserSize, 6f, 120f, 28.0f);

        state.CounterFormat = SafeEnum(s.CounterFormat, CounterFormat.Numbers);
        state.CounterAutoIncrement = s.CounterAutoIncrement;
        state.CounterContainerShape = SafeEnum(s.CounterContainerShape, CounterContainerShape.Circle);
        state.StampVisualStyle = SafeEnum(s.StampVisualStyle, StampVisualStyle.SolidBadge);
        state.CustomStampText = s.CustomStampText ?? "NOTE";
        state.StampDefaultTiltDegrees = SafeClamp(s.StampDefaultTiltDegrees, -45f, 45f, 0f);
        state.StampScale = SafeClamp(s.StampScale, 0.6f, 2.2f, 1.0f);
        state.ActiveVectorMark = SafeEnum(s.ActiveVectorMark, VectorMarkKind.Checkmark);
        state.MarkFrameStyle = SafeEnum(s.MarkFrameStyle, MarkFrameStyle.SolidCircle);
        state.MarkScale = SafeClamp(s.MarkScale, 0.6f, 2.2f, 1.0f);
        state.RedactMode = SafeEnum(s.RedactMode, RedactMode.Pixelate);
        state.RedactShape = SafeEnum(s.RedactShape, RedactShapeKind.RoundedRectangle);
        state.RedactStrength = SafeClamp(s.RedactStrength, 4f, 40f, 14f);
        state.RedactCornerRadius = SafeClamp(s.RedactCornerRadius, 0f, 32f, 8f);
        state.RedactShowBorder = s.RedactShowBorder;
        state.RedactSolidOverlay = SafeEnum(s.RedactSolidOverlay, RedactSolidOverlay.None);
        state.RedactLiveCapture = s.RedactLiveCapture;
        state.RedactFreehandEffect = SafeEnum(s.RedactFreehandEffect, RedactFreehandEffect.Pixelate);

        // Gaming Safe Mode always boots into pass-through so games/desktop never start locked
        if (state.IsGamingSafeModeEnabled)
            state.IsDrawMode = false;
    }

    public static UserSettingsData CaptureFromState(AppState state, double? toolbarLeft = null, double? toolbarTop = null) =>
        new()
        {
            Language = state.LanguageCode,
            HoldToSnapEnabled = state.HoldToSnapEnabled,
            HoldToSnapSeconds = state.HoldToSnapSeconds,
            IsLightTheme = state.IsLightTheme,
            UseSystemAccentColor = state.UseSystemAccentColor,
            IsObsStealthEnabled = state.IsObsStealthEnabled,
            IsWindowPinEnabled = state.IsWindowPinEnabled,
            IsGamingSafeModeEnabled = state.IsGamingSafeModeEnabled,
            IsCompactDockEnabled = state.IsCompactDockEnabled,
            SmoothAnimationsEnabled = state.SmoothAnimationsEnabled,
            ArrowheadStyle = state.ArrowheadStyle,
            IsToolbarVertical = state.IsToolbarVertical,
            ToolbarLeft = toolbarLeft,
            ToolbarTop = toolbarTop,
            CustomKeyBindings = state.KeyBindings.ExportToMap(),

            PrimaryColorHex = ColorPaletteData.ToHex(state.PrimaryColor),
            SecondaryColorHex = ColorPaletteData.ToHex(state.SecondaryColor),
            IsNoFill = state.IsNoFill,
            ShapeOutlineStyle = state.ShapeOutlineStyle,
            ShapeFillStyle = state.ShapeFillStyle,
            LastShapeTool = state.LastShapeTool,
            LastEraserTool = state.LastEraserTool,
            LastMarkTool = state.LastMarkTool,
            SelectedCustomStampId = state.SelectedCustomStampId,

            TextPreset = state.TextPreset,
            TextFontFamily = state.TextFontFamily,
            TextFontSize = state.TextFontSize,
            TextBold = state.TextBold,
            TextItalic = state.TextItalic,
            TextOutlineEnabled = state.TextOutlineEnabled,
            TextDropShadow = state.TextDropShadow,

            LastPencilKind = state.LastPencilKind,
            LastPaintBrushKind = state.LastPaintBrushKind,
            StandardPencilSize = state.StandardPencilProfile.Size,
            StandardPencilOpacity = state.StandardPencilProfile.Opacity,
            StandardPencilSmoothing = state.StandardPencilProfile.Smoothing,
            StandardPencilPixelSnap = state.StandardPencilPixelSnap,
            SketchPencilSize = state.SketchPencilProfile.Size,
            SketchPencilOpacity = state.SketchPencilProfile.Opacity,
            SketchPencilSmoothing = state.SketchPencilProfile.Smoothing,
            SketchLeadHardness = state.SketchLeadHardness,
            SketchGrainIntensity = state.SketchGrainIntensity,
            RibbonPencilSize = state.RibbonPencilProfile.Size,
            RibbonPencilOpacity = state.RibbonPencilProfile.Opacity,
            RibbonPencilSmoothing = state.RibbonPencilProfile.Smoothing,
            RibbonTaperStrength = state.RibbonTaperStrength,
            RibbonVelocitySensitivity = state.RibbonVelocitySensitivity,
            PaintBrushSize = state.PaintBrushProfile.Size,
            PaintBrushOpacity = state.PaintBrushProfile.Opacity,
            PaintBrushSmoothing = state.PaintBrushProfile.Smoothing,
            BrushNibAngleDegrees = state.BrushNibAngleDegrees,
            BrushSoftness = state.BrushSoftness,
            BrushTexture = state.BrushTexture,
            PaintBrushFlow = state.PaintBrushFlow,
            ShapeSize = state.ShapeProfile.Size,
            ShapeOpacity = state.ShapeProfile.Opacity,
            AreaEraserSize = state.AreaEraserProfile.Size,

            CounterFormat = state.CounterFormat,
            CounterAutoIncrement = state.CounterAutoIncrement,
            CounterContainerShape = state.CounterContainerShape,
            StampVisualStyle = state.StampVisualStyle,
            CustomStampText = state.CustomStampText,
            StampDefaultTiltDegrees = state.StampDefaultTiltDegrees,
            StampScale = state.StampScale,
            ActiveVectorMark = state.ActiveVectorMark,
            MarkFrameStyle = state.MarkFrameStyle,
            MarkScale = state.MarkScale,
            RedactMode = state.RedactMode,
            RedactShape = state.RedactShape,
            RedactStrength = state.RedactStrength,
            RedactCornerRadius = state.RedactCornerRadius,
            RedactShowBorder = state.RedactShowBorder,
            RedactSolidOverlay = state.RedactSolidOverlay,
            RedactLiveCapture = state.RedactLiveCapture,
            RedactFreehandEffect = state.RedactFreehandEffect
        };
}
