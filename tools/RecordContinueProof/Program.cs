using System.Security.Cryptography;
using System.Text.Json;
using Quill.Models;
using Quill.Services;
using Quill.Tools;

// CONCEPTS-REF 77 (OWNER RULING 2026-11-25): "The new recording just resumes from where the old recording ends."
// Exit code: the number of failing checks. --all prints the passing ones too; --no-sound leaves out part 6.

int failures = 0, passes = 0;
void Check(string label, bool ok, string detail = "")
{
    if (ok) passes++; else failures++;
    if (!ok || args.Contains("--all")) Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
}
async Task Section(string name, Func<Task> body)
{
    try { await body(); }
    catch (Exception ex) { Check($"section '{name}' ran to its end", false, $"{ex.GetType().Name}: {ex.Message} @ {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); }
}
static string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
static async Task<bool> Until(Func<bool> cond, int ms = 10000)
{
    var end = Environment.TickCount64 + ms;
    while (!cond()) { if (Environment.TickCount64 > end) return false; await Task.Delay(10); }
    return true;
}

string root = Path.Combine(Path.GetTempPath(), "quill-record-proof", Guid.NewGuid().ToString("N"));
string dir = Path.Combine(root, "data"), audio = Path.Combine(dir, "audio");
Directory.CreateDirectory(audio);
Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", dir);
if (!LibraryStore.Dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("ABORT: the store is not in the scratch folder: " + LibraryStore.Dir); return 99; }
string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "synccursors.json");
string? realBefore = File.Exists(real) ? Sha(real) : null;

static NotePage OnePage(string name) => new() { Name = name };
static Library LibOf(params NotePage[] pages)
{
    var sec = new Section { Name = "Section" };
    sec.Pages.AddRange(pages);
    var nb = new Notebook { Name = "Notebook" };
    nb.Sections.Add(sec);
    var lib = new Library();
    lib.Notebooks.Add(nb);
    return lib;
}
string Bytes(string name, int n) { var p = Path.Combine(audio, name); File.WriteAllBytes(p, new byte[n]); return p; }
static string Names(NotePage p) => string.Join(" ", PageAudio.Of(p).Select(x => $"{Path.GetFileName(x.File)}@{x.StartTicks}"));
static bool Save(Library lib) { LibraryStore.EnableSaving(); bool ok = LibraryStore.Save(lib); LibraryStore.Flush(); return ok; }
Library OnDisk() => JsonSerializer.Deserialize<Library>(File.ReadAllText(Path.Combine(dir, "library.json")))!;

// ---- 1. the list of parts ------------------------------------------------------------------------------------------------
await Section("parts", async () =>
{
    var p = OnePage("p");
    Check("a page with no recording has no parts", PageAudio.Of(p).Count == 0 && !PageAudio.Settle(p));
    p.AudioFile = @"X:\a\one.m4a"; p.AudioStartTicks = 100;
    string single = JsonSerializer.Serialize(p);
    Check("a page with ONE recording is written exactly as before: no word about parts", !single.Contains("AudioParts") && Names(p) == "one.m4a@100");
    PageAudio.Append(p, @"X:\a\two.m4a", 200);
    PageAudio.Append(p, @"X:\a\three.m4a", 300);
    Check("two continuations: three parts in order", Names(p) == "one.m4a@100 two.m4a@200 three.m4a@300", Names(p));
    Check("...and AudioFile and AudioStartTicks still name the FIRST part (what an older build plays)", p.AudioFile == @"X:\a\one.m4a" && p.AudioStartTicks == 100);
    Check("...and reading or settling it changes nothing", !PageAudio.Settle(p) && p.AudioParts!.Count == 3);
    var back = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(p))!;
    Check("the parts survive a save and a load", Names(back) == Names(p) && !PageAudio.Settle(back));

    var moved = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(p))!;
    moved.AudioFile = @"Y:\b\one.m4a";
    Check("a first part an older build re-pointed at a moved folder is the same part with the new path",
          PageAudio.Of(moved).Count == 3 && PageAudio.Of(moved)[0].File == @"Y:\b\one.m4a" && PageAudio.Settle(moved) && moved.AudioParts![0].File == @"Y:\b\one.m4a");

    var over = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(p))!;
    over.AudioFile = @"X:\a\four.m4a"; over.AudioStartTicks = 400;
    Check("a take an OLDER build recorded over the link becomes one more part; none of the others is lost",
          PageAudio.Settle(over) && Names(over) == "one.m4a@100 two.m4a@200 three.m4a@300 four.m4a@400" && over.AudioFile == @"X:\a\one.m4a" && over.AudioStartTicks == 100, Names(over));

    var sameName = OnePage("s"); sameName.AudioFile = @"X:\old\one.m4a"; sameName.AudioStartTicks = 100;
    PageAudio.Append(sameName, @"X:\old\two.m4a", 200);
    sameName.AudioFile = @"X:\new\one.m4a"; sameName.AudioStartTicks = 500;
    Check("a different recording that only has the same file NAME is not taken for the first part", PageAudio.Of(sameName).Count == 3, Names(sameName));

    string here = Bytes("found.m4a", 10), empty = Bytes("empty.m4a", 0);
    Check("a part is found by its path, else by its name in this library's audio folder, else not at all",
          PageAudio.Find(new AudioPart { File = here }, audio) == here && PageAudio.Find(new AudioPart { File = @"Q:\gone\found.m4a" }, audio) == here
          && PageAudio.Find(new AudioPart { File = @"Q:\gone\nowhere.m4a" }, audio) == null && PageAudio.Find(new AudioPart { File = empty }, audio) == null);

    var now = new DateTime(2026, 12, 25, 1, 2, 3, 4);
    string n1 = AudioRecorder.NextPartPath(audio, p.Id, now, _ => false);
    File.WriteAllBytes(n1, new byte[5]);
    string n2 = AudioRecorder.NextPartPath(audio, p.Id, now, _ => false);
    string n3 = AudioRecorder.NextPartPath(audio, p.Id, now, x => x == n2);
    Check("a new part never gets a file that holds audio or that an earlier take may still write to",
          Path.GetFileName(n1) == $"{p.Id}-take20261225-010203-004.m4a" && n2 != n1 && n3 != n2 && n3 != n1);
    Check("...and its name is one the load knows as a take of this page, newer than every numbered one",
          AudioTakeAdoption.TryParseTake(Path.GetFileName(n1), out var id, out var order) && id == p.Id
          && AudioTakeAdoption.TryParseTake($"{p.Id}-take999.m4a", out _, out var numbered) && order.CompareTo(numbered) > 0);
    File.Delete(n1);
    await Task.CompletedTask;
});

