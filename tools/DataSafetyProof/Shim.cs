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

    /// <summary>How a <see cref="FakeRecorder"/> ends when it is told to stop.</summary>
    internal enum StopMode
    {
        /// <summary>Finalises the file and returns its length.</summary>
        Ok,
        /// <summary>Finalises the file, then THROWS (what the screen run saw at WM_ENDSESSION: the release of the capture).</summary>
        FinaliseThenThrow,
        /// <summary>Throws BEFORE the file is finalised: some bytes are on disk, the take is not complete.</summary>
        ThrowBeforeFinalise,
        /// <summary>Never finishes.</summary>
        Hang,
    }

    /// <summary>Follow-up (screen step 9): a recorder with the surface MainWindow's shutdown path uses
    /// (IsRecording, ElapsedTime, StopRecordingAsync, TakeFinalised, LastStopProblem), writing a real file under the
    /// harness's scratch folder. Like the real one it is "not recording" from the moment the release has started.</summary>
    internal sealed class FakeRecorder
    {
        private readonly string _path;
        private readonly StopMode _mode;
        private readonly TaskCompletionSource _never = new();
        public int StopCalls;
        public bool IsRecording { get; private set; }
        public bool TakeFinalised { get; private set; }
        public string? LastStopProblem { get; private set; }
        public TimeSpan ElapsedTime { get; set; } = TimeSpan.FromSeconds(4.2);

        public FakeRecorder(string path, StopMode mode, bool running = true)
        {
            _path = path; _mode = mode; IsRecording = running;
        }

        public async Task<TimeSpan> StopRecordingAsync()
        {
            Interlocked.Increment(ref StopCalls);
            await Task.Yield();
            var duration = ElapsedTime;
            switch (_mode)
            {
                case StopMode.Ok:
                    File.WriteAllBytes(_path, new byte[71575]);
                    TakeFinalised = true; IsRecording = false;
                    return duration;
                case StopMode.FinaliseThenThrow:
                    File.WriteAllBytes(_path, new byte[71575]);
                    TakeFinalised = true; IsRecording = false;
                    LastStopProblem = "releasing the capture: InvalidOperationException: The specified object or value does not exist.";
                    throw new InvalidOperationException("The specified object or value does not exist.");
                case StopMode.ThrowBeforeFinalise:
                    File.WriteAllBytes(_path, new byte[10]);
                    IsRecording = false;
                    throw new InvalidOperationException("The recording could not be finished.");
                default:
                    await _never.Task;
                    return duration;
            }
        }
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
