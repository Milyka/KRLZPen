using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using KRLZPen.Core.Models;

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
    public bool SmoothAnimationsEnabled { get; set; } = true;
    public ArrowheadStyle ArrowheadStyle { get; set; } = ArrowheadStyle.OpenChevron;
    public bool IsToolbarVertical { get; set; } = true;
    public double? ToolbarLeft { get; set; }
    public double? ToolbarTop { get; set; }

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
/// Persists user preferences as clean JSON at %LocalAppData%\KRLZPen\settings.json.
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KRLZPen",
        "settings.json");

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
                    loaded.HoldToSnapSeconds = Math.Clamp(loaded.HoldToSnapSeconds, 0.5f, 4.0f);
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
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(path, json);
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
        state.HoldToSnapSeconds = s.HoldToSnapSeconds;
        state.IsLightTheme = s.IsLightTheme;
        state.UseSystemAccentColor = s.UseSystemAccentColor;
        state.IsObsStealthEnabled = s.IsObsStealthEnabled;
        state.IsWindowPinEnabled = s.IsWindowPinEnabled;
        state.SmoothAnimationsEnabled = s.SmoothAnimationsEnabled;
        state.ArrowheadStyle = s.ArrowheadStyle;
        state.IsToolbarVertical = s.IsToolbarVertical;

        state.StandardPencilProfile.Size = Math.Clamp(s.StandardPencilSize, 1f, 60f);
        state.StandardPencilProfile.Opacity = Math.Clamp(s.StandardPencilOpacity, 0.1f, 1f);
        state.StandardPencilProfile.Smoothing = Math.Clamp(s.StandardPencilSmoothing, 0f, 1f);
        state.StandardPencilPixelSnap = s.StandardPencilPixelSnap;
        state.SketchPencilProfile.Size = Math.Clamp(s.SketchPencilSize, 1f, 60f);
        state.SketchPencilProfile.Opacity = Math.Clamp(s.SketchPencilOpacity, 0.1f, 1f);
        state.SketchPencilProfile.Smoothing = Math.Clamp(s.SketchPencilSmoothing, 0f, 1f);
        state.SketchLeadHardness = s.SketchLeadHardness;
        state.SketchGrainIntensity = s.SketchGrainIntensity;
        state.RibbonPencilProfile.Size = Math.Clamp(s.RibbonPencilSize, 1f, 60f);
        state.RibbonPencilProfile.Opacity = Math.Clamp(s.RibbonPencilOpacity, 0.1f, 1f);
        state.RibbonPencilProfile.Smoothing = Math.Clamp(s.RibbonPencilSmoothing, 0f, 1f);
        state.RibbonTaperStrength = s.RibbonTaperStrength;
        state.RibbonVelocitySensitivity = s.RibbonVelocitySensitivity;
        state.PaintBrushProfile.Size = Math.Clamp(s.PaintBrushSize, 1f, 60f);
        state.PaintBrushProfile.Opacity = Math.Clamp(s.PaintBrushOpacity, 0.1f, 1f);
        state.PaintBrushProfile.Smoothing = Math.Clamp(s.PaintBrushSmoothing, 0f, 1f);
        state.LastPencilKind = s.LastPencilKind;
        state.LastPaintBrushKind = s.LastPaintBrushKind;
        state.ActiveBrush = s.LastPencilKind;
        state.BrushNibAngleDegrees = s.BrushNibAngleDegrees;
        state.BrushSoftness = s.BrushSoftness;
        state.BrushTexture = s.BrushTexture;
        state.PaintBrushFlow = s.PaintBrushFlow;

        state.CounterFormat = s.CounterFormat;
        state.CounterAutoIncrement = s.CounterAutoIncrement;
        state.CounterContainerShape = s.CounterContainerShape;
        state.StampVisualStyle = s.StampVisualStyle;
        state.CustomStampText = s.CustomStampText;
        state.StampDefaultTiltDegrees = s.StampDefaultTiltDegrees;
        state.StampScale = s.StampScale;
        state.ActiveVectorMark = s.ActiveVectorMark;
        state.MarkFrameStyle = s.MarkFrameStyle;
        state.MarkScale = s.MarkScale;
        state.RedactMode = s.RedactMode;
        state.RedactShape = s.RedactShape;
        state.RedactStrength = s.RedactStrength;
        state.RedactCornerRadius = s.RedactCornerRadius;
        state.RedactShowBorder = s.RedactShowBorder;
        state.RedactSolidOverlay = s.RedactSolidOverlay;
        state.RedactLiveCapture = s.RedactLiveCapture;
        state.RedactFreehandEffect = s.RedactFreehandEffect;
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
            SmoothAnimationsEnabled = state.SmoothAnimationsEnabled,
            ArrowheadStyle = state.ArrowheadStyle,
            IsToolbarVertical = state.IsToolbarVertical,
            ToolbarLeft = toolbarLeft,
            ToolbarTop = toolbarTop,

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
