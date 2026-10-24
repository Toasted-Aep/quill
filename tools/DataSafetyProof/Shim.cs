// The one type the linked shipping files need from outside their own assembly.
// Same stand-in and same reason as tools/LayerRoundTrip/Shim.cs: LibraryStore's
// delete paths call ThumbnailCache.Forget, the real cache renders through Win2D
// and cannot be linked, and this harness has no cache directory, so doing
// nothing IS what it does here.
namespace Quill.Services
{
    internal static class ThumbnailCache
    {
        public static void Forget(System.Guid pageId) { }
        public static void Forget(System.Collections.Generic.IEnumerable<System.Guid> pageIds) { }
    }
}

namespace Quill.Tools
{
    using System.Runtime.InteropServices;
    using System.Text;

    /// <summary>What one platform call of a recorder stop does in the rig.</summary>
    internal enum Step
    {
        /// <summary>Completes.</summary>
        Ok,
        /// <summary>Throws (the platform's own text for a dead capture object).</summary>
        Throw,
        /// <summary>Never returns until the harness frees it.</summary>
        Hang,
    }

    /// <summary>Fix round: the three platform calls of a recorder stop (LowLagMediaRecording.StopAsync, .FinishAsync,
    /// MediaCapture.Dispose), faked and bound to a REAL <see cref="Quill.Services.AudioRecorder"/> through its test seam
    /// (<c>AttachStepsForTest</c>). The class under test is the shipping one: its <c>StopRecordingAsync</c> (which NEVER
    /// throws), its <c>Cleanup</c>, <c>TakeFinalised</c>, <c>LastStopProblem</c>, <c>IsRecording</c> and
    /// <c>HasAudioContent</c> are the compiled shipping code. Only what Windows does is faked, and it writes a REAL file:
    /// the file's bytes appear when the finish step runs (that is when the 71 KB seen on screen at WM_ENDSESSION appeared),
    /// so a finish that throws can leave a partial file or none.</summary>
    internal sealed class RecorderRig
    {
        public const string DeadCapture = "The specified object or value does not exist.";
        private readonly string _path;
        private readonly int _bytes;
        private readonly TaskCompletionSource _free = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Quill.Services.AudioRecorder Recorder { get; } = new();
        public int StopCalls, FinishCalls, ReleaseCalls;
        /// <summary>Set when the finish step has written its bytes and is about to do its Step (so a hang there is observable without a sleep).</summary>
        public readonly ManualResetEventSlim FinishStarted = new(false);
        /// <summary>Set when the release step has started (before it throws or hangs). By then the recorder has already published the outcome of stop-and-finish.</summary>
        public readonly ManualResetEventSlim ReleaseStarted = new(false);

        /// <param name="path">The take's file (the caller made the placeholder).</param>
        /// <param name="stop">What StopAsync does (it writes nothing).</param>
        /// <param name="finish">What FinishAsync does AFTER it has written <paramref name="bytes"/> into the file.</param>
        /// <param name="release">What MediaCapture.Dispose does.</param>
        /// <param name="bytes">What the finish step leaves in the file (0 = nothing written).</param>
        /// <param name="running">False leaves the recorder idle (a take whose recorder has already stopped).</param>
        public RecorderRig(string path, Step stop, Step finish, Step release, int bytes, bool running = true, double runningFor = 4.2)
        {
            _path = path; _bytes = bytes;
            if (!running) return;
            Recorder.AttachStepsForTest(
                async () => { Interlocked.Increment(ref StopCalls); await Task.Yield(); await Do(stop, async: true); },
                async () =>
                {
                    Interlocked.Increment(ref FinishCalls);
                    await Task.Yield();
                    if (_bytes > 0) File.WriteAllBytes(_path, new byte[_bytes]);
                    FinishStarted.Set();
                    await Do(finish, async: true);
                },
                () => { Interlocked.Increment(ref ReleaseCalls); ReleaseStarted.Set(); Do(release, async: false).GetAwaiter().GetResult(); },
                TimeSpan.FromSeconds(runningFor));
        }

        private async Task Do(Step s, bool async)
        {
            switch (s)
            {
                case Step.Throw: throw new InvalidOperationException(DeadCapture);
                case Step.Hang:
                    if (async) await _free.Task; else _free.Task.Wait();
                    return;
                default: return;
            }
        }

        /// <summary>Lets a hung step go, so no worker thread outlives its scenario.</summary>
        public void Free() => _free.TrySetResult();
    }

    /// <summary>Round 3 (reviewer minor 3): a REAL window the harness owns, so that
    /// ShutdownBlockReasonCreate succeeds on the thread that made it and the only thing
    /// that can make an off-thread call fail is the hook's own guard. It is a
    /// message-only window (HWND_MESSAGE parent, never shown, no taskbar button) of the
    /// system's STATIC class, created on the calling thread. Probed on this build
    /// (26300): Create, Query and Destroy all work on it from the creating thread, and a
    /// Create or Destroy from ANOTHER thread succeeds too, so a hook that stopped
    /// refusing other threads is visible as a changed reason, not hidden by Windows.</summary>
    internal static class TestWindow
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ShutdownBlockReasonQuery(IntPtr h, StringBuilder b, ref uint cch);

        private static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);

        /// <summary>Creates the window on the CALLING thread; IntPtr.Zero if Windows refused.</summary>
        public static IntPtr Create() =>
            CreateWindowEx(0, "STATIC", "DataSafetyProof", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        public static void Destroy(IntPtr h) { if (h != IntPtr.Zero) DestroyWindow(h); }

        /// <summary>What Windows itself says is registered for the window: the reason text, or null for none.
        /// Asks the real API, not the hook's own bookkeeping.</summary>
        public static string? Reason(IntPtr h)
        {
            var sb = new StringBuilder(256);
            uint n = 256;
            return ShutdownBlockReasonQuery(h, sb, ref n) ? sb.ToString() : null;
        }
    }
}
