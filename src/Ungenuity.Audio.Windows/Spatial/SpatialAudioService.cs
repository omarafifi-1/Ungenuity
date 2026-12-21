using System.ComponentModel;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Windows.Spatial;

public sealed class SpatialAudioService : ISpatialAudioService
{
    public const string DefaultDeviceId = @"HyperX Cloud III\Device\Headphones\Render";
    public const string ExecutableFileName = "SoundVolumeView.exe";
    public const string DtsHeadphoneXFormat = "DTS Headphone:X";
    public const string WindowsSonicFormat = "{b53d940c-b846-4831-9f76-d102b9b725a0}";

    private readonly IProcessRunner _processRunner;
    private readonly string? _configuredExecutablePath;
    private string _fallbackDeviceId;
    private string? _resolvedPlaybackDeviceId;
    private readonly string _appBaseDirectory;
    private readonly string _localAppDataDirectory;
    private readonly string? _pathEnvironmentVariable;
    private readonly Func<string, bool> _fileExists;

    private SpatialMode _activeMode = SpatialMode.Off;

    public SpatialAudioService()
        : this(processRunner: null)
    {
    }

    public SpatialAudioService(
        IProcessRunner? processRunner = null,
        string? configuredExecutablePath = null,
        string deviceId = DefaultDeviceId,
        string? appBaseDirectory = null,
        string? localAppDataDirectory = null,
        string? pathEnvironmentVariable = null,
        Func<string, bool>? fileExists = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        _processRunner = processRunner ?? new ProcessRunner();
        _configuredExecutablePath = string.IsNullOrWhiteSpace(configuredExecutablePath)
            ? null
            : configuredExecutablePath.Trim();
        _fallbackDeviceId = deviceId.Trim();
        _appBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppContext.BaseDirectory
            : appBaseDirectory.Trim();
        _localAppDataDirectory = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataDirectory.Trim();
        _pathEnvironmentVariable = pathEnvironmentVariable ?? Environment.GetEnvironmentVariable("PATH");
        _fileExists = fileExists ?? File.Exists;
    }

    public string DeviceId => Volatile.Read(ref _resolvedPlaybackDeviceId) ?? Volatile.Read(ref _fallbackDeviceId);

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
        ArgumentException.ThrowIfNullOrWhiteSpace(audioTarget.SpatialDeviceId);

        Volatile.Write(ref _fallbackDeviceId, audioTarget.SpatialDeviceId.Trim());
        Volatile.Write(ref _resolvedPlaybackDeviceId, null);
    }

    public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint)
    {
        string? resolvedId = playbackEndpoint is not null && AudioEndpointInfo.IsMmDeviceId(playbackEndpoint.Id)
            ? playbackEndpoint.Id.Trim()
            : null;

        Volatile.Write(ref _resolvedPlaybackDeviceId, resolvedId);
    }

    public string? ResolveExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(_configuredExecutablePath) && _fileExists(_configuredExecutablePath))
        {
            return _configuredExecutablePath;
        }

        if (!string.IsNullOrWhiteSpace(_appBaseDirectory))
        {
            string installerToolsPath = Path.Combine(_appBaseDirectory, "Tools", "SoundVolumeView", ExecutableFileName);
            if (_fileExists(installerToolsPath))
            {
                return installerToolsPath;
            }

            string appToolsPath = Path.Combine(_appBaseDirectory, "Tools", ExecutableFileName);
            if (_fileExists(appToolsPath))
            {
                return appToolsPath;
            }

            string appRootPath = Path.Combine(_appBaseDirectory, ExecutableFileName);
            if (_fileExists(appRootPath))
            {
                return appRootPath;
            }
        }

        if (!string.IsNullOrWhiteSpace(_localAppDataDirectory))
        {
            string localToolsPath = Path.Combine(_localAppDataDirectory, "Ungenuity", "tools", ExecutableFileName);
            if (_fileExists(localToolsPath))
            {
                return localToolsPath;
            }
        }

        if (!string.IsNullOrWhiteSpace(_pathEnvironmentVariable))
        {
            foreach (string rawSegment in _pathEnvironmentVariable.Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string segment = rawSegment.Trim('"');
                if (string.IsNullOrWhiteSpace(segment))
                {
                    continue;
                }

                string pathCandidate = Path.Combine(segment, ExecutableFileName);
                if (_fileExists(pathCandidate))
                {
                    return pathCandidate;
                }
            }
        }

        return null;
    }

    public static string MapModeToFormat(SpatialMode mode) => mode switch
    {
        SpatialMode.DtsHeadphoneX => DtsHeadphoneXFormat,
        SpatialMode.WindowsSonic => WindowsSonicFormat,
        SpatialMode.Off => string.Empty,
        SpatialMode.HeSuVi => string.Empty,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported spatial mode."),
    };

    public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_activeMode);
    }

    public async Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string format = MapModeToFormat(mode);
        string? executablePath = ResolveExecutablePath();

        if (executablePath is null)
        {
            return new SpatialSwitchResult(
                Succeeded: false,
                RequestedMode: mode,
                ExecutablePath: null,
                ExitCode: null,
                ErrorMessage:
                $"{ExecutableFileName} was not found. Checked configured path, " +
                "<AppBaseDir>\\Tools\\SoundVolumeView, <AppBaseDir>\\Tools, <AppBaseDir>, %LocalAppData%\\Ungenuity\\tools, and PATH.");
        }

        ProcessExecutionResult result;
        try
        {
            string targetDeviceId = DeviceId;
            result = await _processRunner.RunAsync(
                executablePath,
                ["/SetSpatial", targetDeviceId, format],
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or TimeoutException)
        {
            return new SpatialSwitchResult(
                Succeeded: false,
                RequestedMode: mode,
                ExecutablePath: executablePath,
                ExitCode: null,
                ErrorMessage: $"Failed to execute '{executablePath}': {ex.Message}");
        }

        if (result.ExitCode != 0)
        {
            string details = !string.IsNullOrWhiteSpace(result.StandardError)
                ? result.StandardError.Trim()
                : result.StandardOutput.Trim();
            string message = string.IsNullOrWhiteSpace(details)
                ? $"SoundVolumeView.exe exited with code {result.ExitCode}."
                : $"SoundVolumeView.exe exited with code {result.ExitCode}: {details}";

            return new SpatialSwitchResult(
                Succeeded: false,
                RequestedMode: mode,
                ExecutablePath: executablePath,
                ExitCode: result.ExitCode,
                ErrorMessage: message);
        }

        _activeMode = mode;
        return new SpatialSwitchResult(
            Succeeded: true,
            RequestedMode: mode,
            ExecutablePath: executablePath,
            ExitCode: 0,
            ErrorMessage: null);
    }

    public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<SpatialMode> modes = ResolveExecutablePath() is not null
            ? [SpatialMode.Off, SpatialMode.DtsHeadphoneX, SpatialMode.WindowsSonic, SpatialMode.HeSuVi]
            : [SpatialMode.Off, SpatialMode.HeSuVi];

        return Task.FromResult(modes);
    }
}
