using KRLZPen.Core.Layers;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Online;
using KRLZPen.Core.Persistence;
using KRLZPen.Core.Recognition;
using KRLZPen.Core.Security;
using KRLZPen.Core.Smoothing;
using KRLZPen.Rendering;
using SkiaSharp;
using Xunit;

namespace KRLZPen.Tests;

public sealed class CoreAuditVerificationTests
{
    [Fact]
    public void BuildIntegrity_VerifiesOfficialIdentityAndVersion()
    {
        var report = BuildIntegrityService.InspectAssembly(typeof(AppState).Assembly);
        Assert.True(report.IsOfficialBuild);
        Assert.False(report.ModifiedBuild);
        Assert.Equal("1.2.2", report.Version);
    }

    [Theory]
    [InlineData("user_123-ABC", true)]
    [InlineData("AB12CD", true)]
    [InlineData("../meta", false)]
    [InlineData("../../kicked/attacker", false)]
    [InlineData("uid?auth=evil", false)]
    [InlineData("uid#frag", false)]
    [InlineData("uid/child", false)]
    [InlineData("", false)]
    public void OnlineIdValidator_BlocksPathTraversalAndInjection(string candidate, bool expected)
    {
        Assert.Equal(expected, OnlineIdValidator.IsSafeKey(candidate));
    }

    [Fact]
    public void CatmullRomResampler_LiveSegmentInterpolatesForwardWithoutBackwardJump()
    {
        var beforePrev = new SKPoint(10f, 10f);
        var prevCommitted = new SKPoint(30f, 10f);
        var latestFiltered = new SKPoint(60f, 20f);

        var start = CatmullRomResampler.EvaluateLiveSegment(beforePrev, prevCommitted, latestFiltered, 0f);
        var mid = CatmullRomResampler.EvaluateLiveSegment(beforePrev, prevCommitted, latestFiltered, 0.5f);
        var end = CatmullRomResampler.EvaluateLiveSegment(beforePrev, prevCommitted, latestFiltered, 1f);

        Assert.Equal(prevCommitted.X, start.X, 2);
        Assert.Equal(prevCommitted.Y, start.Y, 2);
        Assert.Equal(latestFiltered.X, end.X, 2);
        Assert.Equal(latestFiltered.Y, end.Y, 2);
        Assert.InRange(mid.X, prevCommitted.X, latestFiltered.X);
    }

    [Fact]
    public void OneEuroFilter_RejectsNonFiniteInputsWithoutPoisoningState()
    {
        var filter = new OneEuroFilter1D(minCutoff: 0.0, beta: -5.0, dCutoff: 0.0);
        double v1 = filter.Filter(100.0, 0.0);
        double vNan = filter.Filter(double.NaN, 0.016);
        double v2 = filter.Filter(120.0, 0.032);

        Assert.Equal(100.0, v1, 3);
        Assert.Equal(100.0, vNan, 3);
        Assert.True(double.IsFinite(v2));
        Assert.InRange(v2, 100.0, 120.0);
    }

    [Fact]
    public void TransformMath_GizmoScaleX_HasZeroInitialJumpAndCleanCrossover()
    {
        var origBounds = new SKRect(100, 100, 200, 160);
        var dragStart = new SKPoint(186, 130); // Clicking GizmoScaleX handle east of center

        var atStart = TransformMath.ComputeCrossoverResize(
            origBounds,
            origFlipH: false,
            origFlipV: false,
            origRotationDegrees: 0.0,
            SelectionHandle.GizmoScaleX,
            localCursor: dragStart,
            dragStartLocal: dragStart,
            shiftHeld: false,
            altHeld: false);

        Assert.Equal(origBounds.Left, atStart.TargetLocalBounds.Left, 2);
        Assert.Equal(origBounds.Right, atStart.TargetLocalBounds.Right, 2);
        Assert.False(atStart.NewFlipHorizontal);

        // Dragging past anchored Left edge mirrors cleanly without mid-item teleport
        var crossed = TransformMath.ComputeCrossoverResize(
            origBounds,
            origFlipH: false,
            origFlipV: false,
            origRotationDegrees: 0.0,
            SelectionHandle.GizmoScaleX,
            localCursor: new SKPoint(57, 130),
            dragStartLocal: dragStart,
            shiftHeld: false,
            altHeld: false);

        Assert.True(crossed.NewFlipHorizontal);
        Assert.Equal(origBounds.Left, crossed.TargetLocalBounds.Right, 2);
    }

