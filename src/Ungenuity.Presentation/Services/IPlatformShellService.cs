namespace Ungenuity.Presentation.Services;

public interface IPlatformShellService
{
    bool SupportsLaunchOnStartup { get; }

    bool IsLaunchOnStartupEnabled();

    void SetLaunchOnStartupEnabled(bool enabled);

    Task CopyTextToClipboardAsync(string text, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    bool TryLaunchExternalFile(string filePath) => false;

    void RequestShowMainWindow()
    {
    }

    void RequestExitApplication()
    {
    }
}
