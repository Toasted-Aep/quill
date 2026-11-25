using System.Numerics;
using System.Text.Json;
using Quill.Models;
using Quill.Services;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

var allKinds = Enum.GetValues<GridKind>();
var allAtomicParts = new[]
{
    GridPart.Preset,
    GridPart.Spacing,
    GridPart.Divisions,
    GridPart.Vanishing,
    GridPart.Density,
    GridPart.Weight,
    GridPart.Colour,
    GridPart.Opacity,
    GridPart.Orientation,
    GridPart.Confine,
    GridPart.Angle,
};

// ---------------------------------------------------------------------------
// 1. Every GridKind resolves (IsPerspective, VpCount, AsGridType, DefaultAngle,
//    Title, RowLabel, Names)
// ---------------------------------------------------------------------------
Check("GridKind has 8 members", allKinds.Length == 8);

var expectedMeta = new Dictionary<GridKind, (bool Persp, int Vps, GridType Type, double DefAngle, string Title, string RowLabel, int NameCount)>
{
    [GridKind.Dot]        = (false, 0, GridType.Dotted,    30, "Dot Grid",       "Dot Grid",    0),
    [GridKind.Lined]      = (false, 0, GridType.Lines,     30, "Lined Paper",    "Lined Paper", 4),
    [GridKind.Graph]      = (false, 0, GridType.Square,    30, "Graph Paper",    "Graph Paper", 4),
    [GridKind.Isometric]  = (false, 0, GridType.Isometric, 30, "Isometric Grid", "Isometric",   2),
    [GridKind.Triangle]   = (false, 0, GridType.Triangle,  60, "Triangle Grid",  "Triangle",    2),
    [GridKind.OnePoint]   = (true,  1, GridType.None,      30, "1-Point",        "1-Point",     2),
    [GridKind.TwoPoint]   = (true,  2, GridType.None,      30, "2-Point",        "2-Point",     10),
    [GridKind.ThreePoint] = (true,  3, GridType.None,      30, "3-Point",        "3-Point",     10),
};

foreach (var kind in allKinds)
{
    var spec = new GridSpec { Kind = kind };
    var exp = expectedMeta[kind];
    Check($"[{kind}] IsPerspective == {exp.Persp} and VpCount == {exp.Vps}",
          spec.IsPerspective == exp.Persp && spec.VpCount == exp.Vps,
          $"IsPerspective={spec.IsPerspective}, VpCount={spec.VpCount}");
    Check($"[{kind}] AsGridType == {exp.Type}",
          spec.AsGridType == exp.Type,
          $"got={spec.AsGridType}");
    Check($"[{kind}] DefaultAngle == {exp.DefAngle}",
          GridSpec.DefaultAngle(kind) == exp.DefAngle,
          $"got={GridSpec.DefaultAngle(kind)}");
    Check($"[{kind}] Title == \"{exp.Title}\" and RowLabel == \"{exp.RowLabel}\"",
          GridPresets.Title(kind) == exp.Title && GridPresets.RowLabel(kind) == exp.RowLabel,
          $"Title=\"{GridPresets.Title(kind)}\", RowLabel=\"{GridPresets.RowLabel(kind)}\"");

    var names = GridPresets.Names(kind);
    bool namesOk = names.Count == exp.NameCount && (exp.NameCount == 0 || names[^1] == "Custom");
    Check($"[{kind}] Names count == {exp.NameCount} and ends with Custom when non-empty",
          namesOk,
          string.Join(", ", names));
}

// ---------------------------------------------------------------------------
// 2. Parts / Has / Shape / Apply round-trip
// ---------------------------------------------------------------------------
foreach (var kind in allKinds)
{
    GridPart mask = GridPresets.Parts(kind);
    GridPart rebuilt = GridPart.None;
    foreach (var part in allAtomicParts)
    {
        bool has = GridPresets.Has(kind, part);
        bool bitSet = (mask & part) != 0;
        if (has != bitSet)
            Check($"[{kind}] Has({part}) matches Parts bitmask", false, $"Has={has}, bitSet={bitSet}");
        if (has) rebuilt |= part;
    }
    Check($"[{kind}] Parts(kind) round-trips exactly with Has(kind, part) across all 11 flags",
          rebuilt == mask && !GridPresets.Has(kind, GridPart.None),
          $"Parts={mask}");
}

