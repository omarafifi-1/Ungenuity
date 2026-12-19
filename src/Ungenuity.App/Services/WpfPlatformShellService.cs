using System.Runtime.InteropServices;
using System.Windows;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Services;

public sealed class WpfPlatformShellService : IPlatformShellService
{
    private readonly WindowsStartupService _windowsStartupService;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action? _onShowMainWindow;
    private readonly Action? _onExitApplication;

    public WpfPlatformShellService(
        WindowsStartupService windowsStartupService,
        IUiDispatcher dispatcher,
        Action? onShowMainWindow = null,
        Action? onExitApplication = null)
    {
        _windowsStartupService = windowsStartupService ?? throw new ArgumentNullException(nameof(windowsStartupService));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _onShowMainWindow = onShowMainWindow;
        _onExitApplication = onExitApplication;
    }

    public bool SupportsLaunchOnStartup => true;

    public bool IsLaunchOnStartupEnabled() => _windowsStartupService.IsEnabled();

    public void SetLaunchOnStartupEnabled(bool enabled) => _windowsStartupService.SetEnabled(enabled);

    public void SetLaunchOnStartupEnabled(bool enabled, bool startMinimized) =>
        _windowsStartupService.SetEnabled(enabled, startMinimized);

    public Task CopyTextToClipboardAsync(string text, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || string.IsNullOrEmpty(text))
        {
            return Task.CompletedTask;
        }

        return _dispatcher.InvokeAsync(() =>
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (ExternalException)
            {
                // Clipboard can be temporarily locked by another Windows process.
            }
        });
    }

    public void RequestShowMainWindow() => _onShowMainWindow?.Invoke();

    public void RequestExitApplication() => _onExitApplication?.Invoke();
}
