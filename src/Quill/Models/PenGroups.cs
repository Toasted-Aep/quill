namespace Quill.Models;

/// <summary>The pens by kind, as the Brushes window shows them (CONCEPTS-REF 75; the owner's "Yes, use groups",
/// 2026-12-24). One list for the window and its proof: every pen but Oil, which has a home of its own, is in it
/// exactly once.</summary>
public static class PenGroups
{
    /// <param name="Key">Name of the group's text in the string files.</param>
    public sealed record Group(string Key, PenType[] Pens);

    public static readonly IReadOnlyList<Group> All = new Group[]
    {
        new("PenGroup.Writing", new[]
        {
            PenType.Standard, PenType.Ballpoint, PenType.Rollerball, PenType.Gel, PenType.Monoline, PenType.Fountain,
            PenType.Calligraphy, PenType.FeltTip, PenType.SpeedPen, PenType.FlowPen, PenType.DipPen,
        }),
        new("PenGroup.Markers", new[]
        {
            PenType.Highlighter, PenType.Marker, PenType.Marker1, PenType.Marker2, PenType.Marker3,
        }),
        new("PenGroup.Lines", new[] { PenType.Dotted, PenType.Dashed, PenType.Hatch, PenType.Halftone }),
        new("PenGroup.Pencils", new[]
        {
            PenType.Pencil, PenType.Pencil1, PenType.Pencil2, PenType.GraphiteStick, PenType.Charcoal,
            PenType.Crayon, PenType.Chalk, PenType.OilPastel,
        }),
        new("PenGroup.Paint", new[]
        {
            PenType.Brush, PenType.DryBrush, PenType.Watercolor, PenType.Airbrush, PenType.Spatter,
        }),
    };

    /// <summary>The size a pen starts at when it is taken up for the first time: the size in use, but never so
    /// small that a broad pen would hide what it is.</summary>
    public static float FirstSize(PenType pen, float inUse) => pen switch
    {
        PenType.GraphiteStick or PenType.Chalk or PenType.OilPastel or PenType.DryBrush => Math.Max(inUse, 8f),
        PenType.Hatch or PenType.Halftone => Math.Max(inUse, 10f),
        PenType.Spatter => Math.Max(inUse, 6f),
        _ => inUse
    };
}
