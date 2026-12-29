namespace Ungenuity.Presentation.Services;

public interface IPlatformShellService
{
    bool SupportsLaunchOnStartup { get; }

    bool IsLaunchOnStartupEnabled();

    void SetLaunchOnStartupEnabled(bool enabled);

    void SetLaunchOnStartupEnabled(bool enabled, bool startMinimized) =>
        SetLaunchOnStartupEnabled(enabled);

    Task CopyTextToClipboardAsync(string text, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    bool TryLaunchExternalFile(string filePath) => false;

    bool TryOpenUrl(string url) => false;

    bool TryLaunchProcess(string filePath, string arguments) => false;

    void RequestShowMainWindow()
    {
    }

    void RequestExitApplication()
    {
    }

    void RequestRelaunchApplication() => RequestExitApplication();
}