// ---- 2. where the ink sits ------------------------------------------------------------------------------------------------
await Section("timeline", async () =>
{
    long s = TimeSpan.TicksPerSecond, a = 1000 * s, b = 5000 * s;
    var one = AudioTimeline.Build(new[] { (a, (TimeSpan?)TimeSpan.FromSeconds(60)) })!;
    Check("one part: created minus start, before, inside and long after (as it always was)",
          new[] { -5L, 0, 30, 60, 100000 }.All(x => one.OffsetOf(a + x * s) == x * s));
    var two = AudioTimeline.Build(new[] { (a, (TimeSpan?)TimeSpan.FromSeconds(60)), (b, TimeSpan.FromSeconds(30)) })!;
    Check("ink of the first part keeps its moment", two.OffsetOf(a + 10 * s) == 10 * s && two.OffsetOf(a - s) < 0);
    Check("ink of the second part sits after the whole first part", two.OffsetOf(b) == 60 * s && two.OffsetOf(b + 7 * s) == 67 * s);
    Check("ink made between the two appears at the join", two.OffsetOf(a + 2000 * s) == 60 * s);
    Check("ink made after the second part comes after the end", two.OffsetOf(b + 500 * s) > 90 * s);
    var noTick = AudioTimeline.Build(new[] { (0L, (TimeSpan?)TimeSpan.FromSeconds(60)), (b, TimeSpan.FromSeconds(30)) })!;
    Check("a first part with no known start: the ink of the second part still follows, older ink always shows",
          noTick.OffsetOf(b + 7 * s) == 67 * s && noTick.OffsetOf(a) < 0 && noTick.FirstStartTicks == b);
    var parts = new List<AudioPart> { new() { File = "1", StartTicks = a }, new() { File = "2", StartTicks = b }, new() { File = "3", StartTicks = 9000 * s } };
    var (line, missing) = AudioTimeline.Of(parts, new[] { "1", null, "3" }, new TimeSpan?[] { TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(20) });
    Check("a part whose file is missing takes no time: the third follows the first, and one is reported missing",
          missing == 1 && line!.OffsetOf(9000 * s + 3 * s) == 63 * s && line.OffsetOf(b + 5 * s) == 60 * s, $"missing {missing}");
    var (late, none) = AudioTimeline.Of(parts, new[] { null, "2", "3" }, new TimeSpan?[] { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(20) });
    Check("the FIRST file missing: the others keep their own lengths", none == 1 && late!.OffsetOf(b + 5 * s) == 5 * s && late.OffsetOf(9000 * s + 3 * s) == 33 * s);
    var (_, bad) = AudioTimeline.Of(parts, new[] { "1", "2", "3" }, new TimeSpan?[] { TimeSpan.FromSeconds(60), null, TimeSpan.FromSeconds(20) });
    Check("a part that is there but does not open counts as missing too", bad == 1);
    Check("no known start at all: no timeline", AudioTimeline.Build(new[] { (0L, (TimeSpan?)TimeSpan.FromSeconds(60)) }) == null);
    Check("the clock shows hours from one hour up", TakeWords.Clock(TimeSpan.FromSeconds(7)) == "0:07" && TakeWords.Clock(TimeSpan.FromSeconds(59 * 60 + 5)) == "59:05" && TakeWords.Clock(TimeSpan.FromSeconds(3905)) == "1:05:05");
    await Task.CompletedTask;
});

