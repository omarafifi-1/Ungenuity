using Ungenuity.App.Avalonia.Services;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using CpuArchitecture = System.Runtime.InteropServices.Architecture;

namespace Ungenuity.Tests;

public sealed class LinuxPackageUpdaterTests
{
    [Fact]
    public void DetectPackageFormat_DetectsDebRpmArchAndRejectsUnownedOrUnsupported()
    {
        Assert.Equal(
            LinuxPackageFormat.Deb,
            LinuxPackageUpdater.DetectPackageFormat(
                "/usr/lib/ungenuity",
                isLinux: true,
                CpuArchitecture.X64,
                executableExists: exe => exe is "pkexec" or "dpkg-query" or "apt-get",
                processProbe: (exe, _) => exe == "dpkg-query" ? (0, "ungenuity: /usr/lib/ungenuity/Ungenuity") : (1, string.Empty)));

        Assert.Equal(
            LinuxPackageFormat.Rpm,
            LinuxPackageUpdater.DetectPackageFormat(
                "/usr/lib/ungenuity",
                isLinux: true,
                CpuArchitecture.X64,
                executableExists: exe => exe is "pkexec" or "rpm",
                processProbe: (exe, _) => exe == "rpm" ? (0, "ungenuity-3.0.0-1.x86_64") : (1, string.Empty)));

        Assert.Equal(
            LinuxPackageFormat.ArchPkg,
            LinuxPackageUpdater.DetectPackageFormat(
                "/usr/lib/ungenuity",
                isLinux: true,
                CpuArchitecture.X64,
                executableExists: exe => exe is "pkexec" or "pacman",
                processProbe: (exe, _) => exe == "pacman" ? (0, "/usr/lib/ungenuity is owned by ungenuity 3.0.0-1") : (1, string.Empty)));

        // Unowned / dev directory -> None
        Assert.Equal(
            LinuxPackageFormat.None,
            LinuxPackageUpdater.DetectPackageFormat(
                "/home/dev/Ungenuity/bin/Debug",
                isLinux: true,
                CpuArchitecture.X64,
                executableExists: _ => true,
                processProbe: (_, _) => (1, "not owned")));

        // Missing pkexec -> None
        Assert.Equal(
            LinuxPackageFormat.None,
            LinuxPackageUpdater.DetectPackageFormat(
                "/usr/lib/ungenuity",
                isLinux: true,
                CpuArchitecture.X64,
                executableExists: exe => exe != "pkexec",
                processProbe: (_, _) => (0, "ungenuity: /usr/lib/ungenuity")));

        // Non-x64 or non-Linux -> None
        Assert.Equal(
            LinuxPackageFormat.None,
            LinuxPackageUpdater.DetectPackageFormat(
                "/usr/lib/ungenuity",
                isLinux: true,
                CpuArchitecture.Arm64,
                executableExists: _ => true,
                processProbe: (_, _) => (0, "ungenuity: /usr/lib/ungenuity")));

        Assert.Equal(
            LinuxPackageFormat.None,
            LinuxPackageUpdater.DetectPackageFormat(
                "/usr/lib/ungenuity",
                isLinux: false,
                CpuArchitecture.X64,
                executableExists: _ => true,
                processProbe: (_, _) => (0, "ungenuity: /usr/lib/ungenuity")));
    }

    [Fact]
    public void GetPackageSpec_MapsEachLinuxFormatToExpectedReleaseAssetPattern()
    {
        PlatformUpdatePackageSpec? deb = LinuxPackageUpdater.GetPackageSpec(LinuxPackageFormat.Deb);
        Assert.NotNull(deb);
        Assert.Equal("ungenuity_{version}_amd64.deb", deb.ExactFileNameTemplate);

        PlatformUpdatePackageSpec? rpm = LinuxPackageUpdater.GetPackageSpec(LinuxPackageFormat.Rpm);
        Assert.NotNull(rpm);
        Assert.Equal("ungenuity-{version}-1.x86_64.rpm", rpm.ExactFileNameTemplate);

        PlatformUpdatePackageSpec? arch = LinuxPackageUpdater.GetPackageSpec(LinuxPackageFormat.ArchPkg);
        Assert.NotNull(arch);
        Assert.Equal("ungenuity-{version}-1-x86_64.pkg.tar.zst", arch.ExactFileNameTemplate);

        Assert.Null(LinuxPackageUpdater.GetPackageSpec(LinuxPackageFormat.None));
    }

