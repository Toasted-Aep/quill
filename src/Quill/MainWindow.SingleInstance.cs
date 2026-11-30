using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Quill;

// One Quill per library (audit finding 9): the first window's half of the hand-over.
public sealed partial class MainWindow
{
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", EntryPoint = "ShowWindow")] private static extern bool ShowWindowSI(IntPtr hWnd, int nCmdShow);
    private const int SW_RESTORE_SI = 9;

    // Both are written from the activation thread and read on the UI thread.
    private volatile bool _closingSI;
    private volatile bool _relaunchAfterClose;

    /// <summary>A second Quill on this library was launched and handed over. Called
    /// on a thread-pool thread. While the window is closing (saving) the launch is
    /// remembered, not acted on: the closing flush must finish first, then a fresh
    /// Quill is started.</summary>
    internal void HandleExternalActivation()
    {
        if (_closingSI) { _relaunchAfterClose = true; return; }
        DispatcherQueue.TryEnqueue(BringToFrontForSecondLaunch);
    }

    private void BringToFrontForSecondLaunch()
    {
        if (_closingSI) { _relaunchAfterClose = true; return; }
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero) return;
            // A minimised window must be restored first; a maximised or normal one keeps its state.
            if (IsIconic(hwnd)) ShowWindowSI(hwnd, SW_RESTORE_SI);
            SetForegroundWindow(hwnd);
            Activate();
        }
        catch { }
    }

    /// <summary>First thing in Closed: from here on a hand-over is latched.</summary>
    private void SingleInstanceClosingBegins() => _closingSI = true;

    /// <summary>Last thing in Closed, after every flush: release the key, then, if a
    /// launch arrived meanwhile, start it. Unregistering BEFORE reading the latch
    /// means a launch either set the latch (and is respawned) or finds the key free
    /// (and starts itself): none is lost.</summary>
    private void SingleInstanceClosingEnds()
    {
        SingleInstance.ReleaseAfterClose();
        if (_relaunchAfterClose) SingleInstance.Respawn();
    }
}
