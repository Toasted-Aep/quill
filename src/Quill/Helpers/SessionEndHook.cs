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
/// the notes are behind the model, and not at any other time. Round 2: both Win32
/// calls (Create and Destroy) run only on the window's own thread, because the
/// documentation says they fail with ERROR_ACCESS_DENIED anywhere else; the window
/// marshals the writer thread's "write over" notification to its UI thread, and the
/// recorded state changes only when the call reports success
/// (<see cref="Quill.Services.ShutdownBlockState"/>).</para>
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
    private readonly Quill.Services.ShutdownBlockState _state;
    private readonly int _uiThread;
    private bool _installed;

    public bool Installed => _installed;

    /// <summary>Whether a block reason is registered, as far as a successful call has said.</summary>
    public bool Blocked => _state.Blocked;

    public SessionEndHook(IntPtr hwnd, Action<uint, long> onMessage)
    {
        _hwnd = hwnd;
        _onMessage = onMessage;
        _proc = Proc;
        // built on the window's own (UI) thread; the only thread the calls are allowed on
        _uiThread = Environment.CurrentManagedThreadId;
        _state = new Quill.Services.ShutdownBlockState(
            create: () => ShutdownBlockReasonCreate(_hwnd, "Quill is saving your notes."),
            destroy: () => ShutdownBlockReasonDestroy(_hwnd),
            onOwnThread: () => Environment.CurrentManagedThreadId == _uiThread);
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
    /// <paramref name="wanted"/>, on the window's own thread only (a call from any
    /// other thread is refused and returns false). Serialised and idempotent; the
    /// caller passes a FRESH reading each time and the last call wins. The state
    /// changes only when the Win32 call succeeded, so a refused Destroy is retried by
    /// the next call instead of being forgotten.</summary>
    public bool SetBlocked(Func<bool> wanted) => _state.Reconcile(wanted);

    public void Dispose()
    {
        SetBlocked(() => false);
        if (!_installed) return;
        _installed = false;
        try { RemoveWindowSubclass(_hwnd, _proc, SubclassId); } catch { }
    }
}