    [Fact]
    public void TryBuildInstallCommand_SelectsExpectedPackageManagerWithPkexec()
    {
        string pkgPath = Path.Combine(Path.GetTempPath(), "ungenuity_3.1.0_amd64.deb");

        Assert.True(LinuxPackageUpdater.TryBuildInstallCommand(
            pkgPath,
            LinuxPackageFormat.Deb,
            out string? debCmd,
            out IReadOnlyList<string>? debArgs,
            executableExists: exe => exe is "pkexec" or "apt-get"));
        Assert.Equal("pkexec", debCmd);
        Assert.Equal("apt-get", debArgs![0]);
        Assert.Equal(Path.GetFullPath(pkgPath), debArgs[^1]);

        Assert.True(LinuxPackageUpdater.TryBuildInstallCommand(
            pkgPath,
            LinuxPackageFormat.Deb,
            out string? dpkgCmd,
            out IReadOnlyList<string>? dpkgArgs,
            executableExists: exe => exe is "pkexec" or "dpkg"));
        Assert.Equal("pkexec", dpkgCmd);
        Assert.Equal(["dpkg", "-i", Path.GetFullPath(pkgPath)], dpkgArgs);

        Assert.True(LinuxPackageUpdater.TryBuildInstallCommand(
            pkgPath,
            LinuxPackageFormat.Rpm,
            out string? rpmCmd,
            out IReadOnlyList<string>? rpmArgs,
            executableExists: exe => exe is "pkexec" or "dnf"));
        Assert.Equal("pkexec", rpmCmd);
        Assert.Equal(["dnf", "install", "-y", Path.GetFullPath(pkgPath)], rpmArgs);

        Assert.True(LinuxPackageUpdater.TryBuildInstallCommand(
            pkgPath,
            LinuxPackageFormat.ArchPkg,
            out string? archCmd,
            out IReadOnlyList<string>? archArgs,
            executableExists: exe => exe is "pkexec" or "pacman"));
        Assert.Equal("pkexec", archCmd);
        Assert.Equal(["pacman", "-U", "--noconfirm", Path.GetFullPath(pkgPath)], archArgs);

        Assert.False(LinuxPackageUpdater.TryBuildInstallCommand(
            pkgPath,
            LinuxPackageFormat.Deb,
            out _,
            out _,
            executableExists: exe => exe != "pkexec"));
    }

    [Fact]
    public async Task LinuxPackageUpdateInstaller_DeletesTempPackageAndRelaunchesOnSuccess()
    {
        string tempPkg = Path.Combine(Path.GetTempPath(), $"ungenuity_test_{Guid.NewGuid():N}.deb");
        File.WriteAllText(tempPkg, "fake-deb");

        try
        {
            var shell = new StubShell();
            LinuxPackageFormat? observedFormat = null;
            var installer = new LinuxPackageUpdateInstaller(
                shell,
                formatDetector: () => LinuxPackageFormat.Deb,
                installRunner: (_, fmt, _) =>
                {
                    observedFormat = fmt;
                    return Task.FromResult(new UpdateInstallResult(Succeeded: true));
                });

            Assert.Equal(AppInstallKind.Installed, installer.InstallKind);
            Assert.Equal(UpdateDownloadPhase.InstallingUpdate, installer.InstallPhase);
            Assert.Equal("ungenuity_{version}_amd64.deb", installer.PackageSpec?.ExactFileNameTemplate);

            UpdateInstallResult result = await installer.InstallVerifiedPackageAsync(tempPkg);
            Assert.True(result.Succeeded);
            Assert.Equal(LinuxPackageFormat.Deb, observedFormat);
            Assert.True(shell.RelaunchRequested);
            Assert.False(File.Exists(tempPkg));
        }
        finally
        {
            if (File.Exists(tempPkg))
            {
                File.Delete(tempPkg);
            }
        }
    }

    private sealed class StubShell : IPlatformShellService
    {
        public bool RelaunchRequested { get; private set; }
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
        public void RequestRelaunchApplication() => RelaunchRequested = true;
    }
}
