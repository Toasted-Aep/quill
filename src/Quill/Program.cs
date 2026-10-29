using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Quill;

/// <summary>The entry point WinUI used to generate (DISABLE_XAML_GENERATED_MAIN),
/// plus the one-Quill-per-library check in front of it. The check runs BEFORE
/// Application.Start, so a second launch never builds an App, a window or a
/// LibraryStore, and writes nothing (see <see cref="SingleInstance"/>).</summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        if (!SingleInstance.ClaimOrHandOver()) return;

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
