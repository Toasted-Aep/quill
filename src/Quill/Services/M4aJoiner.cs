using System.Buffers.Binary;

namespace Quill.Services;

/// <summary>CONCEPTS-REF 77.4: one .m4a out of the parts of a continued recording, for "Save audio" only. It copies the encoded sound as
/// it is (no re-encoding, so nothing is lost and a long lecture takes seconds) and writes a new index for it. It only ever READS the
/// parts and writes a new file. Parts that were not made with the same settings, or that are not plain AAC files, are refused
/// (<see cref="NotSupportedException"/>, <see cref="InvalidDataException"/>) and the caller saves them one by one instead.</summary>
public static class M4aJoiner
{
    private sealed class Track
    {
        public string Path = "";
        public byte[] Ftyp = Array.Empty<byte>(), Mvhd = Array.Empty<byte>(), Tkhd = Array.Empty<byte>(), Mdhd = Array.Empty<byte>(),
                      Hdlr = Array.Empty<byte>(), Stsd = Array.Empty<byte>(), Config = Array.Empty<byte>();
        public List<byte[]> MinfOther = new();
        public uint Timescale, MovieScale;
        public List<(uint Count, uint Delta)> Times = new();
        public List<uint> Sizes = new();
        public List<(long Offset, int Samples)> Chunks = new();
        public ulong Units { get { ulong n = 0; foreach (var (c, d) in Times) n += (ulong)c * d; return n; } }
    }

    /// <summary>The length the file's own index gives, or null when it has none that can be read (a recording that was cut off).</summary>
    public static TimeSpan? LengthOf(string path)
    {
        try { var t = Read(path); return TimeSpan.FromSeconds(t.Units / (double)t.Timescale); }
        catch { return null; }
    }

    /// <summary>Writes <paramref name="parts"/> after one another into the new file <paramref name="target"/>, then reads it back and
    /// checks that it holds every piece of sound. A target that failed is removed again; an existing one is refused.</summary>
    public static void Join(IReadOnlyList<string> parts, string target)
    {
        var tracks = parts.Select(Read).ToList();
        if (tracks.Count == 0) throw new InvalidDataException("nothing to join");
        var first = tracks[0];
        foreach (var t in tracks)
            if (t.Timescale != first.Timescale || !t.Config.AsSpan().SequenceEqual(first.Config))
                throw new NotSupportedException("the parts were recorded with different settings");
        using (var made = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try { Write(tracks, made); made.Flush(true); }
            catch { made.Dispose(); try { File.Delete(target); } catch { } throw; }
        }
        try
        {
            var back = Read(target);
            if (back.Sizes.Count != tracks.Sum(t => t.Sizes.Count) || back.Units != tracks.Aggregate(0UL, (n, t) => n + t.Units))
                throw new InvalidDataException("the joined file did not read back whole");
        }
        catch { try { File.Delete(target); } catch { } throw; }
    }

