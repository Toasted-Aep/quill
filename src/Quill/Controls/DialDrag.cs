using System;

namespace Quill.Controls;

/// <summary>The eight places the radial dial may sit (CONCEPTS-REF-2026-08-07
/// §17.17): the four corners, and the midpoint of each side.
///
/// <para>The order is CLOCKWISE FROM THE TOP LEFT, so a neighbour in the list is
/// a neighbour on screen. Nothing depends on the numbering, but a table that
/// reads round the window is easier to check against a screenshot than one that
/// groups the corners together.</para>
///
/// <para>Persisted by NAME in <c>Library.DialAnchor</c>, so a value written by a
/// build with a different member order still means the same corner.</para></summary>
public enum DialAnchor
{
    TopLeft = 0,
    TopCentre = 1,
    TopRight = 2,
    RightCentre = 3,
    BottomRight = 4,
    BottomCentre = 5,
    BottomLeft = 6,
    LeftCentre = 7,
}

/// <summary>What a press-and-hold on a dial zone does (§60.21, stage 2).</summary>
public enum DialZoneHold
{
    None,
    DragDial,
    OpenBrushes,
}

/// <summary>What a quick tap on a dial zone does (§60.21, stage 2).</summary>
public enum DialZoneTap
{
    None,
    ColourPicker,
    ValuePopover,
    SelectSlot,
    Undo,
    Redo,
}

/// <summary>Input device classification for dial pointer rules.</summary>
public enum DialPointerKind
{
    Touch,
    Mouse,
    Pen,
    Other,
}

/// <summary>The dial's hit-tested regions, mirroring <c>ToolWheel.Zone</c> so the
/// pure rules in <see cref="DialDrag"/> are compiled directly into <c>tools/DialProof</c>.</summary>
public enum DialZoneKind
{
    None,
    Dot,
    Size,
    Opacity,
    Smooth,
    Sector,
    Undo,
    Redo,
    Grip,
    Hub,
}

/// <summary>
/// §60.21 (owner rulings 2026-11-02 and 2026-11-25): DIAL STAGE 2 - the pure,
/// WinUI-free rules and geometry for hold-to-drag, zone actions, who may drag,
/// the 3% lift cue, 48 DIP snapping, clamped free placement, and Copic wheel
/// scaling from the dial. Linked into <c>tools/DialProof</c> and
/// <c>tools/PlacementProof</c> so the harnesses test the shipping arithmetic.
/// </summary>
public static class DialDrag
{
    // ---- Hold time (owner decision 2026-11-02: 500 ms default, 200..1200 ms, step 50) ----
    public const int MinHoldMs = 200;
    public const int MaxHoldMs = 1200;
    public const int HoldStepMs = 50;
    public const int DefaultHoldMs = 500;

    // ---- Snapping & lift cue (owner decision 2026-11-02) ----
    public const double SnapDistance = 48.0;
    public const double LiftFactor = 1.03;
    public const int LiftPeakMs = 75;
    public const int LiftTotalMs = 160;
    public const string FreeAnchor = "Free";

    // ---- Copic wheel reference constants (ColorWheel.cs) ----
    public const float CopicEdgeMargin = 18f;
    public const float CopicTier2OuterRef = 328f;
    public const float CopicTier1InnerRef = 285f;
    public const float CopicHubRoom = 140f;

    /// <summary>Clamps a stored or requested hold time to 200..1200 ms.</summary>
    public static int ClampHoldMs(int ms) => Math.Clamp(ms, MinHoldMs, MaxHoldMs);

    /// <summary>Snaps a slider value to 50 ms steps within 200..1200 ms.</summary>
    public static int SnapHoldMs(double raw)
    {
        if (double.IsNaN(raw) || double.IsInfinity(raw)) return DefaultHoldMs;
        int snapped = (int)Math.Round(raw / HoldStepMs) * HoldStepMs;
        return ClampHoldMs(snapped);
    }

    /// <summary>Commits a hold-time change, reporting whether the stored value moved.</summary>
    public static (int Value, bool Changed) CommitHoldMs(int stored, int want)
    {
        int v = ClampHoldMs(want);
        return (v, stored != v);
    }

    /// <summary>Peak scale during the 3% lift grow pulse when the hold completes.</summary>
    public static double LiftScale(double baseScale) => baseScale * LiftFactor;

    /// <summary>What holding a zone does: rim and centre drag; tool slots open Brushes;
    /// Undo and Redo open nothing and never start a drag (2026-11-25 ring ruling).</summary>
    public static DialZoneHold HoldAction(DialZoneKind zone) => zone switch
    {
        DialZoneKind.Grip or DialZoneKind.Dot or DialZoneKind.Size
            or DialZoneKind.Opacity or DialZoneKind.Smooth or DialZoneKind.Hub => DialZoneHold.DragDial,
        DialZoneKind.Sector => DialZoneHold.OpenBrushes,
        _ => DialZoneHold.None,
    };

