using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Avalonia.Services;

internal enum LinuxPackageFormat
{
    None,
    Deb,
    Rpm,
    ArchPkg,
}

internal sealed class LinuxPackageUpdateInstaller : IPlatformUpdateInstaller
{
    private readonly IPlatformShellService _platformShell;
    private readonly Lazy<LinuxPackageFormat> _packageFormat;
    private readonly Func<string, LinuxPackageFormat, CancellationToken, Task<UpdateInstallResult>> _installRunner;

    public LinuxPackageUpdateInstaller(
        IPlatformShellService platformShell,
        string? appDirectoryOverride = null,
        Func<LinuxPackageFormat>? formatDetector = null,
        Func<string, LinuxPackageFormat, CancellationToken, Task<UpdateInstallResult>>? installRunner = null)
    {
        _platformShell = platformShell ?? throw new ArgumentNullException(nameof(platformShell));
        _packageFormat = new Lazy<LinuxPackageFormat>(formatDetector ?? (() =>
            LinuxPackageUpdater.DetectPackageFormat(
                appDirectoryOverride ?? AppContext.BaseDirectory,
                isLinux: OperatingSystem.IsLinux(),
                RuntimeInformation.OSArchitecture)));
        _installRunner = installRunner ?? LinuxPackageUpdater.InstallPackageAsync;
    }

    public AppInstallKind InstallKind =>
        _packageFormat.Value != LinuxPackageFormat.None
            ? AppInstallKind.Installed
            : AppInstallKind.Portable;

    public PlatformUpdatePackageSpec? PackageSpec =>
        LinuxPackageUpdater.GetPackageSpec(_packageFormat.Value);

    public UpdateDownloadPhase InstallPhase => UpdateDownloadPhase.InstallingUpdate;

    public async Task<UpdateInstallResult> InstallVerifiedPackageAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        UpdateInstallResult result = await _installRunner(packagePath, _packageFormat.Value, cancellationToken)
            .ConfigureAwait(false);

        if (result.Succeeded)
        {
            TryDeleteTempPackage(packagePath);
            _platformShell.RequestRelaunchApplication();
        }

        return result;
    }

    private static void TryDeleteTempPackage(string packagePath)
    {
        try
        {
            if (File.Exists(packagePath))
            {
                File.Delete(packagePath);
            }
        }
        catch
        {
            // Best-effort cleanup of installed temporary package.
        }
    }
}

/// <summary>
/// Detects Linux system-package installations (.deb, .rpm, .pkg.tar.zst) and installs
/// SHA-256-verified update packages via Polkit (<c>pkexec</c>).
/// </summary>
internal static class LinuxPackageUpdater
{
    private static readonly TimeSpan PackageQueryTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PackageInstallTimeout = TimeSpan.FromMinutes(5);

    internal static LinuxPackageFormat DetectPackageFormat(
        string? appDirectory,
        bool isLinux,
        Architecture architecture,
        Func<string, bool>? executableExists = null,
        Func<string, IReadOnlyList<string>, (int ExitCode, string Output)>? processProbe = null)
    {
        if (!isLinux || architecture != Architecture.X64 || string.IsNullOrWhiteSpace(appDirectory))
        {
            return LinuxPackageFormat.None;
        }

        Func<string, bool> hasExecutable = executableExists ?? IsExecutableAvailableOnPath;
        if (!hasExecutable("pkexec"))
        {
            return LinuxPackageFormat.None;
        }

        string probeTarget = ResolveProbeTarget(appDirectory);
        Func<string, IReadOnlyList<string>, (int ExitCode, string Output)> runProbe = processProbe ?? RunQuickProbe;

        if (hasExecutable("dpkg-query") &&
            (hasExecutable("apt-get") || hasExecutable("dpkg")) &&
            IsOwnedByUngenuityPackage(runProbe("dpkg-query", ["-S", probeTarget])))
        {
            return LinuxPackageFormat.Deb;
        }

        if (hasExecutable("rpm") &&
            IsOwnedByUngenuityPackage(runProbe("rpm", ["-qf", probeTarget])))
        {
            return LinuxPackageFormat.Rpm;
        }

        if (hasExecutable("pacman") &&
            IsOwnedByUngenuityPackage(runProbe("pacman", ["-Qo", probeTarget])))
        {
            return LinuxPackageFormat.ArchPkg;
        }

        return LinuxPackageFormat.None;
    }

    internal static PlatformUpdatePackageSpec? GetPackageSpec(LinuxPackageFormat format) =>
        format switch
        {
            LinuxPackageFormat.Deb => new PlatformUpdatePackageSpec(
                ExactFileNameTemplate: "ungenuity_{version}_amd64.deb",
                FallbackPrefix: "ungenuity",
                FallbackSuffix: "_amd64.deb"),
            LinuxPackageFormat.Rpm => new PlatformUpdatePackageSpec(
                ExactFileNameTemplate: "ungenuity-{version}-1.x86_64.rpm",
                FallbackPrefix: "ungenuity",
                FallbackSuffix: ".x86_64.rpm"),
            LinuxPackageFormat.ArchPkg => new PlatformUpdatePackageSpec(
                ExactFileNameTemplate: "ungenuity-{version}-1-x86_64.pkg.tar.zst",
                FallbackPrefix: "ungenuity",
                FallbackSuffix: "-x86_64.pkg.tar.zst"),
            _ => null,
        };

