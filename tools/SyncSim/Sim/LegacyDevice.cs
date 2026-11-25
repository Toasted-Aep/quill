using System.Reflection;
using System.Text.Json;
using Quill.Models;
using Quill.Services;
using Lg = SyncSim.Legacy;

namespace SyncSim.Sim;

/// <summary>
/// A device running today's build: the frozen SyncLog + LibraryStore (SyncSim.Legacy)
/// over a folder of its own, with a stand-in for the part of MainWindow that decides
/// WHEN they are called. The stand-in follows the real code:
///   Boot   = BeginLibraryLoadAsync (MainWindow.xaml.cs:595-618): Load, AdoptInPlace,
///            ApplySettings, SyncLog.Initialize, EnableSaving, then AutoPurgeExpired
///            (which is what loads the trash bin at startup).
///   Save   = SaveNow: Surface.FlushTexts, then LibraryStore.Save; Flush waits for the
///            write queue, which the app does at close and the harness does always.
///   Merge  = RunForeignMerge (MainWindow.xaml.cs:10523): MergeForeign; if any page
///            changed: FlushTexts AFTER the merge and LoadPage on the open page when
///            the merge touched it (LoadPage clears the undo history, InkSurface.cs:879),
///            then ScheduleSave. The open page object is never checked for still being
///            in the library: that is audit finding 19.
/// User actions edit the live Library the way the UI does (the real undo actions where
/// there are any) and are recorded in the world's action log.
/// </summary>
internal sealed class LegacyDevice
{
    public readonly World W;
    public readonly string Name;
    public readonly string Dir;
    internal object? Statics;

    public Library Lib = new();
    public bool Booted, LoadFailed, SavePending;
    public bool Online = true;
    public string? LoadError;
    public NotePage? CurPage;                       // MainWindow._curPage
    public UndoRedoManager Undo = new();
    // text typed into a live RichEdit box and not yet flushed into the model
    public readonly Dictionary<Guid, string> Box = new();

    public LegacyDevice(World w, string name, string dir)
    {
        W = w; Name = name; Dir = Guard.P(dir);
        Directory.CreateDirectory(Dir);
        // a deterministic device id, so op logs and conflict names are the same every run
        var id = Guard.Sha(System.Text.Encoding.UTF8.GetBytes($"{w.Seed}:{name}")).ToLowerInvariant()[..12];
        Guard.WriteText(Path.Combine(Dir, "deviceid.txt"), id);
    }

    public bool Running => Booted && !LoadFailed;
    public string LibraryPath => Path.Combine(Dir, "library.json");
    public string DeviceId { get { Enter(); return Lg.SyncLog.DeviceId; } }
    public string OplogPath => Path.Combine(Dir, $"oplog.{DeviceId}.jsonl");
    public string CursorsPath => Path.Combine(Dir, "synccursors.json");

    public void Enter() => LegacyStatics.Enter(this);

    // ---- process lifecycle ----------------------------------------------------------

    public void Boot()
    {
        Enter();
        if (!File.Exists(LibraryPath)) throw new InvalidOperationException($"{Name}: boot without a library.json (the harness never lets a device seed one)");
        Lib = new Library();
        Undo = new UndoRedoManager();
        Box.Clear();
        SavePending = false;
        CurPage = null;
        var loaded = Lg.LibraryStore.Load();
        if (Lg.LibraryStore.LoadFailed)
        {
            LoadFailed = true; LoadError = Lg.LibraryStore.LoadError; Booted = true;
            return;
        }
        LoadFailed = false; LoadError = null;
        Lg.LibraryStore.AdoptInPlace(Lib, loaded);
        Lg.LibraryStore.ApplySettings(Lib);
        Lg.SyncLog.Initialize(Lib);
        Lg.LibraryStore.EnableSaving();
        try { Lg.LibraryStore.AutoPurgeExpired(); } catch { }
        Booted = true;
    }

    /// <summary>The process dies: memory is gone (unsaved edits, typed text, undo), the
    /// next Boot is a new process on whatever is on disk.</summary>
    public void Crash()
    {
        LegacyStatics.Reset(this);
        Booted = false; LoadFailed = false; SavePending = false;
        Box.Clear();
        Lib = new Library();
        CurPage = null;
        W.Acts.RemoveAll(a => a.Dev == Name && !a.Acked);
    }

