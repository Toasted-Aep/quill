namespace Quill.Models;

/// <summary>ROUND 10 (CONCEPTS-REF 59.68, the owner's ruling of 2026-10-19): A BRAND-NEW LIBRARY
/// STARTS WITH THE INK PEN SELECTED, not the Oil/paint pen.
///
/// <para><b>What was wrong.</b> <c>MainWindow.SeedPens</c> seeded the Oil preset FIRST
/// (<c>OilBrush.SeedOilPreset</c>, a one-time seed meant to reach existing libraries) and only then
/// asked <c>Pens.Count &gt; 0</c> before seeding the first-run pens. On a fresh library the Oil seed
/// had already made the count 1, so the four first-run pens (Ink, Sky note, Red fountain, Marker)
/// were never added, Oil was <c>Pens[0]</c>, and the launch code
/// (<c>ApplyPreset(_library.Pens[0])</c>) selected it. Now the first-run pens are seeded first,
/// and the one-time Oil seed after them, so a fresh library holds Ink, Sky note, Red fountain,
/// Marker and Oil and starts on Ink.</para>
///
/// <para><b>Existing libraries are untouched.</b> A library that already has pens skips the
/// first-run seed whatever it holds (so its <c>Pens[0]</c>, its own choice, stays), and the Oil
/// seed is one-time (<c>OilPenSeeded</c>) and only appends.</para></summary>
public static class PenSeeding
{
    /// <summary>The pens a brand-new library starts with, Ink first.</summary>
    public static PenPreset[] FirstRunPens() => new[]
    {
        new PenPreset { Name = "Ink",          Pen = PenType.Standard,    Color = "#141413", Size = 3.5f, Sens = 1f },
        new PenPreset { Name = "Sky note",     Pen = PenType.Standard,    Color = "#6A9BCC", Size = 3.5f, Sens = 1f },
        new PenPreset { Name = "Red fountain", Pen = PenType.Fountain,    Color = "#D32F2F", Size = 5f,   Sens = 1.4f },
        new PenPreset { Name = "Marker",       Pen = PenType.Highlighter, Color = "#FBC02D", Size = 6f,   Sens = 1f },
    };

    /// <summary>The Oil preset the one-time seed adds.</summary>
    public static PenPreset OilPreset() => new()
    {
        Name = "Oil", Pen = PenType.Oil, Color = "#C1440E", Size = 14f, Sens = 1f,
    };

    /// <summary>The Charcoal preset the one-time pen-overhaul seed adds (CONCEPTS-REF 63).</summary>
    public static PenPreset CharcoalPreset() => new()
    {
        Name = "Charcoal", Pen = PenType.Charcoal, Color = "#2B2A29", Size = 8f, Sens = 1f,
    };

    /// <summary>The Airbrush preset the one-time pen-overhaul seed adds (CONCEPTS-REF 63).</summary>
    public static PenPreset AirbrushPreset() => new()
    {
        Name = "Airbrush", Pen = PenType.Airbrush, Color = "#3B6EA5", Size = 14f, Sens = 1f,
    };

    /// <summary>The whole seeding, in its order: first-run pens for a library with no pens, THEN the
    /// one-time Oil seed, the one-time Charcoal/Airbrush seed and the one-time marker seed (each only
    /// ever appends). A brand-new library does not get the three trial markers in its pen row: they are
    /// there to be compared by someone who already keeps pens, and the Brushes window has them anyway.</summary>
    public static void Seed(Library lib)
    {
        if (lib.Pens.Count == 0)
        {
            lib.Pens.AddRange(FirstRunPens());
            lib.TrialMarkersSeeded = true;
        }
        SeedOilOnce(lib);
        SeedOverhaulPensOnce(lib);
        SeedTrialMarkersOnce(lib);
    }

    /// <summary>One-time seed of Marker 1, 2 and 3 (CONCEPTS-REF 73). All three take the colour, size and
    /// response of the marker the library already keeps, so the only difference between them is the look.
    /// That marker itself is left exactly as it is.</summary>
    public static void SeedTrialMarkersOnce(Library lib)
    {
        if (lib.TrialMarkersSeeded) return;
        lib.TrialMarkersSeeded = true;
        var own = lib.Pens.FirstOrDefault(p => p.Pen == PenType.Marker);
        foreach (var (pen, name) in new[] { (PenType.Marker1, "Marker 1"), (PenType.Marker2, "Marker 2"), (PenType.Marker3, "Marker 3") })
        {
            if (lib.Pens.Any(p => p.Pen == pen)) continue;
            lib.Pens.Add(new PenPreset
            {
                Name = name, Pen = pen,
                Color = own?.Color ?? "#141413", Size = own?.Size ?? 8f, Sens = own?.Sens ?? 1f, Opacity = own?.Opacity ?? 1f,
                Stabiliser = own?.Stabiliser ?? 0f,
                // copies, never the same object: Settings edits a pen's curve in place
                PressureCurve = own?.PressureCurve?.ToList(),
                PressureResponse = own?.PressureResponse is { } r ? new PressureCurve2 { Out0 = r.Out0, Out100 = r.Out100, Bend = r.Bend } : null,
            });
        }
    }

    /// <summary>One-time seed of the Oil preset. Runs independently of the first-run seed, so
    /// libraries that already have pens (every existing user) still get the brush exactly once.</summary>
    public static void SeedOilOnce(Library lib)
    {
        if (lib.OilPenSeeded) return;
        lib.OilPenSeeded = true;
        if (lib.Pens.Any(p => p.Pen == PenType.Oil)) return;
        lib.Pens.Add(OilPreset());
    }

    /// <summary>One-time seed of the Charcoal and Airbrush presets (CONCEPTS-REF 63). Appends each
    /// preset at most once and never replaces or reorders <c>Pens[0]</c>.</summary>
    public static void SeedOverhaulPensOnce(Library lib)
    {
        if (lib.OverhaulPensSeeded) return;
        lib.OverhaulPensSeeded = true;
        if (!lib.Pens.Any(p => p.Pen == PenType.Charcoal))
            lib.Pens.Add(CharcoalPreset());
        if (!lib.Pens.Any(p => p.Pen == PenType.Airbrush))
            lib.Pens.Add(AirbrushPreset());
    }
}
