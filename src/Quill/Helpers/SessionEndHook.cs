using System.Runtime.InteropServices;

namespace Quill.Helpers;

/// <summary>Finding 10 (orchestrator default 1): the window's hook for Windows
/// logoff and shutdown, and its ShutdownBlockReason.
///
/// <para><b>Why a subclass.</b> At a plain logoff or shutdown Windows sends
/// WM_QUERYENDSESSION and then WM_ENDSESSION to every top-level window and does
/// NOT send WM_CLOSE, so <c>Window.Closed</c> - where the only save on a normal
/// exit lives - most likely never runs; WinUI 3 exposes neither message. This
/// subclasses the window with <c>SetWindowSubclass</c>, which chains: each
/// subclass forwards to <c>DefSubclassProc</c>, so another hook installed under a
/// different id (the paint store's session-end hook lives on another branch and is
/// deliberately not duplicated here) still sees the same messages.</para>
///
/// <para><b>What it does and does not decide.</b> It only forwards the two
/// messages to the window (which saves; <see cref="Quill.Services.SessionEnd"/>
/// decides what a message means). It never vetoes the session end.</para>
///
/// <para><b>ShutdownBlockReason</b> is registered only while a library write is
/// actually in flight (<see cref="Quill.Services.LibraryStore.WriteInFlight"/>), so
/// Windows names Quill as the program it is waiting for during exactly the time
/// the notes are behind the model, and not at any other time.</para>
///
/// <para>The subclass procedure runs on the UI thread. It is not reachable from
/// a console, so the screen run (SendMessage of both messages to the window) is
/// the gate for this file.</para></summary>
internal sealed class SessionEndHook : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr refData);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr hWnd, string reason);
    [DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr hWnd);

    // 'QDSA': this hook's own subclass id, so it can never collide with another's.
    private static readonly UIntPtr SubclassId = (UIntPtr)0x51445341u;

    private readonly IntPtr _hwnd;
    private readonly SubclassProc _proc;        // kept in a field: a collected delegate would crash the next message
    private readonly Action<uint, long> _onMessage;
    private readonly object _blockLock = new();
    private bool _installed;
    private bool _blocked;

    public bool Installed => _installed;

    public SessionEndHook(IntPtr hwnd, Action<uint, long> onMessage)
    {
        _hwnd = hwnd;
        _onMessage = onMessage;
        _proc = Proc;
        try { _installed = SetWindowSubclass(hwnd, _proc, SubclassId, UIntPtr.Zero); }
        catch { _installed = false; }
    }

    private IntPtr Proc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        if (msg == Quill.Services.SessionEnd.WM_QUERYENDSESSION || msg == Quill.Services.SessionEnd.WM_ENDSESSION)
        {
            try { _onMessage(msg, wParam.ToInt64()); }
            catch { /* a failed save must not stop the session ending, or the chain */ }
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>Brings the registered block reason in line with
    /// <paramref name="wanted"/>. Serialised and idempotent, so the racing
    /// "true" (UI thread) and "false" (writer thread) notifications cannot leave the
    /// reason registered after the last write has landed: the caller passes a
    /// FRESH reading each time and the last call wins.</summary>
    public void SetBlocked(Func<bool> wanted)
    {
        lock (_blockLock)
        {
            bool want = wanted();
            if (want == _blocked) return;
            try
            {
                if (want) ShutdownBlockReasonCreate(_hwnd, "Quill is saving your notes.");
                else ShutdownBlockReasonDestroy(_hwnd);
                _blocked = want;
            }
            catch { }
        }
    }

    public void Dispose()
    {
        SetBlocked(() => false);
        if (!_installed) return;
        _installed = false;
        try { RemoveWindowSubclass(_hwnd, _proc, SubclassId); } catch { }
    }
}