    public void Restart() { Crash(); Boot(); }

    // ---- the app's save and merge ----------------------------------------------------

    public void FlushTexts()
    {
        foreach (var (id, text) in Box.ToList())
        {
            var t = FindText(id);
            if (t == null) continue;
            if (t.Rtf != text)
            {
                t.Rtf = text;
                W.Record(this, "edit", "tx:" + id, JsonSerializer.Serialize(t));
            }
        }
        Box.Clear();
    }

    public void Save()
    {
        Enter();
        FlushTexts();
        Lg.LibraryStore.Save(Lib);
        Lg.LibraryStore.Flush();
        SavePending = false;
        W.Acknowledge(this);
    }

    public void DebounceFire() { if (SavePending && Running) Save(); }

    public HashSet<Guid> Merge()
    {
        Enter();
        var changed = Lg.SyncLog.MergeForeign(Lib);
        if (changed.Count == 0) return changed;
        if (CurPage != null && changed.Contains(CurPage.Id))
        {
            FlushTexts();       // after the merge has written remote text into the model (D7)
            Undo.Clear();       // Surface.LoadPage -> UndoManager.Clear()
        }
        SavePending = true;     // ScheduleSave
        return changed;
    }

    // ---- looking things up ----------------------------------------------------------------

    public IEnumerable<NotePage> Pages => Lib.Notebooks.SelectMany(n => n.Sections).SelectMany(s => s.Pages);
    public NotePage? PageById(Guid id) => Pages.FirstOrDefault(p => p.Id == id);
    public Section? SecById(Guid id) => Lib.Notebooks.SelectMany(n => n.Sections).FirstOrDefault(s => s.Id == id);
    public Notebook? NbById(Guid id) => Lib.Notebooks.FirstOrDefault(n => n.Id == id);
    public Section? SectionOfPage(Guid pageId) => Lib.Notebooks.SelectMany(n => n.Sections).FirstOrDefault(s => s.Pages.Any(p => p.Id == pageId));
    public Notebook? NotebookOfSection(Guid secId) => Lib.Notebooks.FirstOrDefault(n => n.Sections.Any(s => s.Id == secId));
    public PenStroke? FindStroke(Guid id) => Pages.SelectMany(p => p.Strokes).FirstOrDefault(s => s.Id == id);
    public ShapeElement? FindShape(Guid id) => Pages.SelectMany(p => p.Shapes).FirstOrDefault(s => s.Id == id);
    public TextElement? FindText(Guid id) => Pages.SelectMany(p => p.Texts).FirstOrDefault(s => s.Id == id);
    public PageComment? FindComment(Guid id) => Pages.SelectMany(p => p.Comments).FirstOrDefault(s => s.Id == id);
    public bool InTree(Guid pageId) => PageById(pageId) != null;

    /// <summary>The trash bin this device holds in memory (what its trash dialog shows).</summary>
    public List<(TrashItemKind Kind, Guid Id)> Trash()
    {
        Enter();
        return Lg.LibraryStore.Trash.Items.Select(e => (e.Kind,
            e.Kind switch { TrashItemKind.Notebook => e.Notebook!.Id, TrashItemKind.Section => e.Section!.Id, _ => e.Page!.Id })).ToList();
    }

    public TrashEntry? TrashEntryFor(Guid containerId)
    {
        Enter();
        return Lg.LibraryStore.Trash.Items.FirstOrDefault(e => (e.Notebook?.Id ?? e.Section?.Id ?? e.Page?.Id) == containerId);
    }

    // ---- user actions ----------------------------------------------------------------------

    private static string J(object o) => JsonSerializer.Serialize(o);

    public PenStroke Draw(NotePage page, Guid id, float x, float y, int points = 5, string color = "#1A1A1A")
    {
        var s = new PenStroke { Id = id, Color = color, CreatedTicks = W.NextTicks() };
        for (int i = 0; i < points; i++) s.Points.Add(new StrokePoint(x + i, y + i * 0.5f, 0.5f));
        Undo.Push(new AddStrokeAction(s), page);
        SavePending = true;
        W.Record(this, "add", "st:" + id, J(s));
        return s;
    }

    public void MoveStroke(NotePage page, PenStroke s, float dx, float dy)
    {
        Undo.Push(new MoveStrokesAction(new List<PenStroke> { s }, dx, dy), page);
        SavePending = true;
        W.Record(this, "edit", "st:" + s.Id, J(s));
    }

