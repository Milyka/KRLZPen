using KRLZPen.Rendering;
using SkiaSharp;

namespace KRLZPen.Core.Models;

public readonly record struct NormalizedDragRectResult(SKRect Rect, bool NegativeX, bool NegativeY);

public readonly record struct CrossoverResizeResult(
    SKRect TargetLocalBounds,
    bool NewFlipHorizontal,
    bool NewFlipVertical,
    SKPoint WorldCenterCorrection,
    bool CrossedX = false,
    bool CrossedY = false);

/// <summary>
/// Pure 4-quadrant drag-to-create and crossover-capable resize math (preserving opposite anchor in rotated world space).
/// </summary>
public static class TransformMath
{
    public const float MinVisualExtent = 8f;

    /// <summary>
    /// Computes normalized positive bounds from an immutable drag anchor to the current cursor across all 4 quadrants.
    /// When lockSquare is true (Shift held), preserves the exact quadrant sign of (dx, dy).
    /// </summary>
    public static NormalizedDragRectResult ComputeNormalizedDragRect(SKPoint anchor, SKPoint cursor, bool lockSquare)
    {
        float dx = cursor.X - anchor.X;
        float dy = cursor.Y - anchor.Y;
        bool negX = dx < 0f;
        bool negY = dy < 0f;

        if (lockSquare)
        {
            float size = MathF.Max(MathF.Abs(dx), MathF.Abs(dy));
            dx = (negX ? -1f : 1f) * size;
            dy = (negY ? -1f : 1f) * size;
        }

        float endX = anchor.X + dx;
        float endY = anchor.Y + dy;
        var rect = new SKRect(
            MathF.Min(anchor.X, endX),
            MathF.Min(anchor.Y, endY),
            MathF.Max(anchor.X, endX),
            MathF.Max(anchor.Y, endY));

        return new NormalizedDragRectResult(rect, negX, negY);
    }

    /// <summary>
    /// Computes the world-space pivot translation needed so a rotated item whose local bounds
    /// moved from <paramref name="origBounds"/> to <paramref name="actualLocalBounds"/> keeps its
    /// anchored corner/edge pinned at the exact same world coordinate.
    /// </summary>
    public static SKPoint ComputeWorldCenterCorrection(SKRect origBounds, SKRect actualLocalBounds, double origRotationDegrees)
    {
        if (Math.Abs(origRotationDegrees) < 1e-4)
            return SKPoint.Empty;

        float dcx = actualLocalBounds.MidX - origBounds.MidX;
        float dcy = actualLocalBounds.MidY - origBounds.MidY;
        double rad = origRotationDegrees * Math.PI / 180.0;
        float cos = (float)Math.Cos(rad);
        float sin = (float)Math.Sin(rad);
        float worldDcx = dcx * cos - dcy * sin;
        float worldDcy = dcx * sin + dcy * cos;
        return new SKPoint(worldDcx - dcx, worldDcy - dcy);
    }