    /// <summary>The name for the next file of a recording saved as several files: "name (2).m4a", or the first number that is free, so
    /// nothing in the user's folder is written over.</summary>
    public static string FreeName(string path, int number)
    {
        string dir = Path.GetDirectoryName(path) ?? "", name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        while (true)
        {
            var p = Path.Combine(dir, $"{name} ({number++}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    // ---- reading ----------------------------------------------------------------------------------------------------------

    private static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b[at..]);
    private static ulong U64(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt64BigEndian(b[at..]);

    private static Track Read(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var t = new Track { Path = path };
        byte[]? moov = null;
        var head = new byte[16];
        for (long at = 0; at + 8 <= f.Length;)
        {
            f.Position = at;
            f.ReadExactly(head, 0, 8);
            long size = U32(head, 0);
            string type = System.Text.Encoding.ASCII.GetString(head, 4, 4);
            int header = 8;
            if (size == 1) { f.ReadExactly(head, 8, 8); size = (long)U64(head, 8); header = 16; }
            else if (size == 0) size = f.Length - at;
            if (size < header || size > f.Length - at) throw new InvalidDataException("a damaged or unfinished file");
            if (type == "moof") throw new NotSupportedException("a fragmented file");
            if (type is "ftyp" or "moov")
            {
                if (size > 256 << 20) throw new InvalidDataException("an index of impossible size");
                var box = new byte[size];
                f.Position = at;
                f.ReadExactly(box);
                if (type == "ftyp") t.Ftyp = box; else moov = box[header..];
            }
            at += size;
        }
        if (moov == null) throw new InvalidDataException("the file has no index (a recording that was not finished)");
        bool have = false;
        foreach (var (type, box, body) in Boxes(moov))
        {
            if (type == "mvhd") { t.Mvhd = box; t.MovieScale = U32(box, body + (box[body] == 1 ? 20 : 12)); }
            if (type != "trak") continue;
            if (have) throw new NotSupportedException("more than one track");
            have = true;
            ReadTrack(box[body..], t);
        }
        if (!have || t.Timescale == 0 || t.MovieScale == 0 || t.Mdhd.Length == 0 || t.Tkhd.Length == 0) throw new InvalidDataException("no sound track");
        if (t.Chunks.Sum(c => (long)c.Samples) != t.Sizes.Count || t.Times.Sum(x => (long)x.Count) != t.Sizes.Count)
            throw new InvalidDataException("the index does not add up");
        int n = 0;
        foreach (var (offset, samples) in t.Chunks)
        {
            long bytes = 0;
            for (int i = 0; i < samples; i++) bytes += t.Sizes[n++];
            if (offset < 0 || offset + bytes > f.Length) throw new InvalidDataException("the index points outside the file");
        }
        return t;
    }

    private static IEnumerable<(string Type, byte[] Box, int Body)> Boxes(byte[] data)
    {
        for (int at = 0; at + 8 <= data.Length;)
        {
            long size = U32(data, at);
            int body = 8;
            if (size == 1) { if (at + 16 > data.Length) yield break; size = (long)U64(data, at + 8); body = 16; }
            else if (size == 0) size = data.Length - at;
            if (size < body || size > data.Length - at) throw new InvalidDataException("a damaged index");
            yield return (System.Text.Encoding.ASCII.GetString(data, at + 4, 4), data[at..(int)(at + size)], body);
            at += (int)size;
        }
    }

    private static void ReadTrack(byte[] trak, Track t)
    {
        foreach (var (type, box, body) in Boxes(trak))
        {
            if (type == "tkhd") t.Tkhd = box;
            if (type == "mdia")
                foreach (var (mt, mbox, mbody) in Boxes(box[body..]))
                {
                    if (mt == "mdhd") { t.Mdhd = mbox; t.Timescale = U32(mbox, mbody + (mbox[mbody] == 1 ? 20 : 12)); }
                    if (mt == "hdlr")
                    {
                        t.Hdlr = mbox;
                        if (System.Text.Encoding.ASCII.GetString(mbox, mbody + 8, 4) != "soun") throw new NotSupportedException("not a sound track");
                    }
                    if (mt == "minf")
                        foreach (var (nt, nbox, nbody) in Boxes(mbox[mbody..]))
                            if (nt == "stbl") ReadTable(nbox[nbody..], t); else t.MinfOther.Add(nbox);
                }
        }
    }

    private static void ReadTable(byte[] stbl, Track t)
    {
        var perChunk = new List<(uint First, uint Samples, uint Description)>();
        var offsets = new List<long>();
        foreach (var (type, box, body) in Boxes(stbl))
        {
            int at = body + 4;
            switch (type)
            {
                case "stsd":
                    t.Stsd = box;
                    if (U32(box, at) != 1) throw new NotSupportedException("more than one format in a file");
                    t.Config = SoundSettings(box, at + 4);
                    break;
                case "stts":
                    for (uint i = 0, n = U32(box, at); i < n; i++) t.Times.Add((U32(box, at + 4 + (int)i * 8), U32(box, at + 8 + (int)i * 8)));
                    break;
                case "stsc":
                    for (uint i = 0, n = U32(box, at); i < n; i++)
                        perChunk.Add((U32(box, at + 4 + (int)i * 12), U32(box, at + 8 + (int)i * 12), U32(box, at + 12 + (int)i * 12)));
                    break;
                case "stsz":
                    uint one = U32(box, at), count = U32(box, at + 4);
                    if (count > 1 << 28) throw new InvalidDataException("an index of impossible size");
                    for (uint i = 0; i < count; i++) t.Sizes.Add(one != 0 ? one : U32(box, at + 8 + (int)i * 4));
                    break;
                case "stco":
                    for (uint i = 0, n = U32(box, at); i < n; i++) offsets.Add(U32(box, at + 4 + (int)i * 4));
                    break;
                case "co64":
                    for (uint i = 0, n = U32(box, at); i < n; i++) offsets.Add((long)U64(box, at + 4 + (int)i * 8));
                    break;
            }
        }
        int run = 0;
        for (int c = 0; c < offsets.Count; c++)
        {
            while (run + 1 < perChunk.Count && perChunk[run + 1].First <= c + 1) run++;
            if (perChunk.Count == 0) throw new InvalidDataException("no chunk table");
            t.Chunks.Add((offsets[c], (int)perChunk[run].Samples));
        }
    }

    /// <summary>What decides whether two files can share one format entry: the codec, the channel count, the sample rate and the AAC
    /// settings. The rest of the entry (average bit rate, buffer size) differs from file to file and means nothing to a player.</summary>
    private static byte[] SoundSettings(byte[] stsd, int entry)
    {
        var codec = stsd[(entry + 4)..(entry + 8)];
        if (System.Text.Encoding.ASCII.GetString(codec) != "mp4a") throw new NotSupportedException("not AAC sound");
        var settings = new List<byte>(codec);
        settings.AddRange(stsd[(entry + 24)..(entry + 26)]);   // channels
        settings.AddRange(stsd[(entry + 32)..(entry + 36)]);   // sample rate
        int version = BinaryPrimitives.ReadUInt16BigEndian(stsd.AsSpan(entry + 16));
        int inner = entry + 36 + (version == 1 ? 16 : version == 2 ? 36 : 0);
        foreach (var (type, box, body) in Boxes(stsd[inner..(entry + (int)U32(stsd, entry))]))
        {
            if (type != "esds") continue;
            int at = body + 4;
            while (at < box.Length)
            {
                int tag = box[at++], len = 0;
                for (int i = 0; i < 4 && at < box.Length; i++) { int b = box[at++]; len = len << 7 | b & 0x7F; if ((b & 0x80) == 0) break; }
                if (tag == 3) { int flags = box[at + 2]; at += 3 + ((flags & 0x80) != 0 ? 2 : 0) + ((flags & 0x40) != 0 ? 1 + box[at + 3] : 0) + ((flags & 0x20) != 0 ? 2 : 0); }
                else if (tag == 4) at += 13;
                else if (tag == 5) { settings.AddRange(box[at..(at + len)]); return settings.ToArray(); }
                else at += len;
            }
        }
        throw new NotSupportedException("no AAC settings");
    }

    // ---- writing ----------------------------------------------------------------------------------------------------------

    private static void Write(List<Track> tracks, FileStream made)
    {
        var first = tracks[0];
        made.Write(first.Ftyp);
        long mdat = made.Position;
        made.Write(new byte[16]);   // filled in below: the 64-bit form, so a very long recording has no limit
        var chunks = new List<(long Offset, int Samples)>();
        var buffer = new byte[1 << 20];
        foreach (var t in tracks)
        {
            using var f = new FileStream(t.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int n = 0;
            foreach (var (offset, samples) in t.Chunks)
            {
                long left = 0;
                for (int i = 0; i < samples; i++) left += t.Sizes[n++];
                chunks.Add((made.Position, samples));
                f.Position = offset;
                while (left > 0)
                {
                    int got = f.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                    if (got == 0) throw new EndOfStreamException();
                    made.Write(buffer, 0, got);
                    left -= got;
                }
            }
        }
        long end = made.Position;
        ulong units = tracks.Aggregate(0UL, (n, t) => n + t.Units);
        var stbl = Box("stbl", first.Stsd, Stts(tracks), Stsc(chunks), Stsz(tracks), Offsets(chunks));
        var minf = Box("minf", first.MinfOther.Append(stbl).ToArray());
        var mdia = Box("mdia", WithDuration(first.Mdhd, 16, 24, units), first.Hdlr, minf);
        ulong movie = (ulong)(units / (double)first.Timescale * first.MovieScale);
        var moov = Box("moov", WithDuration(first.Mvhd, 16, 24, movie), Box("trak", WithDuration(first.Tkhd, 20, 28, movie), mdia));
        made.Write(moov);
        var head = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(head, 1);
        "mdat"u8.CopyTo(head.AsSpan(4));
        BinaryPrimitives.WriteUInt64BigEndian(head.AsSpan(8), (ulong)(end - mdat));
        made.Position = mdat;
        made.Write(head);
        made.Position = made.Length;
    }

    /// <summary>A copy of a header box with another duration; the two places are counted from the start of the box's body.</summary>
    private static byte[] WithDuration(byte[] box, int at0, int at1, ulong value)
    {
        var b = (byte[])box.Clone();
        int body = U32(b, 0) == 1 ? 16 : 8;
        if (b[body] == 1) BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(body + at1), value);
        else if (value >= uint.MaxValue) throw new NotSupportedException("too long for one file");
        else BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(body + at0), (uint)value);
        return b;
    }

    private static byte[] Box(string type, params byte[][] content)
    {
        var b = new byte[8 + content.Sum(c => c.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)b.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
        int at = 8;
        foreach (var c in content) { c.CopyTo(b, at); at += c.Length; }
        return b;
    }

    private static byte[] Table(IEnumerable<uint> values)
    {
        var list = values.ToList();
        var b = new byte[list.Count * 4];
        for (int i = 0; i < list.Count; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(i * 4), list[i]);
        return b;
    }

    private static byte[] Stts(List<Track> tracks)
    {
        var runs = new List<(uint Count, uint Delta)>();
        foreach (var (count, delta) in tracks.SelectMany(t => t.Times))
        {
            if (runs.Count > 0 && runs[^1].Delta == delta) runs[^1] = (runs[^1].Count + count, delta);
            else runs.Add((count, delta));
        }
        return Box("stts", Table(new uint[] { 0, (uint)runs.Count }.Concat(runs.SelectMany(r => new[] { r.Count, r.Delta }))));
    }

    private static byte[] Stsc(List<(long Offset, int Samples)> chunks)
    {
        var runs = new List<(uint First, uint Samples)>();
        for (int i = 0; i < chunks.Count; i++)
            if (runs.Count == 0 || runs[^1].Samples != chunks[i].Samples) runs.Add(((uint)i + 1, (uint)chunks[i].Samples));
        return Box("stsc", Table(new uint[] { 0, (uint)runs.Count }.Concat(runs.SelectMany(r => new[] { r.First, r.Samples, 1u }))));
    }

    private static byte[] Stsz(List<Track> tracks) =>
        Box("stsz", Table(new uint[] { 0, 0, (uint)tracks.Sum(t => t.Sizes.Count) }.Concat(tracks.SelectMany(t => t.Sizes))));

    private static byte[] Offsets(List<(long Offset, int Samples)> chunks)
    {
        if (chunks.Count == 0 || chunks[^1].Offset <= uint.MaxValue)
            return Box("stco", Table(new uint[] { 0, (uint)chunks.Count }.Concat(chunks.Select(c => (uint)c.Offset))));
        return Box("co64", Table(new uint[] { 0, (uint)chunks.Count }.Concat(chunks.SelectMany(c => new[] { (uint)(c.Offset >> 32), (uint)c.Offset }))));
    }
}
