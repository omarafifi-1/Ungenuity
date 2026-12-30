using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Interfaces;

namespace Ungenuity.Audio.Windows.Diagnostics;

public sealed class WindowsAudioBackendToolsService : IAudioBackendToolsService
{
    public const string EqualizerApoDownloadUrl = "https://sourceforge.net/projects/equalizerapo/files/1.4.2/";
    public const string SpatialToolFileName = SpatialAudioService.ExecutableFileName;

    private readonly string _appBaseDirectory;
    private readonly string _localAppDataDirectory;

    public WindowsAudioBackendToolsService(
        string? appBaseDirectory = null,
        string? localAppDataDirectory = null)
    {
        _appBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppContext.BaseDirectory
            : appBaseDirectory.Trim();
        _localAppDataDirectory = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataDirectory.Trim();
    }

    public string? DspBackendInstallUrl => EqualizerApoDownloadUrl;

    public string? InstallDspBackendLabel => "Install APO";

    public bool SupportsExternalConfigurator => true;

    public string ExternalConfiguratorLabel => "Open Configurator";

    public string? ResolveExternalConfiguratorPath(string? dspBackendPath)
    {
        if (string.IsNullOrWhiteSpace(dspBackendPath))
        {
            return null;
        }

        string root = dspBackendPath.Trim();

        string deviceSelectorPath = Path.Combine(root, "DeviceSelector.exe");
        if (File.Exists(deviceSelectorPath))
        {
            return deviceSelectorPath;
        }

        string configuratorPath = Path.Combine(root, "Configurator.exe");
        if (File.Exists(configuratorPath))
        {
            return configuratorPath;
        }

        string editorPath = Path.Combine(root, "Editor.exe");
        return File.Exists(editorPath) ? editorPath : null;
    }

    public bool SupportsSpatialToolInstall => true;

    public string? SpatialToolExecutableFileName => SpatialToolFileName;

    public string? GetSuggestedSpatialToolSearchDirectory(string? currentSpatialToolPath)
    {
        if (!string.IsNullOrWhiteSpace(currentSpatialToolPath))
        {
            string? currentDir = Path.GetDirectoryName(currentSpatialToolPath);
            if (!string.IsNullOrWhiteSpace(currentDir) && Directory.Exists(currentDir))
            {
                return currentDir;
            }
        }

        if (!string.IsNullOrWhiteSpace(_appBaseDirectory))
        {
            string installerToolsDir = Path.Combine(_appBaseDirectory, "Tools", "SoundVolumeView");
            if (Directory.Exists(installerToolsDir))
            {
                return installerToolsDir;
            }
        }

        return null;
    }

    public AudioBackendToolResult InstallSpatialTool(string selectedSourcePath)
    {
        if (string.IsNullOrWhiteSpace(selectedSourcePath) || !File.Exists(selectedSourcePath))
        {
            return new AudioBackendToolResult(
                Succeeded: false,
                Title: "SoundVolumeView Error",
                Message: $"Selected file '{selectedSourcePath}' does not exist.",
                IsError: true);
        }

        string toolsDir = Path.Combine(_localAppDataDirectory, "Ungenuity", "tools");
        string targetPath = Path.Combine(toolsDir, SpatialToolFileName);

        try
        {
            Directory.CreateDirectory(toolsDir);
            if (!string.Equals(Path.GetFullPath(selectedSourcePath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selectedSourcePath, targetPath, overwrite: true);
            }

            return new AudioBackendToolResult(
                Succeeded: true,
                Title: "SoundVolumeView Configured",
                Message: $"Installed {SpatialToolFileName} to '{targetPath}'.",
                IsError: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AudioBackendToolResult(
                Succeeded: false,
                Title: "SoundVolumeView Error",
                Message: $"Unable to copy {SpatialToolFileName}: {ex.Message}",
                IsError: true);
        }
    }
}
