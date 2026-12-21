using Ungenuity.App.Services;
using Ungenuity.Audio.Windows.Dsp;
using Ungenuity.Audio.Windows.Profiles;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task CapabilityGating_ShowsSidetoneAndHidesWirelessFeaturesForWiredCapabilities()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel);

        await harness.MainViewModel.InitializeAsync();

        DeviceDiagnosticsViewModel diag = harness.MainViewModel.DeviceDiagnostics;
        Assert.True(diag.SupportsSidetoneToggle);
        Assert.True(diag.SupportsSidetoneLevel);
        Assert.True(diag.SupportsAnySidetone);
        Assert.False(diag.SupportsBatteryStatus);
        Assert.False(diag.SupportsAutoPowerOff);
        Assert.False(diag.SupportsHardwareEq);
        Assert.False(diag.SupportsVoicePrompts);
    }

    [Fact]
    public async Task CapabilityGating_ShowsWirelessPanelsWhenDriverAdvertisesThoseFlags()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.BatteryStatus |
            HeadsetCapabilities.AutoPowerOff |
            HeadsetCapabilities.HardwareEq);

        await harness.MainViewModel.InitializeAsync();

        DeviceDiagnosticsViewModel diag = harness.MainViewModel.DeviceDiagnostics;
        Assert.False(diag.SupportsSidetoneToggle);
        Assert.False(diag.SupportsSidetoneLevel);
        Assert.False(diag.SupportsAnySidetone);
        Assert.True(diag.SupportsBatteryStatus);
        Assert.True(diag.SupportsAutoPowerOff);
        Assert.True(diag.SupportsHardwareEq);
    }

    [Fact]
    public async Task ProfileSwitchingAndCrud_OrchestratesStoreDspSpatialAndHardware()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel);

        await harness.MainViewModel.InitializeAsync();

        Assert.Equal(4, harness.MainViewModel.Profiles.Count);
        Assert.Equal(4, harness.MainViewModel.TrayProfileItems.Count);
        Assert.Equal("flat", harness.MainViewModel.SelectedProfile?.Id);
        Assert.Single(harness.DspWriter.AppliedProfiles);

        // Switch to Competitive FPS via tray/profile selector.
        await harness.MainViewModel.SelectProfileByIdAsync("competitive-fps");
        await WaitUntilAsync(() => harness.DspWriter.AppliedProfiles.Count >= 2);

        Assert.Equal("competitive-fps", harness.MainViewModel.SelectedProfile?.Id);
        Assert.Equal("competitive-fps", await harness.ProfileStore.GetActiveProfileIdAsync());
        Assert.Equal(SpatialMode.DtsHeadphoneX, harness.MainViewModel.SpatialAudio.SelectedMode);
        Assert.True(harness.MainViewModel.Microphone.RnNoiseEnabled);
        Assert.True(harness.MainViewModel.DeviceDiagnostics.SidetoneEnabled);
        Assert.Equal(60, harness.MainViewModel.DeviceDiagnostics.SidetoneUiPercent);
        Assert.Equal(SidetoneCurveMapper.UiPercentToDriverPercent(60), harness.Driver.SidetoneLevelWrites.Last());

        // New, Save, Delete round-trip
        await harness.MainViewModel.NewProfileCommand.ExecuteAsync(null);
        Assert.Equal(5, harness.MainViewModel.Profiles.Count);
        Assert.True(harness.MainViewModel.CanDeleteSelectedProfile);

        harness.MainViewModel.EditableProfileName = "Tournament Mix";
        await harness.MainViewModel.SaveProfileCommand.ExecuteAsync(null);
        Assert.Equal("Tournament Mix", harness.MainViewModel.SelectedProfile?.Name);

        await harness.MainViewModel.DeleteProfileCommand.ExecuteAsync(null);
        Assert.Equal(4, harness.MainViewModel.Profiles.Count);
    }

    [Fact]
    public async Task DebouncedEqApply_CoalescesSliderDragsAndSurfacesPermissionErrorNonFatally()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            eqDebounceDelay: TimeSpan.FromMilliseconds(35));

        await harness.MainViewModel.InitializeAsync();
        harness.DspWriter.AppliedPlaybackCalls.Clear();

        // Rapidly drag multiple bands; debounce should coalesce into a single ApplyPlaybackAsync write.
        harness.MainViewModel.AudioEq.Bands[0].GainDb = 2.0;
        harness.MainViewModel.AudioEq.Bands[1].GainDb = 3.0;
        harness.MainViewModel.AudioEq.Bands[2].GainDb = 4.5;

        await WaitUntilAsync(() => harness.DspWriter.AppliedPlaybackCalls.Count >= 1);
        await Task.Delay(60);

        Assert.Single(harness.DspWriter.AppliedPlaybackCalls);
        Assert.Equal(-4.5, harness.MainViewModel.AudioEq.EffectivePreampDb);

        // UnauthorizedAccessException surfaces on non-fatal status banner without throwing.
        harness.DspWriter.ThrowOnWrite = new UnauthorizedAccessException("Program Files write blocked");
        harness.MainViewModel.AudioEq.Bands[3].GainDb = -2.0;

        await WaitUntilAsync(() => harness.MainViewModel.IsStatusBannerOpen);
        Assert.True(harness.MainViewModel.IsStatusBannerError);
        Assert.Contains("Program Files write blocked", harness.MainViewModel.StatusBannerMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedSpatialSwitch_SurfacesInlineWarningInSpatialAudioViewModel()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel);
        harness.SpatialService.NextResult = new SpatialSwitchResult(
            Succeeded: false,
            RequestedMode: SpatialMode.WindowsSonic,
            ErrorMessage: "SoundVolumeView.exe was not found.");

        await harness.MainViewModel.InitializeAsync();
        await harness.MainViewModel.SpatialAudio.SelectModeCommand.ExecuteAsync(SpatialMode.WindowsSonic);

        Assert.True(harness.MainViewModel.SpatialAudio.HasStatusMessage);
        Assert.True(harness.MainViewModel.SpatialAudio.IsStatusError);
        Assert.Contains("SoundVolumeView.exe", harness.MainViewModel.SpatialAudio.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsbReconnect_AutomaticallyReappliesActiveUserProfile()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel);

        await harness.MainViewModel.InitializeAsync();
        await harness.MainViewModel.SelectProfileByIdAsync("voice-calls");
        await WaitUntilAsync(() => harness.DspWriter.AppliedProfiles.Count >= 2);

        int profilesBeforeReconnect = harness.DspWriter.AppliedProfiles.Count;
        int sidetoneWritesBefore = harness.Driver.SidetoneLevelWrites.Count;

        // Simulate USB disconnect then reconnect.
        harness.Driver.SimulateConnectionChanged(false);
        harness.Driver.SimulateConnectionChanged(true);

        await WaitUntilAsync(() =>
            harness.DspWriter.AppliedProfiles.Count > profilesBeforeReconnect &&
            harness.Driver.SidetoneLevelWrites.Count > sidetoneWritesBefore);

        Assert.Equal("voice-calls", harness.DspWriter.AppliedProfiles.Last().Id);
        Assert.True(harness.Driver.SidetoneEnabledWrites.Last());
        Assert.Equal(SidetoneCurveMapper.UiPercentToDriverPercent(65), harness.Driver.SidetoneLevelWrites.Last());
    }

    [Fact]
    public async Task PeakMeterTimer_RunsOnlyWhileWindowIsVisible()
    {
        using var harness = new TestHarness(HeadsetCapabilities.SidetoneToggle);
        harness.EndpointService.MicPeakValue = 0.64f;

        await harness.MainViewModel.InitializeAsync();

        Assert.False(harness.PeakTimer.IsRunning);

        harness.MainViewModel.OnWindowVisibilityChanged(true);
        Assert.True(harness.PeakTimer.IsRunning);

        harness.PeakTimer.RaiseTick();
        await WaitUntilAsync(() => Math.Abs(harness.MainViewModel.Microphone.MicPeakLevel - 64.0) < 0.01);

        harness.MainViewModel.OnWindowVisibilityChanged(false);
        Assert.False(harness.PeakTimer.IsRunning);
        Assert.Equal(0.0, harness.MainViewModel.Microphone.MicPeakLevel);
    }

    [Fact]
    public async Task PeakMeterTimer_HandlesComOrInvalidCastExceptionGracefully()
    {
        using var harness = new TestHarness(HeadsetCapabilities.SidetoneToggle);
        harness.EndpointService.MicPeakValue = 0.5f;

        await harness.MainViewModel.InitializeAsync();
        harness.MainViewModel.OnWindowVisibilityChanged(true);
        harness.PeakTimer.RaiseTick();
        await WaitUntilAsync(() => Math.Abs(harness.MainViewModel.Microphone.MicPeakLevel - 50.0) < 0.01);

        harness.EndpointService.ThrowOnPeakRead = new InvalidCastException("0x80004002 E_NOINTERFACE");
        harness.PeakTimer.RaiseTick();
        await WaitUntilAsync(() => Math.Abs(harness.MainViewModel.Microphone.MicPeakLevel - 0.0) < 0.01);
        Assert.True(harness.PeakTimer.IsRunning);
    }

    [Fact]
    public void TrayIconFactory_CreatesValidNonEmpty32x32Icon()
    {
        using System.Drawing.Icon icon = TrayIconFactory.CreateTrayIcon();
        Assert.Equal(32, icon.Width);
        Assert.Equal(32, icon.Height);

        System.Windows.Media.ImageSource windowIcon = TrayIconFactory.CreateWindowIcon();
        Assert.True(windowIcon.IsFrozen);
        Assert.Equal(32.0, windowIcon.Width, 0.5);
        Assert.Equal(32.0, windowIcon.Height, 0.5);

        var frame = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapFrame>(windowIcon);
        Assert.NotNull(frame.Decoder);
        Assert.Equal(5, frame.Decoder.Frames.Count);
    }

    [Fact]
    public async Task SetSidetonePresetCommand_UpdatesPercentDbAndHardwareLevel()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel);

        await harness.MainViewModel.InitializeAsync();
        harness.Driver.SidetoneLevelWrites.Clear();

        foreach (int expectedPercent in new[] { 25, 50, 75, 100 })
        {
            harness.MainViewModel.DeviceDiagnostics.SetSidetonePresetCommand.Execute(expectedPercent.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(expectedPercent, harness.MainViewModel.DeviceDiagnostics.SidetoneUiPercent);
            Assert.Equal(
                SidetoneCurveMapper.FormatDbFromUiPercent(expectedPercent),
                harness.MainViewModel.DeviceDiagnostics.SidetoneDbDisplay);

            await WaitUntilAsync(() =>
                harness.Driver.SidetoneLevelWrites.Count > 0 &&
                harness.Driver.SidetoneLevelWrites.Last() == SidetoneCurveMapper.UiPercentToDriverPercent(expectedPercent));
        }
    }

    [Fact]
    public async Task ToggleRenameProfileCommand_TogglesEditModeAndResetsOnSave()
    {
        using var harness = new TestHarness(HeadsetCapabilities.SidetoneToggle);

        await harness.MainViewModel.InitializeAsync();
        Assert.False(harness.MainViewModel.IsRenamingProfile);

        harness.MainViewModel.ToggleRenameProfileCommand.Execute(null);
        Assert.True(harness.MainViewModel.IsRenamingProfile);
        Assert.Equal(harness.MainViewModel.SelectedProfile?.Name, harness.MainViewModel.EditableProfileName);

        harness.MainViewModel.EditableProfileName = "Temporary Edit";
        Assert.True(harness.MainViewModel.HasUnsavedChanges);
        harness.MainViewModel.CancelRenameProfileCommand.Execute(null);
        Assert.False(harness.MainViewModel.IsRenamingProfile);
        Assert.False(harness.MainViewModel.HasUnsavedChanges);
        Assert.Equal(harness.MainViewModel.SelectedProfile?.Name, harness.MainViewModel.EditableProfileName);

        harness.MainViewModel.ToggleRenameProfileCommand.Execute(null);
        harness.MainViewModel.EditableProfileName = "Studio Reference";
        await harness.MainViewModel.SaveProfileCommand.ExecuteAsync(null);

        Assert.False(harness.MainViewModel.IsRenamingProfile);
        Assert.Equal("Studio Reference", harness.MainViewModel.SelectedProfile?.Name);
    }

    [Fact]
    public async Task HasUnsavedChanges_TracksProfileEditsAndClearsOnSaveAndReset()
    {
        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel);

        await harness.MainViewModel.InitializeAsync();
        Assert.False(harness.MainViewModel.HasUnsavedChanges);

        harness.MainViewModel.AudioEq.Bands[0].GainDb = 3.5;
        Assert.True(harness.MainViewModel.HasUnsavedChanges);

        await harness.MainViewModel.SaveProfileCommand.ExecuteAsync(null);
        Assert.False(harness.MainViewModel.HasUnsavedChanges);

        harness.MainViewModel.Microphone.RnNoiseEnabled = true;
        harness.MainViewModel.DeviceDiagnostics.SidetoneUiPercent = 80;
        Assert.True(harness.MainViewModel.HasUnsavedChanges);

        await harness.MainViewModel.ResetProfileCommand.ExecuteAsync(null);
        Assert.False(harness.MainViewModel.HasUnsavedChanges);
    }

    [Fact]
    public void EqBandViewModel_ShortFrequencyLabel_FormatsAllTenBandsInvariantly()
    {
        System.Globalization.CultureInfo originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

            string[] expected = ["32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"];
            string[] actual = EqProfile.DefaultBandFrequenciesHz
                .Select(f => new EqBandViewModel(f).ShortFrequencyLabel)
                .ToArray();

            Assert.Equal(expected, actual);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void StartupLogger_WritesExceptionDetailsToTargetFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "UngenuityTests", $"StartupLog_{Guid.NewGuid():N}");
        string logPath = Path.Combine(tempDir, "startup.log");

        try
        {
            var ex = new InvalidOperationException("Simulated startup failure");
            StartupLogger.LogException("TestStartupContext", ex, logPath);

            Assert.True(File.Exists(logPath));
            string content = File.ReadAllText(logPath);
            Assert.Contains("TestStartupContext", content, StringComparison.Ordinal);
            Assert.Contains("Simulated startup failure", content, StringComparison.Ordinal);
            Assert.Contains(nameof(InvalidOperationException), content, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SingleInstanceGuard_WhenPrimaryAcknowledges_SecondaryReceivesTrueAck()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutexName = $@"Local\Ungenuity.TestMutex.{suffix}";
        string activateName = $@"Local\Ungenuity.TestActivate.{suffix}";
        string ackName = $@"Local\Ungenuity.TestAck.{suffix}";

        using var primary = new SingleInstanceGuard(mutexName, activateName, ackName);
        Assert.True(primary.IsPrimaryInstance);

        bool callbackInvoked = false;
        primary.StartListening(() =>
        {
            callbackInvoked = true;
            return true;
        });

        bool secondaryIsPrimary = true;
        bool acknowledged = false;
        Exception? threadError = null;

        var secondaryThread = new Thread(() =>
        {
            try
            {
                using var secondary = new SingleInstanceGuard(mutexName, activateName, ackName);
                secondaryIsPrimary = secondary.IsPrimaryInstance;
                acknowledged = secondary.TrySignalPrimaryAndWaitForAck(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });

        secondaryThread.Start();
        Assert.True(secondaryThread.Join(TimeSpan.FromSeconds(5)));
        Assert.Null(threadError);
        Assert.False(secondaryIsPrimary);
        Assert.True(acknowledged);
        Assert.True(callbackInvoked);
    }

    [Fact]
    public void SingleInstanceGuard_WhenPrimaryDoesNotAcknowledge_SecondaryTimesOutAndCanFallback()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutexName = $@"Local\Ungenuity.TestMutex.{suffix}";
        string activateName = $@"Local\Ungenuity.TestActivate.{suffix}";
        string ackName = $@"Local\Ungenuity.TestAck.{suffix}";

        // Simulate a hung/zombie primary holding the mutex without starting/acknowledging listener.
        using var zombiePrimary = new SingleInstanceGuard(mutexName, activateName, ackName);
        Assert.True(zombiePrimary.IsPrimaryInstance);

        bool secondaryIsPrimary = true;
        bool acknowledged = true;
        Exception? threadError = null;

        var secondaryThread = new Thread(() =>
        {
            try
            {
                using var secondary = new SingleInstanceGuard(mutexName, activateName, ackName);
                secondaryIsPrimary = secondary.IsPrimaryInstance;
                acknowledged = secondary.TrySignalPrimaryAndWaitForAck(TimeSpan.FromMilliseconds(100));
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });

        secondaryThread.Start();
        Assert.True(secondaryThread.Join(TimeSpan.FromSeconds(5)));
        Assert.Null(threadError);
        Assert.False(secondaryIsPrimary);
        Assert.False(acknowledged);
    }

    [Fact]
    public async Task BrandingAndAppIdentity_UseUngenuityPathsAndKernelNames()
    {
        string expectedLogSuffix = Path.Combine("Ungenuity", "startup.log");
        Assert.EndsWith(expectedLogSuffix, StartupLogger.DefaultLogPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(@"Local\Ungenuity.SingleInstance.Mutex", SingleInstanceGuard.MutexName);
        Assert.Equal(@"Local\Ungenuity.SingleInstance.ActivateEvent", SingleInstanceGuard.ActivateEventName);
        Assert.Equal(@"Local\Ungenuity.SingleInstance.AckEvent", SingleInstanceGuard.AckEventName);

        using var harness = new TestHarness(HeadsetCapabilities.SidetoneToggle);
        Assert.StartsWith("Ungenuity", harness.MainViewModel.TrayToolTip, StringComparison.Ordinal);

        await harness.MainViewModel.InitializeAsync();
        Assert.StartsWith("Ungenuity", harness.MainViewModel.TrayToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WirelessLifecycle_StandbyToConnected_RefreshesTelemetryAndReappliesActiveProfile()
    {
        var wirelessTarget = new HeadsetAudioTarget(
            EndpointNameToken: "HyperX Cloud III Wireless",
            PlaybackApoDeviceScope: "Headphones HyperX Cloud III Wireless",
            CaptureApoDeviceScope: "Microphone HyperX Cloud III Wireless",
            SpatialDeviceId: @"HyperX Cloud III Wireless\Device\Headphones\Render");

        var wirelessDriver = new FakeWirelessDriver(wirelessTarget)
        {
            BatteryPercent = 82,
            Charging = true,
            InitialHardwareMicMuted = true,
            HardwareAutoPowerOffMinutes = 20,
            HardwareVoicePromptsEnabled = true,
            HardwareEqEnabled = false,
            InitialStateOnConnect = HeadsetConnectionState.Standby,
        };

        using var harness = new TestHarness(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            customDriver: wirelessDriver,
            driverDiscovery: new StubDiscovery(wirelessDriver));

        await harness.MainViewModel.InitializeAsync();

        // Audio target was pushed to endpoint service, DSP writer, and spatial service.
        Assert.Equal(wirelessTarget, harness.EndpointService.LastAudioTarget);
        Assert.Equal(wirelessTarget, harness.DspWriter.LastAudioTarget);
        Assert.Equal(wirelessTarget, harness.SpatialService.LastAudioTarget);

        // In Standby: no hardware writes should happen, and UI shows Standby cleanly.
        DeviceDiagnosticsViewModel diag = harness.MainViewModel.DeviceDiagnostics;
        Assert.Equal(HeadsetConnectionState.Standby, diag.ConnectionState);
        Assert.False(diag.IsConnected);
        Assert.True(diag.IsStandby);
        Assert.True(diag.ShowStandbyNotice);
        Assert.False(diag.ShowDisconnectedNotice);
        Assert.True(diag.ShowHeaderBatteryOrStandbyPill);
        Assert.Equal("Standby", diag.HeaderBatteryOrStandbyLabel);
        Assert.Contains("(Standby)", harness.MainViewModel.TrayToolTip, StringComparison.Ordinal);
        Assert.Empty(wirelessDriver.SidetoneEnabledWrites);
        Assert.Empty(wirelessDriver.SidetoneLevelWrites);

        // EndpointsChanged while in Standby must NOT trigger redundant ConnectAsync calls.
        int connectCallsInStandby = wirelessDriver.ConnectCalls;
        harness.EndpointService.RaiseEndpointsChanged();
        await Task.Delay(40);
        Assert.Equal(connectCallsInStandby, wirelessDriver.ConnectCalls);

        int profilesBeforeWake = harness.DspWriter.AppliedProfiles.Count;

        // Wake headset: Standby -> Connected.
        wirelessDriver.SimulateStateTransition(HeadsetConnectionState.Connected);

        await WaitUntilAsync(() =>
            harness.DspWriter.AppliedProfiles.Count > profilesBeforeWake &&
            wirelessDriver.SidetoneEnabledWrites.Count > 0 &&
            diag.HasBatteryReading);

        Assert.Equal(HeadsetConnectionState.Connected, diag.ConnectionState);
        Assert.True(diag.IsConnected);
        Assert.False(diag.IsStandby);
        Assert.Equal(82, diag.BatteryPercent);
        Assert.True(diag.IsCharging);
        Assert.Equal("82%", diag.HeaderBatteryOrStandbyLabel);
        Assert.Equal("82% · Charging", diag.BatteryStatusDisplay);
        Assert.Contains("(82%, Charging)", harness.MainViewModel.TrayToolTip, StringComparison.Ordinal);
        Assert.True(harness.MainViewModel.Microphone.IsHardwareMicMuted);

        // Profile-null wireless settings were populated from hardware readback WITHOUT dirtying HasUnsavedChanges.
        Assert.Equal(20, diag.AutoPowerOffMinutes);
        Assert.True(diag.VoicePromptsEnabled);
        Assert.False(diag.HardwareEqEnabled);
        Assert.False(harness.MainViewModel.HasUnsavedChanges);

        // Async battery & hardware mic mute events update UI reactively.
        wirelessDriver.SimulateBatteryStatus(new BatteryStatus(64, IsCharging: false));
        wirelessDriver.SimulateHardwareMicMute(false);
        await WaitUntilAsync(() =>
            diag.BatteryPercent == 64 &&
            !diag.IsCharging &&
            !harness.MainViewModel.Microphone.IsHardwareMicMuted);

        Assert.Equal("64%", diag.HeaderBatteryOrStandbyLabel);
        Assert.Contains("(64%)", harness.MainViewModel.TrayToolTip, StringComparison.Ordinal);

        // Default profile (HardwareEqEnabled == null) must NOT overwrite onboard EQ.
        Assert.Empty(wirelessDriver.HardwareEqEnabledWrites);
        Assert.Empty(wirelessDriver.HardwareEqProfileWrites);

        // Enabling HardwareEq flattens software playback EQ while syncing slider edits to hardware.
        harness.DspWriter.AppliedPlaybackCalls.Clear();
        harness.MainViewModel.AudioEq.Bands[0].GainDb = 4.0;
        await WaitUntilAsync(() => harness.DspWriter.AppliedPlaybackCalls.Count >= 1);
        Assert.Equal(4.0, harness.DspWriter.AppliedPlaybackCalls.Last().Eq.Bands[0].GainDb);

        harness.DspWriter.AppliedPlaybackCalls.Clear();
        diag.HardwareEqEnabled = true;
        await WaitUntilAsync(() =>
            wirelessDriver.HardwareEqEnabledWrites.Count == 1 &&
            wirelessDriver.HardwareEqProfileWrites.Count == 1 &&
            harness.DspWriter.AppliedPlaybackCalls.Count >= 1);
        Assert.All(harness.DspWriter.AppliedPlaybackCalls.Last().Eq.Bands, b => Assert.Equal(0.0, b.GainDb));
        Assert.Equal(4.0, wirelessDriver.HardwareEqProfileWrites.Last().Bands[0].GainDb);

        // Dragging EQ slider while HardwareEq is enabled updates hardware EQ and keeps software playback EQ flat.
        harness.DspWriter.AppliedPlaybackCalls.Clear();
        harness.MainViewModel.AudioEq.Bands[1].GainDb = -3.0;
        await WaitUntilAsync(() =>
            wirelessDriver.HardwareEqProfileWrites.Count >= 2 &&
            harness.DspWriter.AppliedPlaybackCalls.Count >= 1);
        Assert.All(harness.DspWriter.AppliedPlaybackCalls.Last().Eq.Bands, b => Assert.Equal(0.0, b.GainDb));
        Assert.Equal(-3.0, wirelessDriver.HardwareEqProfileWrites.Last().Bands[1].GainDb);
    }

    [Fact]
    public async Task EndpointsChanged_WithNewUsbPortGuid_UpdatesResolvedEndpointsAndRewritesApoConfigs()
    {
        var initialPlayback = new AudioEndpointInfo(
            "{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}",
            "Speakers (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");
        var initialCapture = new AudioEndpointInfo(
            "{0.0.1.00000000}.{22222222-2222-2222-2222-222222222222}",
            "Microphone (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");

        using var harness = new TestHarness(HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel);
        harness.EndpointService.PlaybackEndpoint = initialPlayback;
        harness.EndpointService.CaptureEndpoint = initialCapture;

        await harness.MainViewModel.InitializeAsync();
        Assert.Equal(initialPlayback, harness.DspWriter.LastResolvedPlayback);
        Assert.Equal(initialCapture, harness.DspWriter.LastResolvedCapture);
        Assert.Equal(initialPlayback, harness.SpatialService.LastResolvedPlayback);

        int playbackWritesBefore = harness.DspWriter.AppliedPlaybackCalls.Count;
        int micWritesBefore = harness.DspWriter.AppliedMicCalls.Count;

        // Simulate dongle moved to a different USB port -> Windows assigns new Endpoint GUIDs.
        var port2Playback = new AudioEndpointInfo(
            "{0.0.0.00000000}.{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}",
            "Gaming Audio (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");
        var port2Capture = new AudioEndpointInfo(
            "{0.0.1.00000000}.{bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb}",
            "Mikrofon (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");

        harness.EndpointService.PlaybackEndpoint = port2Playback;
        harness.EndpointService.CaptureEndpoint = port2Capture;
        harness.EndpointService.RaiseEndpointsChanged();

        await WaitUntilAsync(() =>
            harness.DspWriter.LastResolvedPlayback == port2Playback &&
            harness.DspWriter.LastResolvedCapture == port2Capture &&
            harness.SpatialService.LastResolvedPlayback == port2Playback &&
            harness.DspWriter.AppliedPlaybackCalls.Count > playbackWritesBefore &&
            harness.DspWriter.AppliedMicCalls.Count > micWritesBefore);
    }

    [Fact]
    public async Task IsExperimentalDriver_ReflectsExperimentalCapabilityFlag()
    {
        var stableDriver = new FakeWirelessDriver(HeadsetAudioTarget.Cloud3SWireless, isExperimental: false);
        using var stableHarness = new TestHarness(
            stableDriver.Capabilities,
            customDriver: stableDriver,
            driverDiscovery: new StubDiscovery(stableDriver));
        await stableHarness.MainViewModel.InitializeAsync();
        Assert.False(stableHarness.MainViewModel.DeviceDiagnostics.IsExperimentalDriver);

        var experimentalDriver = new FakeWirelessDriver(HeadsetAudioTarget.Cloud3SWireless, isExperimental: true);
        using var experimentalHarness = new TestHarness(
            experimentalDriver.Capabilities,
            customDriver: experimentalDriver,
            driverDiscovery: new StubDiscovery(experimentalDriver));
        await experimentalHarness.MainViewModel.InitializeAsync();
        Assert.True(experimentalHarness.MainViewModel.DeviceDiagnostics.IsExperimentalDriver);
    }

    [Fact]
    public async Task EqBypass_PersistsAcrossRestartReconnectAndProfileSwitching()
    {
        string tempRoot = Path.Combine(
            Path.GetTempPath(),
            "UngenuityTests",
            $"EqBypassRoundTrip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string profilesPath = Path.Combine(tempRoot, "profiles.json");
            string apoRoot = Path.Combine(tempRoot, "EqualizerAPO");
            string expectedFlatBands = string.Join(
                "; ",
                EqProfile.DefaultBandFrequenciesHz.Select(f => $"{EqualizerApoConfigWriter.FormatInvariant(f)} 0"));

            // Instance 1: enable EQ Bypass on a non-flat profile and save.
            var store1 = new JsonProfileStore(profilesPath);
            var apoWriter1 = new EqualizerApoConfigWriter(apoRoot);
            using (var harness1 = new TestHarness(
                HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
                profileStore: store1,
                dspWriter: apoWriter1))
            {
                await harness1.MainViewModel.InitializeAsync();
                await harness1.MainViewModel.SelectProfileByIdAsync("competitive-fps");
                await WaitUntilAsync(() =>
                    TryReadAllText(apoWriter1.PlaybackConfigPath)?.Contains("4000 4;", StringComparison.Ordinal) == true,
                    timeoutMs: 5000);

                Assert.False(harness1.MainViewModel.AudioEq.IsEqBypassed);
                Assert.False(harness1.MainViewModel.HasUnsavedChanges);

                harness1.MainViewModel.AudioEq.IsEqBypassed = true;
                Assert.True(harness1.MainViewModel.HasUnsavedChanges);
                Assert.Equal(0.0, harness1.MainViewModel.AudioEq.EffectivePreampDb);

                await WaitUntilAsync(() =>
                    TryReadAllText(apoWriter1.PlaybackConfigPath)?.Contains($"GraphicEQ: {expectedFlatBands}\r\n", StringComparison.Ordinal) == true,
                    timeoutMs: 5000);

                string playbackBeforeSave = await File.ReadAllTextAsync(apoWriter1.PlaybackConfigPath);
                Assert.Contains("Preamp: 0 dB\r\n", playbackBeforeSave, StringComparison.Ordinal);

                await harness1.MainViewModel.SaveProfileCommand.ExecuteAsync(null);
                Assert.False(harness1.MainViewModel.HasUnsavedChanges);
                Assert.True(harness1.MainViewModel.SelectedProfile?.EqBypassed);
            }

            string persistedJson = await File.ReadAllTextAsync(profilesPath);
            Assert.Contains("\"eqBypassed\": true", persistedJson, StringComparison.OrdinalIgnoreCase);

            // Instance 2 (fresh restart): reload from disk and verify startup keeps Bypass == true and APO flat.
            var store2 = new JsonProfileStore(profilesPath);
            var apoWriter2 = new EqualizerApoConfigWriter(apoRoot);
            using (var harness2 = new TestHarness(
                HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
                profileStore: store2,
                dspWriter: apoWriter2))
            {
                await harness2.MainViewModel.InitializeAsync();

                Assert.Equal("competitive-fps", harness2.MainViewModel.SelectedProfile?.Id);
                Assert.True(harness2.MainViewModel.SelectedProfile?.EqBypassed);
                Assert.True(harness2.MainViewModel.AudioEq.IsEqBypassed);
                Assert.False(harness2.MainViewModel.HasUnsavedChanges);
                Assert.Equal(0.0, harness2.MainViewModel.AudioEq.EffectivePreampDb);
                // Underlying band gains remain preserved even while bypassed.
                EqBandViewModel band4k = Assert.Single(harness2.MainViewModel.AudioEq.Bands, b => Math.Abs(b.FrequencyHz - 4000) < 0.01);
                Assert.Equal(4.0, band4k.GainDb);

                string playbackAfterRestart = await File.ReadAllTextAsync(apoWriter2.PlaybackConfigPath);
                Assert.Contains("Preamp: 0 dB\r\n", playbackAfterRestart, StringComparison.Ordinal);
                Assert.Contains($"GraphicEQ: {expectedFlatBands}\r\n", playbackAfterRestart, StringComparison.Ordinal);

                // USB disconnect & reconnect preserves Bypass == true and keeps Equalizer APO flat.
                File.WriteAllText(apoWriter2.PlaybackConfigPath, "STALE");
                harness2.Driver.SimulateConnectionChanged(false);
                harness2.Driver.SimulateConnectionChanged(true);

                await WaitUntilAsync(() =>
                    TryReadAllText(apoWriter2.PlaybackConfigPath)?.Contains($"GraphicEQ: {expectedFlatBands}\r\n", StringComparison.Ordinal) == true,
                    timeoutMs: 5000);

                Assert.True(harness2.MainViewModel.AudioEq.IsEqBypassed);
                string playbackAfterReconnect = await File.ReadAllTextAsync(apoWriter2.PlaybackConfigPath);
                Assert.Contains("Preamp: 0 dB\r\n", playbackAfterReconnect, StringComparison.Ordinal);

                // Switching to a non-bypassed profile restores active EQ filters; switching back restores Bypass == true.
                await harness2.MainViewModel.SelectProfileByIdAsync("music");
                await WaitUntilAsync(() =>
                    !harness2.MainViewModel.AudioEq.IsEqBypassed &&
                    TryReadAllText(apoWriter2.PlaybackConfigPath)?.Contains("64 3;", StringComparison.Ordinal) == true,
                    timeoutMs: 5000);
                Assert.False(harness2.MainViewModel.AudioEq.IsEqBypassed);

                await harness2.MainViewModel.SelectProfileByIdAsync("competitive-fps");
                await WaitUntilAsync(() =>
                    harness2.MainViewModel.AudioEq.IsEqBypassed &&
                    TryReadAllText(apoWriter2.PlaybackConfigPath)?.Contains($"GraphicEQ: {expectedFlatBands}\r\n", StringComparison.Ordinal) == true,
                    timeoutMs: 5000);
                Assert.True(harness2.MainViewModel.AudioEq.IsEqBypassed);

                // Duplicate preserves EqBypassed == true; New and Reset clear EqBypassed to false.
                await harness2.MainViewModel.DuplicateProfileCommand.ExecuteAsync(null);
                Assert.True(harness2.MainViewModel.AudioEq.IsEqBypassed);
                Assert.True(harness2.MainViewModel.SelectedProfile?.EqBypassed);

                await harness2.MainViewModel.NewProfileCommand.ExecuteAsync(null);
                Assert.False(harness2.MainViewModel.AudioEq.IsEqBypassed);
                Assert.False(harness2.MainViewModel.SelectedProfile?.EqBypassed);

                await harness2.MainViewModel.SelectProfileByIdAsync("competitive-fps");
                await WaitUntilAsync(() => harness2.MainViewModel.AudioEq.IsEqBypassed);
                await harness2.MainViewModel.ResetProfileCommand.ExecuteAsync(null);
                Assert.False(harness2.MainViewModel.AudioEq.IsEqBypassed);
                Assert.False(harness2.MainViewModel.SelectedProfile?.EqBypassed);
                Assert.False(harness2.MainViewModel.HasUnsavedChanges);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task EqBypass_WirelessWakeAndHardwareEq_PreserveBypassedFlatState()
    {
        var wirelessDriver = new FakeWirelessDriver(HeadsetAudioTarget.Cloud3SWireless)
        {
            InitialStateOnConnect = HeadsetConnectionState.Standby,
        };

        using var harness = new TestHarness(
            wirelessDriver.Capabilities,
            customDriver: wirelessDriver,
            driverDiscovery: new StubDiscovery(wirelessDriver));

        await harness.MainViewModel.InitializeAsync();
        await harness.MainViewModel.SelectProfileByIdAsync("competitive-fps");
        await WaitUntilAsync(() => harness.DspWriter.AppliedProfiles.Count >= 2);

        harness.MainViewModel.AudioEq.IsEqBypassed = true;
        await WaitUntilAsync(() => harness.DspWriter.AppliedPlaybackCalls.Count >= 1);
        Assert.All(harness.DspWriter.AppliedPlaybackCalls.Last().Eq.Bands, b => Assert.Equal(0.0, b.GainDb));

        int profilesBeforeWake = harness.DspWriter.AppliedProfiles.Count;
        wirelessDriver.SimulateStateTransition(HeadsetConnectionState.Connected);

        await WaitUntilAsync(() => harness.DspWriter.AppliedProfiles.Count > profilesBeforeWake);

        Assert.True(harness.MainViewModel.AudioEq.IsEqBypassed);
        Assert.All(harness.DspWriter.AppliedProfiles.Last().EqProfile.Bands, b => Assert.Equal(0.0, b.GainDb));

        // Enabling Hardware EQ while bypassed must send a flat EQ curve to the headset and keep software EQ flat.
        harness.DspWriter.AppliedPlaybackCalls.Clear();
        harness.MainViewModel.DeviceDiagnostics.HardwareEqEnabled = true;

        await WaitUntilAsync(() =>
            wirelessDriver.HardwareEqEnabledWrites.Count == 1 &&
            wirelessDriver.HardwareEqProfileWrites.Count == 1 &&
            harness.DspWriter.AppliedPlaybackCalls.Count >= 1);

        Assert.All(wirelessDriver.HardwareEqProfileWrites.Last().Bands, b => Assert.Equal(0.0, b.GainDb));
        Assert.All(harness.DspWriter.AppliedPlaybackCalls.Last().Eq.Bands, b => Assert.Equal(0.0, b.GainDb));
    }

    [Fact]
    public async Task ReconnectHeadset_HotPluggedWirelessDriver_SwapsDriverRebindsEventsAndAudioTargetAndConnects()
    {
        var fallbackDriver = new MockHeadsetDriver(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel)
        {
            ThrowOnConnect = true,
        };
        var discovery = new MutableDiscovery { Preferred = null };

        using var harness = new TestHarness(
            fallbackDriver.Capabilities,
            customDriver: fallbackDriver,
            driverDiscovery: discovery);

        await harness.MainViewModel.InitializeAsync();

        DeviceDiagnosticsViewModel diag = harness.MainViewModel.DeviceDiagnostics;
        Assert.Equal(HeadsetConnectionState.Disconnected, diag.ConnectionState);
        Assert.Equal(fallbackDriver.DisplayName, diag.DeviceDisplayName);
        Assert.Equal(HeadsetAudioTarget.Cloud3Wired, harness.EndpointService.LastAudioTarget);

        // Simulate hot-plugging a wireless headset after startup.
        var wirelessDriver = new FakeWirelessDriver(HeadsetAudioTarget.CloudAlphaWireless)
        {
            InitialStateOnConnect = HeadsetConnectionState.Connected,
            BatteryPercent = 77,
            Charging = true,
        };
        discovery.Preferred = wirelessDriver;

        await diag.ReconnectHeadsetCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => diag.HasBatteryReading);

        Assert.Equal(1, wirelessDriver.ConnectCalls);
        Assert.Equal(HeadsetConnectionState.Connected, diag.ConnectionState);
        Assert.True(diag.IsConnected);
        Assert.Equal(wirelessDriver.DisplayName, diag.DeviceDisplayName);
        Assert.True(diag.SupportsBatteryStatus);
        Assert.Equal(77, diag.BatteryPercent);
        Assert.True(diag.IsCharging);
        Assert.Equal(HeadsetAudioTarget.CloudAlphaWireless, harness.EndpointService.LastAudioTarget);
        Assert.Equal(HeadsetAudioTarget.CloudAlphaWireless, harness.DspWriter.LastAudioTarget);
        Assert.Equal(HeadsetAudioTarget.CloudAlphaWireless, harness.SpatialService.LastAudioTarget);

        // Verify events are bound to the new wireless driver and detached from the old fallback driver.
        wirelessDriver.SimulateBatteryStatus(new BatteryStatus(65, IsCharging: false));
        await WaitUntilAsync(() => diag.BatteryPercent == 65 && !diag.IsCharging);

        fallbackDriver.SimulateConnectionChanged(false);
        Assert.Equal(HeadsetConnectionState.Connected, diag.ConnectionState);
        Assert.Equal(65, diag.BatteryPercent);

        // Swapping away from an owned discovered driver disposes it cleanly.
        fallbackDriver.ThrowOnConnect = false;
        discovery.Preferred = fallbackDriver;
        await diag.ReconnectHeadsetCommand.ExecuteAsync(null);

        Assert.True(wirelessDriver.IsDisposed);
        Assert.Equal(fallbackDriver.DisplayName, diag.DeviceDisplayName);
        Assert.Equal(HeadsetAudioTarget.Cloud3Wired, harness.EndpointService.LastAudioTarget);
    }

    [Fact]
    public async Task SpatialSettingsChanged_WithCloudAlphaWireless_ResolvesPlaybackMmDeviceIdBeforeSwitchingToWindowsSonic()
    {
        var wirelessDriver = new FakeWirelessDriver(HeadsetAudioTarget.CloudAlphaWireless)
        {
            InitialStateOnConnect = HeadsetConnectionState.Connected,
        };
        var discovery = new StubDiscovery(wirelessDriver);
        using var harness = new TestHarness(
            wirelessDriver.Capabilities,
            customDriver: wirelessDriver,
            driverDiscovery: discovery);

        // Simulate playback endpoint unavailable during initial startup.
        harness.EndpointService.PlaybackEndpoint = null;
        await harness.MainViewModel.InitializeAsync();
        harness.SpatialService.SetModeCalls.Clear();

        // Playback endpoint becomes available before EndpointsChanged finishes.
        var alphaPlayback = new AudioEndpointInfo(
            "{0.0.0.00000000}.{7c3b1e90-12ab-45cd-8ef0-998877665544}",
            "Høyttalere (HyperX Cloud Alpha Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud Alpha Wireless");
        harness.EndpointService.PlaybackEndpoint = alphaPlayback;

        await harness.MainViewModel.SpatialAudio.SelectModeCommand.ExecuteAsync(SpatialMode.WindowsSonic);

        var call = Assert.Single(harness.SpatialService.SetModeCalls);
        Assert.Equal(SpatialMode.WindowsSonic, call.Mode);
        Assert.Equal(alphaPlayback, call.ResolvedPlaybackAtCall);
    }

    private static string? TryReadAllText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Timed out waiting for async ViewModel condition.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class TestHarness : IDisposable
    {
        public TestHarness(
            HeadsetCapabilities capabilities,
            TimeSpan? eqDebounceDelay = null,
            IHeadsetDriver? customDriver = null,
            IHeadsetDriverDiscovery? driverDiscovery = null,
            IProfileStore? profileStore = null,
            IDspConfigWriter? dspWriter = null)
        {
            Driver = customDriver as MockHeadsetDriver ?? new MockHeadsetDriver(capabilities);
            IHeadsetDriver activeDriver = customDriver ?? Driver;
            ProfileStore = profileStore ?? new InMemoryProfileStore();
            DspWriter = dspWriter as MockDspConfigWriter ?? new MockDspConfigWriter();
            IDspConfigWriter activeDspWriter = dspWriter ?? DspWriter;
            SpatialService = new MockSpatialAudioService();
            EndpointService = new MockAudioEndpointService();
            PrerequisitesChecker = new MockPrerequisitesChecker();
            StartupService = new MockStartupService();
            PeakTimer = new MockPeakMeterTimer();
            Dispatcher = new InlineDispatcherService();

            var applier = new ProfileApplierService(activeDspWriter, SpatialService);
            var audioEq = new AudioEqViewModel(EndpointService, applier, Dispatcher, eqDebounceDelay ?? TimeSpan.Zero);
            var spatial = new SpatialAudioViewModel(new MockFileDialogService());
            var mic = new MicrophoneViewModel(EndpointService, applier, Dispatcher, PeakTimer, TimeSpan.Zero);
            var diagnostics = new DeviceDiagnosticsViewModel(
                PrerequisitesChecker,
                activeDspWriter,
                StartupService,
                applier,
                Dispatcher,
                TimeSpan.Zero);

            MainViewModel = new MainViewModel(
                activeDriver,
                ProfileStore,
                EndpointService,
                applier,
                Dispatcher,
                audioEq,
                spatial,
                mic,
                diagnostics,
                driverDiscovery: driverDiscovery);
        }

        public MockHeadsetDriver Driver { get; }
        public IProfileStore ProfileStore { get; }
        public MockDspConfigWriter DspWriter { get; }
        public MockSpatialAudioService SpatialService { get; }
        public MockAudioEndpointService EndpointService { get; }
        public MockPrerequisitesChecker PrerequisitesChecker { get; }
        public MockStartupService StartupService { get; }
        public MockPeakMeterTimer PeakTimer { get; }
        public InlineDispatcherService Dispatcher { get; }
        public MainViewModel MainViewModel { get; }

        public void Dispose() => MainViewModel.Dispose();
    }

    private sealed class InlineDispatcherService : IUiDispatcher
    {
        public void Invoke(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class MockPeakMeterTimer : IPeakMeterTimer
    {
        public event EventHandler? Tick;
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void RaiseTick() => Tick?.Invoke(this, EventArgs.Empty);
        public void Dispose() => IsRunning = false;
    }

    private sealed class MockFileDialogService : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class MockStartupService : IPlatformShellService
    {
        private bool _enabled;
        public bool SupportsLaunchOnStartup => true;
        public bool IsLaunchOnStartupEnabled() => _enabled;
        public void SetLaunchOnStartupEnabled(bool enabled) => _enabled = enabled;
    }

    private sealed class MockPrerequisitesChecker : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() =>
            new(
                IsEqualizerApoInstalled: true,
                EqualizerApoInstallPath: @"C:\Program Files\EqualizerAPO",
                HasMasterConfigIncludes: true,
                IsRnNoisePluginInstalled: true,
                RnNoisePluginPath: @"C:\Program Files\EqualizerAPO\VSTPlugins\rnnoise_mono.dll",
                IsSoundVolumeViewAvailable: true,
                SoundVolumeViewPath: @"C:\Tools\SoundVolumeView.exe",
                Warnings: []);
    }

    private sealed class MockAudioEndpointService : IAudioEndpointService
    {
        public float MicPeakValue { get; set; }
        public Exception? ThrowOnPeakRead { get; set; }
        public HeadsetAudioTarget? LastAudioTarget { get; private set; }
        public AudioEndpointInfo? PlaybackEndpoint { get; set; } = new("pb-1", "Headphones (HyperX Cloud III)", true);
        public AudioEndpointInfo CaptureEndpoint { get; set; } = new("cap-1", "Microphone (HyperX Cloud III)", true);

#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067

        public void SetAudioTarget(HeadsetAudioTarget audioTarget) => LastAudioTarget = audioTarget;

        public void RaiseEndpointsChanged() => EndpointsChanged?.Invoke(this, EventArgs.Empty);

        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>(PlaybackEndpoint is null ? [] : [PlaybackEndpoint]);

        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([CaptureEndpoint]);

        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<AudioEndpointInfo?>(PlaybackEndpoint);

        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<AudioEndpointInfo?>(CaptureEndpoint);

        public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0.8f);

        public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public float GetPeakLevel(string endpointId)
        {
            if (ThrowOnPeakRead is not null)
            {
                throw ThrowOnPeakRead;
            }

            return MicPeakValue;
        }

        public float GetHeadsetMicPeakLevel()
        {
            if (ThrowOnPeakRead is not null)
            {
                throw ThrowOnPeakRead;
            }

            return MicPeakValue;
        }

        public void Dispose()
        {
        }
    }

    private sealed class InMemoryProfileStore : IProfileStore
    {
        private readonly List<UserProfile> _profiles = [.. JsonProfileStore.CreateDefaultProfiles()];
        private string? _activeId = "flat";

        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserProfile>>(_profiles.ToArray());

        public Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)));

        public Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default)
        {
            int idx = _profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _profiles[idx] = profile;
            }
            else
            {
                _profiles.Add(profile);
            }

            return Task.CompletedTask;
        }

        public Task DeleteAsync(string profileId, CancellationToken cancellationToken = default)
        {
            _profiles.RemoveAll(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            return Task.CompletedTask;
        }

        public Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_activeId);

        public Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default)
        {
            _activeId = profileId;
            return Task.CompletedTask;
        }
    }

    private sealed class MockDspConfigWriter : IDspConfigWriter
    {
        public Exception? ThrowOnWrite { get; set; }
        public HeadsetAudioTarget? LastAudioTarget { get; private set; }
        public AudioEndpointInfo? LastResolvedPlayback { get; private set; }
        public AudioEndpointInfo? LastResolvedCapture { get; private set; }
        public List<UserProfile> AppliedProfiles { get; } = [];
        public List<(EqProfile Eq, SpatialMode Spatial, string? Wav)> AppliedPlaybackCalls { get; } = [];
        public List<MicDspSettings> AppliedMicCalls { get; } = [];

        public void SetAudioTarget(HeadsetAudioTarget audioTarget) => LastAudioTarget = audioTarget;

        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint)
        {
            LastResolvedPlayback = playbackEndpoint;
            LastResolvedCapture = captureEndpoint;
        }

        public void EnsureMasterConfigIncludes()
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }
        }

        public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default) =>
            ApplyPlaybackAsync(eqProfile, SpatialMode.Off, null, cancellationToken);

        public Task ApplyPlaybackAsync(
            EqProfile eqProfile,
            SpatialMode spatialMode = SpatialMode.Off,
            string? heSuViWavPath = null,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            AppliedPlaybackCalls.Add((eqProfile, spatialMode, heSuViWavPath));
            return Task.CompletedTask;
        }

        public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            AppliedMicCalls.Add(micSettings);
            return Task.CompletedTask;
        }

        public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            AppliedProfiles.Add(profile);
            return Task.CompletedTask;
        }
    }

    private sealed class MockSpatialAudioService : ISpatialAudioService
    {
        public SpatialSwitchResult? NextResult { get; set; }
        public HeadsetAudioTarget? LastAudioTarget { get; private set; }
        public AudioEndpointInfo? LastResolvedPlayback { get; private set; }
        public List<(SpatialMode Mode, AudioEndpointInfo? ResolvedPlaybackAtCall)> SetModeCalls { get; } = [];

        public void SetAudioTarget(HeadsetAudioTarget audioTarget) => LastAudioTarget = audioTarget;

        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) => LastResolvedPlayback = playbackEndpoint;

        public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(SpatialMode.Off);

        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default)
        {
            SetModeCalls.Add((mode, LastResolvedPlayback));
            return Task.FromResult(NextResult ?? new SpatialSwitchResult(Succeeded: true, RequestedMode: mode, ExitCode: 0));
        }

        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SpatialMode>>(
                [SpatialMode.Off, SpatialMode.DtsHeadphoneX, SpatialMode.WindowsSonic, SpatialMode.HeSuVi]);
    }

    private sealed class MockHeadsetDriver(HeadsetCapabilities capabilities)
        : IHeadsetDriver, ISidetoneControl
    {
        public string DisplayName => "Mock Headset";
        public HeadsetCapabilities Capabilities => capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState => IsConnected
            ? HeadsetConnectionState.Connected
            : HeadsetConnectionState.Disconnected;
        public bool IsConnected { get; private set; }

        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;

        public bool ThrowOnConnect { get; set; }
        public List<bool> SidetoneEnabledWrites { get; } = [];
        public List<int> SidetoneLevelWrites { get; } = [];
        public List<bool> HardwareEqEnabledWrites { get; } = [];
        public List<EqProfile> HardwareEqProfileWrites { get; } = [];

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            if (ThrowOnConnect)
            {
                throw new IOException("Headset not found.");
            }

            IsConnected = true;
            ConnectionChanged?.Invoke(this, true);
            ConnectionStateChanged?.Invoke(this, HeadsetConnectionState.Connected);
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = false;
            ConnectionChanged?.Invoke(this, false);
            ConnectionStateChanged?.Invoke(this, HeadsetConnectionState.Disconnected);
            return Task.CompletedTask;
        }

        public void SimulateConnectionChanged(bool connected)
        {
            IsConnected = connected;
            ConnectionChanged?.Invoke(this, connected);
            ConnectionStateChanged?.Invoke(
                this,
                connected ? HeadsetConnectionState.Connected : HeadsetConnectionState.Disconnected);
        }

        public Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(SidetoneEnabledWrites.LastOrDefault());

        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            SidetoneEnabledWrites.Add(enabled);
            return Task.CompletedTask;
        }

        public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(SidetoneLevelWrites.LastOrDefault());

        public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default)
        {
            SidetoneLevelWrites.Add(level);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubDiscovery(IHeadsetDriver? preferred) : IHeadsetDriverDiscovery
    {
        public IHeadsetDriver? DiscoverPreferredDriver() => preferred;
    }

    private sealed class MutableDiscovery : IHeadsetDriverDiscovery
    {
        public IHeadsetDriver? Preferred { get; set; }
        public IHeadsetDriver? DiscoverPreferredDriver() => Preferred;
    }

    private sealed class FakeWirelessDriver(HeadsetAudioTarget audioTarget, bool isExperimental = false)
        : IHeadsetDriver,
          ISidetoneControl,
          IBatteryMonitor,
          IAutoPowerOffControl,
          IVoicePromptControl,
          IHardwareMicMuteMonitor,
          IHardwareEqControl
    {
        private HeadsetConnectionState _state = HeadsetConnectionState.Disconnected;

        public string DisplayName => "HyperX Cloud III S Wireless";
        public HeadsetCapabilities Capabilities =>
            HeadsetCapabilities.SidetoneToggle |
            HeadsetCapabilities.SidetoneLevel |
            HeadsetCapabilities.BatteryStatus |
            HeadsetCapabilities.AutoPowerOff |
            HeadsetCapabilities.VoicePrompts |
            HeadsetCapabilities.HardwareEq |
            HeadsetCapabilities.HardwareMicMuteEvents |
            (isExperimental ? HeadsetCapabilities.Experimental : HeadsetCapabilities.None);

        public HeadsetAudioTarget AudioTarget { get; } = audioTarget;
        public HeadsetConnectionState ConnectionState => _state;
        public bool IsConnected => _state == HeadsetConnectionState.Connected;

        public HeadsetConnectionState InitialStateOnConnect { get; set; } = HeadsetConnectionState.Standby;
        public int BatteryPercent { get; set; } = 85;
        public bool Charging { get; set; }
        public bool? InitialHardwareMicMuted { get; set; }
        public int HardwareAutoPowerOffMinutes { get; set; } = 10;
        public bool HardwareVoicePromptsEnabled { get; set; }
        public bool? HardwareEqEnabled { get; set; }

        public int ConnectCalls { get; private set; }
        public bool IsDisposed { get; private set; }
        public List<bool> SidetoneEnabledWrites { get; } = [];
        public List<int> SidetoneLevelWrites { get; } = [];
        public List<bool> HardwareEqEnabledWrites { get; } = [];
        public List<EqProfile> HardwareEqProfileWrites { get; } = [];

        public bool? IsHardwareMicMuted { get; private set; }

        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
        public event EventHandler<int>? BatteryLevelChanged;
        public event EventHandler<BatteryStatus>? BatteryStatusChanged;
        public event EventHandler<bool>? HardwareMicMuteChanged;

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            ConnectCalls++;
            IsHardwareMicMuted = InitialHardwareMicMuted;
            SimulateStateTransition(InitialStateOnConnect);
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            SimulateStateTransition(HeadsetConnectionState.Disconnected);
            return Task.CompletedTask;
        }

        public void SimulateStateTransition(HeadsetConnectionState nextState)
        {
            bool wasConnected = IsConnected;
            _state = nextState;
            if (wasConnected != IsConnected)
            {
                ConnectionChanged?.Invoke(this, IsConnected);
            }

            ConnectionStateChanged?.Invoke(this, nextState);
        }

        public void SimulateBatteryStatus(BatteryStatus status)
        {
            BatteryPercent = status.Percent;
            Charging = status.IsCharging;
            BatteryLevelChanged?.Invoke(this, status.Percent);
            BatteryStatusChanged?.Invoke(this, status);
        }

        public void SimulateHardwareMicMute(bool muted)
        {
            IsHardwareMicMuted = muted;
            HardwareMicMuteChanged?.Invoke(this, muted);
        }

        public Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            SidetoneEnabledWrites.Add(enabled);
            return Task.CompletedTask;
        }
        public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) => Task.FromResult(50);
        public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default)
        {
            SidetoneLevelWrites.Add(level);
            return Task.CompletedTask;
        }
        public Task<int> GetBatteryPercentAsync(CancellationToken cancellationToken = default) => Task.FromResult(BatteryPercent);
        public Task<bool> IsChargingAsync(CancellationToken cancellationToken = default) => Task.FromResult(Charging);
        public Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default) => Task.FromResult(HardwareAutoPowerOffMinutes);
        public Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default)
        {
            HardwareAutoPowerOffMinutes = minutes;
            return Task.CompletedTask;
        }
        public Task<bool> GetVoicePromptsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(HardwareVoicePromptsEnabled);
        public Task SetVoicePromptsEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            HardwareVoicePromptsEnabled = enabled;
            return Task.CompletedTask;
        }
        public Task<bool?> GetHardwareEqEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(HardwareEqEnabled);
        public Task SetHardwareEqEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            HardwareEqEnabled = enabled;
            HardwareEqEnabledWrites.Add(enabled);
            return Task.CompletedTask;
        }
        public Task ApplyHardwareEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default)
        {
            HardwareEqProfileWrites.Add(eqProfile);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