// ---- 3. the take machine with a faked microphone ----------------------------------------------------------------------------
await Section("machine", async () =>
{
    var page = OnePage("Lecture");
    var other = OnePage("Other");
    var lib = LibOf(page, other);
    var rec = new AudioRecorder();
    var said = new List<string>();
    var decided = new List<RecordingTake>();
    int bytes = 500, changed = 0;
    bool finishThrows = false, startThrows = false, finishHangs = false;
    var hang = new TaskCompletionSource();
    var m = new TakeMachine(rec, new TakeHost
    {
        PathFor = (pg, inUse) => PageAudio.Of(pg).Count > 0 ? AudioRecorder.NextPartPath(audio, pg.Id, DateTime.Now, inUse) : AudioRecorder.NextTakePath(audio, pg.Id, inUse),
        StartDevice = path =>
        {
            if (startThrows) throw new InvalidOperationException("no microphone");
            File.WriteAllBytes(path, Array.Empty<byte>());
            rec.AttachStepsForTest(() => Task.CompletedTask, async () =>
            {
                if (bytes > 0) File.WriteAllBytes(path, Enumerable.Repeat((byte)said.Count, bytes).ToArray());
                if (finishHangs) await hang.Task;
                if (finishThrows) throw new IOException("There is not enough space on the disk.");
            }, () => { }, TimeSpan.FromSeconds(75));
            return Task.CompletedTask;
        },
        Render = v => { if (v.Status != null && (said.Count == 0 || said[^1] != v.Status)) said.Add(v.Status); },
        KeepOff = (pg, path) => KeptOffNotice.Keep(lib, pg.Id, path),
        Changed = () => changed++,
        Decided = decided.Add,
    });
    async Task Take(NotePage pg) { await m.Press(pg); await Task.Delay(3); await m.Press(pg); }

    await Take(page);
    string first = page.AudioFile!; long t1 = page.AudioStartTicks; string sha1 = Sha(first);
    Check("the first recording of a page is linked the way it always was", page.AudioParts == null && t1 != 0 && Path.GetFileName(first) == page.Id + ".m4a" && said[^1].StartsWith("Recording saved"));

    await m.Press(page);
    Check("Record on a page with a recording says it goes on", said[^1] == TakeWords.English(TakeWords.Continuing), said[^1]);
    Check("...and while it records, the page still has the first recording only", Names(page) == $"{page.Id}.m4a@{t1}");
    await Task.Delay(3);
    await m.Press(page);
    await Take(page);
    var parts = PageAudio.Of(page);
    Check("stopping adds the new part at the end, twice in a row", parts.Count == 3 && parts[0].File == first && parts[1].StartTicks > t1 && parts[2].StartTicks > parts[1].StartTicks, Names(page));
    Check("...the first recording's file, link and start are untouched", page.AudioFile == first && page.AudioStartTicks == t1 && Sha(first) == sha1);
    Check("...every part has a file of its own, with sound in it", parts.Select(x => x.File).Distinct().Count() == 3 && parts.All(x => new FileInfo(x.File).Length == 500));
    Check("...the page says how much was added", said[^1] == "Added 1:15 to this page's recording.", said[^1]);
    Check("...and the library is asked to save each time", changed == 3, changed.ToString());

    string before = Names(page);
    bytes = 0;
    await Take(page);
    Check("a continuation that caught nothing leaves the recording as it was", Names(page) == before && decided[^1].Outcome == TakeOutcome.Discarded && !File.Exists(decided[^1].Path));
    bytes = 500; startThrows = true;
    await m.Press(page);
    Check("a microphone that does not open leaves the recording as it was", Names(page) == before && m.Phase == TakePhase.Idle && said[^1].Contains("no microphone"));
    startThrows = false; finishThrows = true;
    await Take(page);
    Check("the disk filling up (the file cannot be finished): the recording stays as it was, the piece is kept on disk and noted for the next launch",
          Names(page) == before && decided[^1].Outcome == TakeOutcome.KeptOff && File.Exists(decided[^1].Path) && lib.KeptOffTakes!.Count == 1 && KeptOffNotice.Prepare(lib, audio) != null);
    finishThrows = false;

    await m.Press(page);
    await Task.Delay(3);
    rec.RaiseDeviceLostForTest("unplugged");
    bool idle = await Until(() => m.Phase == TakePhase.Idle);
    Check("the microphone going away: what was caught is added", idle && PageAudio.Of(page).Count == 4 && said[^1] == TakeMachine.MicLostKept, said[^1]);

    await m.Press(page);
    await m.PageVisit(other)!;
    Check("turning the page ends it and adds it to the page it was made on", PageAudio.Of(page).Count == 5 && PageAudio.Of(other).Count == 0);

    await m.Press(page);
    await Task.Delay(3);
    var verdict = m.StopForShutdown(StopReason.WindowClose, 4000);
    Check("closing Quill while it goes on adds what was caught before the last save", verdict.Action == ShutdownTakeAction.Commit && PageAudio.Of(page).Count == 6);

    before = Names(page);
    finishHangs = true;
    await m.Press(page);
    await Task.Delay(3);
    verdict = m.StopForShutdown(StopReason.SessionEnd, 200);
    Check("Windows shutting down while the end cannot be written: the recording is as it was, the piece is noted",
          verdict.Action == ShutdownTakeAction.Leave && Names(page) == before && lib.KeptOffTakes!.Count == 2, $"{verdict.Action} {lib.KeptOffTakes!.Count}");
    hang.SetResult(); finishHangs = false;
    Check("after all of that the first recording is still byte for byte the same", Sha(first) == sha1);

    // the first file cannot be found just now, a later part is good
    var gone = OnePage("gone"); gone.AudioFile = Path.Combine(audio, "not-here.m4a"); gone.AudioStartTicks = 50;
    var r = TakeCommit.Apply(gone, Bytes("g2.m4a", 9), 60, AudioRecorder.HasAudioContent, File.Delete, false);
    Check("a first file that is missing just now keeps its place at the front", r.Kind == TakeCommitKind.Committed && r.Continued && Names(gone) == "not-here.m4a@50 g2.m4a@60", Names(gone));
    var keep = TakeCommit.Apply(gone, Bytes("g3.m4a", 9), 70, AudioRecorder.HasAudioContent, File.Delete, false, finishFailed: true);
    Check("...and an unfinished piece is kept off it, because a later part is good", keep.Kind == TakeCommitKind.KeptOff && Names(gone) == "not-here.m4a@50 g2.m4a@60");
});