    internal static bool TryBuildInstallCommand(
        string packagePath,
        LinuxPackageFormat packageFormat,
        [NotNullWhen(true)] out string? fileName,
        [NotNullWhen(true)] out IReadOnlyList<string>? arguments,
        Func<string, bool>? executableExists = null)
    {
        fileName = null;
        arguments = null;

        if (string.IsNullOrWhiteSpace(packagePath) || packageFormat == LinuxPackageFormat.None)
        {
            return false;
        }

        Func<string, bool> hasExecutable = executableExists ?? IsExecutableAvailableOnPath;
        if (!hasExecutable("pkexec"))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(packagePath.Trim());
        switch (packageFormat)
        {
            case LinuxPackageFormat.Deb:
                if (hasExecutable("apt-get"))
                {
                    fileName = "pkexec";
                    arguments =
                    [
                        "apt-get",
                        "install",
                        "-y",
                        "-o",
                        "Dpkg::Options::=--force-confdef",
                        "-o",
                        "Dpkg::Options::=--force-confold",
                        fullPath,
                    ];
                    return true;
                }

                if (hasExecutable("dpkg"))
                {
                    fileName = "pkexec";
                    arguments = ["dpkg", "-i", fullPath];
                    return true;
                }

                return false;

            case LinuxPackageFormat.Rpm:
                if (hasExecutable("dnf"))
                {
                    fileName = "pkexec";
                    arguments = ["dnf", "install", "-y", fullPath];
                    return true;
                }

                if (hasExecutable("zypper"))
                {
                    fileName = "pkexec";
                    arguments = ["zypper", "--non-interactive", "install", "--allow-unsigned-rpm", fullPath];
                    return true;
                }

                if (hasExecutable("rpm"))
                {
                    fileName = "pkexec";
                    arguments = ["rpm", "-Uvh", fullPath];
                    return true;
                }

                return false;

            case LinuxPackageFormat.ArchPkg:
                if (hasExecutable("pacman"))
                {
                    fileName = "pkexec";
                    arguments = ["pacman", "-U", "--noconfirm", fullPath];
                    return true;
                }

                return false;

            default:
                return false;
        }
    }

    internal static async Task<UpdateInstallResult> InstallPackageAsync(
        string packagePath,
        LinuxPackageFormat packageFormat,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildInstallCommand(packagePath, packageFormat, out string? fileName, out IReadOnlyList<string>? arguments))
        {
            return new UpdateInstallResult(
                Succeeded: false,
                ErrorMessage: "Could not locate pkexec or a supported Linux package manager. You can download the update from GitHub.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        foreach (string arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        try
        {
            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return new UpdateInstallResult(Succeeded: false, ErrorMessage: $"Failed to start '{fileName}'.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(PackageInstallTimeout);

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best-effort cleanup on timeout.
                }

                return new UpdateInstallResult(
                    Succeeded: false,
                    ErrorMessage: "Package installation timed out after 5 minutes.");
            }

            string stderr = string.Empty;
            string stdout = string.Empty;
            try
            {
                stderr = await stderrTask.ConfigureAwait(false);
                stdout = await stdoutTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore stream read errors after process exit.
            }

            if (process.ExitCode == 0)
            {
                return new UpdateInstallResult(Succeeded: true);
            }

            if (process.ExitCode is 126 or 127)
            {
                return new UpdateInstallResult(
                    Succeeded: false,
                    WasCanceled: true,
                    ErrorMessage: "Authentication was canceled or denied.");
            }

            string detail = ExtractLastNonEmptyLine(stderr) ?? ExtractLastNonEmptyLine(stdout) ?? $"Process exited with code {process.ExitCode}.";
            return new UpdateInstallResult(
                Succeeded: false,
                ErrorMessage: $"Package installation failed: {detail}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new UpdateInstallResult(
                Succeeded: false,
                ErrorMessage: $"Unable to launch '{fileName}': {ex.Message}");
        }
    }

    private static string ResolveProbeTarget(string appDirectory)
    {
        string trimmed = appDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmed))
        {
            return appDirectory;
        }

        string binaryCandidate = Path.Combine(trimmed, "Ungenuity");
        return File.Exists(binaryCandidate) ? binaryCandidate : trimmed;
    }

    private static bool IsOwnedByUngenuityPackage((int ExitCode, string Output) probeResult) =>
        probeResult.ExitCode == 0 &&
        !string.IsNullOrWhiteSpace(probeResult.Output) &&
        probeResult.Output.Contains("ungenuity", StringComparison.OrdinalIgnoreCase);

    private static bool IsExecutableAvailableOnPath(string executableName)
    {
        if (string.IsNullOrWhiteSpace(executableName))
        {
            return false;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return false;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(dir, executableName)))
                {
                    return true;
                }
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return false;
    }

    private static (int ExitCode, string Output) RunQuickProbe(string fileName, IReadOnlyList<string> arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            foreach (string arg in arguments)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return (-1, string.Empty);
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit((int)PackageQueryTimeout.TotalMilliseconds))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore kill race.
                }

                return (-1, string.Empty);
            }

            string output = stdoutTask.Wait(TimeSpan.FromMilliseconds(250)) ? stdoutTask.Result : string.Empty;
            return (process.ExitCode, output);
        }
        catch
        {
            return (-1, string.Empty);
        }
    }

    private static string? ExtractLastNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 ? lines[^1] : null;
    }
}