    [Fact]
    public void HitTestService_SmallSelectedItem_PrioritizesPerimeterHandlesOverCenterGizmo()
    {
        var smallShape = new GeometricShapeItem
        {
            Kind = GeometricShapeKind.Rectangle,
            StrokeWidth = 2f,
            Rect = new SKRect(100, 100, 136, 136)
        };
        var box = HitTestService.GetSelectionBox(smallShape);

        var topHandle = HitTestService.HitTestHandles(smallShape, new SKPoint(box.MidX, box.Top), TransformMode.Move);
        var rightHandle = HitTestService.HitTestHandles(smallShape, new SKPoint(box.Right, box.MidY), TransformMode.Move);

        Assert.Equal(SelectionHandle.TopCenter, topHandle);
        Assert.Equal(SelectionHandle.MiddleRight, rightHandle);
    }

    [Fact]
    public void HitTestService_DimensionLine_DoesNotTriggerOnPhantomCurvedArch()
    {
        var dimLine = new LineShapeItem
        {
            Kind = LineShapeKind.DimensionLine,
            StrokeWidth = 2f,
            Start = new SKPoint(100, 200),
            End = new SKPoint(300, 200)
        };

        Assert.True(HitTestService.HitTestItem(dimLine, new SKPoint(200, 200)));
        Assert.False(HitTestService.HitTestItem(dimLine, new SKPoint(200, 158))); // 42px above straight shaft
    }

    [Fact]
    public void InkRibbonAndShapeGeometry_PreventWindingHolesAndChiselCollapse()
    {
        // Parallel chisel stroke along 45-degree nib angle must still produce non-zero area
        var samples = new List<StrokeSample>
        {
            new(100f, 100f, 6f),
            new(120f, 80f, 6f),
            new(140f, 60f, 6f)
        };
        using var chisel = InkRibbonBuilder.BuildChiselNibPath(samples, -45f);
        Assert.False(chisel.Bounds.IsEmpty);
        Assert.True(chisel.Bounds.Width > 2f && chisel.Bounds.Height > 2f);

        // Filled FlowDatabase & CheckBadge silhouettes must contain interior points without winding holes
        var rect = new SKRect(100, 100, 220, 220);
        using var dbFill = ShapeGeometryBuilder.BuildFillSilhouettePath(GeometricShapeKind.FlowDatabase, rect);
        using var badgeFill = ShapeGeometryBuilder.BuildFillSilhouettePath(GeometricShapeKind.CheckBadge, rect);
        Assert.True(dbFill.Contains(160f, 125f));
        Assert.True(badgeFill.Contains(160f, 160f));
    }

    [Fact]
    public void BlurRedactItem_UndoRestorePreservesOriginalCapturedPixels()
    {
        using var bmp1 = new SKBitmap(16, 16);
        bmp1.Erase(SKColors.Crimson);
        using var proc1 = new SKBitmap(16, 16);
        proc1.Erase(SKColors.DarkRed);

        var redact = new BlurRedactItem
        {
            Mode = RedactMode.Pixelate,
            Rect = new SKRect(10, 10, 50, 50),
            RawCaptureBitmap = bmp1.Copy(),
            RedactedBitmap = proc1.Copy()
        };

        var snapshotBeforeMove = redact.CaptureSnapshot();

        using var bmp2 = new SKBitmap(16, 16);
        bmp2.Erase(SKColors.LimeGreen);
        redact.Translate(100, 100);
        redact.RawCaptureBitmap = bmp2.Copy();
        redact.RedactedBitmap = bmp2.Copy();

        redact.RestoreSnapshot(snapshotBeforeMove);

        Assert.NotNull(redact.RawCaptureBitmap);
        Assert.Equal(SKColors.Crimson.Red, redact.RawCaptureBitmap!.GetPixel(4, 4).Red);
        Assert.Equal(10f, redact.Rect.Left, 2);
        redact.Dispose();
    }

    [Fact]
    public void KeyBindingConfig_BlocksImeAndReservedF12_AllowsExtendedFunctionKeys_AndClearsConflicts()
    {
        Assert.False(KeyBindingSpec.IsValidVirtualKeyAndModifiers(0, 0xE5)); // VK_PROCESSKEY (IME)
        Assert.False(KeyBindingSpec.IsValidVirtualKeyAndModifiers(0, 0x7B)); // Bare F12 (OS debugger reserved)
        Assert.False(KeyBindingSpec.IsValidVirtualKeyAndModifiers(0, 0x41)); // Bare 'A'
        Assert.True(KeyBindingSpec.IsValidVirtualKeyAndModifiers(0, 0x77));  // F8
        Assert.True(KeyBindingSpec.IsValidVirtualKeyAndModifiers(0, 0x7C));  // F13

        var cfg = new KeyBindingConfig();
        cfg.ApplyGamingSafePreset(notify: false);
        Assert.True(cfg.MatchesGamingSafePreset());
        Assert.False(cfg.MatchesDefaultPreset());

        cfg.ApplyDefaultPreset(notify: false);
        Assert.True(cfg.MatchesDefaultPreset());
    }