// ---- 4. a save, a load, a crash ----------------------------------------------------------------------------------------------
await Section("load", async () =>
{
    foreach (var f in Directory.GetFiles(audio)) File.Delete(f);
    var a = OnePage("A"); var b = OnePage("B"); var c = OnePage("C"); var d = OnePage("D");
    string A(string tail) => Bytes(a.Id + tail + ".m4a", 100);
    a.AudioFile = A(""); a.AudioStartTicks = 10;
    PageAudio.Append(a, A("-take20261225-010000-000"), 20);
    PageAudio.Append(a, A("-take20261225-020000-000"), 30);
    A("-take2");                                                   // an older take the page no longer shows
    b.AudioFile = Bytes(b.Id + ".m4a", 100); b.AudioStartTicks = 11;
    Bytes(b.Id + "-take20261225-030000-000.m4a", 77);             // Quill was killed while B went on
    c.AudioFile = @"Q:\old pc\audio\" + c.Id + ".m4a"; c.AudioStartTicks = 12; Bytes(c.Id + ".m4a", 100);
    PageAudio.Append(c, @"Q:\old pc\audio\" + c.Id + "-take20261225-040000-000.m4a", 22); Bytes(c.Id + "-take20261225-040000-000.m4a", 100);
    d.AudioFile = Bytes(d.Id + ".m4a", 100); d.AudioStartTicks = 13;
    PageAudio.Append(d, Bytes(d.Id + "-take20261225-050000-000.m4a", 100), 23);
    d.AudioFile = Bytes(d.Id + "-take2.m4a", 100); d.AudioStartTicks = 33;      // an older build recorded over D's link
    File.WriteAllText(Path.Combine(dir, "library.json"), JsonSerializer.Serialize(LibOf(a, b, c, d)));

    var lib = LibraryStore.Load();
    NotePage P(string n) => lib.Notebooks[0].Sections[0].Pages.First(x => x.Name == n);
    var r = LibraryStore.RecoveredTakes!;
    Check("a load gives every part back, in order", PageAudio.Of(P("A")).Select(x => x.StartTicks).SequenceEqual(new long[] { 10, 20, 30 }));
    Check("...and does not take a page's own later part for a stray recording", !r.Unattached.Any(u => u.PageName is "A" or "D"),
          string.Join(", ", r.Unattached.Select(u => u.PageName)));
    Check("a piece left by a crash is not joined by guess: the page keeps its recording, the file stays, and the next launch says so once",
          Names(P("B")) == $"{b.Id}.m4a@11" && r.Unattached.Count(u => u.PageName == "B") == 1 && lib.KeptOffTakes!.Count == 1 && KeptOffNotice.Prepare(lib, audio)!.Text.Contains("\"B\""));
    Check("the folder moved: the first part is re-linked and the list with it, and the other part is found by its name",
          PageAudio.Of(P("C")).Count == 2 && PageAudio.Of(P("C")).All(x => PageAudio.Find(x, audio) != null) && P("C").AudioFile == Path.Combine(audio, c.Id + ".m4a")
          && P("C").AudioParts![0].File == P("C").AudioFile && P("C").AudioStartTicks == 12, Names(P("C")));
    Check("what an older build recorded over the link is put at the end at the load, and saved", P("D").AudioStartTicks == 13 && P("D").AudioParts!.Select(x => x.StartTicks).SequenceEqual(new long[] { 13, 23, 33 }) && r.RecordsChanged);
    lib.KeptOffTakes!.Add(new KeptOffTake { PageId = a.Id, File = PageAudio.Of(P("A"))[2].File });
    Check("a piece that has become part of the page is not announced as kept off", KeptOffNotice.Prepare(lib, audio)!.Entries.Count == 1);

    int files = Directory.GetFiles(audio).Length;
    Check("a save works", Save(lib));
    Check("...and the file on disk holds every part", OnDisk().Notebooks[0].Sections[0].Pages.Select(Names).SequenceEqual(lib.Notebooks[0].Sections[0].Pages.Select(Names)));
    Check("no sound file was deleted by any of it", Directory.GetFiles(audio).Length == files);

    // the page that is not on screen: its cached bytes must be made again when a part is added
    LibraryStore.SetActivePage(P("B"));
    Save(lib);
    TakeCommit.Apply(P("A"), A("-take20261225-060000-000"), 40, AudioRecorder.HasAudioContent, File.Delete, false);
    Save(lib);
    Check("a part added to a page that is not on screen reaches the file", PageAudio.Of(OnDisk().Notebooks[0].Sections[0].Pages.First(x => x.Name == "A")).Count == 4);
    var trash = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(P("A")))!;
    Check("a page that goes through the trash comes back with every part", Names(trash) == Names(P("A")) && PageAudio.Of(trash).Count == 4);
    await Task.CompletedTask;
});

