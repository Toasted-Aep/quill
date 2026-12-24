using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace Quill.Services;

/// <summary>Round 9 (round 8 review m4, probe P4): a start that was REFUSED because the file it was given already holds a recording. It is
/// thrown by the start's own look at the file (once when the start begins and once more just before the platform is handed the file), so
/// the take state machine can tell "this file holds somebody's audio" from "this start left a half-written file": a start refused for this
/// reason never deletes or empties the file, whatever the file looked like when the take began.</summary>
public sealed class TakeFileOccupiedException : InvalidOperationException
{
    public TakeFileOccupiedException() : base("A recording already exists at this path. Record to a new file instead.") { }
}

public class AudioRecorder : IDisposable
{
    private MediaCapture? _mediaCapture;
    private LowLagMediaRecording? _mediaRecording;
    // Round 8 (OWNER RULING 2026-11-10): this class is the DEVICE the take state machine (TakeMachine) drives. _isRecording is the device's own
    // private fact ("a capture is live and must be released"); nothing outside this class decides by it, and the machine never reads it: the
    // machine's phase is the only answer to "is something starting, recording or stopping". The round-7 busy flag (_starting) is gone: the
    // machine refuses a second start, and stops a take once and only once.
    private bool _isRecording;
    private System.Threading.Timer? _timer;
    private DateTime _startTime;

    // The three platform calls of a stop (LowLagMediaRecording.StopAsync, .FinishAsync, MediaCapture.Dispose). StopRecordingAsync
    // and Cleanup run EXACTLY the same code whatever they are bound to: StartRecordingAsync binds the real ones, and
    // tools/DataSafetyProof binds fakes through AttachStepsForTest so the harness drives this class's real stop.
    private Func<Task>? _stopStep;
    private Func<Task>? _finishStep;
    private Action? _releaseCapture;

    // Round 4 (review minor 3, K59): ONE object per recording, replaced when a new recording starts. A stop worker that is still
    // running when MarkStoppedAtShutdown has let a NEW recording begin carries the generation of ITS recording, so when it finally
    // returns its Cleanup releases ITS capture and timer only, and it publishes TakeFinalised / LastStopProblem only while its
    // recording is still the current one. Without it the old worker released the new recording's capture and left the old take's
    // "finished" in the new take's state.
    private object? _generation;

    // Round 8 (OWNER RULING 2026-11-10 item 3): the generation of the recording whose microphone loss is reported; set when a start has
    // ended, cleared when that recording's capture is released. A capture that fails or hits its limit raises DeviceLost for it once.
    private object? _liveGeneration;

    /// <summary>The device's own fact that a capture is live (the harness and <see cref="ElapsedTime"/> read it; no decision of the app does).</summary>
    public bool IsRecording => _isRecording;
    public long RecordingStartTicks { get; private set; }

    /// <summary>Round 8 (OWNER RULING 2026-11-10 item 3): the microphone was lost while a take recorded (MediaCapture.Failed, or
    /// RecordLimitationExceeded). Raised on whatever thread the platform uses, for the live recording only, never after its capture was
    /// released. The machine stops the take at that moment.</summary>
    public event Action<string>? DeviceLost;

    /// <summary>True once the last stop finished the take's file (StopAsync and FinishAsync both completed), even if
    /// releasing the capture afterwards threw or never returned: it is set BEFORE the release starts. It words the crash.log
    /// line; whether a take is committed is whether the file holds audio, with ONE exception (owner ruling 2026-10-25): when
    /// the finish failed or timed out (this is false) and the page already links a recording, the take is kept off the page
    /// (RecordingShutdown).</summary>
    public bool TakeFinalised { get; private set; }

    /// <summary>What went wrong in the last stop, as text, or null (set before the release starts, and again when the stop
    /// has ended). StopRecordingAsync never throws, so this is the only place a failure shows. Logged by the window so the
    /// next screen run shows which step threw.</summary>
    public string? LastStopProblem { get; private set; }
    public TimeSpan ElapsedTime => _isRecording ? DateTime.UtcNow - _startTime : TimeSpan.Zero;

    public event Action<TimeSpan>? ElapsedChanged;

