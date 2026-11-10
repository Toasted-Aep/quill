using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Lg = SyncSim.Legacy;

namespace SyncSim.Sim;

/// <summary>
/// The frozen legacy code is two STATIC classes (SyncLog, LibraryStore) whose state is
/// per process: one device per process. The harness runs several devices in one
/// process, so entering a device swaps every static field of the Legacy namespace for
/// that device's own copy. A "crash" or a reinstall hands the device a pristine copy,
/// which is exactly what a new process has. The frozen code is not edited to allow this.
///
/// Static readonly dictionaries (SyncLog's shadow) cannot be assigned, so their
/// CONTENT is swapped. Locks, serializer options and other readonly singletons are
/// shared, which is harmless: devices never run at the same time (a device's pending
/// write is flushed before another is entered).
///
/// Entering a device also points QUILL_DATA_FOLDER at its folder and asserts that every
/// folder the legacy code resolves - data folder, anchor (settings.json) and SyncLog's
/// state folder - is inside the scratch root.
/// </summary>
internal static class LegacyStatics
{
    private const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;
    private sealed class Snap
    {
        public readonly Dictionary<FieldInfo, object?> Values = new();
        public readonly Dictionary<FieldInfo, List<KeyValuePair<object, object?>>> Dicts = new();
    }

    private static readonly FieldInfo[] Fields = Discover();
    private static LegacyDevice? _current;

    private static FieldInfo[] Discover()
    {
        var types = typeof(Lg.LibraryStore).Assembly.GetTypes()
            .Where(t => t.Namespace == "SyncSim.Legacy" && !t.IsDefined(typeof(CompilerGeneratedAttribute), false)
                        && !t.IsGenericTypeDefinition)
            .ToList();
        foreach (var t in types) RuntimeHelpers.RunClassConstructor(t.TypeHandle);
        return types
            .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(f => !f.IsLiteral && (!f.Name.StartsWith("<") || f.Name.EndsWith(">k__BackingField")))
            .ToArray();
    }

    private static readonly Snap Pristine = Capture();

    private static Snap Capture()
    {
        var s = new Snap();
        foreach (var f in Fields)
        {
            var v = f.GetValue(null);
            if (f.IsInitOnly)
            {
                if (v is IDictionary d)
                {
                    var items = new List<KeyValuePair<object, object?>>();
                    foreach (DictionaryEntry e in d) items.Add(new(e.Key, e.Value));
                    s.Dicts[f] = items;
                }
            }
            else s.Values[f] = v;
        }
        return s;
    }

    private static object? Fresh(object? v)
    {
        if (v == null) return null;
        var t = v.GetType();
        if (t.IsValueType || v is string || v is Task || v is Delegate || v is Type) return v;
        try { return Activator.CreateInstance(t, true) ?? v; } catch { return v; }
    }

    private static Snap MakePristine()
    {
        var s = new Snap();
        foreach (var (f, v) in Pristine.Values) s.Values[f] = Fresh(v);
        foreach (var f in Pristine.Dicts.Keys) s.Dicts[f] = new();
        return s;
    }

    private static void Apply(Snap s)
    {
        foreach (var (f, v) in s.Values) f.SetValue(null, v);
        foreach (var (f, items) in s.Dicts)
        {
            var d = (IDictionary)f.GetValue(null)!;
            d.Clear();
            foreach (var kv in items) d[kv.Key] = kv.Value;
        }
    }

    public static void Enter(LegacyDevice d)
    {
        if (!ReferenceEquals(_current, d))
        {
            if (_current != null)
            {
                try { Lg.LibraryStore.Flush(); } catch { }
                _current.Statics = Capture();
            }
            d.Statics ??= MakePristine();
            Apply((Snap)d.Statics);
            _current = d;
        }
        Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", Guard.P(d.Dir));
        AssertContained();
    }

    /// <summary>The device's process is gone; the next entry is a brand-new process.</summary>
    public static void Reset(LegacyDevice d)
    {
        if (ReferenceEquals(_current, d)) { try { Lg.LibraryStore.Flush(); } catch { } }
        d.Statics = MakePristine();
        if (ReferenceEquals(_current, d)) Apply((Snap)d.Statics);
    }

    private static void AssertContained()
    {
        if (!Lg.LibraryStore.IsIsolated) throw new InvalidOperationException("the frozen LibraryStore is not isolated");
        Guard.P(Lg.LibraryStore.Dir);
        Guard.P((string)typeof(Lg.LibraryStore).GetProperty("AnchorDir", NS)!.GetValue(null)!);
        Guard.P((string)typeof(Lg.SyncLog).GetProperty("StateDir", NS)!.GetValue(null)!);
    }
}
