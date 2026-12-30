using System.Collections.ObjectModel;
using System.Globalization;
using System.Security;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

public enum PrerequisiteStatusTone
{
    Ready,
    Optional,
    Warning,
}

public sealed record AutoPowerOffPresetOption(int Minutes, string Label);

public sealed partial class DeviceDiagnosticsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultSidetoneDebounceDelay = TimeSpan.FromMilliseconds(100);

    private readonly IAudioPrerequisitesChecker _prerequisitesChecker;
    private readonly IDspConfigWriter _dspConfigWriter;
    private readonly IPlatformShellService _platformShellService;
    private readonly IProfileApplierService _profileApplier;
    private readonly IUiDispatcher _dispatcher;
    private readonly IFileDialogService? _fileDialogService;
    private readonly IHidTraceLogger? _hidTraceLogger;
    private readonly IAppSettingsStore? _appSettingsStore;
    private readonly IAudioBackendToolsService _backendTools;
    private readonly TimeSpan _sidetoneDebounceDelay;
    private readonly Lock _debounceGate = new();
    private readonly List<AudioDiagnosticWarning> _rawDiagnosticWarnings = [];

    private readonly string _initialUiScale;
    private IHeadsetDriver? _activeDriver;
    private SidetoneGainRange _sidetoneGainRange = SidetoneGainRange.Cloud3WiredDefault;
    private IReadOnlyList<int> _supportedAutoPowerOffMinutes = IAutoPowerOffControl.DefaultSupportedMinutes;
    private string? _dspBackendRawPath;
    private string? _spatialToolRawPath;
    private CancellationTokenSource? _sidetoneDebounceCts;
    private CancellationTokenSource? _autoPowerOffDebounceCts;
    private bool _suppressHardwareWrites;
    private bool _suppressStartupWrites;
    private bool _disposed;

    public DeviceDiagnosticsViewModel(
        IAudioPrerequisitesChecker prerequisitesChecker,
        IDspConfigWriter dspConfigWriter,
        IPlatformShellService platformShellService,
        IProfileApplierService profileApplier,
        IUiDispatcher dispatcher,
        TimeSpan? sidetoneDebounceDelay = null,
        IFileDialogService? fileDialogService = null,
        IHidTraceLogger? hidTraceLogger = null,
        IAppSettingsStore? appSettingsStore = null,
        IAudioBackendToolsService? backendTools = null)
    {
        _prerequisitesChecker = prerequisitesChecker ?? throw new ArgumentNullException(nameof(prerequisitesChecker));
        _dspConfigWriter = dspConfigWriter ?? throw new ArgumentNullException(nameof(dspConfigWriter));
        _platformShellService = platformShellService ?? throw new ArgumentNullException(nameof(platformShellService));
        _profileApplier = profileApplier ?? throw new ArgumentNullException(nameof(profileApplier));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _fileDialogService = fileDialogService;
        _hidTraceLogger = hidTraceLogger;
        _appSettingsStore = appSettingsStore;
        _backendTools = backendTools ?? NoOpAudioBackendToolsService.Instance;
        _sidetoneDebounceDelay = sidetoneDebounceDelay ?? DefaultSidetoneDebounceDelay;

        DiagnosticWarnings = [];
        ChecklistItems = [];
        AutoPowerOffPresetOptions = [];
        RebuildAutoPowerOffPresetOptions(IAutoPowerOffControl.DefaultSupportedMinutes);
        DeviceDisplayName = "No Headset";
        SidetoneUiPercent = 50;
        HidTraceLoggingEnabled = _hidTraceLogger?.IsEnabled ?? false;

        _suppressStartupWrites = true;
        try
        {
            LaunchOnStartup = _platformShellService.IsLaunchOnStartupEnabled();
            AppSettings loadedSettings = _appSettingsStore?.Load() ?? AppSettings.Default;
            StartMinimizedToTray = loadedSettings.StartMinimizedToTray;
            SelectedUiScaleOption = UiScaleSetting.ResolveOption(loadedSettings.UiScale);
            _initialUiScale = SelectedUiScaleOption.Value;
        }
        finally
        {
            _suppressStartupWrites = false;
        }
    }

    public Action<string, string, bool>? StatusReporter { get; set; }

    public Func<Task>? ReconnectRequested { get; set; }

    public Func<Task>? DiagnosticsRefreshed { get; set; }

    public Func<EqProfile?>? ActiveEqProfileProvider { get; set; }

    public Func<Task>? HardwareEqStateAppliedCallback { get; set; }

    public bool HasExplicitHardwareEqSelection { get; private set; }

    public bool SupportsLaunchOnStartup => _platformShellService.SupportsLaunchOnStartup;

    public bool IsUiScaleSupported { get; init; } = OperatingSystem.IsLinux();

    public IReadOnlyList<UiScaleOption> UiScaleOptions => UiScaleSetting.Options;

    public bool ShowUiScaleRestartNotice =>
        !string.Equals(SelectedUiScaleOption.Value, _initialUiScale, StringComparison.Ordinal);

    public string HidTraceLogPathDisplay => _hidTraceLogger?.LogFilePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Ungenuity",
        "hid-trace.log");

    public ObservableCollection<string> DiagnosticWarnings { get; }

    public ObservableCollection<string> ChecklistItems { get; }

    public ObservableCollection<AutoPowerOffPresetOption> AutoPowerOffPresetOptions { get; }

    public IReadOnlyList<int> SupportedAutoPowerOffMinutes => _supportedAutoPowerOffMinutes;

    public int MinAutoPowerOffMinutes => _supportedAutoPowerOffMinutes.Count > 0 ? _supportedAutoPowerOffMinutes[0] : 0;

    public int MaxAutoPowerOffMinutes => _supportedAutoPowerOffMinutes.Count > 0 ? _supportedAutoPowerOffMinutes[^1] : 60;

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial HeadsetConnectionState ConnectionState { get; set; } = HeadsetConnectionState.Disconnected;

    [ObservableProperty]
    public partial string DeviceDisplayName { get; set; }

    [ObservableProperty]
    public partial string UsbVidPidDisplay { get; set; } = "Not detected";

    [ObservableProperty]
    public partial string? FirmwareVersion { get; set; }

    [ObservableProperty]
    public partial HeadsetCapabilities Capabilities { get; set; }

    [ObservableProperty]
    public partial bool SidetoneEnabled { get; set; }

    [ObservableProperty]
    public partial int SidetoneUiPercent { get; set; }

    [ObservableProperty]
    public partial int BatteryPercent { get; set; }

    [ObservableProperty]
    public partial bool IsCharging { get; set; }

    [ObservableProperty]
    public partial bool HasBatteryReading { get; set; }

    [ObservableProperty]
    public partial int AutoPowerOffMinutes { get; set; }

    [ObservableProperty]
    public partial bool VoicePromptsEnabled { get; set; }

    [ObservableProperty]
    public partial bool HardwareEqEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsHardwareMicMuted { get; set; }

    [ObservableProperty]
    public partial bool? IsBoomMicAttached { get; set; }

    [ObservableProperty]
    public partial bool? IsHardwareSidetoneEnabled { get; set; }

    [ObservableProperty]
    public partial bool? IsHardwareSurroundEnabled { get; set; }

    [ObservableProperty]
    public partial bool LaunchOnStartup { get; set; }

    [ObservableProperty]
    public partial bool StartMinimizedToTray { get; set; } = true;

    [ObservableProperty]
    public partial UiScaleOption SelectedUiScaleOption { get; set; } = UiScaleSetting.Options[0];

    [ObservableProperty]
    public partial bool IsDspCurrentlyRequired { get; set; }

    [ObservableProperty]
    public partial bool HidTraceLoggingEnabled { get; set; }

    [ObservableProperty]
    public partial string DspBackendName { get; set; } = "Software DSP";

    [ObservableProperty]
    public partial string DspBackendShortName { get; set; } = "DSP";

    [ObservableProperty]
    public partial string DiagnosticsSectionTitle { get; set; } = "AUDIO ENGINE";

    [ObservableProperty]
    public partial bool IsDspBackendReady { get; set; }

    [ObservableProperty]
    public partial string DspBackendPathDisplay { get; set; } = "Unavailable";

    [ObservableProperty]
    public partial bool HasDspConfigLinked { get; set; }

    [ObservableProperty]
    public partial bool RequiresDspConfigLink { get; set; } = true;

    [ObservableProperty]
    public partial string DspConfigLinkLabel { get; set; } = "DSP Configuration Hooks";

    [ObservableProperty]
    public partial string DspConfigLinkDetails { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsMicNoiseSuppressionReady { get; set; }

    [ObservableProperty]
    public partial string MicNoiseSuppressionPluginPathDisplay { get; set; } = "Not found";

    [ObservableProperty]
    public partial string MicNoiseSuppressionLabel { get; set; } = "Noise Suppression Plugin";

    [ObservableProperty]
    public partial string MicNoiseSuppressionDescription { get; set; } =
        "Real-time neural voice isolation before EQ and gain (requires 48 kHz mic format).";

    [ObservableProperty]
    public partial bool SupportsMicNoiseSuppressionChunkData { get; set; }

    [ObservableProperty]
    public partial string MicNoiseSuppressionChunkDataDescription { get; set; } =
        "Optional plugin preset ChunkData string. Leave blank unless supplying a custom preset.";

    [ObservableProperty]
    public partial bool SupportsSpatialTool { get; set; }

    [ObservableProperty]
    public partial string SpatialToolLabel { get; set; } = "Spatial Audio Helper";

    [ObservableProperty]
    public partial bool IsSpatialToolAvailable { get; set; }

    [ObservableProperty]
    public partial string SpatialToolPathDisplay { get; set; } = "Not found";

    [ObservableProperty]
    public partial string? ChecklistTitle { get; set; }

    public bool HasChecklist => !string.IsNullOrWhiteSpace(ChecklistTitle) && ChecklistItems.Count > 0;

    public bool SupportsSidetoneToggle => Capabilities.HasFlag(HeadsetCapabilities.SidetoneToggle);
    public bool SupportsSidetoneLevel => Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel);
    public bool SupportsAnySidetone => SupportsSidetoneToggle || SupportsSidetoneLevel;
    public bool SupportsBatteryStatus => Capabilities.HasFlag(HeadsetCapabilities.BatteryStatus);
    public bool SupportsAutoPowerOff => Capabilities.HasFlag(HeadsetCapabilities.AutoPowerOff);
    public bool SupportsHardwareEq => Capabilities.HasFlag(HeadsetCapabilities.HardwareEq);
    public bool SupportsVoicePrompts => Capabilities.HasFlag(HeadsetCapabilities.VoicePrompts);
    public bool SupportsHardwareMicMuteEvents => Capabilities.HasFlag(HeadsetCapabilities.HardwareMicMuteEvents);
    public bool SupportsBoomMicDetection => Capabilities.HasFlag(HeadsetCapabilities.BoomMicDetection);
    public bool SupportsHardwareSidetoneStatus => Capabilities.HasFlag(HeadsetCapabilities.HardwareSidetoneStatus);
    public bool SupportsHardwareSurroundStatus => Capabilities.HasFlag(HeadsetCapabilities.HardwareSurroundStatus);
    public bool IsHardwareSurroundOn => IsHardwareSurroundEnabled == true;
    public string HardwareSurroundStatusLabel => IsHardwareSurroundEnabled switch
    {
        true => "On",
        false => "Off",
        null => "--",
    };
    public string HardwareSurroundPillLabel => IsHardwareSurroundEnabled switch
    {
        true => "On (Earcup Button)",
        false => "Off (Earcup Button)",
        null => "-- (Earcup Button)",
    };
    public string HardwareSurroundSummaryText => IsHardwareSurroundEnabled switch
    {
        true => "Hardware 7.1 Surround is ON via the headset's built-in DSP. Press the earcup Power/7.1 button to toggle; disable it when using OS spatial audio or HeSuVi to avoid double virtualization.",
        false => "Hardware 7.1 Surround is OFF. Press the earcup Power/7.1 button to toggle the dongle's built-in 7.1 virtualization (read-only over USB HID).",
        null => "Read-only status over USB HID. Press the earcup Power/7.1 button to toggle the dongle's built-in 7.1 Surround.",
    };
    public bool IsBoomMicDetached => SupportsBoomMicDetection && IsBoomMicAttached == false;
    public string BoomMicStatusLabel => IsBoomMicAttached switch
    {
        true => "Attached",
        false => "Detached",
        null => "Connected",
    };
    public bool IsExperimentalDriver => Capabilities.HasFlag(HeadsetCapabilities.Experimental);
    public bool IsStandby => ConnectionState == HeadsetConnectionState.Standby;
    public bool IsDisconnected => ConnectionState == HeadsetConnectionState.Disconnected;
    public bool ShowDisconnectedNotice => IsDisconnected;
    public bool ShowStandbyNotice => IsStandby;
    public bool ShowHeaderBatteryOrStandbyPill => IsStandby || (SupportsBatteryStatus && IsConnected);
    public bool ShowHeaderChargingIcon => !IsStandby && SupportsBatteryStatus && IsConnected && IsCharging;
    public bool ShowHeaderBatteryIcon => !IsStandby && SupportsBatteryStatus && IsConnected && !IsCharging;
    public bool CanInstallDspBackend => !string.IsNullOrWhiteSpace(_backendTools.DspBackendInstallUrl);

    public string InstallDspBackendLabel => string.IsNullOrWhiteSpace(_backendTools.InstallDspBackendLabel)
        ? $"Install {DspBackendShortName}"
        : _backendTools.InstallDspBackendLabel;

    public bool ShowInstallDspBackendButton => CanInstallDspBackend && !IsDspBackendReady;

    public bool ShowExternalConfiguratorButton => _backendTools.SupportsExternalConfigurator;

    public string ExternalConfiguratorLabel => _backendTools.ExternalConfiguratorLabel;

    public bool CanOpenExternalConfigurator =>
        ShowExternalConfiguratorButton &&
        IsDspBackendReady &&
        !string.IsNullOrWhiteSpace(_dspBackendRawPath);

    public bool ShowLinkDspConfigButton => RequiresDspConfigLink && IsDspBackendReady && !HasDspConfigLinked;

    public bool ShowBrowseSpatialToolButton => SupportsSpatialTool && _backendTools.SupportsSpatialToolInstall;

    public bool IsDspPipelineReady => IsDspBackendReady && (!RequiresDspConfigLink || HasDspConfigLinked);

    public bool IsDspPipelineInactive => !IsDspPipelineReady;

    public string DspBackendStatusLabel
    {
        get
        {
            bool installable = RequiresDspConfigLink || CanInstallDspBackend;
            if (IsDspBackendReady)
            {
                return installable ? "Installed" : "Ready";
            }

            return !IsDspCurrentlyRequired
                ? installable ? "Not Installed (Optional)" : "Unavailable (Optional)"
                : installable ? "Not Installed" : "Unavailable";
        }
    }

    public PrerequisiteStatusTone DspBackendStatusTone => IsDspBackendReady
        ? PrerequisiteStatusTone.Ready
        : !IsDspCurrentlyRequired
            ? PrerequisiteStatusTone.Optional
            : PrerequisiteStatusTone.Warning;

    public string DspConfigLinkStatusLabel => HasDspConfigLinked
        ? "Hooked"
        : !IsDspBackendReady && !IsDspCurrentlyRequired
            ? "Optional"
            : "Action Needed";

    public PrerequisiteStatusTone DspConfigLinkStatusTone => HasDspConfigLinked
        ? PrerequisiteStatusTone.Ready
        : !IsDspBackendReady && !IsDspCurrentlyRequired
            ? PrerequisiteStatusTone.Optional
            : PrerequisiteStatusTone.Warning;

    public string MicNoiseSuppressionStatusLabel => IsMicNoiseSuppressionReady
        ? "Ready"
        : !IsDspBackendReady && !IsDspCurrentlyRequired
            ? "Optional"
            : "Missing";

    public PrerequisiteStatusTone MicNoiseSuppressionStatusTone => IsMicNoiseSuppressionReady
        ? PrerequisiteStatusTone.Ready
        : !IsDspBackendReady && !IsDspCurrentlyRequired
            ? PrerequisiteStatusTone.Optional
            : PrerequisiteStatusTone.Warning;

    public string SpatialToolStatusLabel => IsSpatialToolAvailable ? "Ready" : "Missing";

    public string HeSuViPrerequisiteWarningTitle => $"{DspBackendName} Prerequisite Inactive";

    public string HeSuViPrerequisiteWarningMessage => RequiresDspConfigLink
        ? $"HeSuVi convolution requires {DspBackendName} and active Ungenuity playback hooks."
        : $"HeSuVi convolution requires an active {DspBackendName} backend.";

    public string DiagnosticsCopyHint => $"Copy formatted device, USB ID, and {DspBackendShortName} status for issue reports.";

    public string DiagnosticSummaryText => DiagnosticWarnings.Count == 0
        ? "All audio pipeline checks passed"
        : string.Create(CultureInfo.InvariantCulture, $"{DiagnosticWarnings.Count} diagnostic warning(s)");

    public string PowerStateDisplay => ConnectionState switch
    {
        HeadsetConnectionState.Standby => "Standby",
        HeadsetConnectionState.Disconnected => "Disconnected",
        _ when !HasBatteryReading => "Reading...",
        _ when IsCharging => string.Create(CultureInfo.InvariantCulture, $"Charging · {BatteryPercent}%"),
        _ when BatteryPercent <= 20 => string.Create(CultureInfo.InvariantCulture, $"Low Battery · {BatteryPercent}%"),
        _ => string.Create(CultureInfo.InvariantCulture, $"Discharging · {BatteryPercent}%"),
    };

    public string VoicePromptsStatusLabel => VoicePromptsEnabled ? "Enabled" : "Disabled";

    public string SidetoneStatusLabel => !SupportsAnySidetone && SupportsHardwareSidetoneStatus
        ? IsHardwareSidetoneEnabled switch
        {
            true => "Enabled",
            false => "Off",
            null => "--",
        }
        : SidetoneEnabled ? "Enabled" : "Off";

    public string CapabilitiesSummary => string.Join(", ", SupportedCapabilitiesList);

    public string ConnectionStatusLabel => ConnectionState switch
    {
        HeadsetConnectionState.Connected => "Connected",
        HeadsetConnectionState.Standby => "Standby",
        _ => "Disconnected",
    };

    public string SidebarDeviceDisplayName => IsDisconnected ? "No Headset Detected" : DeviceDisplayName;

    public string SidebarConnectionSubtitle => ConnectionState switch
    {
        HeadsetConnectionState.Connected => "Connected · USB HID",
        HeadsetConnectionState.Standby => "Standby · Receiver Ready",
        _ => "Disconnected",
    };

    public bool IsBatteryLow =>
        !IsStandby &&
        SupportsBatteryStatus &&
        IsConnected &&
        HasBatteryReading &&
        !IsCharging &&
        BatteryPercent <= 20;

    public string ExplicitBatteryPillLabel => ConnectionState switch
    {
        HeadsetConnectionState.Standby => "Standby",
        _ when !HasBatteryReading => "Battery --%",
        _ when IsCharging => string.Create(CultureInfo.InvariantCulture, $"Charging {BatteryPercent}%"),
        _ when BatteryPercent <= 20 => string.Create(CultureInfo.InvariantCulture, $"Battery Low {BatteryPercent}%"),
        _ => string.Create(CultureInfo.InvariantCulture, $"Battery {BatteryPercent}%"),
    };

    public string ExplicitBatteryCardLabel => ConnectionState switch
    {
        HeadsetConnectionState.Standby => "Standby",
        HeadsetConnectionState.Disconnected => "Disconnected",
        _ when !HasBatteryReading => "Battery --%",
        _ when IsCharging => string.Create(CultureInfo.InvariantCulture, $"Charging {BatteryPercent}%"),
        _ when BatteryPercent <= 20 => string.Create(CultureInfo.InvariantCulture, $"Battery Low {BatteryPercent}% · Discharging"),
        _ => string.Create(CultureInfo.InvariantCulture, $"Battery {BatteryPercent}% · Discharging"),
    };

    public double BatteryProgressPercent => HasBatteryReading && IsConnected ? BatteryPercent : 0.0;

    public bool HasWirelessPowerFeatures => SupportsBatteryStatus || SupportsAutoPowerOff || SupportsVoicePrompts;

    public bool ShowWirelessPowerCard => !IsDisconnected && HasWirelessPowerFeatures;

    public bool ShowWiredHardwareInfoCard => !IsDisconnected && !HasWirelessPowerFeatures;

    public bool ShowDisconnectedHardwareCard => IsDisconnected;

    public IReadOnlyList<string> SupportedCapabilitiesList
    {
        get
        {
            var list = new List<string>();
            if (SupportsSidetoneToggle) list.Add("Sidetone Toggle");
            if (SupportsSidetoneLevel) list.Add("Sidetone Gain Control");
            if (SupportsBatteryStatus) list.Add("Battery Telemetry");
            if (SupportsAutoPowerOff) list.Add("Auto Power-Off");
            if (SupportsVoicePrompts) list.Add("Voice Prompts");
            if (SupportsHardwareEq) list.Add("On-Device Hardware EQ");
            if (SupportsHardwareMicMuteEvents) list.Add("Hardware Mic Mute");
            if (SupportsBoomMicDetection) list.Add("Boom Mic Detection");
            if (SupportsHardwareSidetoneStatus) list.Add("Hardware Sidetone Status");
            if (SupportsHardwareSurroundStatus) list.Add("Hardware 7.1 Surround Status");
            if (list.Count == 0) list.Add("No USB HID Capabilities");
            return list;
        }
    }

    public string HeaderBatteryOrStandbyLabel => IsStandby
        ? "Standby"
        : HasBatteryReading
            ? $"{BatteryPercent}%"
            : "--%";

    public string HeaderBatteryOrStandbyToolTip => IsStandby
        ? "Wireless headset is in standby (powered off or asleep)."
        : BatteryStatusDisplay;

    public string BatteryStatusDisplay => ConnectionState switch
    {
        HeadsetConnectionState.Standby => "Standby",
        HeadsetConnectionState.Disconnected => "Disconnected",
        _ when !HasBatteryReading => "Reading...",
        _ when IsCharging => $"{BatteryPercent}% · Charging",
        _ => $"{BatteryPercent}%",
    };

    public string AutoPowerOffDisplay => AutoPowerOffMinutes <= 0
        ? "Never"
        : $"{AutoPowerOffMinutes} min";

    public int AutoPowerOffPresetIndex
    {
        get
        {
            for (int i = 0; i < AutoPowerOffPresetOptions.Count; i++)
            {
                if (AutoPowerOffPresetOptions[i].Minutes == AutoPowerOffMinutes)
                {
                    return i;
                }
            }

            return -1;
        }
        set
        {
            if (value < 0 || value >= AutoPowerOffPresetOptions.Count)
            {
                return;
            }

            int minutes = AutoPowerOffPresetOptions[value].Minutes;
            if (AutoPowerOffMinutes != minutes)
            {
                AutoPowerOffMinutes = minutes;
            }
        }
    }

    public string SidetoneDbDisplay => SidetoneCurveMapper.FormatDbFromUiPercent(SidetoneUiPercent, _sidetoneGainRange);

    public string SidetoneBadgeDisplay => _sidetoneGainRange.DiscreteStepMax.HasValue
        ? SidetoneDbDisplay
        : $"≈ {SidetoneDbDisplay}";

    public string SidetoneMonitoringSectionLabel =>
        SupportsSidetoneLevel ? "MONITORING GAIN" : "SIDETONE STATE";

    public string SidetoneHardwareModeSummary => IsDisconnected
        ? "Not Connected"
        : !SupportsAnySidetone
            ? SupportsHardwareSidetoneStatus
                ? "Read-Only (Headset Button)"
                : "Not Supported"
            : !SupportsSidetoneLevel
                ? "Toggle Only (On / Off)"
                : _sidetoneGainRange.DiscreteStepMax is int stepMax and > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"Discrete 0–{stepMax} Steps")
                    : SidetoneSliderIsBipolar
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"Hardware {_sidetoneGainRange.MinDb:+0;-0;0} to {_sidetoneGainRange.MaxDb:+0;-0;0} dB")
                        : "Hardware Perceptual Curve";

    public bool IsSidetoneInteractive => IsConnected && (SupportsAnySidetone
        ? (!SupportsSidetoneToggle || SidetoneEnabled)
        : (SupportsHardwareSidetoneStatus && IsHardwareSidetoneEnabled == true));

    public double SidetoneArcValue => !IsSidetoneInteractive
        ? 0.0
        : SupportsSidetoneLevel
            ? SidetoneUiPercent
            : 100.0;

    public string SidetoneHeroReadout => !SupportsAnySidetone
        ? SupportsHardwareSidetoneStatus
            ? IsHardwareSidetoneEnabled switch
            {
                true => "ON",
                false => "OFF",
                null => "--",
            }
            : "N/A"
        : (SupportsSidetoneToggle && !SidetoneEnabled)
            ? "OFF"
            : !SupportsSidetoneLevel
                ? "ON"
                : SidetoneDbDisplay;

    public string SidetoneArcCenterText
    {
        get
        {
            if (!SupportsAnySidetone)
            {
                return SupportsHardwareSidetoneStatus
                    ? IsHardwareSidetoneEnabled switch
                    {
                        true => "ON",
                        false => "OFF",
                        null => "--",
                    }
                    : "N/A";
            }

            if (SupportsSidetoneToggle && !SidetoneEnabled)
            {
                return "OFF";
            }

            if (!SupportsSidetoneLevel)
            {
                return "ON";
            }

            if (_sidetoneGainRange.DiscreteStepMax is int maxStep and > 0)
            {
                int step = Math.Clamp(
                    (int)Math.Round(Math.Clamp(SidetoneUiPercent, 0, 100) * maxStep / 100.0, MidpointRounding.AwayFromZero),
                    0,
                    maxStep);
                return string.Create(CultureInfo.InvariantCulture, $"{step} / {maxStep}");
            }

            return SidetoneDbDisplay;
        }
    }

    public string SidetoneArcCaption => !SupportsAnySidetone && SupportsHardwareSidetoneStatus
        ? "READ-ONLY"
        : (SupportsSidetoneToggle && !SidetoneEnabled) || !SupportsSidetoneLevel
            ? "SIDETONE"
            : _sidetoneGainRange.DiscreteStepMax.HasValue
                ? "LEVEL"
                : "GAIN";

    public string SidetoneToggleStatusLabel => SidetoneEnabled ? "Active" : "Off";

    public bool SidetoneSliderIsBipolar =>
        !_sidetoneGainRange.DiscreteStepMax.HasValue &&
        _sidetoneGainRange.MinDb < 0.0 &&
        _sidetoneGainRange.MaxDb > 0.0;

    public double SidetoneSliderMinimum =>
        _sidetoneGainRange.DiscreteStepMax.HasValue
            ? 0.0
            : SidetoneSliderIsBipolar
                ? _sidetoneGainRange.MinDb
                : 0.0;

    public double SidetoneSliderMaximum =>
        _sidetoneGainRange.DiscreteStepMax is int maxStep and > 0
            ? maxStep
            : SidetoneSliderIsBipolar
                ? _sidetoneGainRange.MaxDb
                : 100.0;

    public double SidetoneSliderTickFrequency =>
        _sidetoneGainRange.DiscreteStepMax.HasValue
            ? 1.0
            : SidetoneSliderIsBipolar
                ? 1.0
                : 5.0;

    public bool SidetoneSliderSnapToTick =>
        _sidetoneGainRange.DiscreteStepMax.HasValue || SidetoneSliderIsBipolar;

    public double SidetoneSliderZeroValue => 0.0;

    public int SidetoneSliderDetentStepCount =>
        _sidetoneGainRange.DiscreteStepMax is int maxStep and > 0
            ? maxStep
            : SidetoneSliderIsBipolar
                ? Math.Clamp((int)Math.Round(_sidetoneGainRange.MaxDb - _sidetoneGainRange.MinDb), 2, 24)
                : 10;

    public string SidetoneSliderMinLabel =>
        _sidetoneGainRange.DiscreteStepMax.HasValue
            ? "0"
            : string.Create(CultureInfo.InvariantCulture, $"{_sidetoneGainRange.MinDb:+0;-0;0} dB");

    public string SidetoneSliderMidLabel =>
        SidetoneSliderIsBipolar ? "0 dB" : string.Empty;

    public string SidetoneSliderMaxLabel =>
        _sidetoneGainRange.DiscreteStepMax is int maxStep and > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{maxStep}")
            : string.Create(CultureInfo.InvariantCulture, $"{_sidetoneGainRange.MaxDb:+0;-0;0} dB");

    public double SidetoneSliderValue
    {
        get
        {
            if (_sidetoneGainRange.DiscreteStepMax is int maxStep and > 0)
            {
                return Math.Clamp(
                    Math.Round(Math.Clamp(SidetoneUiPercent, 0, 100) * maxStep / 100.0, MidpointRounding.AwayFromZero),
                    0,
                    maxStep);
            }

            if (SidetoneSliderIsBipolar)
            {
                double db = SidetoneCurveMapper.EstimateDbFromUiPercent(SidetoneUiPercent, _sidetoneGainRange);
                return Math.Clamp(
                    Math.Round(db, MidpointRounding.AwayFromZero),
                    _sidetoneGainRange.MinDb,
                    _sidetoneGainRange.MaxDb);
            }

            return SidetoneUiPercent;
        }
        set
        {
            int nextPercent;
            if (_sidetoneGainRange.DiscreteStepMax is int maxStep and > 0)
            {
                double clampedStep = Math.Clamp(value, 0.0, maxStep);
                nextPercent = (int)Math.Round(clampedStep * 100.0 / maxStep, MidpointRounding.AwayFromZero);
            }
            else if (SidetoneSliderIsBipolar)
            {
                double span = _sidetoneGainRange.MaxDb - _sidetoneGainRange.MinDb;
                double clampedDb = Math.Clamp(value, _sidetoneGainRange.MinDb, _sidetoneGainRange.MaxDb);
                double t = span > 0.0 ? (clampedDb - _sidetoneGainRange.MinDb) / span : 0.5;
                nextPercent = (int)Math.Round(t * 100.0, MidpointRounding.AwayFromZero);
            }
            else
            {
                nextPercent = (int)Math.Round(Math.Clamp(value, 0.0, 100.0), MidpointRounding.AwayFromZero);
            }

            if (SidetoneUiPercent != nextPercent)
            {
                SidetoneUiPercent = nextPercent;
            }
        }
    }

    public string SidetoneLevelDescription => IsDisconnected
        ? "Connect a supported HyperX headset to inspect and adjust hardware sidetone."
        : !SupportsAnySidetone
            ? SupportsHardwareSidetoneStatus
                ? "Sidetone status is read-only over USB HID. Hold the earcup Mic button (3 s) to toggle."
                : "Hardware sidetone is not supported on this headset."
            : SupportsSidetoneToggle && !SupportsSidetoneLevel
                ? "Hardware sidetone on this headset is toggle-only (no hardware gain level control)."
                : _sidetoneGainRange.DiscreteStepMax is int maxStep and > 0
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"Direct hardware gain adjustment ({maxStep + 1} discrete levels: 0 to {maxStep}).")
                    : _sidetoneGainRange.UsePerceptualCurve
                        ? "Perceptual curve adjusts low-to-mid travel for natural voice monitoring."
                        : string.Create(
                            CultureInfo.InvariantCulture,
                            $"Direct hardware gain adjustment ({_sidetoneGainRange.MinDb:+0;-0;0} dB to {_sidetoneGainRange.MaxDb:+0;-0;0} dB).");

    public void UpdateDriverState(IHeadsetDriver? driver)
    {
        bool driverChanged = !ReferenceEquals(_activeDriver, driver);
        _activeDriver = driver;
        SidetoneGainRange nextGainRange = (driver as ISidetoneControl)?.SidetoneGainRange ?? SidetoneGainRange.Cloud3WiredDefault;
        bool gainRangeChanged = nextGainRange != _sidetoneGainRange;
        _sidetoneGainRange = nextGainRange;

        IReadOnlyList<int> nextPresets = (driver as IAutoPowerOffControl)?.SupportedAutoPowerOffMinutes
            ?? IAutoPowerOffControl.DefaultSupportedMinutes;
        SyncAutoPowerOffPresets(nextPresets);

        if (driver is null)
        {
            HasExplicitHardwareEqSelection = false;
            ConnectionState = HeadsetConnectionState.Disconnected;
            IsConnected = false;
            DeviceDisplayName = "No Headset";
            UsbVidPidDisplay = "Not detected";
            FirmwareVersion = null;
            Capabilities = HeadsetCapabilities.None;
            HasBatteryReading = false;
            BatteryPercent = 0;
            IsCharging = false;
            IsHardwareMicMuted = false;
            IsBoomMicAttached = null;
            IsHardwareSidetoneEnabled = null;
            IsHardwareSurroundEnabled = null;
            if (gainRangeChanged)
            {
                NotifySidetonePresentation();
            }
            return;
        }

        if (driverChanged)
        {
            HasExplicitHardwareEqSelection = false;
        }

        ConnectionState = driver.ConnectionState;
        IsConnected = driver.ConnectionState == HeadsetConnectionState.Connected;
        DeviceDisplayName = driver.DisplayName;
        UsbVidPidDisplay = driver is { VendorId: ushort vid, ProductId: ushort pid } &&
                           driver.ConnectionState != HeadsetConnectionState.Disconnected
            ? string.Create(CultureInfo.InvariantCulture, $"{vid:X4}:{pid:X4}")
            : "Not detected";
        FirmwareVersion = driver.ConnectionState != HeadsetConnectionState.Disconnected
            ? driver.FirmwareVersion
            : null;
        Capabilities = driver.Capabilities;

        if (gainRangeChanged)
        {
            NotifySidetonePresentation();
        }

        if (!IsConnected)
        {
            HasBatteryReading = false;
            BatteryPercent = 0;
            IsCharging = false;
            IsHardwareMicMuted = false;
            IsBoomMicAttached = null;
            IsHardwareSidetoneEnabled = null;
            IsHardwareSurroundEnabled = null;
        }
        else if (driver is IHardwareSurroundMonitor surroundMonitor &&
                 surroundMonitor.IsHardwareSurroundEnabled.HasValue)
        {
            IsHardwareSurroundEnabled = surroundMonitor.IsHardwareSurroundEnabled.Value;
        }
    }

    public void UpdateBatteryState(int percent, bool isCharging)
    {
        BatteryPercent = Math.Clamp(percent, 0, 100);
        IsCharging = isCharging;
        HasBatteryReading = true;
    }

    public void UpdateBatteryLevel(int percent)
    {
        BatteryPercent = Math.Clamp(percent, 0, 100);
        HasBatteryReading = true;
    }

    public void UpdateHardwareMicMuteState(bool muted)
    {
        IsHardwareMicMuted = muted;
    }

    public void UpdateBoomMicState(bool? attached)
    {
        IsBoomMicAttached = attached;
    }

    public void UpdateHardwareSidetoneState(bool? enabled)
    {
        IsHardwareSidetoneEnabled = enabled;
        if (!SupportsSidetoneToggle && enabled.HasValue)
        {
            ApplySidetoneEnabledSilently(enabled.Value);
        }

        NotifySidetonePresentation();
    }

    public void UpdateHardwareSurroundState(bool? enabled)
    {
        IsHardwareSurroundEnabled = enabled;
    }

    public void ApplySidetoneEnabledSilently(bool enabled)
    {
        CancelPendingSidetoneDebounce();

        _suppressHardwareWrites = true;
        try
        {
            SidetoneEnabled = enabled;
        }
        finally
        {
            _suppressHardwareWrites = false;
        }
    }

    public void ApplyHardwareTelemetrySilently(
        int? autoPowerOffMinutes = null,
        bool? voicePromptsEnabled = null,
        bool? hardwareEqEnabled = null)
    {
        CancelPendingAutoPowerOffDebounce();

        _suppressHardwareWrites = true;
        try
        {
            if (autoPowerOffMinutes.HasValue)
            {
                AutoPowerOffMinutes = Math.Clamp(autoPowerOffMinutes.Value, 0, 60);
            }

            if (voicePromptsEnabled.HasValue)
            {
                VoicePromptsEnabled = voicePromptsEnabled.Value;
            }

            if (hardwareEqEnabled.HasValue)
            {
                HardwareEqEnabled = hardwareEqEnabled.Value;
            }
        }
        finally
        {
            _suppressHardwareWrites = false;
        }
    }

    public void LoadFromProfile(UserProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        CancelPendingSidetoneDebounce();
        CancelPendingAutoPowerOffDebounce();

        _suppressHardwareWrites = true;
        try
        {
            if (profile.SidetoneEnabled.HasValue)
            {
                SidetoneEnabled = profile.SidetoneEnabled.Value;
            }

            if (profile.SidetoneLevelPercent.HasValue)
            {
                SidetoneUiPercent = Math.Clamp(profile.SidetoneLevelPercent.Value, 0, 100);
            }

            if (profile.AutoPowerOffMinutes.HasValue)
            {
                AutoPowerOffMinutes = Math.Clamp(profile.AutoPowerOffMinutes.Value, 0, 60);
            }

            if (profile.VoicePromptsEnabled.HasValue)
            {
                VoicePromptsEnabled = profile.VoicePromptsEnabled.Value;
            }

            if (profile.HardwareEqEnabled.HasValue)
            {
                HardwareEqEnabled = profile.HardwareEqEnabled.Value;
                HasExplicitHardwareEqSelection = true;
            }
            else
            {
                HardwareEqEnabled = false;
                HasExplicitHardwareEqSelection = false;
            }
        }
        finally
        {
            _suppressHardwareWrites = false;
        }
    }

    [RelayCommand]
    public void RefreshDiagnostics()
    {
        AudioDiagnosticStatus status = _prerequisitesChecker.Check();

        DspBackendName = string.IsNullOrWhiteSpace(status.DspBackendName) ? "Software DSP" : status.DspBackendName;
        DspBackendShortName = string.IsNullOrWhiteSpace(status.DspBackendShortName) ? "DSP" : status.DspBackendShortName;
        DiagnosticsSectionTitle = string.IsNullOrWhiteSpace(status.DiagnosticsSectionTitle) ? "AUDIO ENGINE" : status.DiagnosticsSectionTitle;
        IsDspBackendReady = status.IsDspBackendReady;
        _dspBackendRawPath = string.IsNullOrWhiteSpace(status.DspBackendPath) ? null : status.DspBackendPath.Trim();
        DspBackendPathDisplay = _dspBackendRawPath ?? (status.RequiresDspConfigLink || CanInstallDspBackend ? "Not found" : "Not active on this host");
        RequiresDspConfigLink = status.RequiresDspConfigLink;
        HasDspConfigLinked = status.HasDspConfigLinked;
        DspConfigLinkLabel = status.DspConfigLinkLabel;
        DspConfigLinkDetails = status.DspConfigLinkDetails;
        IsMicNoiseSuppressionReady = status.IsMicNoiseSuppressionReady;
        MicNoiseSuppressionPluginPathDisplay = status.MicNoiseSuppressionPluginPath ?? "Not found";
        MicNoiseSuppressionLabel = status.MicNoiseSuppressionLabel;
        MicNoiseSuppressionDescription = status.MicNoiseSuppressionDescription;
        SupportsMicNoiseSuppressionChunkData = status.SupportsMicNoiseSuppressionChunkData;
        MicNoiseSuppressionChunkDataDescription = status.MicNoiseSuppressionChunkDataDescription;
        SupportsSpatialTool = status.SupportsSpatialTool;
        SpatialToolLabel = status.SpatialToolLabel;
        IsSpatialToolAvailable = status.IsSpatialToolAvailable;
        _spatialToolRawPath = string.IsNullOrWhiteSpace(status.SpatialToolPath) ? null : status.SpatialToolPath.Trim();
        SpatialToolPathDisplay = _spatialToolRawPath ?? "Not found";

        ChecklistTitle = status.ChecklistTitle;
        ChecklistItems.Clear();
        foreach (string item in status.ChecklistItems)
        {
            ChecklistItems.Add(item);
        }

        _rawDiagnosticWarnings.Clear();
        foreach (AudioDiagnosticWarning warning in status.GetEffectiveWarnings())
        {
            _rawDiagnosticWarnings.Add(warning);
        }

        RebuildVisibleDiagnosticWarnings();
        NotifyDiagnosticsSummaryPresentation();

        if (DiagnosticsRefreshed is not null)
        {
            _ = InvokeDiagnosticsRefreshedSafeAsync();
        }
    }

    private async Task InvokeDiagnosticsRefreshedSafeAsync()
    {
        try
        {
            if (DiagnosticsRefreshed is not null)
            {
                await DiagnosticsRefreshed().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StartupLogger.LogException("DiagnosticsRefreshed", ex);
        }
    }

    private void RebuildVisibleDiagnosticWarnings()
    {
        bool suppressOptionalWarnings = !IsDspBackendReady && !IsDspCurrentlyRequired;
        DiagnosticWarnings.Clear();
        foreach (AudioDiagnosticWarning warning in _rawDiagnosticWarnings)
        {
            if (suppressOptionalWarnings && warning.IsOptionalWhenDspUnused)
            {
                continue;
            }

            DiagnosticWarnings.Add(warning.Message);
        }

        OnPropertyChanged(nameof(DiagnosticSummaryText));
    }

    public string BuildDiagnosticsReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Ungenuity Hardware & Audio Pipeline Diagnostics");
        sb.AppendLine("================================================");
        sb.AppendLine($"Model: {SidebarDeviceDisplayName}");
        sb.AppendLine($"USB VID:PID: {UsbVidPidDisplay}");
        if (!string.IsNullOrWhiteSpace(FirmwareVersion))
        {
            sb.AppendLine($"Firmware: {FirmwareVersion}");
        }
        sb.AppendLine($"Connection: {ConnectionStatusLabel}");
        sb.AppendLine($"Capabilities: {CapabilitiesSummary}");
        sb.AppendLine($"{DspBackendName}: {DspBackendStatusLabel} ({DspBackendPathDisplay})");
        if (RequiresDspConfigLink)
        {
            sb.AppendLine($"{DspConfigLinkLabel}: {DspConfigLinkStatusLabel}");
        }
        sb.AppendLine($"{MicNoiseSuppressionLabel}: {MicNoiseSuppressionStatusLabel} ({MicNoiseSuppressionPluginPathDisplay})");
        if (SupportsSpatialTool)
        {
            sb.AppendLine($"{SpatialToolLabel}: {SpatialToolStatusLabel} ({SpatialToolPathDisplay})");
        }
        sb.AppendLine($"HID Trace Logging: {(HidTraceLoggingEnabled ? "Enabled" : "Disabled")} ({HidTraceLogPathDisplay})");
        sb.AppendLine($"Pipeline Summary: {DiagnosticSummaryText}");
        if (DiagnosticWarnings.Count > 0)
        {
            sb.AppendLine("Warnings:");
            foreach (string warning in DiagnosticWarnings)
            {
                sb.AppendLine($"- {warning}");
            }
        }
        return sb.ToString().TrimEnd();
    }

    [RelayCommand]
    private void OpenDspBackendDownload()
    {
        string? url = _backendTools.DspBackendInstallUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            _platformShellService.TryOpenUrl(url);
        }
    }

    [RelayCommand]
    private void OpenExternalConfigurator()
    {
        if (!CanOpenExternalConfigurator)
        {
            StatusReporter?.Invoke(
                $"{DspBackendName} Not Found",
                $"{DspBackendName} installation directory was not detected on this system.",
                true);
            return;
        }

        string? targetPath = _backendTools.ResolveExternalConfiguratorPath(_dspBackendRawPath);
        if (targetPath is not null && _platformShellService.TryLaunchExternalFile(targetPath))
        {
            StatusReporter?.Invoke(
                $"{DspBackendName} Launched",
                $"Opened {Path.GetFileName(targetPath)}.",
                false);
            return;
        }

        StatusReporter?.Invoke(
            "Unable to Open Configurator",
            $"Could not locate or launch the {DspBackendName} configurator in '{DspBackendPathDisplay}'.",
            true);
    }

    [RelayCommand]
    private async Task CopyDiagnosticsAsync()
    {
        string report = BuildDiagnosticsReport();
        await _platformShellService.CopyTextToClipboardAsync(report).ConfigureAwait(false);
        _dispatcher.Invoke(() => StatusReporter?.Invoke(
            "Diagnostics Copied",
            "Copied hardware and audio pipeline diagnostics to the clipboard.",
            false));
    }

    [RelayCommand]
    private void LinkDspConfig()
    {
        try
        {
            _dspConfigWriter.EnsureMasterConfigIncludes();
            RefreshDiagnostics();
            StatusReporter?.Invoke(
                $"{DspBackendName} Updated",
                $"Added Ungenuity playback and microphone hooks to {DspBackendName}.",
                false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            StatusReporter?.Invoke(
                "Permission Required",
                $"Could not update {DspBackendName} configuration: {ex.Message}",
                true);
        }
    }

    [RelayCommand]
    private async Task ReconnectHeadsetAsync()
    {
        if (ReconnectRequested is not null)
        {
            await ReconnectRequested().ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private void SetSidetonePreset(object? parameter)
    {
        int? parsed = parameter switch
        {
            int i => i,
            double d => (int)Math.Round(d),
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) => result,
            _ => null,
        };

        if (parsed.HasValue)
        {
            SidetoneUiPercent = Math.Clamp(parsed.Value, 0, 100);
        }
    }

    [RelayCommand]
    private void SetAutoPowerOffPreset(object? parameter)
    {
        int? parsed = parameter switch
        {
            int i => i,
            double d => (int)Math.Round(d),
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) => result,
            _ => null,
        };

        if (parsed.HasValue)
        {
            AutoPowerOffMinutes = Math.Clamp(parsed.Value, 0, 60);
        }
    }

    [RelayCommand]
    private Task CopyHidTraceLogPathAsync() =>
        _platformShellService.CopyTextToClipboardAsync(HidTraceLogPathDisplay);

    [RelayCommand]
    private async Task BrowseSpatialToolAsync()
    {
        if (_fileDialogService is null || !_backendTools.SupportsSpatialToolInstall)
        {
            return;
        }

        string? toolFileName = _backendTools.SpatialToolExecutableFileName;
        if (string.IsNullOrWhiteSpace(toolFileName))
        {
            return;
        }

        string? initialDir = _backendTools.GetSuggestedSpatialToolSearchDirectory(_spatialToolRawPath);
        string? selectedPath = await _fileDialogService
            .PickExecutableFileAsync(toolFileName, initialDir)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        AudioBackendToolResult installResult = _backendTools.InstallSpatialTool(selectedPath);
        await _dispatcher.InvokeAsync(() =>
        {
            if (installResult.Succeeded)
            {
                RefreshDiagnostics();
            }

            StatusReporter?.Invoke(installResult.Title, installResult.Message, installResult.IsError);
        }).ConfigureAwait(false);
    }

    partial void OnIsConnectedChanged(bool value) =>
        NotifyConnectionAndBatteryPresentation();

    partial void OnConnectionStateChanged(HeadsetConnectionState value) =>
        NotifyConnectionAndBatteryPresentation();

    partial void OnBatteryPercentChanged(int value)
    {
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyLabel));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyToolTip));
        OnPropertyChanged(nameof(BatteryStatusDisplay));
        OnPropertyChanged(nameof(PowerStateDisplay));
        OnPropertyChanged(nameof(IsBatteryLow));
        OnPropertyChanged(nameof(ExplicitBatteryPillLabel));
        OnPropertyChanged(nameof(ExplicitBatteryCardLabel));
        OnPropertyChanged(nameof(BatteryProgressPercent));
    }

    partial void OnIsChargingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowHeaderChargingIcon));
        OnPropertyChanged(nameof(ShowHeaderBatteryIcon));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyToolTip));
        OnPropertyChanged(nameof(BatteryStatusDisplay));
        OnPropertyChanged(nameof(PowerStateDisplay));
        OnPropertyChanged(nameof(IsBatteryLow));
        OnPropertyChanged(nameof(ExplicitBatteryPillLabel));
        OnPropertyChanged(nameof(ExplicitBatteryCardLabel));
    }

    partial void OnHasBatteryReadingChanged(bool value)
    {
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyLabel));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyToolTip));
        OnPropertyChanged(nameof(BatteryStatusDisplay));
        OnPropertyChanged(nameof(PowerStateDisplay));
        OnPropertyChanged(nameof(IsBatteryLow));
        OnPropertyChanged(nameof(ExplicitBatteryPillLabel));
        OnPropertyChanged(nameof(ExplicitBatteryCardLabel));
        OnPropertyChanged(nameof(BatteryProgressPercent));
    }

    partial void OnDeviceDisplayNameChanged(string value) =>
        OnPropertyChanged(nameof(SidebarDeviceDisplayName));

    partial void OnCapabilitiesChanged(HeadsetCapabilities value)
    {
        OnPropertyChanged(nameof(SupportsSidetoneToggle));
        OnPropertyChanged(nameof(SupportsSidetoneLevel));
        OnPropertyChanged(nameof(SupportsAnySidetone));
        OnPropertyChanged(nameof(SupportsBatteryStatus));
        OnPropertyChanged(nameof(SupportsAutoPowerOff));
        OnPropertyChanged(nameof(SupportsHardwareEq));
        OnPropertyChanged(nameof(SupportsVoicePrompts));
        OnPropertyChanged(nameof(SupportsHardwareMicMuteEvents));
        OnPropertyChanged(nameof(SupportsBoomMicDetection));
        OnPropertyChanged(nameof(SupportsHardwareSidetoneStatus));
        OnPropertyChanged(nameof(SupportsHardwareSurroundStatus));
        OnPropertyChanged(nameof(IsHardwareSurroundOn));
        OnPropertyChanged(nameof(HardwareSurroundStatusLabel));
        OnPropertyChanged(nameof(HardwareSurroundPillLabel));
        OnPropertyChanged(nameof(HardwareSurroundSummaryText));
        OnPropertyChanged(nameof(IsBoomMicDetached));
        OnPropertyChanged(nameof(IsExperimentalDriver));
        OnPropertyChanged(nameof(HasWirelessPowerFeatures));
        OnPropertyChanged(nameof(ShowWirelessPowerCard));
        OnPropertyChanged(nameof(ShowWiredHardwareInfoCard));
        OnPropertyChanged(nameof(ShowDisconnectedHardwareCard));
        OnPropertyChanged(nameof(SupportedCapabilitiesList));
        OnPropertyChanged(nameof(CapabilitiesSummary));
        OnPropertyChanged(nameof(SidetoneMonitoringSectionLabel));
        OnPropertyChanged(nameof(SidetoneHardwareModeSummary));
        NotifySidetonePresentation();
        NotifyConnectionAndBatteryPresentation();
    }

    partial void OnIsDspBackendReadyChanged(bool value)
    {
        RebuildVisibleDiagnosticWarnings();
        NotifyDiagnosticsSummaryPresentation();
    }

    partial void OnIsDspCurrentlyRequiredChanged(bool value)
    {
        RebuildVisibleDiagnosticWarnings();
        NotifyDiagnosticsSummaryPresentation();
    }

    partial void OnDspBackendNameChanged(string value) =>
        NotifyDiagnosticsSummaryPresentation();

    partial void OnDspBackendShortNameChanged(string value) =>
        NotifyDiagnosticsSummaryPresentation();

    partial void OnDspBackendPathDisplayChanged(string value) =>
        OnPropertyChanged(nameof(CanOpenExternalConfigurator));

    partial void OnHasDspConfigLinkedChanged(bool value) =>
        NotifyDiagnosticsSummaryPresentation();

    partial void OnRequiresDspConfigLinkChanged(bool value) =>
        NotifyDiagnosticsSummaryPresentation();

    partial void OnIsMicNoiseSuppressionReadyChanged(bool value) =>
        NotifyDiagnosticsSummaryPresentation();

    partial void OnSupportsSpatialToolChanged(bool value) =>
        NotifyDiagnosticsSummaryPresentation();

    partial void OnIsSpatialToolAvailableChanged(bool value) =>
        NotifyDiagnosticsSummaryPresentation();

    partial void OnChecklistTitleChanged(string? value) =>
        OnPropertyChanged(nameof(HasChecklist));

    partial void OnSidetoneEnabledChanged(bool value)
    {
        NotifySidetonePresentation();
        if (_suppressHardwareWrites)
        {
            return;
        }

        CancelPendingSidetoneDebounce();
        _ = ApplyHardwareSidetoneNowAsync();
    }

    partial void OnSidetoneUiPercentChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 100);
        if (clamped != value)
        {
            SidetoneUiPercent = clamped;
            return;
        }

        NotifySidetonePresentation();

        if (_suppressHardwareWrites)
        {
            return;
        }

        ScheduleDebouncedSidetoneApply();
    }

    partial void OnAutoPowerOffMinutesChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 60);
        if (clamped != value)
        {
            AutoPowerOffMinutes = clamped;
            return;
        }

        OnPropertyChanged(nameof(AutoPowerOffDisplay));
        OnPropertyChanged(nameof(AutoPowerOffPresetIndex));

        if (_suppressHardwareWrites)
        {
            return;
        }

        ScheduleDebouncedAutoPowerOffApply();
    }

    partial void OnVoicePromptsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(VoicePromptsStatusLabel));
        if (_suppressHardwareWrites)
        {
            return;
        }

        _ = ApplyVoicePromptsNowAsync(value);
    }

    partial void OnHardwareEqEnabledChanged(bool value)
    {
        if (_suppressHardwareWrites)
        {
            return;
        }

        HasExplicitHardwareEqSelection = true;
        _ = ApplyHardwareEqNowAsync(value);
    }

    partial void OnIsBoomMicAttachedChanged(bool? value)
    {
        OnPropertyChanged(nameof(IsBoomMicDetached));
        OnPropertyChanged(nameof(BoomMicStatusLabel));
    }

    partial void OnIsHardwareSidetoneEnabledChanged(bool? value) =>
        NotifySidetonePresentation();

    partial void OnIsHardwareSurroundEnabledChanged(bool? value)
    {
        OnPropertyChanged(nameof(IsHardwareSurroundOn));
        OnPropertyChanged(nameof(HardwareSurroundStatusLabel));
        OnPropertyChanged(nameof(HardwareSurroundPillLabel));
        OnPropertyChanged(nameof(HardwareSurroundSummaryText));
    }

    partial void OnHidTraceLoggingEnabledChanged(bool value)
    {
        if (_hidTraceLogger is not null)
        {
            _hidTraceLogger.IsEnabled = value;
            if (value)
            {
                _hidTraceLogger.LogInfo(
                    "Trace",
                    $"HID trace logging enabled (Active device: {DeviceDisplayName}, {UsbVidPidDisplay}).");
            }
        }
    }

    partial void OnLaunchOnStartupChanged(bool value)
    {
        if (_suppressStartupWrites)
        {
            return;
        }

        try
        {
            _platformShellService.SetLaunchOnStartupEnabled(value, StartMinimizedToTray);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
        {
            _suppressStartupWrites = true;
            try
            {
                LaunchOnStartup = !value;
            }
            finally
            {
                _suppressStartupWrites = false;
            }

            StatusReporter?.Invoke(
                "Startup Setting Error",
                $"Failed to update startup setting: {ex.Message}",
                true);
        }
    }

    partial void OnStartMinimizedToTrayChanged(bool value)
    {
        if (_suppressStartupWrites)
        {
            return;
        }

        if (_appSettingsStore is not null)
        {
            AppSettings current = _appSettingsStore.Load();
            _appSettingsStore.Save(current with { StartMinimizedToTray = value });
        }

        if (!LaunchOnStartup || !_platformShellService.SupportsLaunchOnStartup)
        {
            return;
        }

        try
        {
            _platformShellService.SetLaunchOnStartupEnabled(enabled: true, startMinimized: value);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
        {
            StatusReporter?.Invoke(
                "Startup Setting Error",
                $"Failed to update startup arguments: {ex.Message}",
                true);
        }
    }

    partial void OnSelectedUiScaleOptionChanged(UiScaleOption value)
    {
        if (value is null)
        {
            SelectedUiScaleOption = UiScaleSetting.ResolveOption(_initialUiScale);
            return;
        }

        OnPropertyChanged(nameof(ShowUiScaleRestartNotice));

        if (_suppressStartupWrites || _appSettingsStore is null)
        {
            return;
        }

        AppSettings current = _appSettingsStore.Load();
        _appSettingsStore.Save(current with { UiScale = value.Value });
    }

    private void ScheduleDebouncedSidetoneApply()
    {
        if (_disposed)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_debounceGate)
        {
            _sidetoneDebounceCts?.Cancel();
            _sidetoneDebounceCts?.Dispose();
            _sidetoneDebounceCts = new CancellationTokenSource();
            cts = _sidetoneDebounceCts;
        }

        _ = DebouncedSidetoneApplyAsync(cts.Token);
    }

    private async Task DebouncedSidetoneApplyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_sidetoneDebounceDelay > TimeSpan.Zero)
            {
                await Task.Delay(_sidetoneDebounceDelay, cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            await ApplyHardwareSidetoneNowAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer slider movement.
        }
    }

    private async Task ApplyHardwareSidetoneNowAsync(CancellationToken cancellationToken = default)
    {
        HardwareApplyResult result = await _profileApplier
            .ApplyHardwareStateAsync(
                _activeDriver,
                SupportsSidetoneToggle ? SidetoneEnabled : null,
                SupportsSidetoneLevel ? SidetoneUiPercent : null,
                autoPowerOffMinutes: null,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _dispatcher.Invoke(() => StatusReporter?.Invoke(
                "Headset Hardware Error",
                result.ErrorMessage ?? "Failed to update headset sidetone settings.",
                true));
        }
    }

    private async Task ApplyAutoPowerOffNowAsync(int minutes, CancellationToken cancellationToken = default)
    {
        HardwareApplyResult result = await _profileApplier
            .ApplyHardwareStateAsync(
                _activeDriver,
                sidetoneEnabled: null,
                sidetoneUiPercent: null,
                autoPowerOffMinutes: minutes,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _dispatcher.Invoke(() => StatusReporter?.Invoke(
                "Headset Hardware Error",
                result.ErrorMessage ?? "Failed to update auto power-off timer.",
                true));
        }
    }

    private async Task ApplyVoicePromptsNowAsync(bool enabled)
    {
        HardwareApplyResult result = await _profileApplier
            .ApplyHardwareStateAsync(
                _activeDriver,
                sidetoneEnabled: null,
                sidetoneUiPercent: null,
                autoPowerOffMinutes: null,
                voicePromptsEnabled: enabled)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _dispatcher.Invoke(() => StatusReporter?.Invoke(
                "Headset Hardware Error",
                result.ErrorMessage ?? "Failed to update voice prompts setting.",
                true));
        }
    }

    private async Task ApplyHardwareEqNowAsync(bool enabled)
    {
        EqProfile? eqProfile = enabled ? ActiveEqProfileProvider?.Invoke() : null;
        HardwareApplyResult result = await _profileApplier
            .ApplyHardwareStateAsync(
                _activeDriver,
                sidetoneEnabled: null,
                sidetoneUiPercent: null,
                autoPowerOffMinutes: null,
                voicePromptsEnabled: null,
                hardwareEqEnabled: enabled,
                hardwareEqProfile: eqProfile)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _dispatcher.Invoke(() => StatusReporter?.Invoke(
                "Headset Hardware Error",
                result.ErrorMessage ?? "Failed to update on-device hardware EQ setting.",
                true));
        }

        if (HardwareEqStateAppliedCallback is not null)
        {
            await HardwareEqStateAppliedCallback().ConfigureAwait(false);
        }
    }

    private void ScheduleDebouncedAutoPowerOffApply()
    {
        if (_disposed)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_debounceGate)
        {
            _autoPowerOffDebounceCts?.Cancel();
            _autoPowerOffDebounceCts?.Dispose();
            _autoPowerOffDebounceCts = new CancellationTokenSource();
            cts = _autoPowerOffDebounceCts;
        }

        _ = DebouncedAutoPowerOffApplyAsync(cts.Token);
    }

    private async Task DebouncedAutoPowerOffApplyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_sidetoneDebounceDelay > TimeSpan.Zero)
            {
                await Task.Delay(_sidetoneDebounceDelay, cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested || _disposed)
            {
                return;
            }

            await ApplyAutoPowerOffNowAsync(AutoPowerOffMinutes, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer slider movement.
        }
    }

    private void CancelPendingSidetoneDebounce()
    {
        lock (_debounceGate)
        {
            _sidetoneDebounceCts?.Cancel();
            _sidetoneDebounceCts?.Dispose();
            _sidetoneDebounceCts = null;
        }
    }

    private void CancelPendingAutoPowerOffDebounce()
    {
        lock (_debounceGate)
        {
            _autoPowerOffDebounceCts?.Cancel();
            _autoPowerOffDebounceCts?.Dispose();
            _autoPowerOffDebounceCts = null;
        }
    }

    private void NotifySidetonePresentation()
    {
        OnPropertyChanged(nameof(SidetoneDbDisplay));
        OnPropertyChanged(nameof(SidetoneBadgeDisplay));
        OnPropertyChanged(nameof(SidetoneLevelDescription));
        OnPropertyChanged(nameof(IsSidetoneInteractive));
        OnPropertyChanged(nameof(SidetoneArcValue));
        OnPropertyChanged(nameof(SidetoneHeroReadout));
        OnPropertyChanged(nameof(SidetoneArcCenterText));
        OnPropertyChanged(nameof(SidetoneArcCaption));
        OnPropertyChanged(nameof(SidetoneToggleStatusLabel));
        OnPropertyChanged(nameof(SidetoneStatusLabel));
        OnPropertyChanged(nameof(SidetoneSliderIsBipolar));
        OnPropertyChanged(nameof(SidetoneSliderMinimum));
        OnPropertyChanged(nameof(SidetoneSliderMaximum));
        OnPropertyChanged(nameof(SidetoneSliderTickFrequency));
        OnPropertyChanged(nameof(SidetoneSliderSnapToTick));
        OnPropertyChanged(nameof(SidetoneSliderZeroValue));
        OnPropertyChanged(nameof(SidetoneSliderDetentStepCount));
        OnPropertyChanged(nameof(SidetoneSliderMinLabel));
        OnPropertyChanged(nameof(SidetoneSliderMidLabel));
        OnPropertyChanged(nameof(SidetoneSliderMaxLabel));
        OnPropertyChanged(nameof(SidetoneSliderValue));
        OnPropertyChanged(nameof(SidetoneMonitoringSectionLabel));
        OnPropertyChanged(nameof(SidetoneHardwareModeSummary));
    }

    private void SyncAutoPowerOffPresets(IReadOnlyList<int> nextPresets)
    {
        if (nextPresets.Count == 0)
        {
            nextPresets = IAutoPowerOffControl.DefaultSupportedMinutes;
        }

        if (_supportedAutoPowerOffMinutes.SequenceEqual(nextPresets))
        {
            return;
        }

        _supportedAutoPowerOffMinutes = nextPresets.ToArray();
        RebuildAutoPowerOffPresetOptions(_supportedAutoPowerOffMinutes);

        if (!_supportedAutoPowerOffMinutes.Contains(AutoPowerOffMinutes) &&
            !_supportedAutoPowerOffMinutes.Contains(0))
        {
            int fallback = AutoPowerOffMinutes <= 0
                ? _supportedAutoPowerOffMinutes[^1]
                : _supportedAutoPowerOffMinutes
                    .OrderBy(m => Math.Abs(m - AutoPowerOffMinutes))
                    .First();

            _suppressHardwareWrites = true;
            try
            {
                AutoPowerOffMinutes = fallback;
            }
            finally
            {
                _suppressHardwareWrites = false;
            }
        }

        OnPropertyChanged(nameof(SupportedAutoPowerOffMinutes));
        OnPropertyChanged(nameof(MinAutoPowerOffMinutes));
        OnPropertyChanged(nameof(MaxAutoPowerOffMinutes));
        OnPropertyChanged(nameof(AutoPowerOffPresetIndex));
    }

    private void RebuildAutoPowerOffPresetOptions(IReadOnlyList<int> minutesList)
    {
        AutoPowerOffPresetOptions.Clear();
        foreach (int minutes in minutesList)
        {
            string label = minutes <= 0
                ? "Never"
                : string.Create(CultureInfo.InvariantCulture, $"{minutes} min");
            AutoPowerOffPresetOptions.Add(new AutoPowerOffPresetOption(minutes, label));
        }
    }

    private void NotifyConnectionAndBatteryPresentation()
    {
        OnPropertyChanged(nameof(ConnectionStatusLabel));
        OnPropertyChanged(nameof(SidebarDeviceDisplayName));
        OnPropertyChanged(nameof(SidebarConnectionSubtitle));
        OnPropertyChanged(nameof(IsStandby));
        OnPropertyChanged(nameof(IsDisconnected));
        OnPropertyChanged(nameof(ShowDisconnectedNotice));
        OnPropertyChanged(nameof(ShowStandbyNotice));
        OnPropertyChanged(nameof(ShowWirelessPowerCard));
        OnPropertyChanged(nameof(ShowWiredHardwareInfoCard));
        OnPropertyChanged(nameof(ShowDisconnectedHardwareCard));
        OnPropertyChanged(nameof(ShowHeaderBatteryOrStandbyPill));
        OnPropertyChanged(nameof(ShowHeaderChargingIcon));
        OnPropertyChanged(nameof(ShowHeaderBatteryIcon));
        OnPropertyChanged(nameof(IsBatteryLow));
        OnPropertyChanged(nameof(ExplicitBatteryPillLabel));
        OnPropertyChanged(nameof(ExplicitBatteryCardLabel));
        OnPropertyChanged(nameof(BatteryProgressPercent));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyLabel));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyToolTip));
        OnPropertyChanged(nameof(BatteryStatusDisplay));
        OnPropertyChanged(nameof(PowerStateDisplay));
        NotifySidetonePresentation();
    }

    private void NotifyDiagnosticsSummaryPresentation()
    {
        OnPropertyChanged(nameof(IsDspPipelineReady));
        OnPropertyChanged(nameof(IsDspPipelineInactive));
        OnPropertyChanged(nameof(CanInstallDspBackend));
        OnPropertyChanged(nameof(InstallDspBackendLabel));
        OnPropertyChanged(nameof(ShowInstallDspBackendButton));
        OnPropertyChanged(nameof(ShowExternalConfiguratorButton));
        OnPropertyChanged(nameof(ExternalConfiguratorLabel));
        OnPropertyChanged(nameof(CanOpenExternalConfigurator));
        OnPropertyChanged(nameof(ShowLinkDspConfigButton));
        OnPropertyChanged(nameof(ShowBrowseSpatialToolButton));
        OnPropertyChanged(nameof(DspBackendStatusLabel));
        OnPropertyChanged(nameof(DspBackendStatusTone));
        OnPropertyChanged(nameof(DspConfigLinkStatusLabel));
        OnPropertyChanged(nameof(DspConfigLinkStatusTone));
        OnPropertyChanged(nameof(MicNoiseSuppressionStatusLabel));
        OnPropertyChanged(nameof(MicNoiseSuppressionStatusTone));
        OnPropertyChanged(nameof(SpatialToolStatusLabel));
        OnPropertyChanged(nameof(HeSuViPrerequisiteWarningTitle));
        OnPropertyChanged(nameof(HeSuViPrerequisiteWarningMessage));
        OnPropertyChanged(nameof(DiagnosticsCopyHint));
        OnPropertyChanged(nameof(HasChecklist));
        OnPropertyChanged(nameof(DiagnosticSummaryText));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingSidetoneDebounce();
        CancelPendingAutoPowerOffDebounce();
    }
}
