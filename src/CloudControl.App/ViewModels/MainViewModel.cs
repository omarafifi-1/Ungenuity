using System.Collections.ObjectModel;
using System.IO;
using CloudControl.App.Services;
using CloudControl.Audio.Windows.Profiles;
using CloudControl.Core.Interfaces;
using CloudControl.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CloudControl.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DriverConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ProfileApplyTimeout = TimeSpan.FromSeconds(12);

    private readonly IHeadsetDriver _activeDriver;
    private readonly IProfileStore _profileStore;
    private readonly IAudioEndpointService _audioEndpointService;
    private readonly IProfileApplierService _profileApplier;
    private readonly IDispatcherService _dispatcher;
    private readonly Func<IReadOnlyList<UserProfile>> _defaultProfilesFactory;

    private bool _suppressProfileSwitch;
    private bool _initialized;
    private bool _disposed;

    public MainViewModel(
        IHeadsetDriver activeDriver,
        IProfileStore profileStore,
        IAudioEndpointService audioEndpointService,
        IProfileApplierService profileApplier,
        IDispatcherService dispatcher,
        AudioEqViewModel audioEq,
        SpatialAudioViewModel spatialAudio,
        MicrophoneViewModel microphone,
        DeviceDiagnosticsViewModel deviceDiagnostics,
        Func<IReadOnlyList<UserProfile>>? defaultProfilesFactory = null)
    {
        _activeDriver = activeDriver ?? throw new ArgumentNullException(nameof(activeDriver));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _audioEndpointService = audioEndpointService ?? throw new ArgumentNullException(nameof(audioEndpointService));
        _profileApplier = profileApplier ?? throw new ArgumentNullException(nameof(profileApplier));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        AudioEq = audioEq ?? throw new ArgumentNullException(nameof(audioEq));
        SpatialAudio = spatialAudio ?? throw new ArgumentNullException(nameof(spatialAudio));
        Microphone = microphone ?? throw new ArgumentNullException(nameof(microphone));
        DeviceDiagnostics = deviceDiagnostics ?? throw new ArgumentNullException(nameof(deviceDiagnostics));
        _defaultProfilesFactory = defaultProfilesFactory ?? JsonProfileStore.CreateDefaultProfiles;

        Profiles = [];
        TrayProfileItems = [];
        EditableProfileName = string.Empty;
        TrayToolTip = "CloudControl";

        WireChildViewModels();
    }

    public AudioEqViewModel AudioEq { get; }
    public SpatialAudioViewModel SpatialAudio { get; }
    public MicrophoneViewModel Microphone { get; }
    public DeviceDiagnosticsViewModel DeviceDiagnostics { get; }

    public ObservableCollection<UserProfile> Profiles { get; }
    public ObservableCollection<ProfileMenuItemViewModel> TrayProfileItems { get; }

    public event EventHandler? RequestShowWindow;
    public event EventHandler? RequestExitApplication;

    [ObservableProperty]
    public partial UserProfile? SelectedProfile { get; set; }

    [ObservableProperty]
    public partial string EditableProfileName { get; set; }

    [ObservableProperty]
    public partial int SelectedTabIndex { get; set; }

    [ObservableProperty]
    public partial bool IsStatusBannerOpen { get; set; }

    [ObservableProperty]
    public partial string StatusBannerTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusBannerMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsStatusBannerError { get; set; }

    [ObservableProperty]
    public partial string TrayToolTip { get; set; }

    public bool CanDeleteSelectedProfile => Profiles.Count > 1 && SelectedProfile is not null;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        IReadOnlyList<UserProfile> loadedProfiles = await _profileStore.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        if (loadedProfiles.Count == 0)
        {
            IReadOnlyList<UserProfile> seeded = _defaultProfilesFactory();
            foreach (UserProfile preset in seeded)
            {
                await _profileStore.SaveAsync(preset, cancellationToken).ConfigureAwait(false);
            }

            loadedProfiles = await _profileStore.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        }

        string? activeProfileId = await _profileStore.GetActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        UserProfile? initialProfile = loadedProfiles.FirstOrDefault(
            p => string.Equals(p.Id, activeProfileId, StringComparison.OrdinalIgnoreCase))
            ?? loadedProfiles.FirstOrDefault();

        _activeDriver.ConnectionChanged += OnDriverConnectionChanged;
        _audioEndpointService.EndpointVolumeChanged += OnEndpointVolumeChanged;
        _audioEndpointService.EndpointsChanged += OnEndpointsChanged;

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(DriverConnectTimeout);
            await _activeDriver.ConnectAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Headset may be unplugged at launch; watcher remains armed or reconnects on endpoint change.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            StartupLogger.Log("Initial headset HID ConnectAsync timed out after 5 seconds.");
        }

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                Profiles.Clear();
                foreach (UserProfile profile in loadedProfiles)
                {
                    Profiles.Add(profile);
                }

                SelectedProfile = initialProfile;
                EditableProfileName = initialProfile?.Name ?? string.Empty;

                if (initialProfile is not null)
                {
                    LoadProfileIntoViewModels(initialProfile);
                }

                RebuildTrayProfileItems();
                UpdateDriverPresentation();
                DeviceDiagnostics.RefreshDiagnostics();
                DeleteProfileCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await RefreshEndpointsAsync(cancellationToken).ConfigureAwait(false);

        _initialized = true;

        if (initialProfile is not null)
        {
            await ApplyProfileAndSurfaceResultAsync(initialProfile, cancellationToken).ConfigureAwait(false);
        }
    }

    public void OnWindowVisibilityChanged(bool isVisible)
    {
        if (_disposed)
        {
            return;
        }

        Microphone.SetMeterActive(isVisible);
    }

    [RelayCommand]
    private async Task NewProfileAsync()
    {
        string baseName = "Custom";
        int suffix = 1;
        while (Profiles.Any(p => string.Equals(p.Name, $"{baseName} {suffix}", StringComparison.OrdinalIgnoreCase)))
        {
            suffix++;
        }

        string name = $"{baseName} {suffix}";
        string id = GenerateUniqueId(name);

        var created = new UserProfile(
            Id: id,
            Name: name,
            EqProfile: EqProfile.CreateFlat(name),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.Off,
            HeSuViWavPath: null,
            SidetoneEnabled: DeviceDiagnostics.SupportsSidetoneToggle ? false : null,
            SidetoneLevelPercent: DeviceDiagnostics.SupportsSidetoneLevel ? 50 : null);

        await _profileStore.SaveAsync(created).ConfigureAwait(false);
        await _profileStore.SetActiveProfileIdAsync(created.Id).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                Profiles.Add(created);
                SelectedProfile = created;
                EditableProfileName = created.Name;
                LoadProfileIntoViewModels(created);
                RebuildTrayProfileItems();
                DeleteProfileCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await ApplyProfileAndSurfaceResultAsync(created).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task DuplicateProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        UserProfile snapshot = CaptureCurrentProfileSnapshot(SelectedProfile);
        string copyName = $"{snapshot.Name} (Copy)";
        int suffix = 2;
        while (Profiles.Any(p => string.Equals(p.Name, copyName, StringComparison.OrdinalIgnoreCase)))
        {
            copyName = $"{snapshot.Name} (Copy {suffix++})";
        }

        UserProfile duplicated = snapshot with
        {
            Id = GenerateUniqueId(copyName),
            Name = copyName,
            EqProfile = snapshot.EqProfile with { Name = copyName },
        };

        await _profileStore.SaveAsync(duplicated).ConfigureAwait(false);
        await _profileStore.SetActiveProfileIdAsync(duplicated.Id).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                Profiles.Add(duplicated);
                SelectedProfile = duplicated;
                EditableProfileName = duplicated.Name;
                LoadProfileIntoViewModels(duplicated);
                RebuildTrayProfileItems();
                DeleteProfileCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await ApplyProfileAndSurfaceResultAsync(duplicated).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        UserProfile updated = CaptureCurrentProfileSnapshot(SelectedProfile);
        await _profileStore.SaveAsync(updated).ConfigureAwait(false);
        await _profileStore.SetActiveProfileIdAsync(updated.Id).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                int index = IndexOfProfile(updated.Id);
                if (index >= 0)
                {
                    Profiles[index] = updated;
                }
                else
                {
                    Profiles.Add(updated);
                }

                SelectedProfile = updated;
                EditableProfileName = updated.Name;
                RebuildTrayProfileItems();
                ShowStatusBanner("Profile Saved", $"Saved settings to '{updated.Name}'.", isError: false);
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedProfile))]
    private async Task DeleteProfileAsync()
    {
        if (SelectedProfile is null || Profiles.Count <= 1)
        {
            return;
        }

        UserProfile toDelete = SelectedProfile;
        await _profileStore.DeleteAsync(toDelete.Id).ConfigureAwait(false);

        UserProfile? fallback = null;
        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                int index = IndexOfProfile(toDelete.Id);
                if (index >= 0)
                {
                    Profiles.RemoveAt(index);
                }

                fallback = Profiles.FirstOrDefault();
                SelectedProfile = fallback;
                EditableProfileName = fallback?.Name ?? string.Empty;
                if (fallback is not null)
                {
                    LoadProfileIntoViewModels(fallback);
                }

                RebuildTrayProfileItems();
                DeleteProfileCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        if (fallback is not null)
        {
            await _profileStore.SetActiveProfileIdAsync(fallback.Id).ConfigureAwait(false);
            await ApplyProfileAndSurfaceResultAsync(fallback).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task ResetProfileAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        UserProfile? factoryPreset = _defaultProfilesFactory().FirstOrDefault(
            p => string.Equals(p.Id, SelectedProfile.Id, StringComparison.OrdinalIgnoreCase));

        UserProfile resetProfile = factoryPreset is not null
            ? factoryPreset
            : new UserProfile(
                Id: SelectedProfile.Id,
                Name: SelectedProfile.Name,
                EqProfile: EqProfile.CreateFlat(SelectedProfile.Name),
                MicDspSettings: MicDspSettings.Default,
                SpatialMode: SpatialMode.Off,
                HeSuViWavPath: null,
                SidetoneEnabled: DeviceDiagnostics.SupportsSidetoneToggle ? false : null,
                SidetoneLevelPercent: DeviceDiagnostics.SupportsSidetoneLevel ? 50 : null);

        await _profileStore.SaveAsync(resetProfile).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            _suppressProfileSwitch = true;
            try
            {
                int index = IndexOfProfile(resetProfile.Id);
                if (index >= 0)
                {
                    Profiles[index] = resetProfile;
                }

                SelectedProfile = resetProfile;
                EditableProfileName = resetProfile.Name;
                AudioEq.IsEqBypassed = false;
                LoadProfileIntoViewModels(resetProfile);
                RebuildTrayProfileItems();
                ShowStatusBanner("Profile Reset", $"Restored '{resetProfile.Name}' to defaults.", isError: false);
            }
            finally
            {
                _suppressProfileSwitch = false;
            }
        }).ConfigureAwait(false);

        await ApplyProfileAndSurfaceResultAsync(resetProfile).ConfigureAwait(false);
    }

    [RelayCommand]
    private void DismissStatusBanner()
    {
        IsStatusBannerOpen = false;
    }

    [RelayCommand]
    private void ShowWindow() => RequestShowWindow?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ExitApplication() => RequestExitApplication?.Invoke(this, EventArgs.Empty);

    public async Task SelectProfileByIdAsync(string profileId)
    {
        UserProfile? match = Profiles.FirstOrDefault(
            p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (match is null || ReferenceEquals(match, SelectedProfile))
        {
            return;
        }

        await _dispatcher.InvokeAsync(() => SelectedProfile = match).ConfigureAwait(false);
    }

    partial void OnSelectedProfileChanged(UserProfile? value)
    {
        DeleteProfileCommand.NotifyCanExecuteChanged();
        if (_suppressProfileSwitch || value is null)
        {
            return;
        }

        EditableProfileName = value.Name;
        LoadProfileIntoViewModels(value);
        RebuildTrayProfileItems();
        _ = SwitchToProfileAsync(value);
    }

    private async Task SwitchToProfileAsync(UserProfile profile)
    {
        await _profileStore.SetActiveProfileIdAsync(profile.Id).ConfigureAwait(false);
        await ApplyProfileAndSurfaceResultAsync(profile).ConfigureAwait(false);
    }

    private async Task ApplyProfileAndSurfaceResultAsync(
        UserProfile profile,
        CancellationToken cancellationToken = default)
    {
        using var applyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        applyCts.CancelAfter(ProfileApplyTimeout);

        ProfileApplyResult result;
        try
        {
            result = await _profileApplier
                .ApplyProfileAsync(profile, _activeDriver, AudioEq.IsEqBypassed, applyCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            StartupLogger.LogException("ApplyProfileTimeout", ex);
            await _dispatcher.InvokeAsync(() => ShowStatusBanner(
                "Profile Apply Timed Out",
                "Applying audio or hardware settings took too long and was canceled.",
                isError: true)).ConfigureAwait(false);
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            SpatialAudio.UpdateFromSwitchResult(result.SpatialResult);

            if (!result.DspSucceeded)
            {
                ShowStatusBanner(
                    "Equalizer APO Write Failed",
                    result.DspError ?? "Unable to write Equalizer APO configuration files.",
                    isError: true);
            }
            else if (!result.HardwareSucceeded)
            {
                ShowStatusBanner(
                    "Headset Hardware Warning",
                    result.HardwareError ?? "Failed to apply hardware settings to the connected headset.",
                    isError: true);
            }
        }).ConfigureAwait(false);
    }

    private async Task ApplyCurrentProfileSnapshotOnReconnectAsync()
    {
        UserProfile? snapshot = null;
        await _dispatcher.InvokeAsync(() =>
        {
            if (SelectedProfile is not null)
            {
                snapshot = CaptureCurrentProfileSnapshot(SelectedProfile);
            }
        }).ConfigureAwait(false);

        if (snapshot is not null)
        {
            await ApplyProfileAndSurfaceResultAsync(snapshot).ConfigureAwait(false);
        }
    }

    private UserProfile CaptureCurrentProfileSnapshot(UserProfile baseline)
    {
        string targetName = string.IsNullOrWhiteSpace(EditableProfileName)
            ? baseline.Name
            : EditableProfileName.Trim();

        return baseline with
        {
            Name = targetName,
            EqProfile = AudioEq.ToEqProfile(targetName),
            MicDspSettings = Microphone.ToMicDspSettings(),
            SpatialMode = SpatialAudio.SelectedMode,
            HeSuViWavPath = string.IsNullOrWhiteSpace(SpatialAudio.HeSuViWavPath)
                ? null
                : SpatialAudio.HeSuViWavPath.Trim(),
            SidetoneEnabled = DeviceDiagnostics.SupportsSidetoneToggle
                ? DeviceDiagnostics.SidetoneEnabled
                : baseline.SidetoneEnabled,
            SidetoneLevelPercent = DeviceDiagnostics.SupportsSidetoneLevel
                ? DeviceDiagnostics.SidetoneUiPercent
                : baseline.SidetoneLevelPercent,
            AutoPowerOffMinutes = DeviceDiagnostics.SupportsAutoPowerOff
                ? DeviceDiagnostics.AutoPowerOffMinutes
                : baseline.AutoPowerOffMinutes,
        };
    }

    private void LoadProfileIntoViewModels(UserProfile profile)
    {
        AudioEq.LoadFromProfile(profile.EqProfile);
        SpatialAudio.LoadFromProfile(profile.SpatialMode, profile.HeSuViWavPath);
        Microphone.LoadFromProfile(profile.MicDspSettings);
        DeviceDiagnostics.LoadFromProfile(profile);
    }

    private void WireChildViewModels()
    {
        AudioEq.SpatialContextProvider = () => (SpatialAudio.SelectedMode, SpatialAudio.HeSuViWavPath);
        AudioEq.StatusReporter = ShowStatusBanner;
        Microphone.StatusReporter = ShowStatusBanner;
        DeviceDiagnostics.StatusReporter = ShowStatusBanner;

        DeviceDiagnostics.ReconnectRequested = ReconnectHeadsetAsync;

        SpatialAudio.SpatialSettingsChanged = async (mode, wavPath) =>
        {
            SpatialSwitchResult spatialResult = await _profileApplier
                .ApplySpatialModeAsync(mode)
                .ConfigureAwait(false);

            DspApplyResult dspResult = await _profileApplier
                .ApplyPlaybackDspAsync(
                    AudioEq.ToEqProfile(SelectedProfile?.Name ?? "Active"),
                    mode,
                    wavPath,
                    AudioEq.IsEqBypassed)
                .ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                SpatialAudio.UpdateFromSwitchResult(spatialResult);
                if (!dspResult.Succeeded)
                {
                    ShowStatusBanner(
                        "Equalizer APO Write Failed",
                        dspResult.ErrorMessage ?? "Unable to update playback convolution config.",
                        isError: true);
                }
            }).ConfigureAwait(false);
        };
    }

    private async Task ReconnectHeadsetAsync()
    {
        try
        {
            bool wasConnected = _activeDriver.IsConnected;
            using var connectCts = new CancellationTokenSource(DriverConnectTimeout);
            await _activeDriver.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            await RefreshEndpointsAsync().ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() => UpdateDriverPresentation()).ConfigureAwait(false);

            // If driver was already connected (ConnectAsync was a no-op), still re-apply active profile.
            if (wasConnected && _activeDriver.IsConnected)
            {
                await ApplyCurrentProfileSnapshotOnReconnectAsync().ConfigureAwait(false);
            }
        }
        catch (IOException ex)
        {
            _dispatcher.Invoke(() =>
            {
                UpdateDriverPresentation();
                ShowStatusBanner("Headset Not Found", ex.Message, isError: true);
            });
        }
        catch (OperationCanceledException)
        {
            _dispatcher.Invoke(() =>
            {
                UpdateDriverPresentation();
                ShowStatusBanner("Headset Connect Timed Out", "Headset HID connection timed out.", isError: true);
            });
        }
    }

    private async Task RefreshEndpointsAsync(CancellationToken cancellationToken = default)
    {
        await AudioEq.RefreshPlaybackEndpointAsync(cancellationToken).ConfigureAwait(false);
        await Microphone.RefreshCaptureEndpointAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnDriverConnectionChanged(object? sender, bool connected)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() => UpdateDriverPresentation());

        if (_initialized && connected)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await RefreshEndpointsAsync().ConfigureAwait(false);
                    await ApplyCurrentProfileSnapshotOnReconnectAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    StartupLogger.LogException("DriverReconnectApply", ex);
                }
            });
        }
    }

    private void OnEndpointVolumeChanged(object? sender, AudioVolumeChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        AudioEq.HandleVolumeChanged(e);
        Microphone.HandleVolumeChanged(e);
    }

    private void OnEndpointsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshEndpointsAsync().ConfigureAwait(false);

                if (!_activeDriver.IsConnected)
                {
                    try
                    {
                        using var connectCts = new CancellationTokenSource(DriverConnectTimeout);
                        await _activeDriver.ConnectAsync(connectCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException)
                    {
                        // Ignore when unrelated endpoints change while headset remains unplugged or busy.
                    }
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogException("EndpointsChangedRefresh", ex);
            }
        });
    }

    private void UpdateDriverPresentation()
    {
        DeviceDiagnostics.UpdateDriverState(_activeDriver);
        string status = _activeDriver.IsConnected ? "Connected" : "Disconnected";
        TrayToolTip = $"CloudControl — {_activeDriver.DisplayName} ({status})";
    }

    private void RebuildTrayProfileItems()
    {
        TrayProfileItems.Clear();
        string? activeId = SelectedProfile?.Id;
        foreach (UserProfile profile in Profiles)
        {
            string capturedId = profile.Id;
            bool isActive = activeId is not null &&
                string.Equals(capturedId, activeId, StringComparison.OrdinalIgnoreCase);

            TrayProfileItems.Add(new ProfileMenuItemViewModel(
                capturedId,
                profile.Name,
                isActive,
                new AsyncRelayCommand(() => SelectProfileByIdAsync(capturedId))));
        }
    }

    private void ShowStatusBanner(string title, string message, bool isError)
    {
        StatusBannerTitle = title;
        StatusBannerMessage = message;
        IsStatusBannerError = isError;
        IsStatusBannerOpen = true;
    }

    private int IndexOfProfile(string profileId)
    {
        for (int i = 0; i < Profiles.Count; i++)
        {
            if (string.Equals(Profiles[i].Id, profileId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private string GenerateUniqueId(string name)
    {
        string slug = new string(
            name.ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-')
                .ToArray())
            .Trim('-');

        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = "profile";
        }

        string candidate = slug;
        int counter = 2;
        while (Profiles.Any(p => string.Equals(p.Id, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{slug}-{counter++}";
        }

        return candidate;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _activeDriver.ConnectionChanged -= OnDriverConnectionChanged;
        _audioEndpointService.EndpointVolumeChanged -= OnEndpointVolumeChanged;
        _audioEndpointService.EndpointsChanged -= OnEndpointsChanged;

        AudioEq.Dispose();
        Microphone.Dispose();
        DeviceDiagnostics.Dispose();
    }
}
