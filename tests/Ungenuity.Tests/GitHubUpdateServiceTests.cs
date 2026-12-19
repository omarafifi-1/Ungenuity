using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class GitHubUpdateServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "UngenuityTests", $"Updates_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("2.0.0", "2.1.0", -1)]
    [InlineData("v2.1.0", "2.1.0", 0)]
    [InlineData("2.1.0.0", "2.1.0", 0)]
    [InlineData("2.1.0-rc.1", "2.1.0", -1)]
    [InlineData("2.1.0-beta.2", "2.1.0-beta.10", -1)]
    [InlineData("2.2.0", "2.1.9", 1)]
    [InlineData("3.0.0", "2.9.9", 1)]
    public void SemVerVersion_ComparesPrecedenceAccurately(string leftRaw, string rightRaw, int expectedSign)
    {
        Assert.True(SemVerVersion.TryParse(leftRaw, out SemVerVersion? left));
        Assert.True(SemVerVersion.TryParse(rightRaw, out SemVerVersion? right));
        Assert.Equal(expectedSign, Math.Sign(left.CompareTo(right)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v")]
    [InlineData("2.1.0-")]
    [InlineData("not-a-version")]
    [InlineData("1")]
    public void SemVerVersion_RejectsInvalidStrings(string? raw)
    {
        Assert.False(SemVerVersion.TryParse(raw, out _));
    }

    [Fact]
    public void DetectInstallKind_DistinguishesInstalledVsPortableAcrossPlatforms()
    {
        string appDir = Path.Combine(_tempDir, "app");
        Directory.CreateDirectory(appDir);

        Assert.Equal(AppInstallKind.Portable, GitHubUpdateService.DetectInstallKind(appDir, isWindows: true));

        File.WriteAllText(Path.Combine(appDir, GitHubUpdateService.UninstallerFileName), "stub");
        Assert.Equal(AppInstallKind.Installed, GitHubUpdateService.DetectInstallKind(appDir, isWindows: true));
        Assert.Equal(AppInstallKind.Portable, GitHubUpdateService.DetectInstallKind(appDir, isWindows: false));
    }

    [Fact]
    public void TryParseSha256ForFile_ParsesStandardAndBinaryFormats_AndRejectsInvalidEntries()
    {
        string validHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string sums = string.Join('\n',
            "# comment line",
            $"{validHash.ToUpperInvariant()}  Ungenuity-Setup-v2.2.0-win-x64.exe",
            $"abcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcd *./Ungenuity-v2.2.0-win-x64-portable.zip",
            "short  Ungenuity-Setup-v9.9.9-win-x64.exe");

        Assert.True(GitHubUpdateService.TryParseSha256ForFile(sums, "ungenuity-setup-v2.2.0-win-x64.exe", out string? installerHash));
        Assert.Equal(validHash, installerHash);

        Assert.True(GitHubUpdateService.TryParseSha256ForFile(sums, "Ungenuity-v2.2.0-win-x64-portable.zip", out string? zipHash));
        Assert.Equal("abcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcd", zipHash);

        Assert.False(GitHubUpdateService.TryParseSha256ForFile(sums, "Ungenuity-Setup-v9.9.9-win-x64.exe", out _));
        Assert.False(GitHubUpdateService.TryParseSha256ForFile(sums, "missing.exe", out _));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_SendsUserAgent_ParsesNewerRelease_AndSwallowsOfflineOrRateLimit()
    {
        string? capturedUserAgent = null;
        string releaseJson = """
        {
          "tag_name": "v2.2.0",
          "name": "Ungenuity v2.2.0",
          "body": "Bug fixes",
          "html_url": "https://github.com/omarafifi-1/Ungenuity/releases/tag/v2.2.0",
          "draft": false,
          "assets": [
            {
              "name": "Ungenuity-Setup-v2.2.0-win-x64.exe",
              "browser_download_url": "https://github.com/omarafifi-1/Ungenuity/releases/download/v2.2.0/Ungenuity-Setup-v2.2.0-win-x64.exe"
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/omarafifi-1/Ungenuity/releases/download/v2.2.0/SHA256SUMS.txt"
            }
          ]
        }
        """;

        var handler = new FakeHttpHandler(req =>
        {
            capturedUserAgent = req.Headers.UserAgent.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(releaseJson, Encoding.UTF8, "application/json"),
            };
        });

        using var service = new GitHubUpdateService(handler, new SemVerVersion(2, 1, 0), _tempDir, isWindows: true);
        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.Equal("Ungenuity/2.1.0", capturedUserAgent);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.NotNull(result.Release);
        Assert.Equal("v2.2.0", result.Release.TagName);
        Assert.Equal("Ungenuity-Setup-v2.2.0-win-x64.exe", result.Release.InstallerFileName);
        Assert.NotNull(result.Release.ChecksumsDownloadUrl);

        // Same version -> UpToDate
        using var currentService = new GitHubUpdateService(handler, new SemVerVersion(2, 2, 0), _tempDir, isWindows: true);
        Assert.Equal(UpdateCheckStatus.UpToDate, (await currentService.CheckForUpdatesAsync()).Status);

        // Rate-limit 403 -> silently OfflineOrUnavailable
        var rateLimitHandler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var rateLimitedService = new GitHubUpdateService(rateLimitHandler, new SemVerVersion(2, 1, 0), _tempDir, isWindows: true);
        Assert.Equal(UpdateCheckStatus.OfflineOrUnavailable, (await rateLimitedService.CheckForUpdatesAsync()).Status);

        // Offline HttpRequestException -> silently OfflineOrUnavailable
        var offlineHandler = new FakeHttpHandler(_ => throw new HttpRequestException("No internet"));
        using var offlineService = new GitHubUpdateService(offlineHandler, new SemVerVersion(2, 1, 0), _tempDir, isWindows: true);
        Assert.Equal(UpdateCheckStatus.OfflineOrUnavailable, (await offlineService.CheckForUpdatesAsync()).Status);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_ValidHashSucceeds_AndBadHashAbortsAndDeletesFile()
    {
        byte[] payload = Encoding.UTF8.GetBytes("fake-installer-binary-payload-v2.2.0");
        string expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string downloadDir = Path.Combine(_tempDir, "dl");

        var release = new UpdateReleaseInfo(
            TagName: "v2.2.0",
            Version: new SemVerVersion(2, 2, 0),
            ReleaseName: "v2.2.0",
            ReleaseNotes: "Notes",
            HtmlUrl: "https://github.com/omarafifi-1/Ungenuity/releases/tag/v2.2.0",
            InstallerDownloadUrl: "https://example.test/Ungenuity-Setup-v2.2.0-win-x64.exe",
            InstallerFileName: "Ungenuity-Setup-v2.2.0-win-x64.exe",
            ChecksumsDownloadUrl: "https://example.test/SHA256SUMS.txt");

        // Valid hash
        var validHandler = new FakeHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{expectedHash}  Ungenuity-Setup-v2.2.0-win-x64.exe\n", Encoding.UTF8),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
        });

        var observedProgress = new List<UpdateDownloadProgress>();
        var syncProgress = new SyncProgress<UpdateDownloadProgress>(observedProgress.Add);
        using (var svc = new GitHubUpdateService(validHandler, new SemVerVersion(2, 1, 0), _tempDir, isWindows: true, tempDownloadDirectory: downloadDir))
        {
            UpdateDownloadResult ok = await svc.DownloadAndVerifyInstallerAsync(release, syncProgress);
            Assert.True(ok.Succeeded);
            Assert.NotNull(ok.InstallerPath);
            Assert.True(File.Exists(ok.InstallerPath));
        }

        Assert.NotEmpty(observedProgress);
        Assert.Equal(UpdateDownloadPhase.Downloading, observedProgress[0].Phase);
        Assert.Equal(payload.Length, observedProgress[^2].BytesReceived);
        Assert.Equal(payload.Length, observedProgress[^2].TotalBytes);
        Assert.Equal(UpdateDownloadPhase.VerifyingChecksum, observedProgress[^1].Phase);

        // Tampered hash
        string wrongHash = new string('0', 64);
        var badHandler = new FakeHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{wrongHash}  Ungenuity-Setup-v2.2.0-win-x64.exe\n", Encoding.UTF8),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
        });

        using (var svc = new GitHubUpdateService(badHandler, new SemVerVersion(2, 1, 0), _tempDir, isWindows: true, tempDownloadDirectory: downloadDir))
        {
            UpdateDownloadResult bad = await svc.DownloadAndVerifyInstallerAsync(release);
            Assert.False(bad.Succeeded);
            Assert.Contains("SHA-256", bad.ErrorMessage);
            Assert.False(File.Exists(Path.Combine(downloadDir, "Ungenuity-Setup-v2.2.0-win-x64.exe")));
        }
    }

    [Fact]
    public async Task UpdateViewModel_FiltersSkippedVersions_AndHandlesInstalledVsPortableActions()
    {
        var release = new UpdateReleaseInfo(
            TagName: "v2.2.0",
            Version: new SemVerVersion(2, 2, 0),
            ReleaseName: "v2.2.0",
            ReleaseNotes: "Notes",
            HtmlUrl: "https://github.com/omarafifi-1/Ungenuity/releases/tag/v2.2.0",
            InstallerDownloadUrl: "https://example.test/setup.exe",
            InstallerFileName: "Ungenuity-Setup-v2.2.0-win-x64.exe",
            ChecksumsDownloadUrl: "https://example.test/SHA256SUMS.txt");

        var settingsStore = new JsonAppSettingsStore(Path.Combine(_tempDir, "settings.json"));
        var shell = new RecordingShell();
        var updateService = new FakeUpdateService(AppInstallKind.Installed, release, @"C:\Temp\setup.exe");

        using var installedVm = new UpdateViewModel(updateService, settingsStore, shell, new SyncDispatcher(), TimeSpan.Zero);
        installedVm.ScheduleStartupUpdateCheck();
        await Task.Delay(50);

        Assert.True(installedVm.IsUpdateBannerVisible);
        Assert.Equal("Download & Install", installedVm.PrimaryUpdateActionLabel);

        // Skip persists and suppresses auto-check banner
        installedVm.SkipUpdateCommand.Execute(null);
        Assert.False(installedVm.IsUpdateBannerVisible);
        Assert.Equal("2.2.0", settingsStore.Load().SkippedUpdateVersion);

        using var secondVm = new UpdateViewModel(updateService, settingsStore, shell, new SyncDispatcher(), TimeSpan.Zero);
        secondVm.ScheduleStartupUpdateCheck();
        await Task.Delay(50);
        Assert.False(secondVm.IsUpdateBannerVisible);

        // Manual check overrides skip
        await secondVm.CheckForUpdatesAsync();
        Assert.True(secondVm.IsUpdateBannerVisible);

        // Installed ApplyUpdate launches silent installer with forced close fallback and requests exit
        await secondVm.ApplyUpdateCommand.ExecuteAsync(null);
        Assert.Equal("/SILENT /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /NORESTART", GitHubUpdateService.InstallerSilentArguments);
        Assert.Equal((@"C:\Temp\setup.exe", "/SILENT /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /NORESTART"), shell.LastLaunchedProcess);
        Assert.True(shell.ExitRequested);

        // Portable build opens release URL in browser instead of running installer
        var portableShell = new RecordingShell();
        var portableService = new FakeUpdateService(AppInstallKind.Portable, release, @"C:\Temp\setup.exe");
        using var portableVm = new UpdateViewModel(portableService, settingsStore, portableShell, new SyncDispatcher(), Timeout.InfiniteTimeSpan);
        await portableVm.CheckForUpdatesAsync();
        Assert.Equal("Download", portableVm.PrimaryUpdateActionLabel);
        await portableVm.ApplyUpdateCommand.ExecuteAsync(null);
        Assert.Equal(release.HtmlUrl, portableShell.LastOpenedUrl);
        Assert.Null(portableShell.LastLaunchedProcess);
        Assert.False(portableShell.ExitRequested);
    }

    [Fact]
    public void UpdateViewModel_FormatsProgressSubtitleAndPrimaryButtonLabelAcrossAllPhases()
    {
        long tenMb = 10L * 1024 * 1024;
        long fortyMb = 40L * 1024 * 1024;

        Assert.Equal(
            "Downloading v2.2.0... 25% (10.0 / 40.0 MB)",
            UpdateViewModel.FormatProgressSubtitle("v2.2.0", new UpdateDownloadProgress(tenMb, fortyMb, UpdateDownloadPhase.Downloading)));

        Assert.Equal(
            "Downloading v2.2.0... 10.0 MB",
            UpdateViewModel.FormatProgressSubtitle("2.2.0", new UpdateDownloadProgress(tenMb, null, UpdateDownloadPhase.Downloading)));

        Assert.Equal(
            "Verifying SHA-256 checksum...",
            UpdateViewModel.FormatProgressSubtitle("v2.2.0", new UpdateDownloadProgress(fortyMb, fortyMb, UpdateDownloadPhase.VerifyingChecksum)));

        Assert.Equal(
            "Verified. Launching installer...",
            UpdateViewModel.FormatProgressSubtitle("v2.2.0", new UpdateDownloadProgress(fortyMb, fortyMb, UpdateDownloadPhase.LaunchingInstaller)));

        Assert.Equal("Download & Install", UpdateViewModel.FormatPrimaryButtonLabel(true, false, null, 0, false));
        Assert.Equal("Download", UpdateViewModel.FormatPrimaryButtonLabel(false, false, null, 0, false));
        Assert.Equal("Downloading... 42%", UpdateViewModel.FormatPrimaryButtonLabel(true, true, UpdateDownloadPhase.Downloading, 41.7, true));
        Assert.Equal("Downloading...", UpdateViewModel.FormatPrimaryButtonLabel(true, true, UpdateDownloadPhase.Downloading, 0, false));
        Assert.Equal("Verifying...", UpdateViewModel.FormatPrimaryButtonLabel(true, true, UpdateDownloadPhase.VerifyingChecksum, 100, true));
        Assert.Equal("Launching...", UpdateViewModel.FormatPrimaryButtonLabel(true, true, UpdateDownloadPhase.LaunchingInstaller, 100, true));
    }

    [Fact]
    public async Task UpdateViewModel_ApplyUpdate_TransitionsDeterminateIndeterminatePhases_AndResetsOnFailure()
    {
        var release = new UpdateReleaseInfo(
            TagName: "v2.2.0",
            Version: new SemVerVersion(2, 2, 0),
            ReleaseName: "v2.2.0",
            ReleaseNotes: "Notes",
            HtmlUrl: "https://github.com/omarafifi-1/Ungenuity/releases/tag/v2.2.0",
            InstallerDownloadUrl: "https://example.test/setup.exe",
            InstallerFileName: "Ungenuity-Setup-v2.2.0-win-x64.exe",
            ChecksumsDownloadUrl: "https://example.test/SHA256SUMS.txt");

        var settingsStore = new JsonAppSettingsStore(Path.Combine(_tempDir, "phase-settings.json"));
        var shell = new RecordingShell();
        var subtitles = new List<string>();
        var buttonLabels = new List<string>();
        var indeterminateStates = new List<bool>();

        long totalBytes = 4L * 1024 * 1024;
        var updateService = new FakeUpdateService(
            AppInstallKind.Installed,
            release,
            @"C:\Temp\setup.exe",
            progressSequence:
            [
                new UpdateDownloadProgress(0, null, UpdateDownloadPhase.Downloading),
                new UpdateDownloadProgress(totalBytes / 2, totalBytes, UpdateDownloadPhase.Downloading),
                new UpdateDownloadProgress(totalBytes, totalBytes, UpdateDownloadPhase.Downloading),
                new UpdateDownloadProgress(totalBytes, totalBytes, UpdateDownloadPhase.VerifyingChecksum),
            ]);

        using var vm = new UpdateViewModel(updateService, settingsStore, shell, new SyncDispatcher(), TimeSpan.Zero);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UpdateViewModel.UpdateBannerSummary))
            {
                subtitles.Add(vm.UpdateBannerSummary);
            }
            else if (e.PropertyName == nameof(UpdateViewModel.PrimaryUpdateActionLabel))
            {
                buttonLabels.Add(vm.PrimaryUpdateActionLabel);
            }
            else if (e.PropertyName == nameof(UpdateViewModel.IsDownloadIndeterminate))
            {
                indeterminateStates.Add(vm.IsDownloadIndeterminate);
            }
        };

        await vm.CheckForUpdatesAsync();
        await vm.ApplyUpdateCommand.ExecuteAsync(null);

        Assert.Contains("Downloading v2.2.0... 0.0 MB", subtitles);
        Assert.Contains("Downloading v2.2.0... 50% (2.0 / 4.0 MB)", subtitles);
        Assert.Contains("Downloading v2.2.0... 100% (4.0 / 4.0 MB)", subtitles);
        Assert.Contains("Verifying SHA-256 checksum...", subtitles);
        Assert.Contains("Verified. Launching installer...", subtitles);

        Assert.Contains("Downloading... 50%", buttonLabels);
        Assert.Contains("Downloading... 100%", buttonLabels);
        Assert.Contains("Verifying...", buttonLabels);
        Assert.Contains("Launching...", buttonLabels);

        Assert.Contains(true, indeterminateStates);
        Assert.Contains(false, indeterminateStates);
        Assert.True(vm.IsDownloadIndeterminate); // Final phase is LaunchingInstaller
        Assert.True(shell.ExitRequested);

        // Verify failure resets download state and re-enables actions
        var failingService = new FakeUpdateService(
            AppInstallKind.Installed,
            release,
            installerPath: null,
            downloadResultOverride: new UpdateDownloadResult(false, ErrorMessage: "SHA-256 checksum verification failed."));
        using var failVm = new UpdateViewModel(failingService, settingsStore, new RecordingShell(), new SyncDispatcher(), Timeout.InfiniteTimeSpan);
        await failVm.CheckForUpdatesAsync();
        await failVm.ApplyUpdateCommand.ExecuteAsync(null);

        Assert.False(failVm.IsDownloadingUpdate);
        Assert.False(failVm.IsDownloadIndeterminate);
        Assert.Null(failVm.ActiveDownloadPhase);
        Assert.Equal("Download & Install", failVm.PrimaryUpdateActionLabel);
        Assert.Equal("SHA-256 checksum verification failed.", failVm.StatusText);
    }

    private sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed class FakeUpdateService(
        AppInstallKind installKind,
        UpdateReleaseInfo release,
        string? installerPath,
        IReadOnlyList<UpdateDownloadProgress>? progressSequence = null,
        UpdateDownloadResult? downloadResultOverride = null) : IUpdateService
    {
        public SemVerVersion CurrentVersion => new(2, 1, 0);
        public AppInstallKind InstallKind => installKind;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, release));
        public Task<UpdateDownloadResult> DownloadAndVerifyInstallerAsync(
            UpdateReleaseInfo r, IProgress<UpdateDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            if (progress is not null && progressSequence is not null)
            {
                foreach (UpdateDownloadProgress item in progressSequence)
                {
                    progress.Report(item);
                }
            }

            return Task.FromResult(downloadResultOverride ?? new UpdateDownloadResult(true, installerPath));
        }
    }

    private sealed class RecordingShell : IPlatformShellService
    {
        public string? LastOpenedUrl { get; private set; }
        public (string FilePath, string Arguments)? LastLaunchedProcess { get; private set; }
        public bool ExitRequested { get; private set; }
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
        public bool TryOpenUrl(string url) { LastOpenedUrl = url; return true; }
        public bool TryLaunchProcess(string filePath, string arguments) { LastLaunchedProcess = (filePath, arguments); return true; }
        public void RequestExitApplication() => ExitRequested = true;
    }

    private sealed class SyncDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }
}