// ---- 5. another device --------------------------------------------------------------------------------------------------------
await Section("sync", async () =>
{
    var lib = LibraryStore.Load();
    var sec = lib.Notebooks[0].Sections[0];
    var page = sec.Pages.First(x => x.Name == "B");
    string myLog = Path.Combine(dir, $"oplog.{SyncLog.DeviceId}.jsonl");
    long lamport = 0;
    void PeerSends(string name, long t1, params (string File, long Ticks)[] rest)
    {
        // what the other device writes for a page: its hand-picked page fields
        var j = new Dictionary<string, object?> { ["Id"] = page.Id, ["Name"] = "B", ["Background"] = page.Background, ["Width"] = page.Width, ["Height"] = page.Height, ["AudioFile"] = name, ["AudioStartTicks"] = t1 };
        if (rest.Length > 0) j["AudioParts"] = rest.Prepend((name, t1)).Select(x => new Dictionary<string, object?> { ["File"] = x.Item1, ["StartTicks"] = x.Item2 }).ToList();
        File.AppendAllText(Path.Combine(dir, "oplog.peer1.jsonl"), JsonSerializer.Serialize(new { K = "pg", page.Id, Parent = sec.Id, J = JsonSerializer.Serialize(j), N = ++lamport, A = "peer1", Ts = 1L }) + "\n");
        SyncLog.MergeForeign(lib);
    }
    string mine = page.AudioFile!, own = Path.GetFileName(mine);
    Save(lib);
    PeerSends(mine, 11, (@"C:\peer\B-late.m4a", 500));
    Check("the other device went on with the recording: its part arrives", Names(page) == $"{own}@11 B-late.m4a@500", Names(page));
    PageAudio.Append(page, Bytes("B-mine.m4a", 5), 600);
    PeerSends(mine, 11, (@"C:\peer\B-late.m4a", 500), (@"C:\peer\B-later.m4a", 550));
    Check("both went on: every part of both, by time", Names(page) == $"{own}@11 B-late.m4a@500 B-later.m4a@550 B-mine.m4a@600", Names(page));
    PeerSends(mine, 11);
    Check("an older build on the other device, which sends no list, takes nothing away", PageAudio.Of(page).Count == 4);
    PeerSends(@"C:\peer\B-over.m4a", 700);
    Check("...and one that recorded over the link adds a part", Names(page).EndsWith("B-mine.m4a@600 B-over.m4a@700") && page.AudioStartTicks == 11, Names(page));

    int Lines() => File.ReadAllLines(myLog).Length;
    Save(lib);
    int n0 = Lines();
    Save(lib);
    Check("a merge that changed nothing more sends nothing back, so two devices never answer each other for ever", Lines() == n0);
    PageAudio.Append(page, Bytes("B-last.m4a", 5), 800);
    page.InvalidateSaveCache();
    Save(lib);
    var sent = File.ReadAllLines(myLog).Skip(n0).ToList();
    Check("a continued recording is sent to the other devices with all its parts", sent.Count == 1 && sent[0].Contains("B-last.m4a") && sent[0].Contains("B-late.m4a") && sent[0].Contains("AudioParts"), $"{sent.Count} line(s)");
    var single = sec.Pages.First(x => x.Name == "C"); single.AudioParts = null; single.InvalidateSaveCache(); n0 = Lines();
    Save(lib);
    Check("a page with one recording is sent without a word about parts", File.ReadAllLines(myLog).Skip(n0).ToList() is { Count: 1 } l && !l[0].Contains("AudioParts"));
    var layered = sec.Pages.First(x => x.Name == "A"); layered.Layers = new() { new Layer { Key = 1, Name = "Layer 1" }, new Layer { Key = 2, Name = "Layer 2" } }; layered.InvalidateSaveCache(); n0 = Lines();
    Save(lib);
    Check("a page with layers AND parts is sent with both", File.ReadAllLines(myLog).Skip(n0).ToList() is { Count: 1 } l2 && l2[0].Contains("AudioParts") && l2[0].Contains("Layer 2"));
    var plain = OnePage("plain"); plain.AudioFile = "x.m4a"; plain.AudioStartTicks = 5;
    PageAudio.TakeFromPeer(plain, new NotePage { AudioFile = "x.m4a", AudioStartTicks = 5, AudioParts = new() { new() { File = "x.m4a", StartTicks = 5 } } });
    Check("a list with one part in it is not kept: one recording is written the old way", plain.AudioFile == "x.m4a" && plain.AudioParts == null);
    PageAudio.TakeFromPeer(plain, new NotePage { AudioFile = "y.m4a", AudioStartTicks = 6 });
    Check("two pages that were never continued merge as before: the later word wins", plain.AudioFile == "y.m4a" && plain.AudioStartTicks == 6 && plain.AudioParts == null);
    await Task.CompletedTask;
});

