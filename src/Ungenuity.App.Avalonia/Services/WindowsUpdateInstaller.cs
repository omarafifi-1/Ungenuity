using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Avalonia.Services;

internal sealed class WindowsUpdateInstaller : IPlatformUpdateInstaller
{
    private static readonly PlatformUpdatePackageSpec WindowsInstallerSpec = new(
        ExactFileNameTemplate: "Ungenuity-Setup-v{version}-win-x64.exe",
        FallbackPrefix: "Ungenuity-Setup-",
        FallbackSuffix: "-win-x64.exe");

    private readonly IPlatformShellService _platformShell;

    public WindowsUpdateInstaller(IPlatformShellService platformShell, string? appDirectoryOverride = null)
    {
        _platformShell = platformShell ?? throw new ArgumentNullException(nameof(platformShell));
        InstallKind = GitHubUpdateService.DetectInstallKind(
            appDirectoryOverride ?? AppContext.BaseDirectory,
            isWindows: true);
    }

    public AppInstallKind InstallKind { get; }

    public PlatformUpdatePackageSpec? PackageSpec =>
        InstallKind == AppInstallKind.Installed ? WindowsInstallerSpec : null;

    public UpdateDownloadPhase InstallPhase => UpdateDownloadPhase.LaunchingInstaller;

    public Task<UpdateInstallResult> InstallVerifiedPackageAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        bool launched = _platformShell.TryLaunchProcess(
            packagePath,
            GitHubUpdateService.InstallerSilentArguments);

        if (launched)
        {
            _platformShell.RequestExitApplication();
            return Task.FromResult(new UpdateInstallResult(Succeeded: true));
        }

        return Task.FromResult(new UpdateInstallResult(
            Succeeded: false,
            WasCanceled: true,
            ErrorMessage: "Installer launch was canceled or blocked. You can retry or download from GitHub."));
    }
}
