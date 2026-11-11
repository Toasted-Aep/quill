using System.Text;
using System.Text.Json;
using Quill.Models;

namespace SyncSim.Sim;

/// <summary>The checks one scenario made. A scenario FAILS the way a test does when some
/// check is false; what the table records is WHICH checks are false, by id, so a known
/// defect that starts failing for a different reason is noticed.</summary>
internal sealed class Result
{
    public readonly List<(string Id, bool Ok, string Detail)> Checks = new();
    public readonly List<string> Notes = new();

    public void Check(string id, bool ok, string detail = "") => Checks.Add((id, ok, detail));
    public void Note(string s) => Notes.Add(s);

    public SortedSet<string> Failing => new(Checks.Where(c => !c.Ok).Select(c => c.Id), StringComparer.Ordinal);
    public IEnumerable<string> FailDetails => Checks.Where(c => !c.Ok).Select(c => c.Id + (c.Detail.Length > 0 ? ": " + c.Detail : ""));
}

/// <summary>Section 14.2's oracle, for the legacy build. Check ids:
/// conv (every running device projects byte-identically), lost (an acknowledged edit is
/// not everywhere), resurrect (something is alive after its last acknowledged delete),
/// integrity (a duplicate id, or an unreachable page), detached (the open page left the
/// tree), noquiesce (the world never settled), plus the scenario-specific ids.</summary>
internal static class Oracle
{
    private static string J(object o) => JsonSerializer.Serialize(o);

    /// <summary>The canonical text of a library: what sync is supposed to carry (a page\r\n    /// meta op carries CreatedTicks but Apply never copies it, so a page made on one device\r\n    /// has another CreatedTicks on its peers; that is a small defect of its own, noted in\r\n    /// docs/design/syncsim-stage0.md, and it is left out here so it does not mask the rest), in an
    /// order that does not depend on arrival order (sibling order is audit-listed D4 and
    /// the legacy build never syncs it, so it is not part of "equal").</summary>
    public static string Project(Library lib)
    {
        var sb = new StringBuilder();
        foreach (var nb in lib.Notebooks.OrderBy(n => n.Id))
        {
            sb.Append("nb ").Append(nb.Id).Append(' ').Append(J(new { nb.Name, nb.Color, nb.CoverEmoji, nb.Folder })).Append('\n');
            foreach (var sec in nb.Sections.OrderBy(s => s.Id))
            {
                sb.Append("sec ").Append(sec.Id).Append(" in ").Append(nb.Id).Append(' ').Append(J(new { sec.Name })).Append('\n');
                foreach (var p in sec.Pages.OrderBy(p => p.Id))
                {
                    sb.Append("pg ").Append(p.Id).Append(" in ").Append(sec.Id).Append(' ')
                      .Append(J(new { p.Name, p.Background, p.Grid, p.GridSpacing, p.PenRowVisible, p.Width, p.Height, p.AudioFile, p.AudioStartTicks, p.Layers }))
                      .Append('\n');
                    foreach (var s in p.Strokes.OrderBy(s => s.Id)) sb.Append("st ").Append(s.Id).Append(" on ").Append(p.Id).Append(' ').Append(J(s)).Append('\n');
                    foreach (var s in p.Shapes.OrderBy(s => s.Id)) sb.Append("sh ").Append(s.Id).Append(" on ").Append(p.Id).Append(' ').Append(J(s)).Append('\n');
                    foreach (var s in p.Texts.OrderBy(s => s.Id)) sb.Append("tx ").Append(s.Id).Append(" on ").Append(p.Id).Append(' ').Append(J(s)).Append('\n');
                    foreach (var s in p.Comments.OrderBy(s => s.Id)) sb.Append("cm ").Append(s.Id).Append(" on ").Append(p.Id).Append(' ').Append(J(s)).Append('\n');
                }
            }
        }
        return sb.ToString();
    }

    public static string Digest(Library lib) => Guard.Sha(Encoding.UTF8.GetBytes(Project(lib)))[..16];

    public static bool Present(LegacyDevice d, string key)
    {
        var id = Guid.Parse(key[(key.IndexOf(':') + 1)..]);
        return key.Split(':')[0] switch
        {
            "st" => d.FindStroke(id) != null,
            "sh" => d.FindShape(id) != null,
            "tx" => d.FindText(id) != null,
            "cm" => d.FindComment(id) != null,
            "pg" => d.InTree(id),
            "sec" => d.SecById(id) != null,
            "nb" => d.NbById(id) != null,
            _ => false,
        };
    }

    /// <summary>Every running device projects the same bytes.</summary>
    public static void Convergence(Result r, IEnumerable<LegacyDevice> devs)
    {
        var run = devs.Where(d => d.Running).ToList();
        if (run.Count < 2) return;
        var proj = run.Select(d => (d.Name, P: Project(d.Lib))).ToList();
        bool same = proj.All(p => p.P == proj[0].P);
        string detail = "";
        if (!same)
        {
            var a = proj[0]; var b = proj.First(p => p.P != a.P);
            var la = a.P.Split('\n').ToHashSet(); var lb = b.P.Split('\n').ToHashSet();
            var onlyA = la.Except(lb).Select(Short).Take(3); var onlyB = lb.Except(la).Select(Short).Take(3);
            detail = $"{a.Name} and {b.Name} differ; only on {a.Name}: [{string.Join(" | ", onlyA)}]; only on {b.Name}: [{string.Join(" | ", onlyB)}]";
        }
        r.Check("conv", same, detail);
    }

    private static string Short(string s) => s.Length > 70 ? s[..70] + "..." : s;

