using System;
using System.Collections.Generic;
using Quill.Models;

namespace Quill.Controls;

/// <summary>
/// Speed round 2, step 3 (F3): decides whether the pen strip needs a full rebuild
/// (<c>BuildPenStrip</c>) or only a selection/colour refresh
/// (<c>RefreshPenSelection</c> + <c>SyncPenRowColour</c>).
///
/// <para>Pure C# with no WinUI and no Win2D so a headless harness can link this
/// exact file and verify that every input the strip draws flips the signature
/// while pressing another pen (changing only the active preset id) does not.</para>
/// </summary>
public static class PenStripPolicy
{
    public readonly record struct PenEntry(
        Guid Id,
        string Name,
        PenType Pen,
        string Color,
        int SizeBits,
        int OpacityBits,
        int SensBits,
        int StabiliserBits,
        int CurveHash,
        int RenderVersion);

    public sealed class Signature : IEquatable<Signature>
    {
        public PenEntry[] Pens { get; }
        public PenQualityLevel PenQuality { get; }
        public string Dock { get; }
        public bool TouchMode { get; }
        public bool DarkTheme { get; }
        public uint PageGroundArgb { get; }
        public string Language { get; }
        public bool HasOilPen { get; }
        public EraserMode EraserMode { get; }
        public EraserStyle EraserStyle { get; }
        public long EraserSizeBits { get; }

        internal Signature(
            PenEntry[] pens,
            PenQualityLevel penQuality,
            string dock,
            bool touchMode,
            bool darkTheme,
            uint pageGroundArgb,
            string language,
            bool hasOilPen,
            EraserMode eraserMode,
            EraserStyle eraserStyle,
            long eraserSizeBits)
        {
            Pens = pens;
            PenQuality = penQuality;
            Dock = dock;
            TouchMode = touchMode;
            DarkTheme = darkTheme;
            PageGroundArgb = pageGroundArgb;
            Language = language;
            HasOilPen = hasOilPen;
            EraserMode = eraserMode;
            EraserStyle = eraserStyle;
            EraserSizeBits = eraserSizeBits;
        }

        public bool Equals(Signature? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other is null) return false;
            if (PenQuality != other.PenQuality
                || TouchMode != other.TouchMode
                || DarkTheme != other.DarkTheme
                || PageGroundArgb != other.PageGroundArgb
                || HasOilPen != other.HasOilPen
                || EraserMode != other.EraserMode
                || EraserStyle != other.EraserStyle
                || EraserSizeBits != other.EraserSizeBits
                || !string.Equals(Dock, other.Dock, StringComparison.Ordinal)
                || !string.Equals(Language, other.Language, StringComparison.Ordinal)
                || Pens.Length != other.Pens.Length)
                return false;

            for (int i = 0; i < Pens.Length; i++)
            {
                if (!Pens[i].Equals(other.Pens[i])) return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as Signature);

        public override int GetHashCode()
        {
            var hc = new HashCode();
            hc.Add(PenQuality);
            hc.Add(Dock, StringComparer.Ordinal);
            hc.Add(TouchMode);
            hc.Add(DarkTheme);
            hc.Add(PageGroundArgb);
            hc.Add(Language, StringComparer.Ordinal);
            hc.Add(HasOilPen);
            hc.Add(EraserMode);
            hc.Add(EraserStyle);
            hc.Add(EraserSizeBits);
            hc.Add(Pens.Length);
            for (int i = 0; i < Pens.Length; i++) hc.Add(Pens[i]);
            return hc.ToHashCode();
        }
    }

    public static uint PackArgb(byte a, byte r, byte g, byte b) =>
        ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    public static int HashCurve(PenPreset pen)
    {
        unchecked
        {
            if (pen.PressureResponse is { } pr)
            {
                int h = 37;
                h = h * 31 + BitConverter.SingleToInt32Bits(pr.Out0);
                h = h * 31 + BitConverter.SingleToInt32Bits(pr.Out100);
                h = h * 31 + BitConverter.SingleToInt32Bits(pr.Bend);
                return h;
            }
            if (pen.PressureCurve is { } pc)
            {
                int h = 19;
                h = h * 31 + pc.Count;
                for (int i = 0; i < pc.Count; i++)
                    h = h * 31 + BitConverter.SingleToInt32Bits(pc[i]);
                return h;
            }
            return 0;
        }
    }

    public static Signature Capture(
        IReadOnlyList<PenPreset>? pens,
        string? penQuality,
        string? dock,
        bool touchMode,
        bool darkTheme,
        uint pageGroundArgb,
        string? language,
        EraserMode eraserMode,
        EraserStyle eraserStyle,
        double eraserSize)
    {
        int count = pens?.Count ?? 0;
        var entries = count == 0 ? Array.Empty<PenEntry>() : new PenEntry[count];
        bool hasOil = false;
        for (int i = 0; i < count; i++)
        {
            var p = pens![i];
            if (p.Pen == PenType.Oil) hasOil = true;
            entries[i] = new PenEntry(
                p.Id,
                p.Name ?? "",
                p.Pen,
                p.Color ?? "",
                BitConverter.SingleToInt32Bits(p.Size),
                BitConverter.SingleToInt32Bits(p.Opacity),
                BitConverter.SingleToInt32Bits(p.Sens),
                BitConverter.SingleToInt32Bits(p.Stabiliser),
                HashCurve(p),
                PenRenderVersion.LatestRv(p.Pen));
        }
        double normEraserSize = double.IsFinite(eraserSize) && eraserSize != 0 ? eraserSize : 0.0;
        return new Signature(
            entries,
            PenRenderVersion.ParseQuality(penQuality),
            string.IsNullOrEmpty(dock) ? "Bottom" : dock,
            touchMode,
            darkTheme,
            pageGroundArgb,
            string.IsNullOrEmpty(language) ? "en" : language,
            hasOil,
            eraserMode,
            eraserStyle,
            BitConverter.DoubleToInt64Bits(normEraserSize));
    }

    public static bool NeedsRebuild(Signature? previous, Signature next) =>
        previous is null || !previous.Equals(next);
}
