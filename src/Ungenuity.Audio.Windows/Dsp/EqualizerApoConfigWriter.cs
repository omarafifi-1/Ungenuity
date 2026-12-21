using System.Globalization;
using System.Security;
using System.Text;
using Ungenuity.Audio.Windows.IO;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Microsoft.Win32;

namespace Ungenuity.Audio.Windows.Dsp;

public sealed class EqualizerApoConfigWriter : IDspConfigWriter
{
    public const string DefaultPlaybackDeviceScope = "Headphones HyperX Cloud III";
    public const string DefaultCaptureDeviceScope = "Microphone HyperX Cloud III";
    public const string BareHeadsetName = "HyperX Cloud III";

    public const string MasterConfigFileName = "config.txt";
    public const string PlaybackConfigFileName = "ungenuity_playback.txt";
    public const string MicConfigFileName = "ungenuity_mic.txt";
    public const string LegacyPlaybackConfigFileName = "cloudcontrol_playback.txt";
    public const string LegacyMicConfigFileName = "cloudcontrol_mic.txt";
    public const string PlaybackIncludeLine = $"Include: {PlaybackConfigFileName}";
    public const string MicIncludeLine = $"Include: {MicConfigFileName}";

    public static IReadOnlyList<string> RnNoiseCandidateFileNames { get; } =
    [
        "rnnoise_mono.dll",
        "rnnoise_stereo.dll",
        "librnnoise_vst.dll",
    ];

    private const double ZeroEpsilon = 1e-9;

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly string? _rnNoiseDllPathOverride;
    private string _fallbackPlaybackDeviceScope;
    private string _fallbackCaptureDeviceScope;
    private string? _resolvedPlaybackGuid;
    private string? _resolvedCaptureGuid;
    private string _bareDeviceName = BareHeadsetName;

    public EqualizerApoConfigWriter()
        : this(equalizerApoRootOverride: null)
    {
    }

    public EqualizerApoConfigWriter(
        string? equalizerApoRootOverride = null,
        string playbackDeviceScope = DefaultPlaybackDeviceScope,
        string captureDeviceScope = DefaultCaptureDeviceScope,
        string? rnNoiseDllPathOverride = null)
    {
        EqualizerApoRoot = !string.IsNullOrWhiteSpace(equalizerApoRootOverride)
            ? Path.GetFullPath(equalizerApoRootOverride.Trim())
            : ResolveEqualizerApoRoot();

        _fallbackPlaybackDeviceScope = ValidateDeviceScope(playbackDeviceScope, nameof(playbackDeviceScope), _bareDeviceName);
        _fallbackCaptureDeviceScope = ValidateDeviceScope(captureDeviceScope, nameof(captureDeviceScope), _bareDeviceName);
        _rnNoiseDllPathOverride = string.IsNullOrWhiteSpace(rnNoiseDllPathOverride)
            ? null
            : rnNoiseDllPathOverride.Trim();

        ConfigDirectory = Path.Combine(EqualizerApoRoot, "config");
        VstPluginsDirectory = Path.Combine(EqualizerApoRoot, "VSTPlugins");
        MasterConfigPath = Path.Combine(ConfigDirectory, MasterConfigFileName);
        PlaybackConfigPath = Path.Combine(ConfigDirectory, PlaybackConfigFileName);
        MicConfigPath = Path.Combine(ConfigDirectory, MicConfigFileName);
    }

    public string EqualizerApoRoot { get; }
    public string ConfigDirectory { get; }
    public string VstPluginsDirectory { get; }
    public string MasterConfigPath { get; }
    public string PlaybackConfigPath { get; }
    public string MicConfigPath { get; }
    public string PlaybackDeviceScope =>
        Volatile.Read(ref _resolvedPlaybackGuid) ?? Volatile.Read(ref _fallbackPlaybackDeviceScope);
    public string CaptureDeviceScope =>
        Volatile.Read(ref _resolvedCaptureGuid) ?? Volatile.Read(ref _fallbackCaptureDeviceScope);

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
        ArgumentException.ThrowIfNullOrWhiteSpace(audioTarget.EndpointNameToken);

