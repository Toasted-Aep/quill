namespace Quill.Services;

/// <summary>CONCEPTS-REF 77.2: where a stroke sits on a recording that may have several parts. Playback runs through the parts as
/// one recording; a part starts at the summed length of the playable parts before it. Built from the lengths the player measured,
/// so the ink and the sound use the same numbers.
///
/// <para>Ink made while a part recorded sits at its own moment in that part. Ink made BETWEEN two parts appears at the join. Ink older
/// than the recording is before its start (negative) and always shows, and ink newer than the last part comes after its end: both
/// exactly as with a single recording, whose arithmetic (created minus start) is unchanged.</para></summary>
public sealed class AudioTimeline
{
    private readonly record struct Span(long Start, long Offset, long Length);
    private readonly List<Span> _spans = new();

    /// <summary>The start tick of the first part whose start is known.</summary>
    public long FirstStartTicks => _spans[0].Start;

    /// <summary>The timeline of a page's parts in playing order: the start tick of each (0: not known, an adopted take) and its length
    /// (null: it cannot be played now, so it takes no time). Null when nothing playable has a known start: then ink cannot follow the audio.</summary>
    public static AudioTimeline? Build(IEnumerable<(long StartTicks, TimeSpan? Length)> parts)
    {
        var line = new AudioTimeline();
        long offset = 0;
        foreach (var (start, length) in parts)
        {
            if (length is not { } len) continue;
            if (start != 0) line._spans.Add(new Span(start, offset, len.Ticks));
            offset += len.Ticks;
        }
        return line._spans.Count > 0 ? line : null;
    }

    /// <summary>The timeline of a page: its parts, the file each can be read from now (null: it is nowhere), and the lengths the player gave
    /// for the files that are there, in their order. <c>Missing</c> counts the parts that will not be heard.</summary>
    public static (AudioTimeline? Line, int Missing) Of(IReadOnlyList<Models.AudioPart> parts, IReadOnlyList<string?> files, IReadOnlyList<TimeSpan?> lengths)
    {
        var timed = new List<(long, TimeSpan?)>();
        int read = 0, missing = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var length = files[i] == null ? null : lengths[read++];
            if (length == null) missing++;
            timed.Add((parts[i].StartTicks, length));
        }
        return (Build(timed), missing);
    }

    /// <summary>The place on the whole recording, in ticks from its beginning, of ink created at <paramref name="createdTicks"/>;
    /// negative when it is older than the first part that has a known start.</summary>
    public long OffsetOf(long createdTicks)
    {
        for (int i = _spans.Count - 1; i >= 0; i--)
        {
            var s = _spans[i];
            if (createdTicks < s.Start) continue;
            long into = createdTicks - s.Start;
            return s.Offset + (i < _spans.Count - 1 ? Math.Min(into, s.Length) : into);
        }
        return createdTicks - _spans[0].Start;
    }
}