Check("Orientation is absent from Dot and Graph, and present on all other 6 kinds",
      !GridPresets.Has(GridKind.Dot, GridPart.Orientation) &&
      !GridPresets.Has(GridKind.Graph, GridPart.Orientation) &&
      GridPresets.Has(GridKind.Lined, GridPart.Orientation) &&
      GridPresets.Has(GridKind.Isometric, GridPart.Orientation) &&
      GridPresets.Has(GridKind.Triangle, GridPart.Orientation) &&
      GridPresets.Has(GridKind.OnePoint, GridPart.Orientation) &&
      GridPresets.Has(GridKind.TwoPoint, GridPart.Orientation) &&
      GridPresets.Has(GridKind.ThreePoint, GridPart.Orientation));

Check("Divisions is present only on Graph",
      allKinds.All(k => GridPresets.Has(k, GridPart.Divisions) == (k == GridKind.Graph)));

Check("Angle part matches GridLattice.Angled(kind) (Isometric and Triangle only)",
      allKinds.All(k => GridPresets.Has(k, GridPart.Angle) == GridLattice.Angled(k)) &&
      GridLattice.Angled(GridKind.Isometric) &&
      GridLattice.Angled(GridKind.Triangle) &&
      !GridLattice.Angled(GridKind.Graph));

Check("Vanishing and Density are present iff IsPerspective; Spacing is present iff !IsPerspective",
      allKinds.All(k =>
      {
          bool persp = new GridSpec { Kind = k }.IsPerspective;
          return GridPresets.Has(k, GridPart.Vanishing) == persp &&
                 GridPresets.Has(k, GridPart.Density) == persp &&
                 GridPresets.Has(k, GridPart.Spacing) == !persp;
      }));

// Lattice presets Apply + Shape() == null
foreach (var kind in allKinds.Where(k => !new GridSpec { Kind = k }.IsPerspective))
{
    var s = new GridSpec { Kind = kind };
    Check($"[{kind}] lattice spec.Shape() is null", s.Shape() == null);
}

{
    var lined = new GridSpec { Kind = GridKind.Lined };
    GridPresets.Apply(lined, "Narrow");
    Check("Apply(Lined, \"Narrow\") sets Spacing=22, Preset=\"Narrow\"", lined.Preset == "Narrow" && lined.Spacing == 22);
    GridPresets.Apply(lined, "Medium");
    Check("Apply(Lined, \"Medium\") sets Spacing=34, Preset=\"Medium\"", lined.Preset == "Medium" && lined.Spacing == 34);
    GridPresets.Apply(lined, "Wide");
    Check("Apply(Lined, \"Wide\") sets Spacing=52, Preset=\"Wide\"", lined.Preset == "Wide" && lined.Spacing == 52);
    lined.Spacing = 77;
    GridPresets.Apply(lined, "Custom");
    Check("Apply(Lined, \"Custom\") keeps custom Spacing=77", lined.Preset == "Custom" && lined.Spacing == 77);

    var graph = new GridSpec { Kind = GridKind.Graph };
    GridPresets.Apply(graph, "Square Grid");
    Check("Apply(Graph, \"Square Grid\") sets Spacing=32, Divisions=1", graph.Spacing == 32 && graph.Divisions == 1);
    GridPresets.Apply(graph, "10 / 100");
    Check("Apply(Graph, \"10 / 100\") sets Spacing=100, Divisions=10", graph.Spacing == 100 && graph.Divisions == 10);
    GridPresets.Apply(graph, "16 / 64");
    Check("Apply(Graph, \"16 / 64\") sets Spacing=96, Divisions=16", graph.Spacing == 96 && graph.Divisions == 16);
    graph.Spacing = 48; graph.Divisions = 6;
    GridPresets.Apply(graph, "Custom");
    Check("Apply(Graph, \"Custom\") keeps custom Spacing=48, Divisions=6", graph.Spacing == 48 && graph.Divisions == 6);

    var iso = new GridSpec { Kind = GridKind.Isometric, Spacing = 50, Angle = 45 };
    GridPresets.Apply(iso, "Isometric");
    Check("Apply(Isometric, \"Isometric\") resets Spacing=32, Angle=30", iso.Spacing == 32 && iso.Angle == 30);

    var tri = new GridSpec { Kind = GridKind.Triangle, Spacing = 50, Angle = 45 };
    GridPresets.Apply(tri, "Triangle");
    Check("Apply(Triangle, \"Triangle\") resets Spacing=32, Angle=60", tri.Spacing == 32 && tri.Angle == 60);
}

