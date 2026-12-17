using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia.Services.Fallback;

/// <summary>
/// Safe audio diagnostics checker used on non-Windows hosts or fallback mode.
/// </summary>
public sealed class NoOpAudioPrerequisitesChecker : IAudioPrerequisitesChecker
{
    public AudioDiagnosticStatus Check() =>
        new(
            IsEqualizerApoInstalled: false,
            EqualizerApoInstallPath: null,
            HasMasterConfigIncludes: false,
            IsRnNoisePluginInstalled: false,
            RnNoisePluginPath: null,
            IsSoundVolumeViewAvailable: false,
            SoundVolumeViewPath: null,
            Warnings:
            [
                "Windows Core Audio, Equalizer APO, and SoundVolumeView integration are inactive on this host.",
            ]);
}