    /// <summary>Object erase: the stroke goes, as an undoable action.</summary>
    public void EraseStroke(NotePage page, PenStroke s)
    {
        int idx = page.Strokes.IndexOf(s);
        Undo.Push(new RemoveStrokesAction(new List<(int, PenStroke)> { (idx, s) }), page);
        SavePending = true;
        W.Record(this, "del", "st:" + s.Id, null);
    }

    /// <summary>Point erase: the original goes, two fragments with new ids come (what the
    /// eraser does; ReplaceStrokesAction is the real action).</summary>
    public (PenStroke, PenStroke) PartialErase(NotePage page, PenStroke s, Guid f1, Guid f2)
    {
        int idx = page.Strokes.IndexOf(s);
        int half = Math.Max(1, s.Points.Count / 2);
        var a = s.CloneWithPoints(s.Points.Take(half).Select(p => new StrokePoint(p.X, p.Y, p.Pressure)).ToList());
        var b = s.CloneWithPoints(s.Points.Skip(half).Select(p => new StrokePoint(p.X, p.Y, p.Pressure)).ToList());
        a.Id = f1; b.Id = f2;
        Undo.Push(new ReplaceStrokesAction(new List<(int, PenStroke)> { (idx, s) }, new List<PenStroke> { a, b }), page);
        SavePending = true;
        W.Record(this, "del", "st:" + s.Id, null);
        W.Record(this, "add", "st:" + f1, J(a));
        W.Record(this, "add", "st:" + f2, J(b));
        return (a, b);
    }

    /// <summary>Undo or redo one step and record what it did to the page's elements.</summary>
    public void UndoStep(NotePage page, bool redo = false)
    {
        var before = PageElements(page);
        if (redo) Undo.Redo(page); else Undo.Undo(page);
        var after = PageElements(page);
        foreach (var (k, v) in after) if (!before.TryGetValue(k, out var o)) W.Record(this, "add", k, v); else if (o != v) W.Record(this, "edit", k, v);
        foreach (var k in before.Keys) if (!after.ContainsKey(k)) W.Record(this, "del", k, null);
        SavePending = true;
    }

    private static Dictionary<string, string> PageElements(NotePage p)
    {
        var d = new Dictionary<string, string>();
        foreach (var s in p.Strokes) d["st:" + s.Id] = J(s);
        foreach (var s in p.Shapes) d["sh:" + s.Id] = J(s);
        foreach (var s in p.Texts) d["tx:" + s.Id] = J(s);
        foreach (var s in p.Comments) d["cm:" + s.Id] = J(s);
        return d;
    }

    public ShapeElement AddShape(NotePage page, Guid id, double x, double y, string color = "#141413")
    {
        var s = new ShapeElement { Id = id, X = x, Y = y, W = 40, H = 30, Color = color, CreatedTicks = W.NextTicks() };
        Undo.Push(new AddShapeAction(s), page);
        SavePending = true;
        W.Record(this, "add", "sh:" + id, J(s));
        return s;
    }

    public void RecolourShape(ShapeElement s, string color)
    {
        s.Color = color; SavePending = true;
        W.Record(this, "edit", "sh:" + s.Id, J(s));
    }

    public TextElement AddText(NotePage page, Guid id, string rtf, double x = 10, double y = 10)
    {
        var t = new TextElement { Id = id, Rtf = rtf, X = x, Y = y, CreatedTicks = W.NextTicks() };
        Undo.Push(new AddTextAction(t), page);
        SavePending = true;
        W.Record(this, "add", "tx:" + id, J(t));
        return t;
    }

    /// <summary>Typing into a box: the text lives in the RichEdit until FlushTexts.</summary>
    public void TypeText(Guid textId, string text) { Box[textId] = text; SavePending = true; }

    public PageComment AddComment(NotePage page, Guid id, string text)
    {
        var c = new PageComment { Id = id, Text = text, Author = Name, CreatedTicks = W.NextTicks() };
        page.Comments.Add(c);
        SavePending = true;
        W.Record(this, "add", "cm:" + id, J(c));
        return c;
    }

    public void RenamePage(NotePage page, string name)
    {
        page.Name = name; SavePending = true;
        W.Record(this, "edit", "pg:" + page.Id, "name=" + name);
    }