// Perspective presets: all 19 named presets resolve and round-trip through Apply -> Shape()
int namedPerspCount = 0;
foreach (var kind in new[] { GridKind.OnePoint, GridKind.TwoPoint, GridKind.ThreePoint })
{
    var spec = new GridSpec { Kind = kind };
    int vps = spec.VpCount;
    string defName = GridPresets.DefaultPreset(vps);
    Check($"[{kind}] DefaultPreset({vps}) == \"{defName}\" and is first in Names({kind})",
          GridPresets.Names(kind)[0] == defName);

    var defShape = GridPresets.Shape(kind, defName, vps);
    Check($"[{kind}] default preset \"{defName}\" resolves a non-null VpShape", defShape != null);

    foreach (var name in GridPresets.Names(kind))
    {
        GridPresets.Apply(spec, name);
        var shape = spec.Shape();
        bool shapeOk = shape != null &&
                       double.IsFinite(shape.HorizonF) &&
                       shape.VpXF.Length == (kind == GridKind.OnePoint ? 1 : 2) &&
                       shape.VpXF.All(double.IsFinite) &&
                       (kind == GridKind.ThreePoint
                           ? shape.ThirdXF is double tx && double.IsFinite(tx) &&
                             shape.ThirdYF is double ty && double.IsFinite(ty)
                           : shape.ThirdXF == null && shape.ThirdYF == null);
        Check($"[{kind}] preset \"{name}\" Apply -> Shape() resolves valid VpShape", shapeOk);
        if (name != "Custom") namedPerspCount++;
        else Check($"[{kind}] \"Custom\" preset falls back to DefaultPreset \"{defName}\" shape", ReferenceEquals(shape, defShape));
    }

    Check($"[{kind}] unknown preset name falls back to DefaultPreset \"{defName}\" shape",
          ReferenceEquals(GridPresets.Shape(kind, "NonExistentPreset", vps), defShape));
    Check($"[{kind}] GridPresets.Shape with vpCount=0 returns null",
          GridPresets.Shape(kind, defName, 0) == null);
}
Check("all 19 named perspective presets were verified (1 + 9 + 9)", namedPerspCount == 19);

// Spot-check exact measured fractions from the table in GridSpec.cs
{
    var s1 = GridPresets.Shape(GridKind.OnePoint, "1 Point", 1)!;
    Check("1 Point exact shape: HorizonF=0.4989, VpXF=[0.4998]",
          s1.HorizonF == 0.4989 && s1.VpXF.SequenceEqual(new[] { 0.4998 }) && s1.ThirdXF == null);

    var s2 = GridPresets.Shape(GridKind.TwoPoint, "1/2 Wide Below", 2)!;
    Check("2 Point '1/2 Wide Below' exact shape: HorizonF=1.1996, VpXF=[-0.5004, 0.9563]",
          s2.HorizonF == 1.1996 && s2.VpXF.SequenceEqual(new[] { -0.5004, 0.9563 }) && s2.ThirdXF == null);

    var s3 = GridPresets.Shape(GridKind.ThreePoint, "3/4 Ultrawide Below", 3)!;
    Check("3 Point '3/4 Ultrawide Below' exact shape: HorizonF=1.3365, VpXF=[-0.0967, 1.0895], Third=(0.4957, -0.4554)",
          s3.HorizonF == 1.3365 && s3.VpXF.SequenceEqual(new[] { -0.0967, 1.0895 }) &&
          s3.ThirdXF == 0.4957 && s3.ThirdYF == -0.4554);
}

// ---------------------------------------------------------------------------
// 3. Saved-page mapping: KindOf, FromPage, Clone, and JSON persistence
// ---------------------------------------------------------------------------
Check("KindOf(null) returns null", GridSpec.KindOf(null) == null);
Check("KindOf(new NotePage()) with GridType.None and no Perspective returns null",
      GridSpec.KindOf(new NotePage()) == null);

// Lattice KindOf mapping
foreach (var kind in new[] { GridKind.Dot, GridKind.Lined, GridKind.Graph, GridKind.Isometric, GridKind.Triangle })
{
    var p = new NotePage { Grid = new GridSpec { Kind = kind }.AsGridType };
    Check($"KindOf maps NotePage.Grid={p.Grid} back to {kind}", GridSpec.KindOf(p) == kind);
}