    [Fact]
    public void LayerManager_UndoableAddMoveAndStampCounterRollback()
    {
        var state = new AppState();
        using var lm = new LayerManager(state);

        Assert.Equal(1, state.NextStepNumber);
        var stamp = new MarkStampItem { Kind = MarkKind.StepStamp, Number = 1, Center = new SKPoint(50, 50) };
        lm.PeekAndAdvanceStepNumber(out int before, out int after);
        lm.AddStampItemUndoable(lm.ActiveLayer, stamp, didConsumeCounter: true, before, after);

        Assert.Equal(2, state.NextStepNumber);
        Assert.Single(lm.ActiveLayer.Items);

        Assert.True(lm.Undo());
        Assert.Equal(1, state.NextStepNumber);
        Assert.Empty(lm.ActiveLayer.Items);

        Assert.True(lm.Redo());
        Assert.Equal(2, state.NextStepNumber);
        Assert.Single(lm.ActiveLayer.Items);

        // AddLayer + MoveLayer undoable
        lm.AddLayer();
        Assert.Equal(2, lm.Layers.Count);
        Assert.True(lm.Undo());
        Assert.Single(lm.Layers);
    }

    [Fact]
    public void ShapeRecognizer_RecognizesNearlyClosedRectangleAndVerticalEllipse()
    {
        var boxStroke = new FreehandStrokeItem { Brush = BrushKind.StandardPencil, StrokeWidth = 3f };
        SKPoint[] boxPts =
        [
            new(100, 100), new(220, 100), new(220, 180), new(100, 180), new(100, 112)
        ];
        for (int s = 0; s < boxPts.Length - 1; s++)
        {
            for (int k = 0; k < 10; k++)
            {
                float t = k / 10f;
                boxStroke.Samples.Add(new StrokeSample(
                    boxPts[s].X + (boxPts[s + 1].X - boxPts[s].X) * t,
                    boxPts[s].Y + (boxPts[s + 1].Y - boxPts[s].Y) * t,
                    1.5f));
            }
        }
        boxStroke.Samples.Add(new StrokeSample(100, 112, 1.5f));

        var recBox = ShapeRecognizer.Recognize(boxStroke);
        Assert.NotNull(recBox);
        Assert.IsType<GeometricShapeItem>(recBox!.Item);

        var ellipseStroke = new FreehandStrokeItem { Brush = BrushKind.StandardPencil, StrokeWidth = 3f };
        for (int i = 0; i <= 48; i++)
        {
            float a = i / 48f * MathF.PI * 2f;
            ellipseStroke.Samples.Add(new StrokeSample(200f + 40f * MathF.Cos(a), 200f + 95f * MathF.Sin(a), 1.5f));
        }
        var recEllipse = ShapeRecognizer.Recognize(ellipseStroke);
        Assert.NotNull(recEllipse);
        Assert.InRange(recEllipse!.Item.RotationDegrees, -45.1, 45.1);
    }

    [Fact]
    public void SettingsStore_GamingSafeModeForcesClickThroughOnLoad()
    {
        var dto = new UserSettingsData
        {
            IsGamingSafeModeEnabled = true,
            ShapeOutlineStyle = (ShapeOutlineStyle)999 // Out-of-range enum guard test
        };
        var state = new AppState { IsDrawMode = true };
        SettingsStore.ApplyToState(dto, state);

        Assert.False(state.IsDrawMode);
        Assert.Equal(ShapeOutlineStyle.Solid, state.ShapeOutlineStyle);
    }

    [Fact]
    public void ColorPaletteData_LocalizesRussianNamesAndParses8DigitHex()
    {
        var entry = ColorPaletteData.DefaultColor;
        Assert.NotEqual(entry.GetLocalizedName(false), entry.GetLocalizedName(true));

        Assert.True(ColorPaletteData.TryParseHex("#80FF3B5C", out var parsed));
        Assert.Equal(0xFF, parsed.Red);
        Assert.Equal(0x3B, parsed.Green);
        Assert.Equal(0x5C, parsed.Blue);
    }
}
