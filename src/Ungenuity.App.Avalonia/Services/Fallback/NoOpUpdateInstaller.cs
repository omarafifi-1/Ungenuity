using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia.Services.Fallback;

internal sealed class NoOpUpdateInstaller : IPlatformUpdateInstaller
{
    public static NoOpUpdateInstaller Instance { get; } = new();

    public AppInstallKind InstallKind => AppInstallKind.Portable;

    public PlatformUpdatePackageSpec? PackageSpec => null;

    public UpdateDownloadPhase InstallPhase => UpdateDownloadPhase.LaunchingInstaller;

    public Task<UpdateInstallResult> InstallVerifiedPackageAsync(
        string packagePath,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new UpdateInstallResult(
            Succeeded: false,
            ErrorMessage: "In-app package installation is not supported on this platform."));
}