// Perspective KindOf mapping and precedence over NotePage.Grid
{
    var p1 = new NotePage { Grid = GridType.Square, Perspective = new PerspectiveDef { Vps = { new CanvasPoint(1, 2) } } };
    var p2 = new NotePage { Grid = GridType.Lines, Perspective = new PerspectiveDef { Vps = { new CanvasPoint(1, 2), new CanvasPoint(3, 4) } } };
    var p3 = new NotePage { Grid = GridType.Dotted, Perspective = new PerspectiveDef { Vps = { new CanvasPoint(1, 2), new CanvasPoint(3, 4), new CanvasPoint(5, 6) } } };
    Check("KindOf with 1 VP returns OnePoint (winning over Grid=Square)", GridSpec.KindOf(p1) == GridKind.OnePoint);
    Check("KindOf with 2 VPs returns TwoPoint (winning over Grid=Lines)", GridSpec.KindOf(p2) == GridKind.TwoPoint);
    Check("KindOf with 3 VPs returns ThreePoint (winning over Grid=Dotted)", GridSpec.KindOf(p3) == GridKind.ThreePoint);
}

// Zeroed / legacy saved page defaults in FromPage
{
    var legacy = new NotePage
    {
        GridPreset = null,
        GridSpacing = 0,
        GridDivisions = 0,
        GridWeight = 0,
        GridOpacity = 1,
        GridColor = null,
        GridAngle = 0,
        Perspective = null
    };
    var specIso = GridSpec.FromPage(legacy, GridKind.Isometric);
    var specTri = GridSpec.FromPage(legacy, GridKind.Triangle);
    Check("FromPage on zeroed legacy fields uses defaults (Preset=Custom, Spacing=32, Divisions=1, Weight=1, Density=24, Iso Angle=30, Tri Angle=60)",
          specIso.Preset == "Custom" && specIso.Spacing == 32 && specIso.Divisions == 1 &&
          specIso.Weight == 1 && specIso.Opacity == 1 && specIso.Angle == 30 && specIso.Density == 24 &&
          specTri.Angle == 60);

    // A new NotePage has GridAngle == 0 (unset), so FromPage resolves to DefaultAngle(kind):
    // 60 for Triangle, 30 for Isometric and every other kind.
    var freshPageTri = GridSpec.FromPage(new NotePage(), GridKind.Triangle);
    Check("FromPage(new NotePage(), GridKind.Triangle) returns Angle=60 (DefaultAngle)",
          freshPageTri.Angle == 60, $"got Angle={freshPageTri.Angle}");

    var nullPageTri = GridSpec.FromPage(null, GridKind.Triangle);
    Check("FromPage(null, GridKind.Triangle) returns Angle=60 (DefaultAngle)",
          nullPageTri.Angle == 60, $"got Angle={nullPageTri.Angle}");

    Check("new GridSpec { Kind = Triangle }.Angle defaults to 60 and Isometric defaults to 30",
          new GridSpec { Kind = GridKind.Triangle }.Angle == 60 &&
          new GridSpec { Kind = GridKind.Isometric }.Angle == 30);

    Check("FromPage(new NotePage(), kind) keeps Angle=30 for Isometric and all non-Triangle kinds",
          allKinds.Where(k => k != GridKind.Triangle)
                  .All(k => GridSpec.FromPage(new NotePage(), k).Angle == 30));

    // Saved-angle-kept: a page saved by today's build with GridAngle 30 must still show 30
    var savedTriMem = new NotePage { Grid = GridType.Triangle, GridAngle = 30 };
    var savedTriJson = JsonSerializer.Deserialize<NotePage>("{\"Grid\":5,\"GridAngle\":30}")!;
    var savedTriCustomJson = JsonSerializer.Deserialize<NotePage>("{\"Grid\":5,\"GridAngle\":45}")!;
    var savedTriUnsetJson = JsonSerializer.Deserialize<NotePage>("{\"Grid\":5}")!;
    Check("Saved page in-memory with GridAngle=30 keeps Angle=30 on Triangle grid",
          GridSpec.FromPage(savedTriMem, GridKind.Triangle).Angle == 30,
          $"got Angle={GridSpec.FromPage(savedTriMem, GridKind.Triangle).Angle}");
    Check("Saved page deserialized from JSON with GridAngle=30 keeps Angle=30 on Triangle grid",
          GridSpec.FromPage(savedTriJson, GridKind.Triangle).Angle == 30,
          $"got Angle={GridSpec.FromPage(savedTriJson, GridKind.Triangle).Angle}");
    Check("Saved page deserialized from JSON with custom GridAngle=45 keeps Angle=45 on Triangle grid",
          GridSpec.FromPage(savedTriCustomJson, GridKind.Triangle).Angle == 45,
          $"got Angle={GridSpec.FromPage(savedTriCustomJson, GridKind.Triangle).Angle}");
    Check("Saved page deserialized from JSON without GridAngle key resolves to DefaultAngle=60 on Triangle and 30 on Isometric",
          GridSpec.FromPage(savedTriUnsetJson, GridKind.Triangle).Angle == 60 &&
          GridSpec.FromPage(savedTriUnsetJson, GridKind.Isometric).Angle == 30);
}

