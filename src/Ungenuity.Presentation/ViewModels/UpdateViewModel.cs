using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan DefaultStartupCheckDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan UiProgressThrottleInterval = TimeSpan.FromMilliseconds(100);
    private const double BytesPerMegabyte = 1024.0 * 1024.0;

    private readonly IUpdateService _updateService;
    private readonly IAppSettingsStore _appSettingsStore;
    private readonly IPlatformShellService _platformShell;
    private readonly IPlatformUpdateInstaller _updateInstaller;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeSpan _startupCheckDelay;
    private readonly CancellationTokenSource _disposeCts = new();
    private bool _suppressSettingPersistence;
    private int _startupCheckScheduled;
    private bool _disposed;

    public UpdateViewModel(
        IUpdateService updateService,
        IAppSettingsStore appSettingsStore,
        IPlatformShellService platformShell,
        IUiDispatcher dispatcher,
        TimeSpan? startupCheckDelay = null,
        IPlatformUpdateInstaller? updateInstaller = null)
    {
        _updateService = updateService ?? throw new ArgumentNullException(nameof(updateService));
        _appSettingsStore = appSettingsStore ?? throw new ArgumentNullException(nameof(appSettingsStore));
        _platformShell = platformShell ?? throw new ArgumentNullException(nameof(platformShell));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _startupCheckDelay = startupCheckDelay ?? DefaultStartupCheckDelay;
        _updateInstaller = updateInstaller ?? new DefaultShellUpdateInstaller(_platformShell, _updateService.InstallKind);

        AppSettings settings = _appSettingsStore.Load();
        _suppressSettingPersistence = true;
        try
        {
            CheckForUpdatesAutomatically = settings.CheckForUpdatesAutomatically;
            SkippedUpdateVersion = settings.SkippedUpdateVersion;
        }
        finally
        {
            _suppressSettingPersistence = false;
        }

        StatusText = string.Empty;
    }

    public Action<string, string, bool>? StatusReporter { get; set; }

    public string CurrentVersionDisplay => _updateService.CurrentVersion.ToDisplayTag();

    public bool IsInstalledBuild => _updateService.InstallKind == AppInstallKind.Installed;

    public string PrimaryUpdateActionLabel => FormatPrimaryButtonLabel(
        IsInstalledBuild,
        IsDownloadingUpdate,
        ActiveDownloadPhase,
        DownloadProgressPercent,
        DownloadTotalBytes is > 0);

    public bool CanCheckForUpdates => !IsChecking && !IsDownloadingUpdate;

    public bool CanApplyUpdate => AvailableRelease is not null && !IsDownloadingUpdate;

    public string UpdateBannerTitle => AvailableRelease is not null
        ? $"Ungenuity {AvailableRelease.TagName} Available"
        : string.Empty;

    public string UpdateBannerSummary
    {
        get
        {
            if (IsDownloadingUpdate && ActiveDownloadPhase.HasValue && AvailableRelease is not null)
            {
                return FormatProgressSubtitle(
                    AvailableRelease.TagName,
                    new UpdateDownloadProgress(DownloadBytesReceived, DownloadTotalBytes, ActiveDownloadPhase.Value));
            }

            return IsInstalledBuild
                ? "A new release is available. Download, verify SHA-256, and update automatically."
                : "A new release is available on GitHub.";
        }
    }

    [ObservableProperty]
    public partial bool CheckForUpdatesAutomatically { get; set; } = true;

    [ObservableProperty]
    public partial string? SkippedUpdateVersion { get; set; }

    [ObservableProperty]
    public partial bool IsChecking { get; set; }

    [ObservableProperty]
    public partial bool IsDownloadingUpdate { get; set; }

    [ObservableProperty]
    public partial bool IsDownloadIndeterminate { get; set; }

    [ObservableProperty]
    public partial UpdateDownloadPhase? ActiveDownloadPhase { get; set; }

    [ObservableProperty]
    public partial long DownloadBytesReceived { get; set; }

    [ObservableProperty]
    public partial long? DownloadTotalBytes { get; set; }

    [ObservableProperty]
    public partial double DownloadProgressPercent { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial UpdateReleaseInfo? AvailableRelease { get; set; }

    [ObservableProperty]
    public partial bool IsUpdateBannerVisible { get; set; }

    public static string FormatProgressSubtitle(string versionTag, UpdateDownloadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);

        string normalizedTag = NormalizeVersionTag(versionTag);
        return progress.Phase switch
        {
            UpdateDownloadPhase.VerifyingChecksum => "Verifying SHA-256 checksum...",
            UpdateDownloadPhase.LaunchingInstaller => "Verified. Launching installer...",
            UpdateDownloadPhase.InstallingUpdate => "Verified. Installing update...",
            _ when progress.TotalBytes is > 0 => string.Create(
                CultureInfo.InvariantCulture,
                $"Downloading {normalizedTag}... {(int)Math.Round(Math.Clamp(progress.Percent ?? 0.0, 0.0, 100.0), MidpointRounding.AwayFromZero)}% ({progress.BytesReceived / BytesPerMegabyte:0.0} / {progress.TotalBytes.Value / BytesPerMegabyte:0.0} MB)"),
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"Downloading {normalizedTag}... {progress.BytesReceived / BytesPerMegabyte:0.0} MB"),
        };
    }

    public static string FormatPrimaryButtonLabel(
        bool isInstalledBuild,
        bool isDownloadingUpdate,
        UpdateDownloadPhase? phase,
        double progressPercent,
        bool hasKnownTotalBytes)
    {
        if (!isDownloadingUpdate)
        {
            return isInstalledBuild ? "Download & Install" : "Download";
        }

        return phase switch
        {
            UpdateDownloadPhase.VerifyingChecksum => "Verifying...",
            UpdateDownloadPhase.LaunchingInstaller => "Launching...",
            UpdateDownloadPhase.InstallingUpdate => "Installing...",
            _ when hasKnownTotalBytes => string.Create(
                CultureInfo.InvariantCulture,
                $"Downloading... {(int)Math.Round(Math.Clamp(progressPercent, 0.0, 100.0), MidpointRounding.AwayFromZero)}%"),
            _ => "Downloading...",
        };
    }

    public void ScheduleStartupUpdateCheck()
    {
        if (_disposed || !CheckForUpdatesAutomatically || _startupCheckDelay == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        if (Interlocked.Exchange(ref _startupCheckScheduled, 1) != 0)
        {
            return;
        }

        _ = RunDelayedStartupCheckAsync(_disposeCts.Token);
    }

    private async Task RunDelayedStartupCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_startupCheckDelay > TimeSpan.Zero)
            {
                await Task.Delay(_startupCheckDelay, cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested || _disposed || !CheckForUpdatesAutomatically)
            {
                return;
            }

            await CheckForUpdatesInternalAsync(isManual: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // App shutting down before delayed update check executed.
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    public Task CheckForUpdatesAsync() =>
        CheckForUpdatesInternalAsync(isManual: true, _disposeCts.Token);

    private async Task CheckForUpdatesInternalAsync(bool isManual, CancellationToken cancellationToken)
    {
        if (_disposed || IsChecking || IsDownloadingUpdate)
        {
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            IsChecking = true;
            if (isManual)
            {
                StatusText = "Checking for updates...";
            }
        }).ConfigureAwait(false);

        UpdateCheckResult result;
        try
        {
            result = await _updateService.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            result = new UpdateCheckResult(UpdateCheckStatus.OfflineOrUnavailable);
        }

        if (_disposed)
        {
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            IsChecking = false;

            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Release is not null:
                    AvailableRelease = result.Release;
                    string releaseNormalized = result.Release.Version.ToNormalizedString();
                    bool isSkipped = !isManual &&
                        !string.IsNullOrWhiteSpace(SkippedUpdateVersion) &&
                        string.Equals(releaseNormalized, SkippedUpdateVersion.Trim(), StringComparison.OrdinalIgnoreCase);

                    StatusText = $"Update available: {result.Release.TagName}";
                    IsUpdateBannerVisible = !isSkipped;
                    break;

                case UpdateCheckStatus.UpToDate:
                    AvailableRelease = null;
                    IsUpdateBannerVisible = false;
                    if (isManual)
                    {
                        StatusText = "Up to date";
                    }
                    break;

                case UpdateCheckStatus.OfflineOrUnavailable:
                case UpdateCheckStatus.Error:
                    if (isManual)
                    {
                        StatusText = "Offline — unable to check for updates";
                    }
                    break;
            }
        }).ConfigureAwait(false);
    }

    [RelayCommand]
    private void ViewReleaseNotes()
    {
        if (AvailableRelease is not null && !string.IsNullOrWhiteSpace(AvailableRelease.HtmlUrl))
        {
            _platformShell.TryOpenUrl(AvailableRelease.HtmlUrl);
        }
    }

    [RelayCommand]
    private void SkipUpdate()
    {
        if (IsDownloadingUpdate)
        {
            return;
        }

        if (AvailableRelease is null)
        {
            IsUpdateBannerVisible = false;
            return;
        }

        string skipped = AvailableRelease.Version.ToNormalizedString();
        SkippedUpdateVersion = skipped;
        IsUpdateBannerVisible = false;
        PersistSettings();
    }

    [RelayCommand(CanExecute = nameof(CanApplyUpdate))]
    private async Task ApplyUpdateAsync()
    {
        UpdateReleaseInfo? release = AvailableRelease;
        if (_disposed || release is null)
        {
            return;
        }

        if (!IsInstalledBuild || string.IsNullOrWhiteSpace(release.InstallerDownloadUrl))
        {
            _platformShell.TryOpenUrl(release.HtmlUrl);
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            IsDownloadingUpdate = true;
            ActiveDownloadPhase = UpdateDownloadPhase.Downloading;
            DownloadBytesReceived = 0;
            DownloadTotalBytes = null;
            DownloadProgressPercent = 0.0;
            IsDownloadIndeterminate = true;
            StatusText = UpdateBannerSummary;
        }).ConfigureAwait(false);

        long lastUiUpdateTimestamp = 0;
        UpdateDownloadPhase? lastReportedPhase = null;
        bool lastHasKnownTotal = false;
        var throttleGate = new Lock();

        var progress = new InlineProgress<UpdateDownloadProgress>(update =>
        {
            bool shouldEmit;
            bool hasKnownTotal = update.TotalBytes is > 0;
            lock (throttleGate)
            {
                bool phaseChanged = lastReportedPhase != update.Phase;
                bool knownTotalChanged = lastHasKnownTotal != hasKnownTotal;
                bool isFinalDownloadByte = update.Phase == UpdateDownloadPhase.Downloading &&
                                           hasKnownTotal &&
                                           update.BytesReceived >= update.TotalBytes!.Value;
                bool throttleElapsed = lastUiUpdateTimestamp == 0 ||
                                       Stopwatch.GetElapsedTime(lastUiUpdateTimestamp) >= UiProgressThrottleInterval;

                shouldEmit = phaseChanged || knownTotalChanged || isFinalDownloadByte || throttleElapsed;
                if (shouldEmit)
                {
                    lastReportedPhase = update.Phase;
                    lastHasKnownTotal = hasKnownTotal;
                    lastUiUpdateTimestamp = Stopwatch.GetTimestamp();
                }
            }

            if (!shouldEmit || _disposed)
            {
                return;
            }

            _dispatcher.Invoke(() => ApplyDownloadProgressOnUi(update));
        });

        UpdateDownloadResult downloadResult;
        try
        {
            downloadResult = await _updateService
                .DownloadAndVerifyInstallerAsync(release, progress, _disposeCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            downloadResult = new UpdateDownloadResult(Succeeded: false, ErrorMessage: ex.Message);
        }

        if (_disposed)
        {
            return;
        }

        if (!downloadResult.Succeeded || string.IsNullOrWhiteSpace(downloadResult.InstallerPath))
        {
            string error = downloadResult.ErrorMessage ?? "Update download or checksum verification failed.";
            await _dispatcher.InvokeAsync(() =>
            {
                ResetDownloadStateOnUi();
                StatusText = error;
                StatusReporter?.Invoke("Update Failed", error, true);
            }).ConfigureAwait(false);
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            ActiveDownloadPhase = _updateInstaller.InstallPhase;
            IsDownloadIndeterminate = true;
            StatusText = UpdateBannerSummary;
        }).ConfigureAwait(false);

        UpdateInstallResult installResult;
        try
        {
            installResult = await _updateInstaller
                .InstallVerifiedPackageAsync(downloadResult.InstallerPath, _disposeCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            installResult = new UpdateInstallResult(Succeeded: false, ErrorMessage: ex.Message);
        }

        if (_disposed)
        {
            return;
        }

        if (installResult.Succeeded)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                StatusText = UpdateBannerSummary;
            }).ConfigureAwait(false);
            return;
        }

        if (installResult.WasCanceled)
        {
            string cancelError = string.IsNullOrWhiteSpace(installResult.ErrorMessage)
                ? "Update installation was canceled. You can retry or download from GitHub."
                : installResult.ErrorMessage;
            await _dispatcher.InvokeAsync(() =>
            {
                ResetDownloadStateOnUi();
                StatusText = cancelError;
                StatusReporter?.Invoke("Update Canceled", cancelError, true);
            }).ConfigureAwait(false);
            return;
        }

        string failureMessage = string.IsNullOrWhiteSpace(installResult.ErrorMessage)
            ? "Update installation failed. You can retry or download from GitHub."
            : installResult.ErrorMessage;
        await _dispatcher.InvokeAsync(() =>
        {
            ResetDownloadStateOnUi();
            StatusText = failureMessage;
            StatusReporter?.Invoke("Update Failed", failureMessage, true);
        }).ConfigureAwait(false);
    }

    private void ApplyDownloadProgressOnUi(UpdateDownloadProgress update)
    {
        if (_disposed)
        {
            return;
        }

        DownloadTotalBytes = update.TotalBytes;
        DownloadProgressPercent = update.Percent ?? 0.0;
        DownloadBytesReceived = update.BytesReceived;
        ActiveDownloadPhase = update.Phase;
        IsDownloadIndeterminate = update.Phase != UpdateDownloadPhase.Downloading || update.TotalBytes is not > 0;
        StatusText = UpdateBannerSummary;
    }

    private void ResetDownloadStateOnUi()
    {
        IsDownloadingUpdate = false;
        ActiveDownloadPhase = null;
        IsDownloadIndeterminate = false;
        DownloadBytesReceived = 0;
        DownloadTotalBytes = null;
        DownloadProgressPercent = 0.0;
    }

    partial void OnCheckForUpdatesAutomaticallyChanged(bool value)
    {
        if (!_suppressSettingPersistence)
        {
            PersistSettings();
        }
    }

    partial void OnIsCheckingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCheckForUpdates));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsDownloadingUpdateChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCheckForUpdates));
        OnPropertyChanged(nameof(CanApplyUpdate));
        OnPropertyChanged(nameof(PrimaryUpdateActionLabel));
        OnPropertyChanged(nameof(UpdateBannerSummary));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        ApplyUpdateCommand.NotifyCanExecuteChanged();
    }

    partial void OnActiveDownloadPhaseChanged(UpdateDownloadPhase? value)
    {
        OnPropertyChanged(nameof(PrimaryUpdateActionLabel));
        OnPropertyChanged(nameof(UpdateBannerSummary));
    }

    partial void OnDownloadBytesReceivedChanged(long value)
    {
        OnPropertyChanged(nameof(UpdateBannerSummary));
    }

    partial void OnDownloadTotalBytesChanged(long? value)
    {
        OnPropertyChanged(nameof(PrimaryUpdateActionLabel));
        OnPropertyChanged(nameof(UpdateBannerSummary));
    }

    partial void OnDownloadProgressPercentChanged(double value)
    {
        OnPropertyChanged(nameof(PrimaryUpdateActionLabel));
        OnPropertyChanged(nameof(UpdateBannerSummary));
    }

    partial void OnAvailableReleaseChanged(UpdateReleaseInfo? value)
    {
        OnPropertyChanged(nameof(CanApplyUpdate));
        OnPropertyChanged(nameof(UpdateBannerTitle));
        OnPropertyChanged(nameof(UpdateBannerSummary));
        ApplyUpdateCommand.NotifyCanExecuteChanged();
    }

    private void PersistSettings()
    {
        AppSettings current = _appSettingsStore.Load();
        _appSettingsStore.Save(current with
        {
            CheckForUpdatesAutomatically = CheckForUpdatesAutomatically,
            SkippedUpdateVersion = SkippedUpdateVersion,
        });
    }

    private static string NormalizeVersionTag(string versionTag)
    {
        string trimmed = (versionTag ?? string.Empty).Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            return $"v{trimmed[1..]}";
        }

        return string.IsNullOrEmpty(trimmed) ? "update" : $"v{trimmed}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class DefaultShellUpdateInstaller(
        IPlatformShellService platformShell,
        AppInstallKind installKind) : IPlatformUpdateInstaller
    {
        public AppInstallKind InstallKind => installKind;

        public PlatformUpdatePackageSpec? PackageSpec => null;

        public UpdateDownloadPhase InstallPhase => UpdateDownloadPhase.LaunchingInstaller;

        public Task<UpdateInstallResult> InstallVerifiedPackageAsync(
            string packagePath,
            CancellationToken cancellationToken = default)
        {
            bool launched = platformShell.TryLaunchProcess(
                packagePath,
                GitHubUpdateService.InstallerSilentArguments);

            if (launched)
            {
                platformShell.RequestExitApplication();
                return Task.FromResult(new UpdateInstallResult(Succeeded: true));
            }

            return Task.FromResult(new UpdateInstallResult(
                Succeeded: false,
                WasCanceled: true,
                ErrorMessage: "Installer launch was canceled or blocked. You can retry or download from GitHub."));
        }
    }
}