    /// <summary>True when <paramref name="path"/> already holds a recording that
    /// must not be written over. Errs towards "occupied": if the file cannot be
    /// inspected we refuse to touch it rather than risk destroying a take. This is also the ONLY test between a finished
    /// take and the deletion of its placeholder (TakeCommit), so it is pinned exactly and driven at every commit path.</summary>
    public static bool HasAudioContent(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 0; }
        catch { return true; }
    }

    /// <summary>Picks the file for a NEW take on a page: the plain per-page name
    /// while it is free, then numbered takes. Never returns a path that already
    /// holds audio, so starting a recording cannot overwrite an earlier one.</summary>
    public static string NextTakePath(string dir, Guid pageId)
    {
        var first = Path.Combine(dir, $"{pageId}.m4a");
        if (!HasAudioContent(first)) return first;
        for (int i = 2; i < 1000; i++)
        {
            var p = Path.Combine(dir, $"{pageId}-take{i}.m4a");
            if (!HasAudioContent(p)) return p;
        }
        return Path.Combine(dir, $"{pageId}-take{DateTime.Now:yyyyMMdd-HHmmss-fff}.m4a");
    }

    /// <summary>Round 9 (round 8 review m4, probe P5): the same names in the same order, but a name is also passed over while
    /// <paramref name="inUse"/> says another take of this process may still write to it (a take whose platform stop has not returned
    /// leaves a 0-byte file that looks free). The take state machine hands in its own list.</summary>
    public static string NextTakePath(string dir, Guid pageId, Func<string, bool> inUse)
    {
        var first = Path.Combine(dir, $"{pageId}.m4a");
        if (!HasAudioContent(first) && !inUse(first)) return first;
        for (int i = 2; i < 1000; i++)
        {
            var p = Path.Combine(dir, $"{pageId}-take{i}.m4a");
            if (!HasAudioContent(p) && !inUse(p)) return p;
        }
        return Path.Combine(dir, $"{pageId}-take{DateTime.Now:yyyyMMdd-HHmmss-fff}.m4a");
    }

    /// <summary>CONCEPTS-REF 77: the file for a part that CONTINUES a page's recording: always the time-stamped name, never a number. Two
    /// PCs that both go on with the same page then never make two files of one name, and it sorts after every take the page had before.</summary>
    public static string NextPartPath(string dir, Guid pageId, DateTime now, Func<string, bool> inUse)
    {
        for (int i = 0; ; i++, now = now.AddMilliseconds(1))
        {
            var p = Path.Combine(dir, $"{pageId}-take{now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture)}.m4a");
            if (i == 1000 || (!HasAudioContent(p) && !inUse(p))) return p;   // the start itself refuses a file that holds audio
        }
    }

    /// <summary>Starts a recording to <paramref name="filePath"/>. Round 8: the machine (TakeMachine) is the only caller and begins at most one
    /// start at a time, so this has no busy guard of its own (the round-6 and round-7 guards moved there). It throws when the start cannot
    /// happen; its platform awaits do not return to the caller's thread, so a window that is closing can still wait for it within a bound.</summary>
    public Task StartRecordingAsync(string filePath) => StartCoreAsync(filePath);

    private async Task StartCoreAsync(string filePath)
    {
        _generation = new object();
        TakeFinalised = false;
        LastStopProblem = null;

        // Ensure directory exists
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // MediaCapture needs the target file to already exist, but creating it
        // must never destroy a take that is already there: the old code wrote an
        // empty file unconditionally, so tapping record a second time truncated
        // the previous recording to zero bytes BEFORE the microphone was even
        // opened — unrecoverable even if the user stopped immediately.
        // Only ever create a missing (or already-empty) file; anything with
        // content in it is refused, and the caller records to a new path.
        if (File.Exists(filePath))
        {
            long existing;
            try { existing = new FileInfo(filePath).Length; }
            catch { existing = -1; }   // cannot tell: assume occupied
            if (existing != 0)
                throw new TakeFileOccupiedException();
        }
        else
        {
            File.WriteAllBytes(filePath, Array.Empty<byte>());
        }

        _mediaCapture = new MediaCapture();
        var settings = new MediaCaptureInitializationSettings
        {
            StreamingCaptureMode = StreamingCaptureMode.Audio,
            MediaCategory = MediaCategory.Speech
        };

        try
        {
            await _mediaCapture.InitializeAsync(settings).AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _mediaCapture.Dispose();
            _mediaCapture = null;
            throw new InvalidOperationException("Failed to initialize audio capture device. Ensure microphone access is enabled.", ex);
        }
        var capture = _mediaCapture;
        _releaseCapture = capture.Dispose;
        var generation = _generation;
        capture.Failed += (_, e) => RaiseDeviceLost(generation, e.Message);
        capture.RecordLimitationExceeded += _ => RaiseDeviceLost(generation, "the recording limit was exceeded");

        // Windows has no MP3 *encoder* for MediaCapture — recording to MP3
        // throws at runtime on most machines. AAC in an .m4a container is the
        // supported, efficient choice (#55).
        var profile = MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium);

        // Round 9 (round 8 review m4, probe P4): opening the microphone can take seconds. The start looks at the file ONCE MORE before the
        // platform is handed it: a file that has got content meanwhile is somebody's audio, so the start is refused and nothing is written.
        if (HasAudioContent(filePath))
        {
            try { Cleanup(); } catch { }
            throw new TakeFileOccupiedException();
        }

        // Round 8 (audit F9): the file lookup is inside the try, so a lookup that throws (the file removed or locked since the placeholder was
        // made, the folder gone) releases the capture that was initialised above instead of leaving the microphone held.
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath).AsTask().ConfigureAwait(false);
            var recording = await _mediaCapture.PrepareLowLagRecordToStorageFileAsync(profile, file).AsTask().ConfigureAwait(false);
            _mediaRecording = recording;
            _stopStep = async () => await recording.StopAsync();
            _finishStep = async () => await recording.FinishAsync();
            await recording.StartAsync().AsTask().ConfigureAwait(false);

            _isRecording = true;
            _startTime = DateTime.UtcNow;
            RecordingStartTicks = DateTime.UtcNow.Ticks;

            _timer = new System.Threading.Timer(OnTimerTick, null, 1000, 1000);
            System.Threading.Volatile.Write(ref _liveGeneration, generation);
        }
        catch (Exception)
        {
            try { Cleanup(); } catch { }
            throw;
        }
    }

    private void RaiseDeviceLost(object? generation, string detail)
    {
        if (!ReferenceEquals(System.Threading.Volatile.Read(ref _liveGeneration), generation)) return;
        try { DeviceLost?.Invoke(detail); } catch { }
    }

    private void OnTimerTick(object? state)
    {
        ElapsedChanged?.Invoke(ElapsedTime);
    }

    public async Task<TimeSpan> StopRecordingAsync() => (await StopForTakeAsync()).Duration;

    /// <summary>The platform stop of the current recording, with its OWN report (round 8, audit F13: a take's problem is the take's, never the
    /// recorder's mutable flag that a newer recording has since reset). The machine calls it once per take. Never throws.</summary>
    internal async Task<(TimeSpan Duration, RecorderStopReport Report)> StopForTakeAsync()
    {
        if (!_isRecording) return (TimeSpan.Zero, new RecorderStopReport(false, "there was no live recording to stop"));

        var duration = ElapsedTime;

        // Follow-up (screen step 9): every step is guarded on its own and nothing thrown by the release can leave this
        // method, so the caller always gets its duration back (it NEVER throws; a failure is only in TakeFinalised /
        // LastStopProblem). Follow-up fix round: the outcome of stop-and-finish is published BEFORE the release starts, so a
        // release that hangs cannot hide that the file was finished. Round 4 (K59): this stop belongs to THIS recording's
        // objects, taken now; a worker that outlives MarkStoppedAtShutdown touches nothing of a recording that started after it.
        var gen = _generation;
        var timer = _timer;
        var release = _releaseCapture;
        var report = await RecorderStop.Run(_stopStep, _finishStep, () => Cleanup(gen, timer, release),
            done => { if (ReferenceEquals(_generation, gen)) { TakeFinalised = done.Finalised; LastStopProblem = done.Problem; } });
        if (ReferenceEquals(_generation, gen))
        {
            TakeFinalised = report.Finalised;
            LastStopProblem = report.Problem;
        }
        return (duration, report);
    }

    /// <summary>Round 3 (fix-round reviewer, minor 1, K38): after a shutdown stop was ATTEMPTED, whatever its outcome, the
    /// recorder counts as stopped. A finish that hangs leaves <c>_isRecording</c> true (Cleanup never ran), and the later
    /// polite close then ran a second stop on the same platform objects, waited the full bound and wrote a crash.log line that
    /// contradicted the first. The hung worker keeps the platform objects (if it ever returns, <see cref="Cleanup"/> clears
    /// the rest); this only stops the recorder from claiming it is still recording, and stops its timer. Never throws.</summary>
    public void MarkStoppedAtShutdown()
    {
        _isRecording = false;   // the recorder counts as stopped
        System.Threading.Volatile.Write(ref _liveGeneration, null);
        var timer = _timer;
        _timer = null;
        try { timer?.Dispose(); } catch { }
    }

    /// <summary>Test seam for tools/DataSafetyProof: puts a recorder in the "recording" state with the three platform calls of
    /// a stop replaced by <paramref name="stop"/>, <paramref name="finish"/> and <paramref name="releaseCapture"/>, so the
    /// harness runs the real <see cref="StopRecordingAsync"/> and <see cref="Cleanup"/>. Nothing in the app calls it.</summary>
    internal void AttachStepsForTest(Func<Task>? stop, Func<Task>? finish, Action? releaseCapture, TimeSpan runningFor)
    {
        TakeFinalised = false;
        LastStopProblem = null;
        _stopStep = stop;
        _finishStep = finish;
        _releaseCapture = releaseCapture;
        _startTime = DateTime.UtcNow - runningFor;
        RecordingStartTicks = _startTime.Ticks;
        _generation = new object();
        _isRecording = true;
        System.Threading.Volatile.Write(ref _liveGeneration, _generation);
    }

    /// <summary>Test seam for tools/DataSafetyProof: the platform reports the microphone lost for the current recording (what MediaCapture.Failed
    /// does), through the same guard the real event goes through.</summary>
    internal void RaiseDeviceLostForTest(string detail) { var live = System.Threading.Volatile.Read(ref _liveGeneration); if (live != null) RaiseDeviceLost(live, detail); }

    /// <summary>Test seam: the generation of the recording that is live now (what a MediaCapture event captured when it was subscribed), or null.</summary>
    internal object? LiveGenerationForTest => System.Threading.Volatile.Read(ref _liveGeneration);

    /// <summary>Test seam: an event of a capture that is NOT the live recording (an older one, or one that never went live): it must be ignored.</summary>
    internal void RaiseDeviceLostForTest(object generation, string detail) => RaiseDeviceLost(generation, detail);

    /// <summary>Releases the timer and the capture. The fields are cleared FIRST, so even if a dispose throws the recorder
    /// is stopped and clean; the capture is disposed even if the timer's dispose threw; the first exception is
    /// rethrown for <see cref="RecorderStop.Run"/> to record. Round 4 (K59): it acts on the recording it was started for
    /// (<paramref name="generation"/>, <paramref name="timer"/>, <paramref name="release"/>); the recorder's own fields are
    /// cleared only while that recording is still the current one.</summary>
    private void Cleanup(object? generation, System.Threading.Timer? timer, Action? release)
    {
        if (ReferenceEquals(_generation, generation))
        {
            _isRecording = false;
            System.Threading.Volatile.Write(ref _liveGeneration, null);
            _timer = null;
            _mediaRecording = null;
            _mediaCapture = null;
            _stopStep = null;
            _finishStep = null;
            _releaseCapture = null;
        }
        try { timer?.Dispose(); }
        finally { release?.Invoke(); }
    }

    /// <summary>Releases whatever the CURRENT recording holds (a failed start, and <see cref="Dispose"/>).</summary>
    private void Cleanup() => Cleanup(_generation, _timer, _releaseCapture);

    public void Dispose()
    {
        try { Cleanup(); } catch { }
    }
}