// Opacity clamping in FromPage
{
    var pLow = new NotePage { GridOpacity = -0.25 };
    var pHigh = new NotePage { GridOpacity = 2.5 };
    Check("FromPage clamps GridOpacity to [0, 1]",
          GridSpec.FromPage(pLow, GridKind.Dot).Opacity == 0 &&
          GridSpec.FromPage(pHigh, GridKind.Dot).Opacity == 1);
}

// Full JSON serialize/deserialize round-trip stability across all 8 GridKinds
foreach (var kind in allKinds)
{
    var page = new NotePage
    {
        Grid = new GridSpec { Kind = kind }.AsGridType,
        GridPreset = GridPresets.Names(kind).FirstOrDefault() ?? "Custom",
        GridSpacing = 44,
        GridDivisions = 8,
        GridWeight = 2.5,
        GridOpacity = 0.65,
        GridColor = "#336699",
        GridAngle = kind == GridKind.Triangle ? 55 : 35,
        GridPortrait = true,
        GridConfine = true,
    };
    int vps = new GridSpec { Kind = kind }.VpCount;
    if (vps > 0)
    {
        page.Perspective = new PerspectiveDef { HorizonY = 120, RayCount = 36, HorizonAngle = 5 };
        for (int i = 0; i < vps; i++) page.Perspective.Vps.Add(new CanvasPoint(100 * i, 120));
    }

    string json = JsonSerializer.Serialize(page);
    var reloaded = JsonSerializer.Deserialize<NotePage>(json)!;
    var resolvedKind = GridSpec.KindOf(reloaded);
    var before = GridSpec.FromPage(page, kind);
    var after = GridSpec.FromPage(reloaded, resolvedKind!.Value);
    var cloned = after.Clone();
    after.Spacing = 999; // mutate original after Clone to prove independence

    bool stable = resolvedKind == kind &&
                  cloned.Kind == before.Kind &&
                  cloned.Preset == before.Preset &&
                  cloned.Spacing == before.Spacing &&
                  cloned.Divisions == before.Divisions &&
                  cloned.Weight == before.Weight &&
                  Math.Abs(cloned.Opacity - before.Opacity) < 1e-12 &&
                  cloned.Colour == before.Colour &&
                  cloned.Angle == before.Angle &&
                  cloned.Portrait == before.Portrait &&
                  cloned.Confine == before.Confine &&
                  cloned.Density == before.Density;
    Check($"[{kind}] saved NotePage JSON round-trip and Clone() preserve KindOf and every GridSpec field", stable);
}

