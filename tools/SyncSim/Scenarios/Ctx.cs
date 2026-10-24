using System.Text.Json;
using Quill.Models;
using SyncSim.Sim;

namespace SyncSim.Scenarios;

/// <summary>One scenario's world: devices booted on the same standard library.</summary>
internal sealed class Ctx
{
    public readonly World W;
    public readonly LegacyDevice A;
    public readonly LegacyDevice? B, C;
    public readonly Result R = new();
    public readonly string Id;

    // the standard library (see Standard): two notebooks, three sections, four pages
    public Guid N1, N2, S1, S2, S3, P1, P2, P3, P4;
    public Guid St1, St2, St3, St4, St5, Sh1, Tx1, Cm1;

    public Ctx(string id, int seed = 1, CloudProfile profile = CloudProfile.OneDrive, int devices = 2)
    {
        Id = id;
        W = new World(id, seed, profile);
        A = W.AddDevice("A");
        if (devices > 1) B = W.AddDevice("B");
        if (devices > 2) C = W.AddDevice("C");
        Provision();
        foreach (var d in W.Devices) d.Boot();
    }

    public IEnumerable<LegacyDevice> Devices => W.Devices;
    public LegacyDevice Bd => B ?? throw new InvalidOperationException("scenario needs a second device");

    /// <summary>The same library on every device, delivered the way a synced folder delivers it.</summary>
    private void Provision()
    {
        var lib = Standard();
        W.Cloud.Seed("library.json", System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(lib)));
        foreach (var d in W.Devices) W.Cloud.Download(d);
    }

    private Library Standard()
    {
        N1 = W.Id("N1"); N2 = W.Id("N2"); S1 = W.Id("S1"); S2 = W.Id("S2"); S3 = W.Id("S3");
        P1 = W.Id("P1"); P2 = W.Id("P2"); P3 = W.Id("P3"); P4 = W.Id("P4");
        St1 = W.Id("st1"); St2 = W.Id("st2"); St3 = W.Id("st3"); St4 = W.Id("st4"); St5 = W.Id("st5");
        Sh1 = W.Id("sh1"); Tx1 = W.Id("tx1"); Cm1 = W.Id("cm1");

        NotePage Pg(Guid id, string name) => new() { Id = id, Name = name, CreatedTicks = W.NextTicks(), Background = "#FAF9F5" };
        PenStroke St(Guid id, float x) { var s = new PenStroke { Id = id, CreatedTicks = W.NextTicks() }; for (int i = 0; i < 5; i++) s.Points.Add(new StrokePoint(x + i, x + i * 0.5f, 0.5f)); return s; }

        var p1 = Pg(P1, "P1"); p1.Strokes.Add(St(St1, 10)); p1.Strokes.Add(St(St2, 30));
        p1.Shapes.Add(new ShapeElement { Id = Sh1, X = 5, Y = 5, W = 40, H = 30, CreatedTicks = W.NextTicks() });
        p1.Texts.Add(new TextElement { Id = Tx1, Rtf = "hello", X = 50, Y = 50, CreatedTicks = W.NextTicks() });
        p1.Comments.Add(new PageComment { Id = Cm1, Text = "note", Author = "A", CreatedTicks = W.NextTicks() });
        var p2 = Pg(P2, "P2"); p2.Strokes.Add(St(St3, 50));
        var p3 = Pg(P3, "P3"); p3.Strokes.Add(St(St4, 70));
        var p4 = Pg(P4, "P4"); p4.Strokes.Add(St(St5, 90));

        var s1 = new Section { Id = S1, Name = "S1", CreatedTicks = W.NextTicks() }; s1.Pages.Add(p1); s1.Pages.Add(p2);
        var s2 = new Section { Id = S2, Name = "S2", CreatedTicks = W.NextTicks() }; s2.Pages.Add(p3);
        var s3 = new Section { Id = S3, Name = "S3", CreatedTicks = W.NextTicks() }; s3.Pages.Add(p4);
        var n1 = new Notebook { Id = N1, Name = "Notebook", CreatedTicks = W.NextTicks() }; n1.Sections.Add(s1); n1.Sections.Add(s2);
        var n2 = new Notebook { Id = N2, Name = "Notebook 2", CreatedTicks = W.NextTicks() }; n2.Sections.Add(s3);
        var lib = new Library();
        lib.Notebooks.Add(n1); lib.Notebooks.Add(n2);
        return lib;
    }

    /// <summary>A device joining later: its folder arrives from the cloud, then it starts.</summary>
    public LegacyDevice Join(string name)
    {
        var d = W.AddDevice(name);
        W.Cloud.Download(d);
        d.Boot();
        return d;
    }

    public NotePage Page(LegacyDevice d, Guid id) => d.PageById(id) ?? throw new InvalidOperationException($"{d.Name} has no page {id}");

    /// <summary>One device's files reach another's, nothing else moves.</summary>
    public void Deliver(LegacyDevice from, LegacyDevice to)
    {
        W.Cloud.Upload(from);
        W.Cloud.Download(to);
    }

    /// <summary>Settle the world, then the generic oracle. <paramref name="acked"/> adds the
    /// by-acknowledgement-order rules; scenarios about concurrent edits leave it off,
    /// because "the later acknowledgement wins" is not a rule the legacy build has.</summary>
    public Result Finish(bool acked = true, bool integrity = true, bool compareJson = false)
    {
        bool settled = W.Quiesce();
        R.Check("noquiesce", settled, "the world never settled in 8 rounds");
        Oracle.Convergence(R, W.Devices);
        if (integrity) Oracle.Integrity(R, W.Devices);
        if (acked) Oracle.Acknowledged(R, W, W.Devices, compareJson);
        return R;
    }

    public long Lines(string path) => File.Exists(path) ? File.ReadAllLines(path).Length : 0;
}