    /// <summary>What tapping a zone does.</summary>
    public static DialZoneTap TapAction(DialZoneKind zone) => zone switch
    {
        DialZoneKind.Dot => DialZoneTap.ColourPicker,
        DialZoneKind.Size or DialZoneKind.Opacity or DialZoneKind.Smooth => DialZoneTap.ValuePopover,
        DialZoneKind.Sector => DialZoneTap.SelectSlot,
        DialZoneKind.Undo => DialZoneTap.Undo,
        DialZoneKind.Redo => DialZoneTap.Redo,
        _ => DialZoneTap.None,
    };

    /// <summary>Owner decision 2026-11-02: a one-finger hold and a left-button mouse hold
    /// can drag; the pen NEVER drags (and right/middle mouse buttons never drag).</summary>
    public static bool CanDeviceDrag(DialPointerKind pointer, bool leftMousePressed, bool otherMouseButtonsPressed) =>
        pointer switch
        {
            DialPointerKind.Touch => true,
            DialPointerKind.Mouse => leftMousePressed && !otherMouseButtonsPressed,
            _ => false,
        };

    /// <summary>True when a pointer-down on <paramref name="zone"/> should arm the hold-to-drag timer.</summary>
    public static bool CanArmDrag(bool dragEnabled, DialZoneKind zone, DialPointerKind pointer,
                                  bool leftMousePressed, bool otherMouseButtonsPressed) =>
        dragEnabled
        && HoldAction(zone) == DialZoneHold.DragDial
        && CanDeviceDrag(pointer, leftMousePressed, otherMouseButtonsPressed);

    /// <summary>True when a pointer-down on <paramref name="zone"/> should arm the slot-hold timer.</summary>
    public static bool CanArmSlotHold(DialZoneKind zone, bool rightButtonPressed) =>
        zone == DialZoneKind.Sector && !rightButtonPressed;

    /// <summary>Whether <paramref name="dialAnchor"/> denotes a free (un-snapped) position.</summary>
    public static bool IsFree(string? dialAnchor) =>
        string.Equals(dialAnchor?.Trim(), FreeAnchor, StringComparison.OrdinalIgnoreCase);

    /// <summary>Safe centre bounds for a free-placed dial in host DIPs, honouring the
    /// top chrome inset, bottom mode-bar reserve and dock edge pad, while collapsing
    /// cleanly (never throwing in <c>Math.Clamp</c>) when the window is smaller than the dial.</summary>
    public static (double MinX, double MaxX, double MinY, double MaxY) FreeBounds(
        double hostW, double hostH, double half, double topInset, double bottomReserve)
    {
        if (!(hostW > 0) || double.IsNaN(hostW) || double.IsInfinity(hostW)) hostW = 0;
        if (!(hostH > 0) || double.IsNaN(hostH) || double.IsInfinity(hostH)) hostH = 0;
        if (!(half > 0) || double.IsNaN(half) || double.IsInfinity(half)) half = 0;
        topInset = double.IsFinite(topInset) && topInset > 0 ? topInset : 0;
        bottomReserve = double.IsFinite(bottomReserve) && bottomReserve > 0 ? bottomReserve : 0;

        const double pad = DialSize.DockPad;
        double minX, maxX;
        if (hostW <= 2 * half)
        {
            minX = maxX = hostW > 0 ? hostW * 0.5 : half;
        }
        else if (hostW <= 2 * (half + pad))
        {
            minX = half;
            maxX = hostW - half;
        }
        else
        {
            minX = half + pad;
            maxX = hostW - half - pad;
        }

        double minY, maxY;
        if (hostH <= 2 * half)
        {
            minY = maxY = hostH > 0 ? hostH * 0.5 : half;
        }
        else
        {
            double wantTop = Math.Min(half + pad + topInset, hostH - half);
            double wantBot = Math.Max(half, hostH - half - pad - bottomReserve);
            if (wantTop <= wantBot)
            {
                minY = wantTop;
                maxY = wantBot;
            }
            else
            {
                minY = maxY = Math.Clamp((wantTop + wantBot) * 0.5, half, hostH - half);
            }
        }
        return (minX, maxX, minY, maxY);
    }

    /// <summary>Clamps an arbitrary centre point into <see cref="FreeBounds"/>.</summary>
    public static (double X, double Y) ClampCentre(
        double cx, double cy, double hostW, double hostH, double half, double topInset, double bottomReserve)
    {
        var (minX, maxX, minY, maxY) = FreeBounds(hostW, hostH, half, topInset, bottomReserve);
        double x = double.IsFinite(cx) ? Math.Clamp(cx, minX, maxX) : (minX + maxX) * 0.5;
        double y = double.IsFinite(cy) ? Math.Clamp(cy, minY, maxY) : (minY + maxY) * 0.5;
        return (x, y);
    }

