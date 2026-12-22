using System;
using Quill.Models;

namespace Quill.Controls;

/// <summary>
/// Speed round 2, step 3 (F4 part 2): per-segment and per-centre-glyph
/// signatures for <see cref="ToolWheel.Refresh"/>.
///
/// <para>Pure C# with no WinUI and no Win2D so a headless harness can link this
/// exact file and prove that every visual input of a ring segment or centre
/// glyph flips its signature while identical inputs do not.</para>
/// </summary>
public static class DialRefreshSignature
{
    public readonly record struct Segment(
        DialRing.SegmentKind RoleKind,
        int RoleSlot,
        string Id,
        uint PageGroundArgb,
        bool Active,
        bool Hover,
        bool Live,
        bool Enabled,
        bool HasSlotColour,
        uint SlotColourArgb,
        int PreviewPx,
        bool HasPen,
        PenType PenType,
        int PenSizeBits,
        int PenOpacityBits,
        int PenSensBits,
        int PenCurveHash,
        int PenRenderVersion,
        PenQualityLevel PenQuality,
        string ExtraIcon,
        bool ExtraStroked);

    public readonly record struct CenterGlyph(
        string IconData,
        uint ColourArgb,
        bool Stroked,
        bool Enabled);

    public static uint PackArgb(byte a, byte r, byte g, byte b) =>
        ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    public static Segment ForAction(
        DialRing.SegmentKind roleKind,
        uint pageGroundArgb,
        bool canAct) => new(
            RoleKind: roleKind,
            RoleSlot: -1,
            Id: "",
            PageGroundArgb: pageGroundArgb,
            Active: false,
            Hover: false,
            Live: false,
            Enabled: canAct,
            HasSlotColour: false,
            SlotColourArgb: 0u,
            PreviewPx: 0,
            HasPen: false,
            PenType: default,
            PenSizeBits: 0,
            PenOpacityBits: 0,
            PenSensBits: 0,
            PenCurveHash: 0,
            PenRenderVersion: 0,
            PenQuality: PenQualityLevel.Normal,
            ExtraIcon: "",
            ExtraStroked: false);

    public static Segment ForTool(
        int roleSlot,
        string id,
        uint pageGroundArgb,
        bool active,
        bool hover,
        bool live,
        bool hasSlotColour,
        uint slotColourArgb,
        int previewPx,
        PenPreset? pen,
        PenQualityLevel penQuality,
        string? extraIcon = null,
        bool extraStroked = false)
    {
        if (pen != null)
        {
            return new Segment(
                RoleKind: DialRing.SegmentKind.Tool,
                RoleSlot: roleSlot,
                Id: id,
                PageGroundArgb: pageGroundArgb,
                Active: active,
                Hover: hover,
                Live: live,
                Enabled: live,
                HasSlotColour: hasSlotColour,
                SlotColourArgb: slotColourArgb,
                PreviewPx: previewPx,
                HasPen: true,
                PenType: pen.Pen,
                PenSizeBits: BitConverter.SingleToInt32Bits(pen.Size),
                PenOpacityBits: BitConverter.SingleToInt32Bits(pen.Opacity),
                PenSensBits: BitConverter.SingleToInt32Bits(pen.Sens),
                PenCurveHash: PenStripPolicy.HashCurve(pen),
                PenRenderVersion: PenRenderVersion.LatestRv(pen.Pen),
                PenQuality: penQuality,
                ExtraIcon: "",
                ExtraStroked: false);
        }

        return new Segment(
            RoleKind: DialRing.SegmentKind.Tool,
            RoleSlot: roleSlot,
            Id: id,
            PageGroundArgb: pageGroundArgb,
            Active: active,
            Hover: hover,
            Live: live,
            Enabled: live,
            HasSlotColour: hasSlotColour,
            SlotColourArgb: slotColourArgb,
            PreviewPx: 0,
            HasPen: false,
            PenType: default,
            PenSizeBits: 0,
            PenOpacityBits: 0,
            PenSensBits: 0,
            PenCurveHash: 0,
            PenRenderVersion: 0,
            PenQuality: PenQualityLevel.Normal,
            ExtraIcon: extraIcon ?? "",
            ExtraStroked: extraStroked);
    }

    public static CenterGlyph ForCenterGlyph(
        string iconData,
        uint colourArgb,
        bool stroked,
        bool enabled) => new(iconData, colourArgb, stroked, enabled);

    public static bool NeedsSegmentUpdate(Segment? previous, Segment next) =>
        !previous.HasValue || !previous.Value.Equals(next);

    public static bool NeedsCenterGlyphUpdate(CenterGlyph? previous, CenterGlyph next) =>
        !previous.HasValue || !previous.Value.Equals(next);
}
