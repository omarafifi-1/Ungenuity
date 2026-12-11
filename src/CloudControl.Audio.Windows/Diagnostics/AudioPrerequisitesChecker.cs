using CloudControl.Audio.Windows.Dsp;
using CloudControl.Audio.Windows.Spatial;
using CloudControl.Core.Interfaces;
using CloudControl.Core.Models;

namespace CloudControl.Audio.Windows.Diagnostics;

public sealed class AudioPrerequisitesChecker : IAudioPrerequisitesChecker
{
    private readonly EqualizerApoConfigWriter _configWriter;
    private readonly SpatialAudioService _spatialAudioService;

    public AudioPrerequisitesChecker(
        EqualizerApoConfigWriter? configWriter = null,
        SpatialAudioService? spatialAudioService = null)
    {
        _configWriter = configWriter ?? new EqualizerApoConfigWriter();
        _spatialAudioService = spatialAudioService ?? new SpatialAudioService();
    }

    public AudioDiagnosticStatus Check()
    {
        var warnings = new List<string>();

        string root = _configWriter.EqualizerApoRoot;
        bool isApoInstalled = Directory.Exists(root) &&
            (Directory.Exists(_configWriter.ConfigDirectory) ||
             File.Exists(Path.Combine(root, "EqualizerAPO.dll")) ||
             File.Exists(Path.Combine(root, "Editor.exe")));

        if (!isApoInstalled)
        {
            warnings.Add(
                $"Equalizer APO was not found at '{root}'. Install Equalizer APO so EQ, HeSuVi convolution, and mic DSP can run.");
        }

        bool hasMasterIncludes = _configWriter.HasMasterConfigIncludes();
        if (!hasMasterIncludes)
        {
            warnings.Add(
                $"Master config '{_configWriter.MasterConfigPath}' does not yet include both '{EqualizerApoConfigWriter.PlaybackConfigFileName}' and '{EqualizerApoConfigWriter.MicConfigFileName}'.");
        }

        string? rnNoisePath = _configWriter.ResolveRnNoisePluginPath();
        bool isRnNoiseInstalled = rnNoisePath is not null;
        if (!isRnNoiseInstalled)
        {
            warnings.Add(
                $"RNNoise VST2 DLL (rnnoise_mono.dll, rnnoise_stereo.dll, or librnnoise_vst.dll) was not found in '{_configWriter.VstPluginsDirectory}'.");
        }

        string? soundVolumeViewPath = _spatialAudioService.ResolveExecutablePath();
        bool isSoundVolumeViewAvailable = soundVolumeViewPath is not null;
        if (!isSoundVolumeViewAvailable)
        {
            warnings.Add(
                "SoundVolumeView.exe was not found; Windows Spatial Sound switching (DTS Headphone:X / Windows Sonic) will be unavailable.");
        }

        return new AudioDiagnosticStatus(
            IsEqualizerApoInstalled: isApoInstalled,
            EqualizerApoInstallPath: isApoInstalled ? root : null,
            HasMasterConfigIncludes: hasMasterIncludes,
            IsRnNoisePluginInstalled: isRnNoiseInstalled,
            RnNoisePluginPath: rnNoisePath,
            IsSoundVolumeViewAvailable: isSoundVolumeViewAvailable,
            SoundVolumeViewPath: soundVolumeViewPath,
            Warnings: warnings);
    }
}