    /// <summary>
    /// Computes crossover-safe resize bounds in unrotated local coordinates.
    /// Dragging any edge/corner or Godot X/Y scale gizmo handle past the opposite anchor smoothly flips
    /// the item onto the opposite side without getting clamped or drifting when rotated.
    /// </summary>
    public static CrossoverResizeResult ComputeCrossoverResize(
        SKRect origBounds,
        bool origFlipH,
        bool origFlipV,
        double origRotationDegrees,
        SelectionHandle handle,
        SKPoint localCursor,
        SKPoint dragStartLocal,
        bool shiftHeld,
        bool altHeld)
    {
        var origCenter = new SKPoint(origBounds.MidX, origBounds.MidY);
        float origW = MathF.Max(origBounds.Width, 1f);
        float origH = MathF.Max(origBounds.Height, 1f);

        float left = origBounds.Left;
        float top = origBounds.Top;
        float right = origBounds.Right;
        float bottom = origBounds.Bottom;

        bool crossedX = false;
        bool crossedY = false;

        // Godot Scale Mode X/Y axis gizmo handles (measured from the true active pivot so clicking never jumps or teleports)
        if (handle == SelectionHandle.GizmoScaleX)
        {
            if (altHeld)
            {
                float startOffset = MathF.Max(4f, MathF.Abs(dragStartLocal.X - origCenter.X));
                float curOffset = localCursor.X - origCenter.X;
                float ratio = curOffset / startOffset;
                crossedX = ratio < 0f;
                float newW = MathF.Max(MinVisualExtent, origW * MathF.Abs(ratio));
                left = origCenter.X - newW * 0.5f;
                right = origCenter.X + newW * 0.5f;
            }
            else
            {
                float startOffset = MathF.Max(8f, dragStartLocal.X - origBounds.Left);
                float curOffset = localCursor.X - origBounds.Left;
                float ratio = curOffset / startOffset;
                crossedX = ratio < 0f;
                float newW = MathF.Max(MinVisualExtent, origW * MathF.Abs(ratio));
                if (crossedX)
                {
                    left = origBounds.Left - newW;
                    right = origBounds.Left;
                }
                else
                {
                    left = origBounds.Left;
                    right = origBounds.Left + newW;
                }
            }

            if (shiftHeld)
            {
                float newW = right - left;
                float newH = MathF.Max(MinVisualExtent, origH * (newW / origW));
                top = origCenter.Y - newH * 0.5f;
                bottom = origCenter.Y + newH * 0.5f;
            }

            return FinalizeResult(origBounds, origFlipH, origFlipV, origRotationDegrees, new SKRect(left, top, right, bottom), crossedX, crossedY);
        }

        if (handle == SelectionHandle.GizmoScaleY)
        {
            if (altHeld)
            {
                float startOffset = MathF.Max(4f, MathF.Abs(origCenter.Y - dragStartLocal.Y));
                float curOffset = origCenter.Y - localCursor.Y;
                float ratio = curOffset / startOffset;
                crossedY = ratio < 0f;
                float newH = MathF.Max(MinVisualExtent, origH * MathF.Abs(ratio));
                top = origCenter.Y - newH * 0.5f;
                bottom = origCenter.Y + newH * 0.5f;
            }
            else
            {
                float startOffset = MathF.Max(8f, origBounds.Bottom - dragStartLocal.Y);
                float curOffset = origBounds.Bottom - localCursor.Y;
                float ratio = curOffset / startOffset;
                crossedY = ratio < 0f;
                float newH = MathF.Max(MinVisualExtent, origH * MathF.Abs(ratio));
                if (crossedY)
                {
                    top = origBounds.Bottom;
                    bottom = origBounds.Bottom + newH;
                }
                else
                {
                    top = origBounds.Bottom - newH;
                    bottom = origBounds.Bottom;
                }
            }

            if (shiftHeld)
            {
                float newH = bottom - top;
                float newW = MathF.Max(MinVisualExtent, origW * (newH / origH));
                left = origCenter.X - newW * 0.5f;
                right = origCenter.X + newW * 0.5f;
            }

            return FinalizeResult(origBounds, origFlipH, origFlipV, origRotationDegrees, new SKRect(left, top, right, bottom), crossedX, crossedY);
        }

        bool movesLeft = handle is SelectionHandle.TopLeft or SelectionHandle.MiddleLeft or SelectionHandle.BottomLeft;
        bool movesRight = handle is SelectionHandle.TopRight or SelectionHandle.MiddleRight or SelectionHandle.BottomRight;
        bool movesTop = handle is SelectionHandle.TopLeft or SelectionHandle.TopCenter or SelectionHandle.TopRight;
        bool movesBottom = handle is SelectionHandle.BottomLeft or SelectionHandle.BottomCenter or SelectionHandle.BottomRight;
        bool isCorner = (movesLeft || movesRight) && (movesTop || movesBottom);

        float anchorX = movesRight ? origBounds.Left : origBounds.Right;
        float anchorY = movesBottom ? origBounds.Top : origBounds.Bottom;

        if (altHeld)
        {
            if (movesLeft || movesRight)
            {
                float signedHalfW = movesRight ? (localCursor.X - origCenter.X) : (origCenter.X - localCursor.X);
                crossedX = signedHalfW < 0f;
                float absHalfW = MathF.Max(MinVisualExtent * 0.5f, MathF.Abs(signedHalfW));
                left = origCenter.X - absHalfW;
                right = origCenter.X + absHalfW;
            }
            if (movesTop || movesBottom)
            {
                float signedHalfH = movesBottom ? (localCursor.Y - origCenter.Y) : (origCenter.Y - localCursor.Y);
                crossedY = signedHalfH < 0f;
                float absHalfH = MathF.Max(MinVisualExtent * 0.5f, MathF.Abs(signedHalfH));
                top = origCenter.Y - absHalfH;
                bottom = origCenter.Y + absHalfH;
            }
        }
        else
        {
            if (movesRight)
            {
                float signedW = localCursor.X - anchorX;
                crossedX = signedW < 0f;
                float absW = MathF.Max(MinVisualExtent, MathF.Abs(signedW));
                left = crossedX ? anchorX - absW : anchorX;
                right = crossedX ? anchorX : anchorX + absW;
            }
            else if (movesLeft)
            {
                float signedW = anchorX - localCursor.X;
                crossedX = signedW < 0f;
                float absW = MathF.Max(MinVisualExtent, MathF.Abs(signedW));
                left = crossedX ? anchorX : anchorX - absW;
                right = crossedX ? anchorX + absW : anchorX;
            }

            if (movesBottom)
            {
                float signedH = localCursor.Y - anchorY;
                crossedY = signedH < 0f;
                float absH = MathF.Max(MinVisualExtent, MathF.Abs(signedH));
                top = crossedY ? anchorY - absH : anchorY;
                bottom = crossedY ? anchorY : anchorY + absH;
            }
            else if (movesTop)
            {
                float signedH = anchorY - localCursor.Y;
                crossedY = signedH < 0f;
                float absH = MathF.Max(MinVisualExtent, MathF.Abs(signedH));
                top = crossedY ? anchorY : anchorY - absH;
                bottom = crossedY ? anchorY + absH : anchorY;
            }
        }

        // Aspect lock (Shift on corners) while preserving crossover quadrant signs
        if (shiftHeld && isCorner)
        {
            float aspect = origW / origH;
            float w = MathF.Max(MinVisualExtent, right - left);
            float h = MathF.Max(MinVisualExtent, bottom - top);
            if (w / h > aspect)
                h = MathF.Max(MinVisualExtent, w / aspect);
            else
                w = MathF.Max(MinVisualExtent, h * aspect);

            if (altHeld)
            {
                left = origCenter.X - w * 0.5f;
                right = origCenter.X + w * 0.5f;
                top = origCenter.Y - h * 0.5f;
                bottom = origCenter.Y + h * 0.5f;
            }
            else
            {
                bool expandRight = movesRight ? !crossedX : crossedX;
                bool expandDown = movesBottom ? !crossedY : crossedY;

                left = expandRight ? anchorX : anchorX - w;
                right = expandRight ? anchorX + w : anchorX;
                top = expandDown ? anchorY : anchorY - h;
                bottom = expandDown ? anchorY + h : anchorY;
            }
        }

        return FinalizeResult(origBounds, origFlipH, origFlipV, origRotationDegrees, new SKRect(left, top, right, bottom), crossedX, crossedY);
    }

    private static CrossoverResizeResult FinalizeResult(
        SKRect origBounds,
        bool origFlipH,
        bool origFlipV,
        double origRotationDegrees,
        SKRect targetLocal,
        bool crossedX,
        bool crossedY)
    {
        bool newFlipH = crossedX ? !origFlipH : origFlipH;
        bool newFlipV = crossedY ? !origFlipV : origFlipV;
        var correction = ComputeWorldCenterCorrection(origBounds, targetLocal, origRotationDegrees);
        return new CrossoverResizeResult(targetLocal, newFlipH, newFlipV, correction, crossedX, crossedY);
    }
}
