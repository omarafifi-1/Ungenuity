using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Presentation.Services;

public sealed class NoOpUpdateService : IUpdateService
{
    public NoOpUpdateService(SemVerVersion? currentVersion = null, AppInstallKind installKind = AppInstallKind.Portable)
    {
        CurrentVersion = currentVersion ?? new SemVerVersion(2, 1, 0);
        InstallKind = installKind;
    }

    public SemVerVersion CurrentVersion { get; }

    public AppInstallKind InstallKind { get; }

    public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpToDate));

    public Task<UpdateDownloadResult> DownloadAndVerifyInstallerAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new UpdateDownloadResult(Succeeded: false, ErrorMessage: "Updates are disabled."));
}