    /// <summary>No duplicate ids in any list, and each device's open page is still in the tree.</summary>
    public static void Integrity(Result r, IEnumerable<LegacyDevice> devs)
    {
        foreach (var d in devs.Where(d => d.Running))
        {
            var dup = new List<string>();
            void Dups<T>(string what, IEnumerable<T> xs, Func<T, Guid> id) => dup.AddRange(xs.GroupBy(id).Where(g => g.Count() > 1).Select(g => $"{what} {g.Key}"));
            Dups("nb", d.Lib.Notebooks, n => n.Id);
            Dups("sec", d.Lib.Notebooks.SelectMany(n => n.Sections), s => s.Id);
            Dups("pg", d.Pages, p => p.Id);
            foreach (var p in d.Pages)
            {
                Dups("st", p.Strokes, s => s.Id); Dups("sh", p.Shapes, s => s.Id);
                Dups("tx", p.Texts, s => s.Id); Dups("cm", p.Comments, s => s.Id);
            }
            r.Check("integrity", dup.Count == 0, dup.Count == 0 ? "" : $"{d.Name}: duplicate ids {string.Join(", ", dup.Take(3))}");
            if (d.CurPage != null)
                r.Check("detached", d.InTree(d.CurPage.Id), $"{d.Name}'s open page {d.CurPage.Id} is no longer in the library: edits made to it are never saved");
        }
    }

    /// <summary>The generic acknowledged-edit rules, by acknowledgement order: the last
    /// acknowledged action on a key decides. A delete means absent on every running
    /// device; an add or edit means present on every running device, and that the value
    /// (the element's properties or container's name) took effect everywhere.
    /// Failures are recorded under "lost" (missing or wrong value) and "resurrect" (alive after delete).</summary>
    public static void Acknowledged(Result r, World w, IEnumerable<LegacyDevice> devs, bool compareJson = true)
    {
        var run = devs.Where(d => d.Running).ToList();
        var lost = new List<string>(); var res = new List<string>();

        foreach (var g in w.Acts.GroupBy(a => a.Key))
        {
            var acts = g.ToList();
            var last = acts.OrderBy(a => a.AckSeq).ThenBy(a => a.Seq).Last();
            foreach (var d in run)
            {
                if (run.Any(x => x.Name == last.Dev) && !last.Acked)
                {
                    lost.Add($"{g.Key} on {last.Dev} was never acknowledged");
                    break;
                }

                bool present = Present(d, g.Key);
                if (last.Kind == "del" && present) res.Add($"{g.Key} on {d.Name}");
                else if (last.Kind != "del" && !present) lost.Add($"{g.Key} on {d.Name}");
                else if (compareJson && last.Kind != "del" && last.Json != null && present)
                {
                    var prefix = g.Key.Split(':')[0];
                    var id = Guid.Parse(g.Key[(g.Key.IndexOf(':') + 1)..]);
                    if (prefix is "st" or "sh" or "tx" or "cm")
                    {
                        object? o = prefix switch
                        {
                            "st" => d.FindStroke(id),
                            "sh" => d.FindShape(id),
                            "tx" => d.FindText(id),
                            _ => d.FindComment(id),
                        };
                        if (o != null && J(o) != last.Json) lost.Add($"{g.Key} on {d.Name}");
                    }
                    else if (prefix == "pg")
                    {
                        var pg = d.PageById(id);
                        if (pg != null)
                        {
                            if (last.Json.StartsWith("name="))
                            {
                                var expected = last.Json["name=".Length..];
                                if (pg.Name != expected) lost.Add($"{g.Key} on {d.Name} (expected '{expected}', got '{pg.Name}')");
                            }
                            else if (last.Json.StartsWith("{") && JsonSerializer.Deserialize<NotePage>(last.Json) is { } exp)
                            {
                                if (pg.Name != exp.Name) lost.Add($"{g.Key} on {d.Name} (expected '{exp.Name}', got '{pg.Name}')");
                            }
                        }
                    }
                    else if (prefix == "sec")
                    {
                        var sec = d.SecById(id);
                        if (sec != null)
                        {
                            if (last.Json.StartsWith("name="))
                            {
                                var expected = last.Json["name=".Length..];
                                if (sec.Name != expected) lost.Add($"{g.Key} on {d.Name} (expected '{expected}', got '{sec.Name}')");
                            }
                            else if (last.Json.StartsWith("{") && JsonSerializer.Deserialize<Section>(last.Json) is { } exp)
                            {
                                if (sec.Name != exp.Name) lost.Add($"{g.Key} on {d.Name} (expected '{exp.Name}', got '{sec.Name}')");
                            }
                        }
                    }
                    else if (prefix == "nb")
                    {
                        var nb = d.NbById(id);
                        if (nb != null)
                        {
                            if (last.Json.StartsWith("name="))
                            {
                                var expected = last.Json["name=".Length..];
                                if (nb.Name != expected) lost.Add($"{g.Key} on {d.Name} (expected '{expected}', got '{nb.Name}')");
                            }
                            else if (last.Json.StartsWith("{") && JsonSerializer.Deserialize<Notebook>(last.Json) is { } exp)
                            {
                                if (nb.Name != exp.Name) lost.Add($"{g.Key} on {d.Name} (expected '{exp.Name}', got '{nb.Name}')");
                            }
                        }
                    }
                }
            }
        }
        r.Check("lost", lost.Count == 0, lost.Count == 0 ? "" : $"{lost.Count} acknowledged edit(s) missing or wrong, e.g. {string.Join(", ", lost.Take(3))}");
        r.Check("resurrect", res.Count == 0, res.Count == 0 ? "" : $"{res.Count} item(s) alive after their last acknowledged delete, e.g. {string.Join(", ", res.Take(3))}");
    }
}
