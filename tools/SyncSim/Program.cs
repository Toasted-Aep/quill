using System.Reflection;
using SyncSim.Scenarios;
using SyncSim.Sim;

// tools/SyncSim - sync stage 0 (docs/design/sync-v2.md sections 12 and 14).
//
//   SyncSim                 run every row of the table of expected results
//   SyncSim --only AT-01    run the rows whose id starts with this
//   SyncSim --soak N        N seeds for each of the two soaks (default 150)
//   SyncSim --list          print the table and exit
//   SyncSim -v              print the checks behind every row
//
// Exit code 0 only when every row's result matches the table. PASS and XFAIL are matches;
// anything else prints FAIL. Gate scripts must check exit code 0 or regex ^FAIL\b (never
// a substring match on FAIL, which matches XFAIL). See docs/design/syncsim-stage0.md.

var argv = args.ToList();
string? only = null; bool verbose = false, list = false;
for (int i = 0; i < argv.Count; i++)
{
    if (argv[i] == "--only" && i + 1 < argv.Count) only = args[++i];
    else if (argv[i] == "--soak" && i + 1 < argv.Count) { Table.SafeSeeds = Table.FullSeeds = int.Parse(args[++i]); }
    else if (argv[i] == "-v") verbose = true;
    else if (argv[i] == "--list") list = true;
}

var control = typeof(Table).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Control")?.Value ?? "";
if (control.Length > 0) Console.WriteLine($"** NEGATIVE-CONTROL BUILD '{control}': the frozen legacy code is mutated in one place; the table below is the UNMUTATED expectation **");

var rows = Table.Rows.Where(r => only == null || r.Id.StartsWith(only, StringComparison.OrdinalIgnoreCase)).ToList();
if (Table.SafeSeeds == 0 && Table.FullSeeds == 0 && only == null)
{
    rows = rows.Where(r => !r.Id.StartsWith("SOAK")).ToList();
}
if (list)
{
    foreach (var r in rows) Console.WriteLine($"{(r.Xfail == null ? "PASS " : "XFAIL")}  {r.Id,-10} {r.Title}{(r.Xfail != null ? "  [" + string.Join(",", r.Xfail) + "]" : "")}");
    return 0;
}

Guard.Init("run-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Environment.ProcessId);
int pass = 0, xfail = 0, mismatch = 0;
var total = System.Diagnostics.Stopwatch.StartNew();
try
{
    Console.WriteLine($"SyncSim: {rows.Count} rows; scratch folder {Guard.Root}");
    foreach (var row in rows)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Result res;
        try { res = row.Run(); }
        catch (Exception ex)
        {
            mismatch++;
            Console.WriteLine($"FAIL   {row.Id,-10} {row.Title}");
            Console.WriteLine($"         an exception ended the row: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine($"         {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
            continue;
        }
        var failing = res.Failing;
        bool expectPass = row.Xfail == null;
        var expected = new SortedSet<string>(row.Xfail ?? Array.Empty<string>(), StringComparer.Ordinal);
        string t = $"({sw.Elapsed.TotalSeconds:0.0}s)";
        if (expectPass && failing.Count == 0) { pass++; Console.WriteLine($"PASS   {row.Id,-10} {row.Title} {t}"); }
        else if (!expectPass && failing.SetEquals(expected))
        {
            xfail++;
            Console.WriteLine($"XFAIL  {row.Id,-10} {row.Title} {t}");
            Console.WriteLine($"         known defect ({row.Ref}); breaks as expected on: {string.Join(", ", failing)}");
        }
        else
        {
            mismatch++;
            string got = failing.Count == 0 ? "PASS (a known defect did not show)" : "breaks on [" + string.Join(",", failing) + "]";
            string want = expectPass ? "PASS" : "XFAIL [" + string.Join(",", expected) + "]";
            Console.WriteLine($"FAIL   {row.Id,-10} {row.Title} {t}");
            Console.WriteLine($"         expected {want}; got {got}");
            foreach (var d in res.FailDetails) Console.WriteLine($"         - {d}");
        }
        if (verbose || (res.Notes.Count > 0 && (row.Id.StartsWith("SOAK") || verbose)))
            foreach (var n in res.Notes.Where(n => n.Length > 0)) Console.WriteLine($"         note: {n}");
        if (verbose)
            foreach (var c in res.Checks) Console.WriteLine($"         {(c.Ok ? "ok " : "no ")} {c.Id}{(c.Detail.Length > 0 && !c.Ok ? ": " + c.Detail : "")}");
    }
}
finally
{
    Guard.Cleanup();
}
Console.WriteLine();
Console.WriteLine($"results: {pass} PASS, {xfail} XFAIL, {mismatch} unexpected   ({total.Elapsed.TotalSeconds:0.0}s)");
Console.WriteLine(mismatch == 0 ? "every result matches the table of expected results" : "RESULTS DO NOT MATCH THE TABLE: see the FAIL lines above");
return mismatch == 0 ? 0 : 1;