        string bareName = audioTarget.EndpointNameToken.Trim();
        string playbackScope = ValidateDeviceScope(
            audioTarget.PlaybackApoDeviceScope,
            nameof(audioTarget),
            bareName);
        string captureScope = ValidateDeviceScope(
            audioTarget.CaptureApoDeviceScope,
            nameof(audioTarget),
            bareName);

        _writeLock.Wait();
        try
        {
            Volatile.Write(ref _bareDeviceName, bareName);
            Volatile.Write(ref _fallbackPlaybackDeviceScope, playbackScope);
            Volatile.Write(ref _fallbackCaptureDeviceScope, captureScope);
            Volatile.Write(ref _resolvedPlaybackGuid, null);
            Volatile.Write(ref _resolvedCaptureGuid, null);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint)
    {
        string? playbackGuid = ResolveEndpointGuid(playbackEndpoint);
        string? captureGuid = ResolveEndpointGuid(captureEndpoint);

        _writeLock.Wait();
        try
        {
            Volatile.Write(ref _resolvedPlaybackGuid, playbackGuid);
            Volatile.Write(ref _resolvedCaptureGuid, captureGuid);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static string? ResolveEndpointGuid(AudioEndpointInfo? endpoint) =>
        endpoint is null
            ? null
            : AudioEndpointInfo.NormalizeEndpointGuid(endpoint.EndpointGuid)
              ?? AudioEndpointInfo.ExtractEndpointGuid(endpoint.Id);

    public static string ResolveEqualizerApoRoot(
        Func<string?>? registryInstallPathReader = null,
        string? fallbackProgramFilesPath = null)
    {
        string? registryPath = (registryInstallPathReader ?? ReadEqualizerApoRegistryInstallPath)();
        if (!string.IsNullOrWhiteSpace(registryPath))
        {
            return Path.GetFullPath(registryPath.Trim());
        }

        string programFiles = !string.IsNullOrWhiteSpace(fallbackProgramFilesPath)
            ? fallbackProgramFilesPath
            : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        return Path.GetFullPath(Path.Combine(programFiles, "EqualizerAPO"));
    }

    public string? ResolveRnNoisePluginPath()
    {
        if (_rnNoiseDllPathOverride is not null && File.Exists(_rnNoiseDllPathOverride))
        {
            return _rnNoiseDllPathOverride;
        }

        foreach (string fileName in RnNoiseCandidateFileNames)
        {
            string candidatePath = Path.Combine(VstPluginsDirectory, fileName);
            if (File.Exists(candidatePath))
            {
                return candidatePath;
            }
        }

        return null;
    }

    public bool HasMasterConfigIncludes()
    {
        if (!File.Exists(MasterConfigPath))
        {
            return false;
        }

        string content = File.ReadAllText(MasterConfigPath);
        return ContainsIncludeDirective(content, PlaybackConfigFileName)
            && ContainsIncludeDirective(content, MicConfigFileName)
            && !ContainsIncludeDirective(content, LegacyPlaybackConfigFileName)
            && !ContainsIncludeDirective(content, LegacyMicConfigFileName);
    }

    public void EnsureMasterConfigIncludes()
    {
        _writeLock.Wait();
        try
        {
            EnsureMasterConfigIncludesLocked();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);
        return ApplyPlaybackAsync(eqProfile, SpatialMode.Off, heSuViWavPath: null, cancellationToken);
    }

    public async Task ApplyPlaybackAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode = SpatialMode.Off,
        string? heSuViWavPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        string content = BuildPlaybackConfigContent(eqProfile, spatialMode, heSuViWavPath);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            content = BuildPlaybackConfigContent(eqProfile, spatialMode, heSuViWavPath);
            await AtomicFileWriter.WriteAllTextAsync(PlaybackConfigPath, content, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(micSettings);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? rnNoisePluginPath = micSettings.RnNoiseEnabled ? ResolveRnNoisePluginPath() : null;
            string content = BuildMicConfigContent(micSettings, rnNoisePluginPath);
            await AtomicFileWriter.WriteAllTextAsync(MicConfigPath, content, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureMasterConfigIncludesLocked();

            EqProfile effectiveEq = profile.EqBypassed
                ? EqProfile.CreateFlat(profile.EqProfile.Name)
                : profile.EqProfile;
            string playbackContent = BuildPlaybackConfigContent(
                effectiveEq,
                profile.SpatialMode,
                profile.HeSuViWavPath);
            string? rnNoisePluginPath = profile.MicDspSettings.RnNoiseEnabled ? ResolveRnNoisePluginPath() : null;
            string micContent = BuildMicConfigContent(profile.MicDspSettings, rnNoisePluginPath);

            await AtomicFileWriter.WriteAllTextAsync(PlaybackConfigPath, playbackContent, cancellationToken).ConfigureAwait(false);
            await AtomicFileWriter.WriteAllTextAsync(MicConfigPath, micContent, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public string BuildPlaybackConfigContent(
        EqProfile eqProfile,
        SpatialMode spatialMode = SpatialMode.Off,
        string? heSuViWavPath = null)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        double maxPositiveBandDb = eqProfile.Bands.Count > 0
            ? Math.Max(0.0, eqProfile.Bands.Max(b => b.GainDb))
            : 0.0;
        double effectivePreampDb = eqProfile.PreampDb - maxPositiveBandDb;

        var orderedBands = eqProfile.Bands
            .OrderBy(static b => b.FrequencyHz)
            .Select(static b => $"{FormatInvariant(b.FrequencyHz)} {FormatInvariant(b.GainDb)}");

        string playbackScope = PlaybackDeviceScope;
        var sb = new StringBuilder();
        sb.Append("Device: ").Append(playbackScope).Append("\r\n");
        sb.Append("Preamp: ").Append(FormatInvariant(effectivePreampDb)).Append(" dB\r\n");
        sb.Append("GraphicEQ: ").Append(string.Join("; ", orderedBands)).Append("\r\n");

        if (spatialMode == SpatialMode.HeSuVi && !string.IsNullOrWhiteSpace(heSuViWavPath))
        {
            sb.Append("Convolution: \"").Append(heSuViWavPath.Trim()).Append("\"\r\n");
        }

        sb.Append("Device: all\r\n");
        return sb.ToString();
    }

    public string BuildMicConfigContent(MicDspSettings micSettings, string? rnNoisePluginPath)
    {
        ArgumentNullException.ThrowIfNull(micSettings);

        string captureScope = CaptureDeviceScope;
        var sb = new StringBuilder();
        sb.Append("Device: ").Append(captureScope).Append("\r\n");

        // Stage 1: RNNoise VST2 (never fabricate ChunkData if null/empty)
        if (micSettings.RnNoiseEnabled && !string.IsNullOrWhiteSpace(rnNoisePluginPath))
        {
            sb.Append("VSTPlugin: Library \"").Append(rnNoisePluginPath.Trim()).Append('"');
            if (!string.IsNullOrWhiteSpace(micSettings.RnnoiseChunkData))
            {
                sb.Append(" ChunkData \"").Append(micSettings.RnnoiseChunkData.Trim()).Append('"');
            }

            sb.Append("\r\n");
        }

        // Stage 2: High-Pass Filter
        if (micSettings.HighPassEnabled && micSettings.HighPassHz > 0)
        {
            sb.Append("Filter: ON HP Fc ").Append(FormatInvariant(micSettings.HighPassHz)).Append(" Hz\r\n");
        }

        // Stage 3: 3-Band Mic Tone EQ (120 Hz, 1000 Hz, 6000 Hz; non-zero bands only)
        AppendPeakingBandIfNonZero(sb, MicDspSettings.LowBandFrequencyHz, micSettings.LowGainDb);
        AppendPeakingBandIfNonZero(sb, MicDspSettings.MidBandFrequencyHz, micSettings.MidGainDb);
        AppendPeakingBandIfNonZero(sb, MicDspSettings.HighBandFrequencyHz, micSettings.HighGainDb);

        // Stage 4: Mic Preamp (non-zero only)
        if (Math.Abs(micSettings.GainDb) >= ZeroEpsilon)
        {
            sb.Append("Preamp: ").Append(FormatInvariant(micSettings.GainDb)).Append(" dB\r\n");
        }

        // Stage 5: Reset device scope
        sb.Append("Device: all\r\n");
        return sb.ToString();
    }

    internal static string FormatInvariant(double value)
    {
        double normalized = Math.Abs(value) < ZeroEpsilon ? 0.0 : value;
        return normalized.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private void EnsureMasterConfigIncludesLocked()
    {
        string existingContent = ReadMasterConfigContent();

        string lineEnding = existingContent.Contains("\r\n", StringComparison.Ordinal) || !existingContent.Contains('\n')
            ? "\r\n"
            : "\n";

        var keptLines = new List<string>();
        bool hasPlayback = false;
        bool hasMic = false;
        bool legacyRemoved = false;

        using (var reader = new StringReader(existingContent))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (IsIncludeDirectiveFor(line, LegacyPlaybackConfigFileName) ||
                    IsIncludeDirectiveFor(line, LegacyMicConfigFileName))
                {
                    legacyRemoved = true;
                    continue;
                }

                if (IsIncludeDirectiveFor(line, PlaybackConfigFileName))
                {
                    hasPlayback = true;
                }
                else if (IsIncludeDirectiveFor(line, MicConfigFileName))
                {
                    hasMic = true;
                }

                keptLines.Add(line);
            }
        }

        if (legacyRemoved || !hasPlayback || !hasMic)
        {
            if (!hasPlayback)
            {
                keptLines.Add(PlaybackIncludeLine);
            }

            if (!hasMic)
            {
                keptLines.Add(MicIncludeLine);
            }

            string updatedContent = keptLines.Count > 0
                ? string.Join(lineEnding, keptLines) + lineEnding
                : string.Empty;
            AtomicFileWriter.WriteAllText(MasterConfigPath, updatedContent);
        }

        DeleteLegacyIncludeFileSafe(Path.Combine(ConfigDirectory, LegacyPlaybackConfigFileName));
        DeleteLegacyIncludeFileSafe(Path.Combine(ConfigDirectory, LegacyMicConfigFileName));
    }

    private string ReadMasterConfigContent()
    {
        if (!File.Exists(MasterConfigPath))
        {
            return string.Empty;
        }

        try
        {
            return File.ReadAllText(MasterConfigPath);
        }
        catch (UnauthorizedAccessException ex) when (!ex.Message.Contains(MasterConfigPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Failed to read '{MasterConfigPath}': {ex.Message}", ex);
        }
        catch (IOException ex) when (!ex.Message.Contains(MasterConfigPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Failed to read '{MasterConfigPath}': {ex.Message}", ex);
        }
    }

    private static void DeleteLegacyIncludeFileSafe(string legacyPath)
    {
        try
        {
            if (File.Exists(legacyPath))
            {
                File.Delete(legacyPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore transient file locks on orphaned legacy configs; master config no longer includes them.
        }
    }

    private static void AppendPeakingBandIfNonZero(StringBuilder sb, double frequencyHz, double gainDb)
    {
        if (Math.Abs(gainDb) < ZeroEpsilon)
        {
            return;
        }

        sb.Append("Filter: ON PK Fc ")
            .Append(FormatInvariant(frequencyHz))
            .Append(" Hz Gain ")
            .Append(FormatInvariant(gainDb))
            .Append(" dB Q 1\r\n");
    }

    private static bool ContainsIncludeDirective(string content, string includeFileName)
    {
        if (string.IsNullOrEmpty(content))
        {
            return false;
        }

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (IsIncludeDirectiveFor(line, includeFileName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIncludeDirectiveFor(string line, string includeFileName)
    {
        string trimmed = line.Trim();
        if (trimmed.StartsWith('#') || !trimmed.StartsWith("Include:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string target = trimmed["Include:".Length..].Trim().Trim('"');
        return string.Equals(target, includeFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static string ValidateDeviceScope(string scope, string paramName, string? bareDeviceName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope, paramName);
        string trimmed = scope.Trim();

        if (string.Equals(trimmed, BareHeadsetName, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(bareDeviceName) &&
             string.Equals(trimmed, bareDeviceName.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                $"Equalizer APO device scope '{trimmed}' must include the connector prefix " +
                $"(e.g. '{DefaultPlaybackDeviceScope}' or '{DefaultCaptureDeviceScope}') to prevent cross-pipeline filtering.",
                paramName);
        }

        return trimmed;
    }

    private static string? ReadEqualizerApoRegistryInstallPath()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var subKey = hklm.OpenSubKey(@"SOFTWARE\EqualizerAPO");
            return subKey?.GetValue("InstallPath") as string;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
