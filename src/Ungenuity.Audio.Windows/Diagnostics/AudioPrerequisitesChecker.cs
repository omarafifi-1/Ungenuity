using Ungenuity.Audio.Windows.Dsp;
using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Windows.Diagnostics;

public sealed class AudioPrerequisitesChecker : IAudioPrerequisitesChecker
{
    public const string BackendName = "Equalizer APO";
    public const string BackendShortName = "APO";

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
        var detailedWarnings = new List<AudioDiagnosticWarning>();

        string root = _configWriter.EqualizerApoRoot;
        bool isApoInstalled = Directory.Exists(root) &&
            (Directory.Exists(_configWriter.ConfigDirectory) ||
             File.Exists(Path.Combine(root, "EqualizerAPO.dll")) ||
             File.Exists(Path.Combine(root, "DeviceSelector.exe")) ||
             File.Exists(Path.Combine(root, "Configurator.exe")) ||
             File.Exists(Path.Combine(root, "Editor.exe")));

        if (!isApoInstalled)
        {
            string message =
                $"Equalizer APO was not found at '{root}'. Install Equalizer APO so EQ, HeSuVi convolution, and mic DSP can run.";
            warnings.Add(message);
            detailedWarnings.Add(new AudioDiagnosticWarning(message, IsOptionalWhenDspUnused: true));
        }

        bool hasMasterIncludes = _configWriter.HasMasterConfigIncludes();
        if (!hasMasterIncludes)
        {
            string message =
                $"Master config '{_configWriter.MasterConfigPath}' does not yet include both '{EqualizerApoConfigWriter.PlaybackConfigFileName}' and '{EqualizerApoConfigWriter.MicConfigFileName}'.";
            warnings.Add(message);
            detailedWarnings.Add(new AudioDiagnosticWarning(message, IsOptionalWhenDspUnused: true));
        }

        string? rnNoisePath = _configWriter.ResolveRnNoisePluginPath();
        bool isRnNoiseInstalled = rnNoisePath is not null;
        if (!isRnNoiseInstalled)
        {
            string message =
                $"RNNoise VST2 DLL (rnnoise_mono.dll, rnnoise_stereo.dll, or librnnoise_vst.dll) was not found in '{_configWriter.VstPluginsDirectory}'.";
            warnings.Add(message);
            detailedWarnings.Add(new AudioDiagnosticWarning(message, IsOptionalWhenDspUnused: true));
        }

        string? soundVolumeViewPath = _spatialAudioService.ResolveExecutablePath();
        bool isSoundVolumeViewAvailable = soundVolumeViewPath is not null;
        if (!isSoundVolumeViewAvailable)
        {
            string message =
                "SoundVolumeView.exe was not found; Windows Spatial Sound switching (DTS Headphone:X / Windows Sonic) will be unavailable.";
            warnings.Add(message);
            detailedWarnings.Add(new AudioDiagnosticWarning(message, IsOptionalWhenDspUnused: false));
        }

        return new AudioDiagnosticStatus(
            DspBackendName: BackendName,
            IsDspBackendReady: isApoInstalled,
            DspBackendPath: isApoInstalled ? root : null,
            HasDspConfigLinked: hasMasterIncludes,
            IsMicNoiseSuppressionReady: isRnNoiseInstalled,
            MicNoiseSuppressionPluginPath: rnNoisePath,
            IsSpatialToolAvailable: isSoundVolumeViewAvailable,
            SpatialToolPath: soundVolumeViewPath,
            Warnings: warnings)
        {
            DspBackendShortName = BackendShortName,
            DiagnosticsSectionTitle = "AUDIO ENGINE & EQUALIZER APO",
            RequiresDspConfigLink = true,
            DspConfigLinkLabel = "Playback & Capture Hooks",
            DspConfigLinkDetails = $"{EqualizerApoConfigWriter.PlaybackConfigFileName} & {EqualizerApoConfigWriter.MicConfigFileName}",
            MicNoiseSuppressionLabel = "RNNoise VST2 Plugin",
            MicNoiseSuppressionDescription =
                "Real-time neural voice isolation in Equalizer APO before EQ and gain (requires 48 kHz mic format).",
            SupportsMicNoiseSuppressionChunkData = true,
            MicNoiseSuppressionChunkDataDescription =
                "Optional Equalizer APO-exported ChunkData string. Leave blank unless supplying a custom VST preset.",
            SupportsSpatialTool = true,
            SpatialToolLabel = SpatialAudioService.ExecutableFileName,
            DetailedWarnings = detailedWarnings,
            ChecklistTitle = "WINDOWS AUDIO CHECKLIST",
            ChecklistItems =
            [
                "• Set your headset Microphone format to 48,000 Hz in Windows Sound settings (required by RNNoise VST2).",
                "• Keep Audio Enhancements set to Device Default Effects on both Playback and Microphone endpoints.",
            ],
        };
    }
}
