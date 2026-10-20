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
