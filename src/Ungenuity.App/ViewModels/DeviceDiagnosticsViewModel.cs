using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Security;
using Ungenuity.App.Services;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ungenuity.App.ViewModels;

public sealed partial class DeviceDiagnosticsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultSidetoneDebounceDelay = TimeSpan.FromMilliseconds(100);

    private readonly IAudioPrerequisitesChecker _prerequisitesChecker;
    private readonly IDspConfigWriter _dspConfigWriter;
    private readonly IWindowsStartupService _startupService;
    private readonly IProfileApplierService _profileApplier;
    private readonly IDispatcherService _dispatcher;
    private readonly IFileDialogService? _fileDialogService;
    private readonly TimeSpan _sidetoneDebounceDelay;
    private readonly Lock _debounceGate = new();

    private IHeadsetDriver? _activeDriver;
    private CancellationTokenSource? _sidetoneDebounceCts;
    private bool _suppressHardwareWrites;
    private bool _suppressStartupWrites;
    private bool _disposed;

    public DeviceDiagnosticsViewModel(
        IAudioPrerequisitesChecker prerequisitesChecker,
        IDspConfigWriter dspConfigWriter,
        IWindowsStartupService startupService,
        IProfileApplierService profileApplier,
        IDispatcherService dispatcher,
        TimeSpan? sidetoneDebounceDelay = null,
        IFileDialogService? fileDialogService = null)
    {
        _prerequisitesChecker = prerequisitesChecker ?? throw new ArgumentNullException(nameof(prerequisitesChecker));
        _dspConfigWriter = dspConfigWriter ?? throw new ArgumentNullException(nameof(dspConfigWriter));
        _startupService = startupService ?? throw new ArgumentNullException(nameof(startupService));
        _profileApplier = profileApplier ?? throw new ArgumentNullException(nameof(profileApplier));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _fileDialogService = fileDialogService;
        _sidetoneDebounceDelay = sidetoneDebounceDelay ?? DefaultSidetoneDebounceDelay;

        DiagnosticWarnings = [];
        DeviceDisplayName = "No Headset";
        SidetoneUiPercent = 50;

        _suppressStartupWrites = true;
        try
        {
            LaunchOnWindowsStartup = _startupService.IsEnabled();
        }
        finally
        {
            _suppressStartupWrites = false;
        }
    }

    public Action<string, string, bool>? StatusReporter { get; set; }

    public Func<Task>? ReconnectRequested { get; set; }

    public ObservableCollection<string> DiagnosticWarnings { get; }

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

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
    public partial int AutoPowerOffMinutes { get; set; }

    [ObservableProperty]
    public partial bool LaunchOnWindowsStartup { get; set; }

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
    public bool ShowAddIncludesButton => !HasMasterConfigIncludes;

    public string ConnectionStatusLabel => IsConnected ? "Connected" : "Disconnected";

    public string SidetoneDbDisplay => SidetoneCurveMapper.FormatDbFromUiPercent(SidetoneUiPercent);

    public void UpdateDriverState(IHeadsetDriver? driver)
    {
        _activeDriver = driver;
        if (driver is null)
        {
            IsConnected = false;
            DeviceDisplayName = "No Headset";
            Capabilities = HeadsetCapabilities.None;
            return;
        }

        IsConnected = driver.IsConnected;
        DeviceDisplayName = driver.DisplayName;
        Capabilities = driver.Capabilities;
    }

    public void LoadFromProfile(UserProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        CancelPendingSidetoneDebounce();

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
                AutoPowerOffMinutes = Math.Max(0, profile.AutoPowerOffMinutes.Value);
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
    private void BrowseSoundVolumeView()
    {
        if (_fileDialogService is null)
        {
            return;
        }

        string? initialDir = IsSoundVolumeViewAvailable && !string.IsNullOrWhiteSpace(SoundVolumeViewPathDisplay)
            ? Path.GetDirectoryName(SoundVolumeViewPathDisplay)
            : null;

        string? selectedPath = _fileDialogService.PickExecutableFile("SoundVolumeView.exe", initialDir);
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

            RefreshDiagnostics();
            StatusReporter?.Invoke(
                "SoundVolumeView Configured",
                $"Installed SoundVolumeView.exe to '{targetPath}'.",
                false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusReporter?.Invoke(
                "SoundVolumeView Error",
                $"Unable to copy SoundVolumeView.exe: {ex.Message}",
                true);
        }
    }

    partial void OnIsConnectedChanged(bool value) =>
        OnPropertyChanged(nameof(ConnectionStatusLabel));

    partial void OnCapabilitiesChanged(HeadsetCapabilities value)
    {
        OnPropertyChanged(nameof(SupportsSidetoneToggle));
        OnPropertyChanged(nameof(SupportsSidetoneLevel));
        OnPropertyChanged(nameof(SupportsAnySidetone));
        OnPropertyChanged(nameof(SupportsBatteryStatus));
        OnPropertyChanged(nameof(SupportsAutoPowerOff));
        OnPropertyChanged(nameof(SupportsHardwareEq));
        OnPropertyChanged(nameof(SupportsVoicePrompts));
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

        if (_suppressHardwareWrites)
        {
            return;
        }

        ScheduleDebouncedSidetoneApply();
    }

    partial void OnAutoPowerOffMinutesChanged(int value)
    {
        if (_suppressHardwareWrites)
        {
            return;
        }

        _ = ApplyAutoPowerOffNowAsync(value);
    }

    partial void OnLaunchOnWindowsStartupChanged(bool value)
    {
        if (_suppressStartupWrites)
        {
            return;
        }

        try
        {
            _startupService.SetEnabled(value);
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
                cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _dispatcher.Invoke(() => StatusReporter?.Invoke(
                "Headset Hardware Error",
                result.ErrorMessage ?? "Failed to update headset sidetone settings.",
                true));
        }
    }

    private async Task ApplyAutoPowerOffNowAsync(int minutes)
    {
        HardwareApplyResult result = await _profileApplier
            .ApplyHardwareStateAsync(
                _activeDriver,
                sidetoneEnabled: null,
                sidetoneUiPercent: null,
                autoPowerOffMinutes: minutes)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _dispatcher.Invoke(() => StatusReporter?.Invoke(
                "Headset Hardware Error",
                result.ErrorMessage ?? "Failed to update auto power-off timer.",
                true));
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingSidetoneDebounce();
    }
}
