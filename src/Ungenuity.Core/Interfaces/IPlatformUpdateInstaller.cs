using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

/// <summary>
/// Platform-specific strategy for detecting an installed package, selecting the matching
/// release asset, and applying a SHA-256-verified update package.
/// </summary>
public interface IPlatformUpdateInstaller
{
    AppInstallKind InstallKind { get; }

    PlatformUpdatePackageSpec? PackageSpec { get; }

    UpdateDownloadPhase InstallPhase { get; }

    Task<UpdateInstallResult> InstallVerifiedPackageAsync(
        string packagePath,
        CancellationToken cancellationToken = default);
}
