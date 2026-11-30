using System.Text.Json;

namespace Microsoft.Windows.AppLifecycle
{
    public sealed class AppActivationArguments { }

    public sealed class AppInstance
    {
        public static Func<string, AppInstance>? FindOrRegisterHandler { get; set; }
        public static Func<AppInstance>? CurrentHandler { get; set; }
        public static Func<IList<AppInstance>>? InstancesHandler { get; set; }

        public bool IsCurrent { get; set; }
        public uint ProcessId { get; set; }
        public string Key { get; set; } = string.Empty;
        public Func<AppActivationArguments, Task>? OnRedirectActivation { get; set; }
        public Action? OnUnregisterKey { get; set; }

        public event EventHandler<AppActivationArguments>? Activated;

        public void RaiseActivated() => Activated?.Invoke(this, new AppActivationArguments());

        public static AppInstance FindOrRegisterForKey(string key) =>
            FindOrRegisterHandler != null
                ? FindOrRegisterHandler(key)
                : throw new InvalidOperationException("FindOrRegisterHandler not set");

        public static AppInstance GetCurrent() =>
            CurrentHandler != null
                ? CurrentHandler()
                : throw new InvalidOperationException("CurrentHandler not set");

        public static IList<AppInstance> GetInstances() =>
            InstancesHandler != null
                ? InstancesHandler()
                : Array.Empty<AppInstance>();

        public Task RedirectActivationToAsync(AppActivationArguments args) =>
            OnRedirectActivation != null ? OnRedirectActivation(args) : Task.CompletedTask;

        public AppActivationArguments GetActivatedEventArgs() => new();

        public void UnregisterKey() => OnUnregisterKey?.Invoke();
    }
}

namespace Quill.Services
{
    public static class LibraryStore
    {
        public sealed class AppSettings
        {
            public string? DataFolder { get; set; }
            public Dictionary<string, JsonElement>? Settings { get; set; }
        }
    }
}

namespace Quill
{
    internal static class App
    {
        public static object? MainWindowInstance { get; set; }
    }

    internal sealed class MainWindow
    {
        public Action? OnExternalActivation { get; set; }
        public void HandleExternalActivation() => OnExternalActivation?.Invoke();
    }
}