// ---- 6. real sound: the player and the joiner ---------------------------------------------------------------------------------
if (!args.Contains("--no-sound")) await Section("sound", async () =>
{
    string s = Path.Combine(root, "sound"); Directory.CreateDirectory(s);
    string F(string n) => Path.Combine(s, n);
    var files = new List<string> { await Sound.Tone(F("1.m4a"), 440, 3), await Sound.Tone(F("2.m4a"), 880, 2), await Sound.Tone(F("3.m4a"), 1320, 2.5) };
    var shas = files.Select(Sha).ToList();
    var player = new AudioPlayer { Muted = true };
    int ended = 0; player.PlaybackEnded += () => Interlocked.Increment(ref ended);

    var lengths = await player.OpenAsync(files);
    double total = lengths.Sum(x => x!.Value.TotalSeconds);
    Check("the player gives each part's length and the whole", lengths.Length == 3 && Math.Abs(lengths[0]!.Value.TotalSeconds - 3) < 0.15 && Math.Abs(total - 7.5) < 0.3 && Math.Abs(player.Duration.TotalSeconds - total) < 0.001, $"{total:F3} s");
    Check("opening does not play, and it stands at the beginning", !player.IsPlaying && player.Position == TimeSpan.Zero && player.IsOpen);
    await Task.Delay(300);

    // through the first join
    player.SeekTo(TimeSpan.FromSeconds(2));
    player.PlaybackRate = 1.5;
    player.Play();
    var seen = new List<double>(); var sw = System.Diagnostics.Stopwatch.StartNew(); double last = 2, stood = 0, lastMove = 0, from = 0, fromAt = 0;
    while (sw.ElapsedMilliseconds < 5000 && player.Position.TotalSeconds < 4.8)
    {
        double p = player.Position.TotalSeconds; seen.Add(p);
        if (from == 0 && p > 3.3) { from = p; fromAt = sw.Elapsed.TotalSeconds; }
        if (p > last + 0.001) { if (last is > 2.8 and < 3.1) stood = Math.Max(stood, sw.Elapsed.TotalSeconds - lastMove); last = p; lastMove = sw.Elapsed.TotalSeconds; }
        await Task.Delay(10);
    }
    double speed = (player.Position.TotalSeconds - from) / (sw.Elapsed.TotalSeconds - fromAt);
    Check("playback runs through the join on its own and only forwards", player.IsPlaying && player.Position.TotalSeconds is > 4.7 and < 5.5 && seen.Zip(seen.Skip(1)).All(x => x.Second >= x.First - 0.05), $"{seen.Count} looks, at {player.Position.TotalSeconds:F2}");
    Check("the speed chosen stays the same after the join", player.PlaybackRate == 1.5 && speed is > 1.3 and < 1.7, $"{speed:F2}");
    Console.WriteLine($"note: the pause at a join is about {stood * 1000:F0} ms");

    player.SeekTo(TimeSpan.FromSeconds(6));
    await Until(() => player.Position.TotalSeconds > 6.1, 3000);
    Check("a jump into a later part goes on playing from there", player.IsPlaying && player.Position.TotalSeconds is > 6.05 and < 6.9, $"{player.Position.TotalSeconds:F2}");
    player.SeekTo(TimeSpan.FromSeconds(0.5));
    await Until(() => player.Position.TotalSeconds > 0.6, 3000);
    Check("a jump back into the first part too", player.IsPlaying && player.Position.TotalSeconds is > 0.55 and < 1.6, $"{player.Position.TotalSeconds:F2}");
    player.Pause(); await Task.Delay(200);
    var held = player.Position; await Task.Delay(300);
    Check("pause holds the place", !player.IsPlaying && player.Position == held);
    player.SeekTo(TimeSpan.FromSeconds(5.5)); await Task.Delay(500);
    Check("a jump while paused stays paused, at the new place", !player.IsPlaying && Math.Abs(player.Position.TotalSeconds - 5.5) < 0.1, $"{player.Position.TotalSeconds:F2}");
    player.SeekTo(TimeSpan.FromSeconds(1)); player.Play(); player.Pause(); await Task.Delay(500);
    Check("play then pause while a part is still opening ends paused", !player.IsPlaying);
    player.SeekTo(TimeSpan.FromSeconds(total - 0.5)); player.Play();
    Check("the end is told once, after the last part", await Until(() => ended > 0, 4000) && ended == 1);
    await Task.Delay(600);
    Check("...and it stands at the beginning again, not playing", ended == 1 && !player.IsPlaying && player.Position == TimeSpan.Zero, $"{player.Position.TotalSeconds:F2}, ended {ended}");
    player.Play();
    Check("...and plays from there", await Until(() => player.Position.TotalSeconds > 0.2, 3000) && player.Position.TotalSeconds < 1.5);

    string cut = F("cut.m4a"); File.WriteAllBytes(cut, File.ReadAllBytes(files[1])[..(int)(new FileInfo(files[1]).Length / 2)]);
    lengths = await player.OpenAsync(new[] { files[0], cut, files[2] });
    Check("a part that was cut off is passed over", lengths[0] != null && lengths[1] == null && lengths[2] != null && Math.Abs(player.Duration.TotalSeconds - 5.5) < 0.3, $"{player.Duration.TotalSeconds:F2}");
    player.SeekTo(TimeSpan.FromSeconds(2.7)); player.Play();
    Check("...and playback goes from the first to the third", await Until(() => player.Position.TotalSeconds > 3.6, 4000));
    bool threw = false; try { await player.OpenAsync(new[] { cut, cut }); } catch (InvalidOperationException) { threw = true; }
    Check("a recording with nothing playable says so and leaves no player", threw && !player.IsOpen);
    var racing = player.OpenAsync(files); await player.OpenAsync(new[] { files[1] });
    threw = false; try { await racing; } catch (OperationCanceledException) { threw = true; }
    Check("an open that a newer one overtook gives way", threw && player.IsOpen);
    await Task.Delay(300);
    ended = 0; player.Play();
    Check("one file alone plays to its end and tells it", await Until(() => ended == 1, 5000) && Math.Abs(player.Duration.TotalSeconds - 2) < 0.15);
    player.Dispose();
    Check("playing wrote to no part", files.Select(Sha).SequenceEqual(shas));

    // one file out of the parts
    string joined = F("joined.m4a");
    M4aJoiner.Join(files, joined);
    var sound = await Sound.Samples(joined);
    Check("the saved file is as long as the parts together", Math.Abs(M4aJoiner.LengthOf(joined)!.Value.TotalSeconds - total) < 0.01 && Math.Abs(sound.Length / 44100.0 - total) < 0.1, $"{sound.Length / 44100.0:F3} against {total:F3}");
    var jb = File.ReadAllBytes(joined);
    double Header(string box) { int at = jb.AsSpan().LastIndexOf(System.Text.Encoding.ASCII.GetBytes(box)) + 4; return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(jb.AsSpan(at + 16)) / (double)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(jb.AsSpan(at + 12)); }
    Check("...by every length written in it, so any player shows the right one", Math.Abs(Header("mdhd") - total) < 0.01 && Math.Abs(Header("mvhd") - total) < 0.01, $"{Header("mdhd"):F3} {Header("mvhd"):F3}");
    double p1 = Sound.Pitch(sound, 1), p2 = Sound.Pitch(sound, 3.7), p3 = Sound.Pitch(sound, 6);
    Check("...and holds their sound in order", Math.Abs(p1 - 440) < 6 && Math.Abs(p2 - 880) < 6 && Math.Abs(p3 - 1320) < 6, $"{p1} {p2} {p3} Hz");
    Check("joining wrote to no part", files.Select(Sha).SequenceEqual(shas));
    threw = false; try { M4aJoiner.Join(files, joined); } catch (IOException) { threw = true; }
    Check("a file that is there is never written over", threw && Math.Abs(M4aJoiner.LengthOf(joined)!.Value.TotalSeconds - total) < 0.01);

    string slow = await Sound.Tone(F("slow.m4a"), 600, 2, rate: 32000u);
    threw = false; try { M4aJoiner.Join(new[] { files[0], slow }, F("no.m4a")); } catch (NotSupportedException) { threw = true; }
    Check("parts with another sample rate are not forced into one file, and nothing is left behind", threw && !File.Exists(F("no.m4a")));
    player = new AudioPlayer { Muted = true };
    lengths = await player.OpenAsync(new[] { files[0], slow });
    player.SeekTo(TimeSpan.FromSeconds(2.7)); player.Play();
    Check("...but they play one after the other all the same", lengths.All(x => x != null) && await Until(() => player.Position.TotalSeconds > 3.5, 4000));
    player.Dispose();
    threw = false; try { M4aJoiner.Join(new[] { files[0], cut }, F("no.m4a")); } catch (InvalidDataException) { threw = true; }
    Check("a cut-off part is refused by the joiner", threw && !File.Exists(F("no.m4a")) && M4aJoiner.LengthOf(cut) == null);
    File.WriteAllText(F("name (2).m4a"), "");
    Check("saving part by part never writes over a file", M4aJoiner.FreeName(F("name.m4a"), 2) == F("name (3).m4a"));

    // a very long lecture: ten minutes, twelve times
    string ten = await Sound.Tone(F("ten.m4a"), 500, 600);
    var clock = System.Diagnostics.Stopwatch.StartNew();
    M4aJoiner.Join(Enumerable.Repeat(ten, 12).ToList(), F("two hours.m4a"));
    double took = clock.Elapsed.TotalSeconds;
    Check("two hours join in seconds", took < 20 && Math.Abs(M4aJoiner.LengthOf(F("two hours.m4a"))!.Value.TotalMinutes - 120) < 0.1, $"{took:F1} s, {new FileInfo(F("two hours.m4a")).Length >> 20} MB");
    player = new AudioPlayer { Muted = true };
    lengths = await player.OpenAsync(new[] { F("two hours.m4a"), files[1] });
    player.SeekTo(TimeSpan.FromSeconds(7199)); player.Play();
    Check("...and a part after two hours starts at the right place", await Until(() => player.Position.TotalSeconds > 7200.7, 6000) && player.Duration.TotalSeconds > 7201.5, $"{player.Position.TotalSeconds:F1} of {player.Duration.TotalSeconds:F1}");
    player.Dispose();
    Console.WriteLine($"note: two hours joined in {took:F1} s");
});

Check("the real sync state was not touched", (File.Exists(real) ? Sha(real) : null) == realBefore);
try { Directory.Delete(root, true); } catch { }
Console.WriteLine($"{passes} passed, {failures} failed");
return failures;