// ---------------------------------------------------------------------------
// 4. GridLattice.cs: Families, FinestPerp, and Lines
// ---------------------------------------------------------------------------
{
    // At default angle (30 for Isometric, 60 for Triangle), all 3 families share Perp == spacing
    var isoFam = GridLattice.Families(GridKind.Isometric, 30, 40, portrait: false);
    Check("GridLattice.Families(Isometric, 30, 40, false) yields 3 families (90, +30, -30) all with Perp == 40",
          isoFam.Length == 3 &&
          isoFam[0].AngleDeg == 90f && Math.Abs(isoFam[0].Perp - 40f) < 1e-4f &&
          isoFam[1].AngleDeg == 30f && Math.Abs(isoFam[1].Perp - 40f) < 1e-4f &&
          isoFam[2].AngleDeg == -30f && Math.Abs(isoFam[2].Perp - 40f) < 1e-4f);

    var triFam = GridLattice.Families(GridKind.Triangle, 60, 40, portrait: false);
    Check("GridLattice.Families(Triangle, 60, 40, false) yields 3 families (0, +60, -60) all with Perp == 40",
          triFam.Length == 3 &&
          triFam[0].AngleDeg == 0f && Math.Abs(triFam[0].Perp - 40f) < 1e-4f &&
          triFam[1].AngleDeg == 60f && Math.Abs(triFam[1].Perp - 40f) < 1e-4f &&
          triFam[2].AngleDeg == -60f && Math.Abs(triFam[2].Perp - 40f) < 1e-4f);

    // Changing angle leaves straight family untouched (12.11 invariant)
    var iso15 = GridLattice.Families(GridKind.Isometric, 15, 40, portrait: false);
    var iso70 = GridLattice.Families(GridKind.Isometric, 70, 40, portrait: false);
    Check("GridLattice.Families(Isometric): changing angle leaves straight family at 90 deg and Perp=40",
          iso15[0] == iso70[0] && iso15[0].AngleDeg == 90f && iso15[0].Perp == 40f &&
          iso15[1].AngleDeg == 15f && iso70[1].AngleDeg == 70f);

    // Portrait flips all 3 families by +90 deg without changing Perp
    var isoPort = GridLattice.Families(GridKind.Isometric, 30, 40, portrait: true);
    Check("GridLattice.Families with portrait=true adds 90 deg to all 3 families and preserves Perp",
          isoPort[0].AngleDeg == 180f && isoPort[1].AngleDeg == 120f && isoPort[2].AngleDeg == 60f &&
          isoPort[0].Perp == isoFam[0].Perp && isoPort[1].Perp == isoFam[1].Perp);

    // Angle clamping [5, 85]
    var clampedLow = GridLattice.Families(GridKind.Isometric, -20, 32, false);
    var clampedHigh = GridLattice.Families(GridKind.Isometric, 150, 32, false);
    Check("GridLattice.Families clamps angleDeg to [MinAngle=5, MaxAngle=85]",
          clampedLow[1].AngleDeg == (float)GridLattice.MinAngle &&
          clampedHigh[1].AngleDeg == (float)GridLattice.MaxAngle);

    // FinestPerp matches minimum Perp across the 3 families and scales linearly with spacing
    foreach (var k in new[] { GridKind.Isometric, GridKind.Triangle })
    {
        foreach (var ang in new[] { 10.0, 30.0, 45.0, 60.0, 80.0 })
        {
            double finest1 = GridLattice.FinestPerp(k, ang, 25);
            double finest2 = GridLattice.FinestPerp(k, ang, 50);
            float minFam = GridLattice.Families(k, ang, 25, false).Min(f => f.Perp);
            if (Math.Abs(finest1 - minFam) > 1e-4 || Math.Abs(finest2 - 2 * finest1) > 1e-9)
                Check($"FinestPerp({k}, {ang})", false, $"finest1={finest1}, minFam={minFam}, finest2={finest2}");
        }
    }
    Check("GridLattice.FinestPerp equals Min(Families.Perp) and is linear in spacing across angles", true);

    // LineWalk enumeration
    var horizFam = new GridFamily(0f, 10f);
    var lines = new List<GridLine>();
    foreach (var ln in GridLattice.Lines(horizFam, new Vector2(0, 0), new Vector2(100, 50)))
        lines.Add(ln);
    Check("GridLattice.Lines(0 deg, Perp=10, 100x50) yields 6 horizontal lines at Y = 0, 10, 20, 30, 40, 50",
          lines.Count == 6 &&
          Math.Abs(lines[0].A.Y - 0f) < 1e-4f &&
          Math.Abs(lines[5].A.Y - 50f) < 1e-4f &&
          lines.All(l => Math.Abs(l.A.Y - l.B.Y) < 1e-4f && Math.Abs(l.B.X - l.A.X - 100f) < 1e-4f));

    // Cap = 40000 budget safety against infinite loop on dense/huge frame
    int count = 0;
    foreach (var _ in GridLattice.Lines(new GridFamily(30f, 0f), new Vector2(0, 0), new Vector2(1e6f, 1e6f)))
        count++;
    Check("GridLattice.Lines enforces Cap=40000 budget on extreme inputs and never hangs",
          count == 40000, $"count={count}");
}

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0
    ? $"ALL {log.Count} CHECKS PASSED"
    : $"{failures} OF {log.Count} CHECK(S) FAILED");

return failures == 0 ? 0 : 1;
