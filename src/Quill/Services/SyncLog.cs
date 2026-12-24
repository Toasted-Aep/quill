using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quill.Models;

namespace Quill.Services;

/// <summary>
/// Staged collaboration (docs/COLLABORATION-PLAN.md):
/// Stage 0 — operation log: every save diffs the library against an in-memory
/// shadow and appends element-level upsert/delete ops to a per-device
/// oplog.[deviceId].jsonl next to the library (crash recovery + change history).
/// Stage 1 — synced-folder sharing: on a timer, ops appended by OTHER devices
/// (their oplog files arriving via OneDrive/Dropbox/any synced folder) are
/// applied to the local library, element-level last-writer-wins by apply order.
/// Per-actor read cursors live in %LOCALAPPDATA% so they never sync.
/// Compaction — a log only ever needs the LATEST op per element, so once a log
/// passes a size threshold it is rewritten keeping one op per id (tombstones
/// included: dropping them would resurrect deleted elements on peers that never
/// saw the delete). Surviving ops keep their original lamport order, so replay
/// semantics are unchanged. The rewrite goes to a temp file in the same
/// directory and is swapped in with File.Replace — the live log is never
/// truncated in place. Each rewrite bumps a generation counter carried in a
/// header line; peers whose stored byte offset predates that generation reset to
/// offset 0 and filter by the per-actor lamport high-water mark instead.
/// </summary>
public static class SyncLog
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    private const string HeaderKind = "_h";
    // Compact once a log passes this; checked after an append, not every save.
    private const long CompactThresholdBytes = 2L * 1024 * 1024;

    private sealed class Op
    {
        public string K { get; set; } = "";     // nb | sec | pg | st | sh | tx | cm | _h (header)
        public Guid Id { get; set; }
        public Guid Parent { get; set; }        // section->notebook, page->section, element->page
        public string? J { get; set; }          // full entity JSON (null = delete)
        public long N { get; set; }             // per-device lamport
        public string A { get; set; } = "";     // actor (device id)
        public long Ts { get; set; }
        // header only; omitted from ordinary ops so compaction doesn't inflate every line
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public long G { get; set; }             // compaction generation
    }

    private sealed class Cursors
    {
        public Dictionary<string, long> Offsets { get; set; } = new();   // actor -> byte offset
        // actor -> highest lamport applied from that actor. Survives compaction of
        // the peer's log, which byte offsets do not.
        public Dictionary<string, long> Seen { get; set; } = new();
        // actor -> compaction generation the stored offset belongs to
        public Dictionary<string, long> Gens { get; set; } = new();
        public long Lamport { get; set; }
    }

    // don't re-attempt compaction on every save once a log is legitimately large
    private static long _compactFloor = CompactThresholdBytes;

    private readonly record struct EntityKey(string Kind, Guid Id);

    private delegate void EntityVisitor(EntityKey key, Guid parent, ReadOnlySpan<byte> utf8);

    // entity-key -> UTF-8 FNV-1a content hash; what this device believes was last persisted.
    // Purely in-memory (rebuilt by Initialize and MergeForeign, never written to disk).
    private static readonly Dictionary<EntityKey, long> _shadow = new();
    private static readonly HashSet<EntityKey> _seen = new();
    // Speed round 2, step F7b: per-page and container index of _shadow so incremental
    // saves scan ONLY pages that were rebuilt instead of all 23,000+ entities.
    private static readonly Dictionary<Guid, List<EntityKey>> _pageKeys = new();
    private static readonly HashSet<Guid> _nbIds = new();
    private static readonly HashSet<Guid> _secIds = new();
    private static readonly HashSet<Guid> _pgIds = new();
    private static WeakReference<Library>? _shadowLib;
    private static bool _shadowIndexValid;
    internal static bool LastOnSavedUsedIncremental { get; private set; }
    internal static int LastOnSavedScannedPages { get; private set; }
    private static ArrayBufferWriter<byte> _buf = new(64 * 1024);
    private static Utf8JsonWriter? _writer;
    private const int MaxRetainedBufBytes = 2 * 1024 * 1024;
    private static Cursors _cursors = new();
    private static string? _deviceId;
    private static readonly object _lock = new();

    /// <summary>Where this device's per-actor state lives. Normally
    /// %LOCALAPPDATA%\Quill — deliberately NOT the data folder, because these
    /// are per-machine read cursors and a synced copy of them would be wrong.
    ///
    /// <para><b>Under QUILL_DATA_FOLDER it moves inside the data folder, and
    /// that is a data-safety fix rather than a convenience.</b> The variable is
    /// how an isolated instance says "I am a test" (LibraryStore.EnvFolder's own
    /// remarks), and LibraryStore.Save calls OnSaved unconditionally — so a
    /// headless harness that saves used to overwrite the REAL user's
    /// synccursors.json from its own empty in-memory copy, resetting the read
    /// offset for every peer. The roadmap's unowned "SyncLog replay" risk names
    /// exactly that: a lost cursor triggers a full replay that can resurrect
    /// erased strokes. tools/VeilRoundTrip had been doing it on every run.</para>
    ///
    /// <para>An isolated folder is a temp folder that nothing syncs, so the
    /// reason these files live outside the data folder does not apply there.
    /// The real app has no QUILL_DATA_FOLDER set and is completely
    /// unchanged.</para></summary>
    private static string StateDir => LibraryStore.IsIsolated
        ? LibraryStore.Dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill");

    private static string CursorPath => Path.Combine(StateDir, "synccursors.json");

    /// <summary>§39: writes one small state file the way library.json is
    /// written - scratch file, forced to the platter, then swapped in under a
    /// NAMED backup. This is <c>LibraryStore.WriteTemp</c> + <c>PromoteTemp</c>,
    /// which item 4.1 already applied to the oplog compaction swap; those two
    /// are private to <c>LibraryStore</c>, so the pattern is followed rather
    /// than called.
    ///
    /// <para><b>Why these files earn it.</b> <c>File.WriteAllText</c> TRUNCATES
    /// the destination and then writes into it, so there is a window in which
    /// the live file is short or empty. For synccursors.json a torn read is
    /// caught and answered with an EMPTY cursor set, which sets every peer's
    /// offset back to 0 and replays their whole log - re-applying upserts the
    /// user later erased. For deviceid.txt it is worse: a device that forgets
    /// its id stops recognising <c>oplog.[its own id].jsonl</c> as its own and
    /// replays its ENTIRE history at itself. High severity, low likelihood,
    /// and the likelihood was the only thing keeping it quiet.</para>
    ///
    /// <para>The <c>.tmp</c> and <c>.bak</c> names sit outside the
    /// <c>oplog.*.jsonl</c> glob <c>MergeForeign</c> scans, so even under
    /// isolation - where StateDir IS the data folder - neither can ever be
    /// picked up as a peer's log. Same reasoning as 4.1.</para>
    ///
    /// <para>It throws on failure rather than swallowing: every caller is
    /// already inside a try that treats a failed cursor write as "no cursor
    /// update this round", which is safe - the cursor stays where it was and
    /// the same ops are re-examined next pass, where the lamport high-water
    /// mark skips them.</para></summary>
    private static void WriteStateAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var sw = new StreamWriter(fs))
            {
                sw.Write(text);
                sw.Flush();       // StreamWriter buffer + encoder -> the FileStream
                fs.Flush(true);   // to the physical disk, not just the OS cache
            }
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
            else File.Move(tmp, path);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>§39: the cursor state, from the live file or from the backup
    /// the swap above leaves behind; null when neither can be read.
    ///
    /// <para>The backup is a slightly OLDER cursor, never a torn one, and an
    /// older cursor is safe in a way that a missing one is not: every op is an
    /// idempotent upsert-or-delete keyed by id, and <c>MergeForeign</c> skips
    /// anything with <c>N &lt;= seen</c>, so a stale offset re-reads a few ops
    /// and applies none of them twice. A MISSING cursor is offset 0 AND seen 0,
    /// which applies all of them - that is the resurrection this item
    /// names.</para>
    ///
    /// <para>Null still means "no cursor", which on a genuinely first run is
    /// correct: a device that has never merged SHOULD read its peers from the
    /// top. What this recovers is the case where a cursor existed and was
    /// lost, which is the only case where replay is wrong.</para></summary>
    private static Cursors? ReadCursors()
    {
        foreach (var p in new[] { CursorPath, CursorPath + ".bak" })
        {
            try
            {
                if (!File.Exists(p)) continue;
                if (JsonSerializer.Deserialize<Cursors>(File.ReadAllText(p)) is { } c) return c;
            }
            catch { }
        }
        return null;
    }

    public static string DeviceId
    {
        get
        {
            if (_deviceId != null) return _deviceId;
            try
            {
                var path = Path.Combine(StateDir, "deviceid.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path)) _deviceId = File.ReadAllText(path).Trim();
                // §39: minting a fresh Guid here is what makes a lost id
                // catastrophic - this device stops recognising its own oplog and
                // replays its whole history at itself. The backup left by the
                // atomic write below holds a REAL previous id for this machine,
                // which reconnects it to that log instead.
                if (string.IsNullOrEmpty(_deviceId) && File.Exists(path + ".bak"))
                    _deviceId = File.ReadAllText(path + ".bak").Trim();
                if (string.IsNullOrEmpty(_deviceId))
                {
                    _deviceId = Guid.NewGuid().ToString("N")[..12];
                    WriteStateAtomic(path, _deviceId);
                }
            }
            catch { _deviceId ??= "local"; }
            return _deviceId!;
        }
    }

    private static string OplogPath => Path.Combine(LibraryStore.Dir, $"oplog.{DeviceId}.jsonl");

    private static long FnvUtf8Step(long h, ReadOnlySpan<byte> bytes)
    {
        unchecked
        {
            for (int i = 0; i < bytes.Length; i++) { h ^= bytes[i]; h *= 1099511628211; }
            return h;
        }
    }

    private static long FnvUtf8(ReadOnlySpan<byte> bytes) =>
        FnvUtf8Step(unchecked((long)14695981039346656037UL), bytes);

    private static long FnvUtf8(in ReadOnlySequence<byte> seq)
    {
        long h = unchecked((long)14695981039346656037UL);
        foreach (var mem in seq) h = FnvUtf8Step(h, mem.Span);
        return h;
    }

    private static string DecodeUtf8(in ReadOnlySequence<byte> seq)
    {
        if (seq.IsSingleSegment) return Encoding.UTF8.GetString(seq.FirstSpan);
        byte[] tmp = ArrayPool<byte>.Shared.Rent((int)seq.Length);
        try
        {
            seq.CopyTo(tmp);
            return Encoding.UTF8.GetString(tmp, 0, (int)seq.Length);
        }
        finally { ArrayPool<byte>.Shared.Return(tmp); }
    }

    private static ReadOnlySpan<byte> SerializeEntityUtf8<T>(T value)
    {
        _buf.Clear();
        if (_writer == null)
            _writer = new Utf8JsonWriter(_buf, new JsonWriterOptions { Indented = Opts.WriteIndented, Encoder = Opts.Encoder });
        else
            _writer.Reset(_buf);
        JsonSerializer.Serialize(_writer, value, Opts);
        _writer.Flush();
        return _buf.WrittenSpan;
    }

    private static void TrimBufferIfLarge()
    {
        if (_buf.Capacity > MaxRetainedBufBytes)
        {
            _buf = new ArrayBufferWriter<byte>(64 * 1024);
            _writer?.Dispose();
            _writer = null;
        }
        else
        {
            _buf.Clear();
        }
    }

    // page metadata WITHOUT elements or per-device view state
    // CONCEPTS-REF 18.10. An element op serialises the WHOLE element, so
    // LayerKey rides along for free - but this list is hand-picked, and a peer
    // that received the keys without the layers they name would resolve every
    // one of them to the base layer and flatten the drawing.
    //
    // Two shapes rather than one optional field: a page with no layers must
    // hash to EXACTLY what it hashed to before layers existed, or the first
    // save after upgrading emits one page op per page in the library for no
    // reason at all.
    //
    // ActiveLayer is deliberately NOT here. It is per-user UI state - which
    // layer this person is drawing on - and syncing it would make one machine's
    // layer selection jump under the other's hand.
    //
    // CONCEPTS-REF 77.3: the parts of a continued recording go out the same way,
    // and only for a page that has them.
    private static ReadOnlySpan<byte> PageMetaUtf8(NotePage p) =>
        p.AudioParts is { Count: > 0 }
            ? p.Layers is { Count: > 0 }
                ? SerializeEntityUtf8(new
                  { p.Id, p.Name, p.CreatedTicks, p.Background, p.Grid, p.GridSpacing, p.PenRowVisible, p.Width, p.Height, p.AudioFile, p.AudioStartTicks, p.AudioParts, p.Layers })
                : SerializeEntityUtf8(new
                  { p.Id, p.Name, p.CreatedTicks, p.Background, p.Grid, p.GridSpacing, p.PenRowVisible, p.Width, p.Height, p.AudioFile, p.AudioStartTicks, p.AudioParts })
        : p.Layers is { Count: > 0 }
            ? SerializeEntityUtf8(new
              { p.Id, p.Name, p.CreatedTicks, p.Background, p.Grid, p.GridSpacing, p.PenRowVisible, p.Width, p.Height, p.AudioFile, p.AudioStartTicks, p.Layers })
            : SerializeEntityUtf8(new
              { p.Id, p.Name, p.CreatedTicks, p.Background, p.Grid, p.GridSpacing, p.PenRowVisible, p.Width, p.Height, p.AudioFile, p.AudioStartTicks });

    private static ReadOnlySpan<byte> NbMetaUtf8(Notebook n) => SerializeEntityUtf8(new { n.Id, n.Name, n.Color, n.CoverEmoji, n.Folder });
    private static ReadOnlySpan<byte> SecMetaUtf8(Section s) => SerializeEntityUtf8(new { s.Id, s.Name });

    private static void VisitEntities(Library lib, EntityVisitor visit)
    {
        foreach (var nb in lib.Notebooks)
        {
            visit(new EntityKey("nb", nb.Id), Guid.Empty, NbMetaUtf8(nb));
            foreach (var sec in nb.Sections)
            {
                visit(new EntityKey("sec", sec.Id), nb.Id, SecMetaUtf8(sec));
                foreach (var pg in sec.Pages)
                {
                    visit(new EntityKey("pg", pg.Id), sec.Id, PageMetaUtf8(pg));
                    foreach (var s in pg.Strokes) visit(new EntityKey("st", s.Id), pg.Id, SerializeEntityUtf8(s));
                    foreach (var s in pg.Shapes) visit(new EntityKey("sh", s.Id), pg.Id, SerializeEntityUtf8(s));
                    foreach (var t in pg.Texts) visit(new EntityKey("tx", t.Id), pg.Id, SerializeEntityUtf8(t));
                    foreach (var c in pg.Comments) visit(new EntityKey("cm", c.Id), pg.Id, SerializeEntityUtf8(c));
                }
            }
        }
    }

    private static void PopulateIndexFromLibrary(Library lib)
    {
        _pageKeys.Clear();
        _nbIds.Clear();
        _secIds.Clear();
        _pgIds.Clear();
        bool dup = false;
        var allKeys = new HashSet<EntityKey>();
        foreach (var nb in lib.Notebooks)
        {
            if (!_nbIds.Add(nb.Id)) dup = true;
            allKeys.Add(new EntityKey("nb", nb.Id));
            foreach (var sec in nb.Sections)
            {
                if (!_secIds.Add(sec.Id)) dup = true;
                allKeys.Add(new EntityKey("sec", sec.Id));
                foreach (var pg in sec.Pages)
                {
                    if (!_pgIds.Add(pg.Id)) dup = true;
                    allKeys.Add(new EntityKey("pg", pg.Id));
                    var list = new List<EntityKey>(pg.Strokes.Count + pg.Texts.Count + pg.Shapes.Count + pg.Comments.Count);
                    foreach (var s in pg.Strokes) { var k = new EntityKey("st", s.Id); if (!allKeys.Add(k)) dup = true; list.Add(k); }
                    foreach (var t in pg.Texts) { var k = new EntityKey("tx", t.Id); if (!allKeys.Add(k)) dup = true; list.Add(k); }
                    foreach (var s in pg.Shapes) { var k = new EntityKey("sh", s.Id); if (!allKeys.Add(k)) dup = true; list.Add(k); }
                    foreach (var c in pg.Comments) { var k = new EntityKey("cm", c.Id); if (!allKeys.Add(k)) dup = true; list.Add(k); }
                    _pageKeys[pg.Id] = list;
                }
            }
        }
        _shadowLib = new WeakReference<Library>(lib);
        _shadowIndexValid = !dup;
    }

    /// <summary>Prime the shadow from the freshly loaded library WITHOUT
    /// emitting ops — only edits made after launch are logged.</summary>
    public static void Initialize(Library lib)
    {
        lock (_lock)
        {
            _shadow.Clear();
            VisitEntities(lib, static (key, _, utf8) => _shadow[key] = FnvUtf8(utf8));
            PopulateIndexFromLibrary(lib);
            TrimBufferIfLarge();
            _cursors = ReadCursors() ?? new Cursors();
        }
    }

    /// <summary>Stage 0: called after each library save — append ops for
    /// everything that changed since the previous save. Hashes each entity's
    /// UTF-8 JSON on a reusable buffer and decodes to a string only when the
    /// entity actually changed, avoiding ~100+ MB of per-save string garbage.</summary>
    public static void OnSaved(Library lib) => OnSaved(lib, default);

    /// <summary>Same op-log diff as <see cref="OnSaved(Library)"/>, reusing the
    /// UTF-8 bytes <see cref="LibraryStore.Save"/> just serialised so strokes,
    /// shapes, texts and comments are scanned and hashed in one pass instead of
    /// being serialised a second time. When <see cref="LibraryStore"/> performed an
    /// incremental save (F7b), scans ONLY the pages that were rebuilt and skips
    /// clean pages completely; falls back to full scan whenever anything is uncertain.</summary>
    internal static void OnSaved(Library lib, ReadOnlySequence<byte> libraryUtf8)
    {
        lock (_lock)
        {
            _seen.Clear();
            StringBuilder? sb = null;
            long ts = DateTime.UtcNow.Ticks;

            bool incremental = TryDiffIncremental(lib, libraryUtf8, ts, ref sb, out int scannedPages);
            if (incremental)
            {
                LastOnSavedUsedIncremental = true;
                LastOnSavedScannedPages = scannedPages;
            }
            else
            {
                LastOnSavedUsedIncremental = false;
                bool scanned = !libraryUtf8.IsEmpty && TryDiffFromLibraryUtf8(lib, libraryUtf8, ts, ref sb);
                if (!scanned)
                {
                    _seen.Clear();
                    sb = null;
                    VisitEntities(lib, (key, parent, utf8) =>
                    {
                        _seen.Add(key);
                        long h = FnvUtf8(utf8);
                        if (_shadow.TryGetValue(key, out long prev) && prev == h) return;
                        _shadow[key] = h;
                        sb ??= new StringBuilder();
                        string json = Encoding.UTF8.GetString(utf8);
                        sb.AppendLine(JsonSerializer.Serialize(new Op { K = key.Kind, Id = key.Id, Parent = parent, J = json, N = ++_cursors.Lamport, A = DeviceId, Ts = ts }, Opts));
                    });
                }

                if (_shadow.Count > _seen.Count)
                {
                    var gone = new List<EntityKey>(_shadow.Count - _seen.Count);
                    foreach (var k in _shadow.Keys)
                        if (!_seen.Contains(k)) gone.Add(k);
                    foreach (var k in gone)
                    {
                        _shadow.Remove(k);
                        sb ??= new StringBuilder();
                        sb.AppendLine(JsonSerializer.Serialize(new Op { K = k.Kind, Id = k.Id, J = null, N = ++_cursors.Lamport, A = DeviceId, Ts = ts }, Opts));
                    }
                }
                PopulateIndexFromLibrary(lib);
                LastOnSavedScannedPages = _pgIds.Count;
            }
            _seen.Clear();
            TrimBufferIfLarge();
            if (sb == null || sb.Length == 0) return;
            try
            {
                File.AppendAllText(OplogPath, sb.ToString());
                WriteStateAtomic(CursorPath, JsonSerializer.Serialize(_cursors, Opts));
            }
            catch { }
            CompactIfNeeded();
        }
    }

    private static bool TryDiffIncremental(
        Library lib, in ReadOnlySequence<byte> libraryUtf8, long ts, ref StringBuilder? sb, out int scannedPages)
    {
        scannedPages = 0;
        if (!LibraryStore.TryConsumeIncrementalInfo(lib, libraryUtf8, out var rebuiltPages) || rebuiltPages == null)
            return false;
        if (!_shadowIndexValid || _shadowLib == null || !_shadowLib.TryGetTarget(out var shadowTarget) || !ReferenceEquals(shadowTarget, lib))
            return false;

        var liveNbIds = new HashSet<Guid>(lib.Notebooks.Count);
        var liveSecIds = new HashSet<Guid>();
        var livePgIds = new HashSet<Guid>();
        var pendingUpserts = new List<(EntityKey Key, Guid Parent, long Hash, byte[]? PageBuf, int Start, int Len, string? MetaJson)>();
        var updatedPageKeys = new List<(Guid PageId, List<EntityKey> Keys)>();
        var deletedKeys = new List<EntityKey>();

        void QueueMeta(EntityKey key, Guid parent, ReadOnlySpan<byte> utf8)
        {
            long h = FnvUtf8(utf8);
            if (_shadow.TryGetValue(key, out long prev) && prev == h) return;
            pendingUpserts.Add((key, parent, h, null, 0, 0, Encoding.UTF8.GetString(utf8)));
        }

        bool ScanElementArray<T>(ref Utf8JsonReader reader, byte[] pageBuf, List<T> list, string kind, Guid pageId,
            Func<T, Guid> getId, HashSet<EntityKey>? oldKeysSet, HashSet<EntityKey> pgSeen, List<EntityKey> pgKeys)
        {
            if (reader.TokenType == JsonTokenType.Null) return list == null || list.Count == 0;
            if (reader.TokenType != JsonTokenType.StartArray) return false;
            int idx = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) return idx == list.Count;
                if (idx >= list.Count) return false;
                int start = (int)reader.TokenStartIndex;
                reader.Skip();
                int end = (int)reader.BytesConsumed;
                var key = new EntityKey(kind, getId(list[idx]));
                if (!pgSeen.Add(key)) return false;
                if ((oldKeysSet == null || !oldKeysSet.Contains(key)) && _shadow.ContainsKey(key))
                    return false; // key belongs to another page (duplicate/moved element) -> full scan
                pgKeys.Add(key);
                long h = FnvUtf8(pageBuf.AsSpan(start, end - start));
                if (!_shadow.TryGetValue(key, out long prev) || prev != h)
                    pendingUpserts.Add((key, pageId, h, pageBuf, start, end - start, null));
                idx++;
            }
            return false;
        }

        try
        {
            foreach (var nb in lib.Notebooks)
            {
                if (!liveNbIds.Add(nb.Id)) return false;
                QueueMeta(new EntityKey("nb", nb.Id), Guid.Empty, NbMetaUtf8(nb));
                foreach (var sec in nb.Sections)
                {
                    if (!liveSecIds.Add(sec.Id)) return false;
                    QueueMeta(new EntityKey("sec", sec.Id), nb.Id, SecMetaUtf8(sec));
                    foreach (var pg in sec.Pages)
                    {
                        if (!livePgIds.Add(pg.Id)) return false;
                        QueueMeta(new EntityKey("pg", pg.Id), sec.Id, PageMetaUtf8(pg));

                        bool hasExisting = _pageKeys.TryGetValue(pg.Id, out var oldKeys);
                        if (!rebuiltPages.Contains(pg) && hasExisting) continue;

                        byte[]? pageBuf = pg._saveCacheBuf;
                        int pageLen = pg._saveCacheLen;
                        if (pageBuf == null || pageLen <= 0 || pageLen > pageBuf.Length) return false;

                        scannedPages++;
                        HashSet<EntityKey>? oldKeysSet = hasExisting && oldKeys != null ? new HashSet<EntityKey>(oldKeys) : null;
                        var pgSeen = new HashSet<EntityKey>(pg.Strokes.Count + pg.Texts.Count + pg.Shapes.Count + pg.Comments.Count);
                        var pgKeys = new List<EntityKey>(pg.Strokes.Count + pg.Texts.Count + pg.Shapes.Count + pg.Comments.Count);

                        var reader = new Utf8JsonReader(pageBuf.AsSpan(0, pageLen), isFinalBlock: true, state: default);
                        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
                        bool sawSt = false, sawTx = false, sawSh = false, sawCm = false;
                        while (reader.Read())
                        {
                            if (reader.TokenType == JsonTokenType.EndObject) break;
                            if (reader.TokenType != JsonTokenType.PropertyName) return false;
                            if (reader.ValueTextEquals("Strokes"u8))
                            {
                                sawSt = true;
                                if (!reader.Read() || !ScanElementArray(ref reader, pageBuf, pg.Strokes, "st", pg.Id, static s => s.Id, oldKeysSet, pgSeen, pgKeys)) return false;
                            }
                            else if (reader.ValueTextEquals("Texts"u8))
                            {
                                sawTx = true;
                                if (!reader.Read() || !ScanElementArray(ref reader, pageBuf, pg.Texts, "tx", pg.Id, static t => t.Id, oldKeysSet, pgSeen, pgKeys)) return false;
                            }
                            else if (reader.ValueTextEquals("Shapes"u8))
                            {
                                sawSh = true;
                                if (!reader.Read() || !ScanElementArray(ref reader, pageBuf, pg.Shapes, "sh", pg.Id, static sh => sh.Id, oldKeysSet, pgSeen, pgKeys)) return false;
                            }
                            else if (reader.ValueTextEquals("Comments"u8))
                            {
                                sawCm = true;
                                if (!reader.Read() || !ScanElementArray(ref reader, pageBuf, pg.Comments, "cm", pg.Id, static c => c.Id, oldKeysSet, pgSeen, pgKeys)) return false;
                            }
                            else
                            {
                                if (!reader.Read()) return false;
                                reader.Skip();
                            }
                        }
                        if (!sawSt || !sawTx || !sawSh || !sawCm) return false;

                        if (oldKeys != null)
                        {
                            for (int i = 0; i < oldKeys.Count; i++)
                                if (!pgSeen.Contains(oldKeys[i])) deletedKeys.Add(oldKeys[i]);
                        }
                        updatedPageKeys.Add((pg.Id, pgKeys));
                    }
                }
            }
        }
        catch { return false; }

        // Deleted containers (and every element belonging to a deleted page).
        foreach (var id in _nbIds)
            if (!liveNbIds.Contains(id)) deletedKeys.Add(new EntityKey("nb", id));
        foreach (var id in _secIds)
            if (!liveSecIds.Contains(id)) deletedKeys.Add(new EntityKey("sec", id));
        List<Guid>? gonePgIds = null;
        foreach (var id in _pgIds)
        {
            if (livePgIds.Contains(id)) continue;
            gonePgIds ??= new List<Guid>();
            gonePgIds.Add(id);
            deletedKeys.Add(new EntityKey("pg", id));
            if (_pageKeys.TryGetValue(id, out var goneElems))
                for (int i = 0; i < goneElems.Count; i++)
                    deletedKeys.Add(goneElems[i]);
        }

        // Commit all upserts, deletes, and index updates atomically.
        for (int i = 0; i < pendingUpserts.Count; i++)
        {
            var item = pendingUpserts[i];
            _shadow[item.Key] = item.Hash;
            sb ??= new StringBuilder();
            string json = item.MetaJson ?? Encoding.UTF8.GetString(item.PageBuf!, item.Start, item.Len);
            sb.AppendLine(JsonSerializer.Serialize(new Op { K = item.Key.Kind, Id = item.Key.Id, Parent = item.Parent, J = json, N = ++_cursors.Lamport, A = DeviceId, Ts = ts }, Opts));
        }
        for (int i = 0; i < deletedKeys.Count; i++)
        {
            var k = deletedKeys[i];
            if (!_shadow.Remove(k)) continue;
            sb ??= new StringBuilder();
            sb.AppendLine(JsonSerializer.Serialize(new Op { K = k.Kind, Id = k.Id, J = null, N = ++_cursors.Lamport, A = DeviceId, Ts = ts }, Opts));
        }

        if (gonePgIds != null)
            for (int i = 0; i < gonePgIds.Count; i++)
                _pageKeys.Remove(gonePgIds[i]);
        for (int i = 0; i < updatedPageKeys.Count; i++)
            _pageKeys[updatedPageKeys[i].PageId] = updatedPageKeys[i].Keys;

        _nbIds.Clear(); foreach (var id in liveNbIds) _nbIds.Add(id);
        _secIds.Clear(); foreach (var id in liveSecIds) _secIds.Add(id);
        _pgIds.Clear(); foreach (var id in livePgIds) _pgIds.Add(id);
        return true;
    }

    private static bool TryDiffFromLibraryUtf8(Library lib, ReadOnlySequence<byte> libraryUtf8, long ts, ref StringBuilder? sb)
    {
        // Fast structural scan over the UTF-8 JSON just written for `lib`.
        // Notebooks/Sections/Pages metadata still uses the hand-picked *MetaUtf8 helpers
        // (~100 tiny objects, < 1 ms); Strokes/Shapes/Texts/Comments reuse the exact
        // UTF-8 slices already inside libraryUtf8 so we never serialise 1M+ points twice.
        // Because we only mutate _shadow after confirming the whole scan matched, a
        // structural mismatch cleanly returns false without corrupting _shadow.
        var pending = new List<(EntityKey Key, Guid Parent, long Hash, ReadOnlySequence<byte> Slice, string? MetaJson)>();
        var tail = libraryUtf8;
        long tailOffset = 0;

        static ReadOnlySequence<byte> TakeSlice(ref ReadOnlySequence<byte> tail, ref long tailOffset, long start, long end)
        {
            long advance = start - tailOffset;
            if (advance > 0) { tail = tail.Slice(advance); tailOffset = start; }
            long len = end - start;
            var slice = tail.Slice(0, len);
            tail = tail.Slice(len);
            tailOffset = end;
            return slice;
        }

        void QueueMeta(EntityKey key, Guid parent, ReadOnlySpan<byte> utf8)
        {
            _seen.Add(key);
            long h = FnvUtf8(utf8);
            if (_shadow.TryGetValue(key, out long prev) && prev == h) return;
            pending.Add((key, parent, h, default, Encoding.UTF8.GetString(utf8)));
        }

        bool ReadElementArray<T>(ref Utf8JsonReader reader, List<T> list, string kind, Guid pageId, Func<T, Guid> getId)
        {
            if (reader.TokenType == JsonTokenType.Null) return list == null || list.Count == 0;
            if (reader.TokenType != JsonTokenType.StartArray) return false;
            int idx = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) return idx == list.Count;
                if (idx >= list.Count) return false;
                long start = reader.TokenStartIndex;
                reader.Skip();
                long end = reader.BytesConsumed;
                var slice = TakeSlice(ref tail, ref tailOffset, start, end);
                var key = new EntityKey(kind, getId(list[idx]));
                _seen.Add(key);
                long h = FnvUtf8(slice);
                if (!_shadow.TryGetValue(key, out long prev) || prev != h)
                    pending.Add((key, pageId, h, slice, null));
                idx++;
            }
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(libraryUtf8, isFinalBlock: true, state: default);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;

            bool sawNotebooks = false;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) break;
                if (reader.TokenType != JsonTokenType.PropertyName) return false;
                if (reader.ValueTextEquals("Notebooks"u8))
                {
                    sawNotebooks = true;
                    if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return false;
                    int ni = 0;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray) break;
                        if (reader.TokenType != JsonTokenType.StartObject || ni >= lib.Notebooks.Count) return false;
                        var nb = lib.Notebooks[ni++];
                        QueueMeta(new EntityKey("nb", nb.Id), Guid.Empty, NbMetaUtf8(nb));

                        bool sawSections = false;
                        while (reader.Read())
                        {
                            if (reader.TokenType == JsonTokenType.EndObject) break;
                            if (reader.TokenType != JsonTokenType.PropertyName) return false;
                            if (reader.ValueTextEquals("Sections"u8))
                            {
                                sawSections = true;
                                if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return false;
                                int si = 0;
                                while (reader.Read())
                                {
                                    if (reader.TokenType == JsonTokenType.EndArray) break;
                                    if (reader.TokenType != JsonTokenType.StartObject || si >= nb.Sections.Count) return false;
                                    var sec = nb.Sections[si++];
                                    QueueMeta(new EntityKey("sec", sec.Id), nb.Id, SecMetaUtf8(sec));

                                    bool sawPages = false;
                                    while (reader.Read())
                                    {
                                        if (reader.TokenType == JsonTokenType.EndObject) break;
                                        if (reader.TokenType != JsonTokenType.PropertyName) return false;
                                        if (reader.ValueTextEquals("Pages"u8))
                                        {
                                            sawPages = true;
                                            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return false;
                                            int pi = 0;
                                            while (reader.Read())
                                            {
                                                if (reader.TokenType == JsonTokenType.EndArray) break;
                                                if (reader.TokenType != JsonTokenType.StartObject || pi >= sec.Pages.Count) return false;
                                                var pg = sec.Pages[pi++];
                                                QueueMeta(new EntityKey("pg", pg.Id), sec.Id, PageMetaUtf8(pg));

                                                bool sawSt = false, sawTx = false, sawSh = false, sawCm = false;
                                                while (reader.Read())
                                                {
                                                    if (reader.TokenType == JsonTokenType.EndObject) break;
                                                    if (reader.TokenType != JsonTokenType.PropertyName) return false;
                                                    if (reader.ValueTextEquals("Strokes"u8))
                                                    {
                                                        sawSt = true;
                                                        if (!reader.Read() || !ReadElementArray(ref reader, pg.Strokes, "st", pg.Id, static s => s.Id)) return false;
                                                    }
                                                    else if (reader.ValueTextEquals("Texts"u8))
                                                    {
                                                        sawTx = true;
                                                        if (!reader.Read() || !ReadElementArray(ref reader, pg.Texts, "tx", pg.Id, static t => t.Id)) return false;
                                                    }
                                                    else if (reader.ValueTextEquals("Shapes"u8))
                                                    {
                                                        sawSh = true;
                                                        if (!reader.Read() || !ReadElementArray(ref reader, pg.Shapes, "sh", pg.Id, static sh => sh.Id)) return false;
                                                    }
                                                    else if (reader.ValueTextEquals("Comments"u8))
                                                    {
                                                        sawCm = true;
                                                        if (!reader.Read() || !ReadElementArray(ref reader, pg.Comments, "cm", pg.Id, static c => c.Id)) return false;
                                                    }
                                                    else
                                                    {
                                                        if (!reader.Read()) return false;
                                                        reader.Skip();
                                                    }
                                                }
                                                if (!sawSt || !sawTx || !sawSh || !sawCm) return false;
                                            }
                                            if (pi != sec.Pages.Count) return false;
                                        }
                                        else
                                        {
                                            if (!reader.Read()) return false;
                                            reader.Skip();
                                        }
                                    }
                                    if (!sawPages) return false;
                                }
                                if (si != nb.Sections.Count) return false;
                            }
                            else
                            {
                                if (!reader.Read()) return false;
                                reader.Skip();
                            }
                        }
                        if (!sawSections) return false;
                    }
                    if (ni != lib.Notebooks.Count) return false;
                }
                else
                {
                    if (!reader.Read()) return false;
                    reader.Skip();
                }
            }
            if (!sawNotebooks) return false;
        }
        catch { return false; }

        // Commit all detected changes atomically after the whole scan succeeded.
        for (int i = 0; i < pending.Count; i++)
        {
            var item = pending[i];
            _shadow[item.Key] = item.Hash;
            sb ??= new StringBuilder();
            string json = item.MetaJson ?? DecodeUtf8(item.Slice);
            sb.AppendLine(JsonSerializer.Serialize(new Op { K = item.Key.Kind, Id = item.Key.Id, Parent = item.Parent, J = json, N = ++_cursors.Lamport, A = DeviceId, Ts = ts }, Opts));
        }
        return true;
    }

    /// <summary>Reads the generation from a log's header line (0 = never compacted).
    /// Leaves the stream position undefined; callers seek afterwards.</summary>
    private static long ReadGeneration(FileStream fs)
    {
        try
        {
            fs.Seek(0, SeekOrigin.Begin);
            using var rd = new StreamReader(fs, Encoding.UTF8, false, 1024, leaveOpen: true);
            var first = rd.ReadLine();
            if (string.IsNullOrEmpty(first)) return 0;
            var op = JsonSerializer.Deserialize<Op>(first);
            return op != null && op.K == HeaderKind ? op.G : 0;
        }
        catch { return 0; }
    }

    /// <summary>Rewrite our own log keeping only the latest op per element once it
    /// grows past the threshold. Crash-safe: temp file in the same directory,
    /// flushed to disk, then atomically swapped in. The live log is never opened
    /// for truncation, so an interrupted compaction loses nothing.</summary>
    private static void CompactIfNeeded()
    {
        var path = OplogPath;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < _compactFloor) return;
        }
        catch { return; }

        long gen;
        var survivors = new Dictionary<string, Op>();
        int total = 0;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            gen = ReadGeneration(fs);
            fs.Seek(0, SeekOrigin.Begin);
            using var rd = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = rd.ReadLine()) != null)
            {
                if (line.Length == 0) continue;
                Op? op;
                try { op = JsonSerializer.Deserialize<Op>(line); } catch { continue; }
                if (op == null || op.K == HeaderKind) continue;
                total++;
                survivors[$"{op.K}:{op.Id}"] = op;   // later op wins; tombstones are kept
            }
        }
        catch { return; }

        // nothing to collapse — back off so we don't rescan a big log every save
        if (survivors.Count >= total)
        {
            try { _compactFloor = new FileInfo(path).Length + CompactThresholdBytes; } catch { }
            return;
        }

        var tmp = path + ".tmp";
        try
        {
            using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(outFs, new UTF8Encoding(false)))
            {
                w.NewLine = "\r\n";
                w.WriteLine(JsonSerializer.Serialize(new Op { K = HeaderKind, A = DeviceId, G = gen + 1, Ts = DateTime.UtcNow.Ticks }, Opts));
                // original lamport order preserved, so replay semantics are unchanged
                foreach (var op in survivors.Values.OrderBy(o => o.N))
                    w.WriteLine(JsonSerializer.Serialize(op, Opts));
                w.Flush();
                outFs.Flush(true);   // to disk, not just to the OS cache
            }
            // 4.1: a null backup here means a failure mid-replace (power loss,
            // a sync client holding the destination at the exact wrong instant)
            // can leave NEITHER the pre-compaction log nor the compacted one -
            // this device's whole change history for the library gone. A fixed
            // backup name costs nothing: File.Replace overwrites it each time
            // (no accumulation across repeated compactions), and its ".bak"
            // suffix keeps it outside the "oplog.*.jsonl" glob MergeForeign
            // scans, so it can never be mistaken for a peer's log. Matches the
            // backup LibraryStore.PromoteTemp already takes for library.json,
            // settings.json and trash.json - this was the one File.Replace in
            // the app that had not caught up to that pattern.
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
            else File.Move(tmp, path);
            _compactFloor = CompactThresholdBytes;
        }
        catch
        {
            // swap failed (log locked by a sync client, disk full, ...). The live
            // log is untouched and still authoritative; drop the temp and retry
            // after the next threshold crossing.
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            try { _compactFloor = new FileInfo(path).Length + CompactThresholdBytes; } catch { }
        }
    }

    /// <summary>True when another device's oplog has unread bytes or a newer compaction
    /// generation, so <see cref="MergeForeign"/> will read and rebuild the shadow.</summary>
    public static bool HasPendingForeign()
    {
        lock (_lock)
        {
            List<string> files;
            try { files = Directory.GetFiles(LibraryStore.Dir, "oplog.*.jsonl").ToList(); }
            catch { return false; }
            foreach (var file in files)
            {
                var actor = Path.GetFileNameWithoutExtension(file).Split('.').Last();
                if (actor == DeviceId) continue;
                long offset = _cursors.Offsets.TryGetValue(actor, out var o) ? o : 0;
                long knownGen = _cursors.Gens.TryGetValue(actor, out var g) ? g : 0;
                try
                {
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (ReadGeneration(fs) != knownGen || fs.Length > offset) return true;
                }
                catch { }
            }
            return false;
        }
    }

    /// <summary>Stage 1: apply unseen ops from OTHER devices' logs in the same
    /// (synced) folder. Returns the ids of pages that changed.</summary>
    public static HashSet<Guid> MergeForeign(Library lib)
    {
        var changedPages = new HashSet<Guid>();
        lock (_lock)
        {
            List<string> files;
            try { files = Directory.GetFiles(LibraryStore.Dir, "oplog.*.jsonl").ToList(); }
            catch { return changedPages; }
            bool cursorsDirty = false;
            foreach (var file in files)
            {
                var actor = Path.GetFileNameWithoutExtension(file).Split('.').Last();
                if (actor == DeviceId) continue;
                long offset = _cursors.Offsets.TryGetValue(actor, out var o) ? o : 0;
                long seen = _cursors.Seen.TryGetValue(actor, out var sn) ? sn : 0;
                long knownGen = _cursors.Gens.TryGetValue(actor, out var g) ? g : 0;
                try
                {
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    long gen = ReadGeneration(fs);
                    if (gen != knownGen)
                    {
                        // the peer compacted: our byte offset points into a file that
                        // no longer exists. Re-read from the top and let the lamport
                        // high-water mark decide what is genuinely new — a compacted
                        // log holds only each element's latest op, so every op with
                        // N <= seen has already been applied.
                        offset = 0;
                    }
                    else if (fs.Length <= offset) continue;
                    fs.Seek(offset, SeekOrigin.Begin);
                    using var rd = new StreamReader(fs, Encoding.UTF8);
                    string? line;
                    while ((line = rd.ReadLine()) != null)
                    {
                        try
                        {
                            var op = JsonSerializer.Deserialize<Op>(line);
                            if (op == null || op.K == HeaderKind) continue;
                            if (op.N <= seen) continue;
                            if (Apply(lib, op) is { } pgId) changedPages.Add(pgId);
                            seen = op.N;
                        }
                        catch { }
                    }
                    _cursors.Offsets[actor] = fs.Length;
                    _cursors.Seen[actor] = seen;
                    _cursors.Gens[actor] = gen;
                    cursorsDirty = true;
                }
                catch { }
            }
            if (cursorsDirty)
            {
                try
                {
                    WriteStateAtomic(CursorPath, JsonSerializer.Serialize(_cursors, Opts));
                }
                catch { }
                // Speed round 2, step F7b: MergeForeign can mutate any notebook, section,
                // or non-active page, so force the next save to fall back to a full save.
                LibraryStore.InvalidateAllPageCaches(forceFullNextSave: true);
                // remote state is now local state: refresh the shadow so the next
                // save doesn't re-emit everything just merged
                _shadow.Clear();
                VisitEntities(lib, static (key, _, utf8) => _shadow[key] = FnvUtf8(utf8));
                PopulateIndexFromLibrary(lib);
                TrimBufferIfLarge();
            }
        }
        return changedPages;
    }

    private static NotePage? FindPage(Library lib, Guid id) =>
        lib.Notebooks.SelectMany(n => n.Sections).SelectMany(s => s.Pages).FirstOrDefault(p => p.Id == id);

    private static Guid? Apply(Library lib, Op op)
    {
        switch (op.K)
        {
            case "nb":
            {
                var nb = lib.Notebooks.FirstOrDefault(n => n.Id == op.Id);
                if (op.J == null) { if (nb != null) lib.Notebooks.Remove(nb); return null; }
                var meta = JsonSerializer.Deserialize<Notebook>(op.J);
                if (meta == null) return null;
                if (nb == null) { nb = new Notebook { Id = op.Id }; nb.Sections.Clear(); lib.Notebooks.Add(nb); }
                nb.Name = meta.Name; nb.Color = meta.Color; nb.CoverEmoji = meta.CoverEmoji; nb.Folder = meta.Folder;
                return null;
            }
            case "sec":
            {
                var nb = lib.Notebooks.FirstOrDefault(n => n.Id == op.Parent) ?? lib.Notebooks.FirstOrDefault();
                if (nb == null) return null;
                var sec = lib.Notebooks.SelectMany(n => n.Sections).FirstOrDefault(s => s.Id == op.Id);
                if (op.J == null)
                {
                    if (sec != null) foreach (var n in lib.Notebooks) n.Sections.Remove(sec);
                    return null;
                }
                var meta = JsonSerializer.Deserialize<Section>(op.J);
                if (meta == null) return null;
                if (sec == null) { sec = new Section { Id = op.Id }; sec.Pages.Clear(); nb.Sections.Add(sec); }
                sec.Name = meta.Name;
                return null;
            }
            case "pg":
            {
                var pg = FindPage(lib, op.Id);
                if (op.J == null)
                {
                    if (pg != null)
                    {
                        foreach (var s in lib.Notebooks.SelectMany(n => n.Sections)) s.Pages.Remove(pg);
                        // 4.2: a peer deleted this page and we just confirmed it
                        // is gone from OUR tree too - reclaim its cached
                        // thumbnail so a merged-in delete doesn't leave a PNG
                        // behind that a local-only delete already wouldn't.
                        ThumbnailCache.Forget(pg.Id);
                    }
                    return op.Id;
                }
                var meta = JsonSerializer.Deserialize<NotePage>(op.J);
                if (meta == null) return null;
                if (pg == null)
                {
                    var sec = lib.Notebooks.SelectMany(n => n.Sections).FirstOrDefault(s => s.Id == op.Parent)
                              ?? lib.Notebooks.SelectMany(n => n.Sections).FirstOrDefault();
                    if (sec == null) return null;
                    pg = new NotePage { Id = op.Id };
                    sec.Pages.Add(pg);
                }
                pg.Name = meta.Name; pg.Background = meta.Background; pg.Grid = meta.Grid;
                pg.GridSpacing = meta.GridSpacing; pg.PenRowVisible = meta.PenRowVisible;
                pg.Width = meta.Width; pg.Height = meta.Height;
                PageAudio.TakeFromPeer(pg, meta);   // CONCEPTS-REF 77.3
                // CONCEPTS-REF 18.10: adopt a layer list, never CLEAR one. An op
                // from a peer that predates layers carries no Layers at all, and
                // copying that absence over would delete the local list while the
                // elements kept their keys - every layer flattened into the base
                // one by a peer that has never heard of layers. A materialised
                // list never legitimately goes back to empty (the base layer
                // cannot be deleted), so this can only ever be the absent case.
                if (meta.Layers is { Count: > 0 }) pg.Layers = meta.Layers;
                return op.Id;
            }
            case "st": case "sh": case "tx": case "cm":
            {
                var pg = FindPage(lib, op.Parent);
                if (pg == null) return null;
                switch (op.K)
                {
                    case "st":
                        pg.Strokes.RemoveAll(s => s.Id == op.Id);
                        if (op.J != null && JsonSerializer.Deserialize<PenStroke>(op.J) is { } st)
                        {
                            pg.Strokes.Add(st);
                            pg.Strokes.Sort((a, b) => a.CreatedTicks.CompareTo(b.CreatedTicks));
                        }
                        break;
                    case "sh":
                        pg.Shapes.RemoveAll(s => s.Id == op.Id);
                        if (op.J != null && JsonSerializer.Deserialize<ShapeElement>(op.J) is { } sh) pg.Shapes.Add(sh);
                        break;
                    case "tx":
                        pg.Texts.RemoveAll(t => t.Id == op.Id);
                        if (op.J != null && JsonSerializer.Deserialize<TextElement>(op.J) is { } tx) pg.Texts.Add(tx);
                        break;
                    case "cm":
                        pg.Comments.RemoveAll(c => c.Id == op.Id);
                        if (op.J != null && JsonSerializer.Deserialize<PageComment>(op.J) is { } cm) pg.Comments.Add(cm);
                        break;
                }
                return op.Parent;
            }
        }
        return null;
    }
}