    public void RenameSection(Section sec, string name)
    {
        sec.Name = name; SavePending = true;
        W.Record(this, "edit", "sec:" + sec.Id, "name=" + name);
    }

    public void RenameNotebook(Notebook nb, string name)
    {
        nb.Name = name; SavePending = true;
        W.Record(this, "edit", "nb:" + nb.Id, "name=" + name);
    }

    public void EditComment(PageComment comment, string text)
    {
        comment.Text = text; SavePending = true;
        W.Record(this, "edit", "cm:" + comment.Id, J(comment));
    }

    public NotePage AddPage(Section sec, Guid id, string name)
    {
        var p = new NotePage { Id = id, Name = name, CreatedTicks = W.NextTicks() };
        sec.Pages.Add(p);
        SavePending = true;
        W.Record(this, "add", "pg:" + id, "name=" + name);
        return p;
    }

    public Section AddSection(Notebook nb, Guid id, string name)
    {
        var s = new Section { Id = id, Name = name, CreatedTicks = W.NextTicks() };
        nb.Sections.Add(s);
        SavePending = true;
        W.Record(this, "add", "sec:" + id, "name=" + name);
        return s;
    }

    public Notebook AddNotebook(Guid id, string name)
    {
        var n = new Notebook { Id = id, Name = name, CreatedTicks = W.NextTicks() };
        Lib.Notebooks.Add(n);
        SavePending = true;
        W.Record(this, "add", "nb:" + id, "name=" + name);
        return n;
    }

    /// <summary>Drag a page into another section (MoveInList: a plain list edit).</summary>
    public void MovePage(NotePage page, Section to)
    {
        foreach (var s in Lib.Notebooks.SelectMany(n => n.Sections)) s.Pages.Remove(page);
        to.Pages.Add(page);
        SavePending = true;
    }

    // deletes go through the real LibraryStore.Delete*: trash.json first, then a save
    public bool DeletePage(NotePage page)
    {
        Enter();
        var sec = SectionOfPage(page.Id)!;
        var nb = NotebookOfSection(sec.Id)!;
        bool ok = Lg.LibraryStore.DeletePage(Lib, nb, sec, page);
        Lg.LibraryStore.Flush();
        if (ok) { W.Record(this, "del", "pg:" + page.Id, null); SavePending = false; W.Acknowledge(this); }
        return ok;
    }

    public bool DeleteSection(Section sec)
    {
        Enter();
        var nb = NotebookOfSection(sec.Id)!;
        bool ok = Lg.LibraryStore.DeleteSection(Lib, nb, sec);
        Lg.LibraryStore.Flush();
        if (ok) { W.Record(this, "del", "sec:" + sec.Id, null); SavePending = false; W.Acknowledge(this); }
        return ok;
    }

    public bool DeleteNotebook(Notebook nb)
    {
        Enter();
        bool ok = Lg.LibraryStore.DeleteNotebook(Lib, nb);
        Lg.LibraryStore.Flush();
        if (ok) { W.Record(this, "del", "nb:" + nb.Id, null); SavePending = false; W.Acknowledge(this); }
        return ok;
    }

    public bool RestoreFromTrash(Guid containerId)
    {
        Enter();
        var e = TrashEntryFor(containerId);
        if (e == null) return false;
        bool ok = Lg.LibraryStore.Restore(Lib, e.Id);
        if (ok) { W.Record(this, "add", (e.Kind == TrashItemKind.Page ? "pg:" : e.Kind == TrashItemKind.Section ? "sec:" : "nb:") + containerId, "restore"); SavePending = false; W.Acknowledge(this); }
        return ok;
    }

    // ---- file-level faults ---------------------------------------------------------------------

    /// <summary>Holds a file open with no sharing, as a sync client or scanner does.</summary>
    public FileStream Hold(string path) =>
        new(Guard.P(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public void SetStatic(string name, object? value)
    {
        Enter();
        var p = typeof(Lg.LibraryStore).GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (p != null) p.SetValue(null, value);
        else typeof(Lg.LibraryStore).GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(null, value);
    }

    public object? GetStatic(string name)
    {
        Enter();
        var p = typeof(Lg.LibraryStore).GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (p != null) return p.GetValue(null);
        return typeof(Lg.LibraryStore).GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
    }
}
