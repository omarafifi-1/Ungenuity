using System.Collections.ObjectModel;
using System.Globalization;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Presentation.ViewModels;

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
    private readonly TimeSpan _sidetoneDebounceDelay;
    private readonly Lock _debounceGate = new();

    private IHeadsetDriver? _activeDriver;
    private SidetoneGainRange _sidetoneGainRange = SidetoneGainRange.Cloud3WiredDefault;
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
        IHidTraceLogger? hidTraceLogger = null)
    {
        _prerequisitesChecker = prerequisitesChecker ?? throw new ArgumentNullException(nameof(prerequisitesChecker));
        _dspConfigWriter = dspConfigWriter ?? throw new ArgumentNullException(nameof(dspConfigWriter));
        _platformShellService = platformShellService ?? throw new ArgumentNullException(nameof(platformShellService));
        _profileApplier = profileApplier ?? throw new ArgumentNullException(nameof(profileApplier));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _fileDialogService = fileDialogService;
        _hidTraceLogger = hidTraceLogger;
        _sidetoneDebounceDelay = sidetoneDebounceDelay ?? DefaultSidetoneDebounceDelay;

        DiagnosticWarnings = [];
        DeviceDisplayName = "No Headset";
        SidetoneUiPercent = 50;
        HidTraceLoggingEnabled = _hidTraceLogger?.IsEnabled ?? false;

        _suppressStartupWrites = true;
        try
        {
            LaunchOnWindowsStartup = _platformShellService.IsLaunchOnStartupEnabled();
        }
        finally
        {
            _suppressStartupWrites = false;
        }
    }

    public Action<string, string, bool>? StatusReporter { get; set; }

    public Func<Task>? ReconnectRequested { get; set; }

    public Func<EqProfile?>? ActiveEqProfileProvider { get; set; }

    public Func<Task>? HardwareEqStateAppliedCallback { get; set; }

    public bool HasExplicitHardwareEqSelection { get; private set; }

    public bool SupportsLaunchOnStartup => _platformShellService.SupportsLaunchOnStartup;

    public string HidTraceLogPathDisplay => _hidTraceLogger?.LogFilePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Ungenuity",
        "hid-trace.log");

    public ObservableCollection<string> DiagnosticWarnings { get; }

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial HeadsetConnectionState ConnectionState { get; set; } = HeadsetConnectionState.Disconnected;

    [ObservableProperty]
    public partial string DeviceDisplayName { get; set; }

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
    public partial bool LaunchOnWindowsStartup { get; set; }

    [ObservableProperty]
    public partial bool HidTraceLoggingEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsEqualizerApoInstalled { get; set; }

    [ObservableProperty]
    public partial string EqualizerApoPathDisplay { get; set; } = "Not installed";

    [ObservableProperty]
    public partial bool HasMasterConfigIncludes { get; set; }

    [ObservableProperty]
    public partial bool IsRnNoisePluginInstalled { get; set; }

    [ObservableProperty]
    public partial string RnNoisePluginPathDisplay { get; set; } = "Not found";

    [ObservableProperty]
    public partial bool IsSoundVolumeViewAvailable { get; set; }

    [ObservableProperty]
    public partial string SoundVolumeViewPathDisplay { get; set; } = "Not found";

    public bool SupportsSidetoneToggle => Capabilities.HasFlag(HeadsetCapabilities.SidetoneToggle);
    public bool SupportsSidetoneLevel => Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel);
    public bool SupportsAnySidetone => SupportsSidetoneToggle || SupportsSidetoneLevel;
    public bool SupportsBatteryStatus => Capabilities.HasFlag(HeadsetCapabilities.BatteryStatus);
    public bool SupportsAutoPowerOff => Capabilities.HasFlag(HeadsetCapabilities.AutoPowerOff);
    public bool SupportsHardwareEq => Capabilities.HasFlag(HeadsetCapabilities.HardwareEq);
    public bool SupportsVoicePrompts => Capabilities.HasFlag(HeadsetCapabilities.VoicePrompts);
    public bool SupportsHardwareMicMuteEvents => Capabilities.HasFlag(HeadsetCapabilities.HardwareMicMuteEvents);
    public bool IsExperimentalDriver => Capabilities.HasFlag(HeadsetCapabilities.Experimental);
    public bool IsStandby => ConnectionState == HeadsetConnectionState.Standby;
    public bool IsDisconnected => ConnectionState == HeadsetConnectionState.Disconnected;
    public bool ShowDisconnectedNotice => IsDisconnected;
    public bool ShowStandbyNotice => IsStandby;
    public bool ShowHeaderBatteryOrStandbyPill => IsStandby || (SupportsBatteryStatus && IsConnected);
    public bool ShowHeaderChargingIcon => !IsStandby && SupportsBatteryStatus && IsConnected && IsCharging;
    public bool ShowHeaderBatteryIcon => !IsStandby && SupportsBatteryStatus && IsConnected && !IsCharging;
    public bool ShowAddIncludesButton => !HasMasterConfigIncludes;

    public string ConnectionStatusLabel => ConnectionState switch
    {
        HeadsetConnectionState.Connected => "Connected",
        HeadsetConnectionState.Standby => "Standby",
        _ => "Disconnected",
    };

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

    public string SidetoneDbDisplay => SidetoneCurveMapper.FormatDbFromUiPercent(SidetoneUiPercent, _sidetoneGainRange);

    public string SidetoneBadgeDisplay => _sidetoneGainRange.DiscreteStepMax.HasValue
        ? SidetoneDbDisplay
        : $"≈ {SidetoneDbDisplay}";

    public string SidetoneLevelDescription => _sidetoneGainRange.DiscreteStepMax is int maxStep and > 0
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

        if (driver is null)
        {
            HasExplicitHardwareEqSelection = false;
            ConnectionState = HeadsetConnectionState.Disconnected;
            IsConnected = false;
            DeviceDisplayName = "No Headset";
            Capabilities = HeadsetCapabilities.None;
            HasBatteryReading = false;
            BatteryPercent = 0;
            IsCharging = false;
            IsHardwareMicMuted = false;
            if (gainRangeChanged)
            {
                OnPropertyChanged(nameof(SidetoneDbDisplay));
                OnPropertyChanged(nameof(SidetoneBadgeDisplay));
                OnPropertyChanged(nameof(SidetoneLevelDescription));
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
        Capabilities = driver.Capabilities;

        if (gainRangeChanged)
        {
            OnPropertyChanged(nameof(SidetoneDbDisplay));
            OnPropertyChanged(nameof(SidetoneBadgeDisplay));
            OnPropertyChanged(nameof(SidetoneLevelDescription));
        }

        if (!IsConnected)
        {
            HasBatteryReading = false;
            BatteryPercent = 0;
            IsCharging = false;
            IsHardwareMicMuted = false;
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

        IsEqualizerApoInstalled = status.IsEqualizerApoInstalled;
        EqualizerApoPathDisplay = status.EqualizerApoInstallPath ?? "Not found";
        HasMasterConfigIncludes = status.HasMasterConfigIncludes;
        IsRnNoisePluginInstalled = status.IsRnNoisePluginInstalled;
        RnNoisePluginPathDisplay = status.RnNoisePluginPath ?? "Not found";
        IsSoundVolumeViewAvailable = status.IsSoundVolumeViewAvailable;
        SoundVolumeViewPathDisplay = status.SoundVolumeViewPath ?? "Not found";

        DiagnosticWarnings.Clear();
        foreach (string warning in status.Warnings)
        {
            DiagnosticWarnings.Add(warning);
        }

        OnPropertyChanged(nameof(ShowAddIncludesButton));
    }

    [RelayCommand]
    private void AddMasterConfigIncludes()
    {
        try
        {
            _dspConfigWriter.EnsureMasterConfigIncludes();
            RefreshDiagnostics();
            StatusReporter?.Invoke(
                "Equalizer APO Updated",
                "Added Ungenuity playback and microphone includes to config.txt.",
                false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            StatusReporter?.Invoke(
                "Permission Required",
                $"Could not update Equalizer APO config.txt: {ex.Message} Try running Ungenuity as Administrator or granting write permissions to EqualizerAPO\\config.",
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
    private async Task BrowseSoundVolumeViewAsync()
    {
        if (_fileDialogService is null)
        {
            return;
        }

        string? initialDir = IsSoundVolumeViewAvailable && !string.IsNullOrWhiteSpace(SoundVolumeViewPathDisplay)
            ? Path.GetDirectoryName(SoundVolumeViewPathDisplay)
            : null;

        string? selectedPath = await _fileDialogService
            .PickExecutableFileAsync("SoundVolumeView.exe", initialDir)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(selectedPath) || !File.Exists(selectedPath))
        {
            return;
        }

        string toolsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Ungenuity",
            "tools");
        string targetPath = Path.Combine(toolsDir, "SoundVolumeView.exe");

        try
        {
            Directory.CreateDirectory(toolsDir);
            if (!string.Equals(Path.GetFullPath(selectedPath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selectedPath, targetPath, overwrite: true);
            }

            await _dispatcher.InvokeAsync(() =>
            {
                RefreshDiagnostics();
                StatusReporter?.Invoke(
                    "SoundVolumeView Configured",
                    $"Installed SoundVolumeView.exe to '{targetPath}'.",
                    false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dispatcher.InvokeAsync(() => StatusReporter?.Invoke(
                "SoundVolumeView Error",
                $"Unable to copy SoundVolumeView.exe: {ex.Message}",
                true)).ConfigureAwait(false);
        }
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
    }

    partial void OnIsChargingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowHeaderChargingIcon));
        OnPropertyChanged(nameof(ShowHeaderBatteryIcon));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyToolTip));
        OnPropertyChanged(nameof(BatteryStatusDisplay));
    }

    partial void OnHasBatteryReadingChanged(bool value)
    {
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyLabel));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyToolTip));
        OnPropertyChanged(nameof(BatteryStatusDisplay));
    }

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
        OnPropertyChanged(nameof(IsExperimentalDriver));
        NotifyConnectionAndBatteryPresentation();
    }

    partial void OnHasMasterConfigIncludesChanged(bool value) =>
        OnPropertyChanged(nameof(ShowAddIncludesButton));

    partial void OnSidetoneEnabledChanged(bool value)
    {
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

        OnPropertyChanged(nameof(SidetoneDbDisplay));
        OnPropertyChanged(nameof(SidetoneBadgeDisplay));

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

        if (_suppressHardwareWrites)
        {
            return;
        }

        ScheduleDebouncedAutoPowerOffApply();
    }

    partial void OnVoicePromptsEnabledChanged(bool value)
    {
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

    partial void OnHidTraceLoggingEnabledChanged(bool value)
    {
        if (_hidTraceLogger is not null)
        {
            _hidTraceLogger.IsEnabled = value;
        }
    }

    partial void OnLaunchOnWindowsStartupChanged(bool value)
    {
        if (_suppressStartupWrites)
        {
            return;
        }

        try
        {
            _platformShellService.SetLaunchOnStartupEnabled(value);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
        {
            _suppressStartupWrites = true;
            try
            {
                LaunchOnWindowsStartup = !value;
            }
            finally
            {
                _suppressStartupWrites = false;
            }

            StatusReporter?.Invoke(
                "Startup Setting Error",
                $"Failed to update Windows startup setting: {ex.Message}",
                true);
        }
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

    private void NotifyConnectionAndBatteryPresentation()
    {
        OnPropertyChanged(nameof(ConnectionStatusLabel));
        OnPropertyChanged(nameof(IsStandby));
        OnPropertyChanged(nameof(IsDisconnected));
        OnPropertyChanged(nameof(ShowDisconnectedNotice));
        OnPropertyChanged(nameof(ShowStandbyNotice));
        OnPropertyChanged(nameof(ShowHeaderBatteryOrStandbyPill));
        OnPropertyChanged(nameof(ShowHeaderChargingIcon));
        OnPropertyChanged(nameof(ShowHeaderBatteryIcon));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyLabel));
        OnPropertyChanged(nameof(HeaderBatteryOrStandbyToolTip));
        OnPropertyChanged(nameof(BatteryStatusDisplay));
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