    /// <summary>Normalises a free centre into [0..1] relative coordinates within <see cref="FreeBounds"/>.</summary>
    public static (double RelX, double RelY) ToRelative(
        double cx, double cy, double hostW, double hostH, double half, double topInset, double bottomReserve)
    {
        var (minX, maxX, minY, maxY) = FreeBounds(hostW, hostH, half, topInset, bottomReserve);
        double rx = maxX > minX ? Math.Clamp((cx - minX) / (maxX - minX), 0.0, 1.0) : 0.5;
        double ry = maxY > minY ? Math.Clamp((cy - minY) / (maxY - minY), 0.0, 1.0) : 0.5;
        return (Math.Round(rx, 6), Math.Round(ry, 6));
    }

    /// <summary>Restores and clamps a saved relative position into the current host's <see cref="FreeBounds"/>.</summary>
    public static (double X, double Y) FromRelative(
        double relX, double relY, double hostW, double hostH, double half, double topInset, double bottomReserve)
    {
        var (minX, maxX, minY, maxY) = FreeBounds(hostW, hostH, half, topInset, bottomReserve);
        double rx = double.IsFinite(relX) ? Math.Clamp(relX, 0.0, 1.0) : 0.5;
        double ry = double.IsFinite(relY) ? Math.Clamp(relY, 0.0, 1.0) : 0.5;
        double cx = minX + rx * (maxX - minX);
        double cy = minY + ry * (maxY - minY);
        return (Math.Clamp(cx, minX, maxX), Math.Clamp(cy, minY, maxY));
    }

    private static readonly (DialAnchor Anchor, int Col, int Row)[] StandardDocks =
    {
        (DialAnchor.TopLeft, -1, -1),
        (DialAnchor.TopCentre, 0, -1),
        (DialAnchor.TopRight, 1, -1),
        (DialAnchor.RightCentre, 1, 0),
        (DialAnchor.BottomRight, 1, 1),
        (DialAnchor.BottomCentre, 0, 1),
        (DialAnchor.BottomLeft, -1, 1),
        (DialAnchor.LeftCentre, -1, 0),
    };

    /// <summary>Resolves where a released drag lands: clamps into the host's safe area,
    /// snaps to the nearest of the 8 side/corner docks when within <see cref="SnapDistance"/>
    /// (48 DIP), and otherwise stays at the clamped free position.</summary>
    public static (DialAnchor? SnappedDock, double X, double Y, double RelX, double RelY) ResolveDrop(
        double rawX, double rawY, double hostW, double hostH, double half, double topInset, double bottomReserve)
    {
        var (cx, cy) = ClampCentre(rawX, rawY, hostW, hostH, half, topInset, bottomReserve);

        DialAnchor best = DialAnchor.TopLeft;
        double bestDistSq = double.MaxValue;
        double bestX = cx, bestY = cy;
        foreach (var (a, col, row) in StandardDocks)
        {
            var (dx0, dy0) = PanelPlacement.DialDockCentre(col, row, hostW, hostH, half, topInset, bottomReserve);
            double dx = dx0 - cx, dy = dy0 - cy;
            double d2 = dx * dx + dy * dy;
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                best = a;
                bestX = dx0;
                bestY = dy0;
            }
        }

        if (bestDistSq <= SnapDistance * SnapDistance + 1e-9)
            return (best, bestX, bestY, -1, -1);

        var (rx, ry) = ToRelative(cx, cy, hostW, hostH, half, topInset, bottomReserve);
        return (null, cx, cy, rx, ry);
    }

    /// <summary>Owner decision 2026-11-02: scales the Copic wheel with <paramref name="userScale"/>
    /// when opened from the dial (<paramref name="userScale"/> = <c>DialScale</c>); when opened from
    /// the pen row (<paramref name="userScale"/> = 1.0) the wheel stays at normal size.</summary>
    public static float CopicScale(float w, float h, float cx, float cy,
                                   bool centerOnAnchor, float hubClearance, float userScale)
    {
        float u = float.IsFinite(userScale) && userScale > 0f
            ? Math.Clamp(userScale, (float)DialSize.Min, (float)DialSize.Max)
            : 1f;
        float halfMin = Math.Min(w, h) * 0.5f - CopicEdgeMargin;
        if (centerOnAnchor)
        {
            float reach = Math.Min(Math.Min(cx, w - cx), Math.Min(cy, h - cy)) - CopicEdgeMargin;
            float fits = (Math.Max(0f, reach) / CopicTier2OuterRef) * u;
            float needs = (Math.Max(0f, hubClearance) + CopicHubRoom * u) / CopicTier1InnerRef;
            float lo = Math.Max(0.5f * u, needs);
            float hi = Math.Max(lo, u);
            return Math.Clamp(Math.Max(fits, needs), lo, hi);
        }
        if (halfMin < CopicTier2OuterRef)
            return Math.Max(0.45f * u, (halfMin / CopicTier2OuterRef) * u);
        return u;
    }
}
