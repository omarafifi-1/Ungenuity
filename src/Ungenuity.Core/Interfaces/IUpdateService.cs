using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IUpdateService
{
    SemVerVersion CurrentVersion { get; }

    AppInstallKind InstallKind { get; }

    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default);

    Task<UpdateDownloadResult> DownloadAndVerifyInstallerAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
