namespace Ungenuity.Core.Models;

public enum AppInstallKind
{
    Portable,
    Installed,
}

public enum UpdateCheckStatus
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    OfflineOrUnavailable,
    Error,
}

public sealed record UpdateReleaseInfo(
    string TagName,
    SemVerVersion Version,
    string ReleaseName,
    string ReleaseNotes,
    string HtmlUrl,
    string? InstallerDownloadUrl,
    string? InstallerFileName,
    string? ChecksumsDownloadUrl);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    UpdateReleaseInfo? Release = null,
    string? ErrorMessage = null);

public enum UpdateDownloadPhase
{
    Downloading,
    VerifyingChecksum,
    LaunchingInstaller,
    InstallingUpdate,
}

public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    UpdateDownloadPhase Phase)
{
    public double? Fraction => TotalBytes is > 0
        ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0.0, 1.0)
        : null;

    public double? Percent => Fraction is double fraction
        ? fraction * 100.0
        : null;
}

public sealed record UpdateDownloadResult(
    bool Succeeded,
    string? InstallerPath = null,
    string? ErrorMessage = null);

public sealed record UpdateInstallResult(
    bool Succeeded,
    bool WasCanceled = false,
    string? ErrorMessage = null);

public sealed record PlatformUpdatePackageSpec(
    string ExactFileNameTemplate,
    string FallbackPrefix,
    string FallbackSuffix);
