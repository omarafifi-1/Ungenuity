# Changelog

All notable changes to **Ungenuity** are documented in this file.

## [3.2.0] - 2026-12-30

### Added
- **HyperX Cloud II Wireless (HP `0x03F0:0x018B`) Support:** Added `Cloud2WirelessHpDriver` and `Cloud2WirelessHpProtocol` (`Usage 0xFF90:0x0303`, 20-byte `0x06 FF BB` reports), `HeadsetAudioTarget.Cloud2WirelessHp`, `HeadsetDriverRegistry` registration, Windows Core Audio and Linux PipeWire endpoint matching, and `packaging/linux/60-ungenuity.rules` udev rule — supporting live battery % and voltage, charging state, Standby/Wake reconnect, binary Sidetone ON/OFF with earcup hold sync, Auto Power-Off (`Off / 10 / 20 / 30 min`), live hardware mic-mute status, and boom-mic attach/detach detection.
- **Linux HiDPI UI Scaling:** Added `UiScaleSetting` (`AppSettings.UiScale`) and `UiScaleResolver` to resolve and apply `AVALONIA_GLOBAL_SCALE_FACTOR` prior to Avalonia startup, with `Auto` detection and manual scale selection in **Settings & Setup** on Linux.

### Fixed
- **Equalizer APO 1.4+ `DeviceSelector.exe` Launcher:** Updated `WindowsAudioBackendToolsService` and `AudioPrerequisitesChecker` to detect and prefer Equalizer APO 1.4+'s `DeviceSelector.exe` before falling back to legacy `Configurator.exe` or `Editor.exe`.
- **Disconnected Headset Neutral Fallback UI:** Replaced the Cloud III Wired startup fallback in `AvaloniaCompositionRoot` with `DisconnectedHeadsetDriver` and updated `DeviceDiagnosticsViewModel`, `MainViewModel`, `DashboardView`, and `HeadsetSidetoneView` to display neutral disconnected hardware states instead of stale Cloud III Wired metadata when no headset is connected.
- **CI & Release Test Teardown Hang:** Added `-- RunConfiguration.CollectSourceInformation=false` to `dotnet test` / `dotnet vstest` invocations across `.github/workflows/ci.yml`, `.github/workflows/release.yml`, and `scripts/build-release.ps1` to prevent vstest host teardown hangs in CI.

## [3.1.0] - 2026-12-29

### Added
- **2026 HyperX Cloud III Wired (`0x03F0:0x03CC`, `0x03F0:0x0ACE`) & Cloud III Wireless (`0x03F0:0x0FCC`) Support:** Extended `Cloud3WiredPacketBuilder`, `Cloud3WiredDriver`, `Cloud3WirelessPacketBuilder`, `Cloud3WirelessDriver`, `HeadsetDriverRegistry`, `HeadsetAudioTarget`, `Ungenuity.Probe`, and `packaging/linux/60-ungenuity.rules` to support all three new revisions identically, matching wired endpoints purely by `Usage 0x01C0:0x0001` + 62-byte Feature Report without `Col02`/`MI_03` path assumptions.
- **Cloud III S Wireless On-Device Hardware EQ Preamp Lock & Peak Shift:** When On-Device Hardware EQ is active, locks/dims the Software Preamp controls without losing the saved `ManualPreampDb`, displays an inline headroom guidance hint, and adds a one-click **Normalize EQ** command that lowers all 10 bands equally by `max(bands)` rounded to `0.1 dB`, clamps at `-8.0 dB`, and reports when any band reaches the limit.
- **Smooth `0.1 dB` EQ & Preamp Fine-Tuning:** Added `DbValueParser`, `InlineDbReadout` click-to-edit controls, and smooth zero-fight-back pointer dragging (`IsSnapToTickEnabled="False"`, `TickPlacement="None"`, `SmallChange="0.1"`, `LargeChange="1.0"`) with double-click `0.0 dB` reset across `VerticalEqSlider`, `PrecisionSlider`, and `EqCurveControl`. Debounces Software EQ writes (~75 ms) and defers Cloud III S Hardware EQ HID commits until pointer release (or ~250 ms idle after keyboard/typed edits).
- **Windows DTS Headphone:X Post-Apply Validation:** Added `WindowsSpatialStateReader` (`Windows.Media.Audio.SpatialAudioDeviceConfiguration` via `combase.dll`) and polling readback verification (~450 ms window) in `SpatialAudioService` (Windows-only; `Ungenuity.Audio.Linux` untouched). Reverts `SpatialAudioViewModel` selection silently to the real active mode on failed/unlicensed activation, surfaces an inline licensing notice in `SpatialAudioView`, ignores stale async completions in `MainViewModel`, and falls back cleanly in `ShortcutDispatcher` `Toggle Spatial Audio` without looping.

## [2.4.0] - 2026-12-24

### Added
- **HyperX Cloud II Wireless (Kingston `0x0951:0x1718`) Support:** Added `Cloud2WirelessKingstonDriver` and `Cloud2WirelessKingstonProtocol` supporting live battery percentage and voltage with transient `0%` (`>= 3500 mV`) boot debounce, charging state (`BB 03`), firmware version (`BB 11` via `IHeadsetDriver.FirmwareVersion`), Standby/Pairing/Wake reconnect (`BB 01`: `0x01`/`0x04` connected, `0x02` pairing, `0x03` standby), interactive binary Sidetone ON/OFF (`BB 19`), Auto Power-Off (`BB 1A` GET / `BB 18` SET with `BB 1A` verification), non-mutating DSP status query (`0x0A`), live read-only Hardware Mic Mute (`IHardwareMicMuteMonitor`) and 7.1 Surround (`IHardwareSurroundMonitor`) status indicators, plus full Equalizer APO EQ, RNNoise mic DSP, Spatial Audio, and global keybinds via `HeadsetAudioTarget.Cloud2WirelessKingston`.
- **Windows Overlapped Single-Handle HID Transport:** Added `Win32OverlappedHidInterop`, `PlatformKingstonHidTransport`, and `KingstonHidSession` using a single overlapped `CreateFileW` handle (`HidD_SetNumInputBuffers(64)`), single-thread serialized I/O loop with mandatory `HidD_GetInputReport(0x06)` pre-reads, ~100 ms write pacing, non-fatal Win32 Error `31` (`ERROR_GEN_FAILURE`) handling, and automatic `HidSharp` fallback on non-Windows platforms.
- **Hardware 7.1 Surround Read-Only UI Indicators:** Added capability-gated (`HeadsetCapabilities.HardwareSurroundStatus`) live read-only Hardware 7.1 Surround status pills on **Dashboard** and **Spatial Audio**.

## [2.3.0] - 2026-12-22

### Added
- **Custom Keybinds / Global Shortcuts (Windows):** Added a dedicated **Custom Keybinds** tab backed by a Win32 Raw Input message-only window (`WindowsRawInputShortcutService` + `RawInputShortcutStateMachine`) with on-demand keyboard and mouse registration for six global actions: Mic Mute (`TOGGLE`), Push-to-Mute Mic (`HOLD`), Sidetone (`TOGGLE`), Playback EQ Bypass (`TOGGLE`), Mic RNNoise (`TOGGLE`), and Spatial Audio (`TOGGLE`).
- **Master Toggle & System Tray Control:** Added a master **Enable Custom Keybinds** toggle and a synced checkable **Custom Keybinds** system tray menu item so all shortcuts can be paused while typing without clearing saved bindings.
- **Universal Input Capture & Validation:** Supports live recording of a single key or up to 2 modifiers + 1 key (e.g., `Ctrl + Alt + D`) plus `Middle Click`, `Mouse4`, and `Mouse5`, with duplicate-binding conflict detection, bare typing-key hints, `Esc`/Cancel restoration, automatic capture cancellation on tab switch or hide/minimize, and a non-destructive capability note when the active headset lacks sidetone toggle.
- **Core Audio Mic Mute & Push-to-Mute:** Added `GetCaptureMuteAsync` / `SetCaptureMuteAsync` mute control with serialized dispatch, key-repeat suppression, and failsafe release on hold end, master disable, binding removal, or shutdown so the mic is restored to its prior state.
- **Optional Synthesized Audio Cues:** Added `WindowsShortcutAudioCueService` using NAudio to synthesize soft, fade-enveloped in-memory PCM confirmation tones (`Activated` rising pair, `Deactivated` falling pair) with zero external audio files, gated by a persisted **Audio Cues** toggle and isolated from shortcut execution on audio errors.

## [2.2.0] - 2026-12-21

### Added
- **HyperX Cloud Alpha Wireless Support (`0x03F0:0x098D`):** Added full USB HID wireless support for Cloud Alpha Wireless, including live battery percentage and USB-C charging state, dongle Standby/Connected detection, toggle-only sidetone with wake restore, 10 / 20 / 30 min auto power-off timer, voice prompts toggle, physical mic-mute status badge, boom-mic attach/detach detection, and software EQ / Spatial Audio via Equalizer APO.

### Fixed
- **HID Trace Logging Fixes:** Injected `IHidTraceLogger` into `Cloud3WiredDriver` across `HeadsetDriverRegistry`, `AvaloniaCompositionRoot`, and legacy WPF `App.xaml.cs` to log `SetFeature` TX, `GetFeature` RX, and connect/disconnect events. Toggling **HID packet trace logging** on now immediately writes a session marker line so `%AppData%\Ungenuity\hid-trace.log` is created right away.
- **Hot-Plug Driver Re-Discovery on Reconnect:** Updated `MainViewModel.ReconnectHeadsetAsync()` to re-run driver discovery before reconnecting. When a different or newly plugged-in headset/wireless receiver is detected after startup, Ungenuity cleanly detaches/disposes the previous driver, swaps `_activeDriver`, rebinds events/capabilities/audio target, and connects the newly discovered driver.

## [2.1.0] - 2026-12-19

### Added
- **Optional Equalizer APO Support:** Added centralized `ApoRequirementPolicy` detection so users on onboard Hardware EQ headsets (such as HyperX Cloud III S Wireless) or non-APO profiles no longer see alarming missing-APO errors. Equalizer APO config writes and error notifications are silently suppressed when APO is absent and unused, `Settings & Setup` displays a neutral `Not Installed (Optional)` status (with an optional install link), and a single non-spammy inline notice appears only when an APO-dependent feature (Software EQ, RNNoise/Mic DSP, or HeSuVi) is actively enabled.
- **Silent / Minimized Auto-Startup (`--minimized`):** Added a persisted `Start minimized to system tray` setting (enabled by default) directly beneath `Launch on Startup`, updating both Windows (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) and Linux (`.desktop` autostart) entries to append `--minimized` when active. Launching with `--minimized` runs headlessly in the system tray (`ShutdownMode.OnExplicitShutdown`) with lazy `MainWindow` creation and zero login window or taskbar flash.
- **In-App GitHub Releases Update Checker & Safe Updater:** Added `IUpdateService` / `GitHubUpdateService` to check `releases/latest` automatically (~10s after startup, toggleable) or manually from `Settings & Setup`, with persisted `SkippedUpdateVersion` support. Installed Windows builds download the setup `.exe` and `SHA256SUMS.txt` into `%TEMP%\UngenuityUpdate\`, show a high-contrast progress bar with live MB/percent/phase labels (`Downloading`, `Verifying SHA-256 checksum...`, `Verified. Launching installer...`), verify the SHA-256 hash before launching with `/SILENT /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /NORESTART`, and exit cleanly for seamless in-place upgrades (`CloseApplications=force` + `PrepareToInstall` grace-period handling in `Ungenuity.iss`). Portable and Linux builds fall back to opening the release URL in the default browser.

### Fixed
- **HyperX Cloud III S Wireless "Power State" Recovery:** Fixed Dashboard `Power State` remaining stuck on `Reading...` after switching from Bluetooth back to 2.4 GHz Adapter mode while the dongle remained plugged in. Added missing `PowerStateDisplay` `PropertyChanged` notifications in `DeviceDiagnosticsViewModel`, separated battery percent and charging telemetry reads on reconnect, and updated both `Cloud3SWirelessDriver` and `Cloud3WirelessDriver` with nullable charging state tracking and debounced (`400 ms`) in-band wake re-queries.

## [2.0.0] - 2026-12-17

### Added
- **Avalonia 12 Studio Dark Bento UI:** Complete cross-platform desktop UI redesign built on Avalonia 12 and shared `Ungenuity.Presentation` MVVM ViewModels (`src/Ungenuity.App` WPF-UI client retained as a Windows fallback).
- **Scoped Live Microphone Metering:** Added live WASAPI microphone peak metering (`AudioSampleLevelCalculator` + `MicLevelMeterControl`) that activates only while the Microphone tab is open to eliminate idle audio capture overhead.
- **Dynamic Wireless Battery Glyph:** Added proportional `BatteryIconControl` with live fill level and charging indicator in the top status bar for wireless HyperX Cloud III models.
- **Windows Installer & Automated Release Packager:**
  - Added native dark-mode Inno Setup installer (`installer/Ungenuity.iss`) with on-demand downloads for Equalizer APO `1.4.2` (SHA-256 verified), NirSoft SoundVolumeView (`x64`), and RNNoise VST2 `v1.22` (SHA-256 verified).
  - Added automated test-gated release script (`scripts/build-release.ps1`) producing single-file self-contained `Ungenuity.exe`, `Ungenuity-Setup-v2.0.0-win-x64.exe`, `Ungenuity-v2.0.0-win-x64-portable.zip`, and `SHA256SUMS.txt`.
- **Zero-Config Tool Auto-Detection:** `SpatialAudioService` now automatically resolves installer-placed `Tools\SoundVolumeView\SoundVolumeView.exe` alongside Equalizer APO and RNNoise VST2 plugins.
- **Cross-Platform Shell & Single-Instance Guard:** Added cross-platform single-instance focus restoration (Windows `Mutex` + `EventWaitHandle`; Linux lock file + Unix domain socket IPC), `PerMonitorV2` DPI awareness, and a monochrome 3-bar system tray icon.
- **Linux `x64` Source Build Support:** Added `net10.0` Linux `x64` compilation support with native Avalonia UI and HidSharp USB HID drivers paired with safe no-op host audio/DSP fallbacks ahead of Linux DSP packaging in `v2.x`.

### Changed
- **Single-File Distribution (`Ungenuity.exe`):** Windows releases now publish as a single-file self-contained `Ungenuity.exe` (`PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract`) with zero loose runtime DLL clutter.
- **Seamless `v1.1.1` → `v2.0.0` Upgrade Compatibility:** Preserves existing `%AppData%\Ungenuity\` user profiles (safely defaulting newer fields such as `EqBypassed`), cleanly closes running tray instances via the single-instance mutex during setup, and removes/replaces legacy `CloudControl` / WPF Windows startup registry entries.

## [1.1.1] - 2026-12-16

### Added
- Enabled wireless sidetone gain control (`0–5` discrete hardware steps on Cloud III Wireless; `-6` to `+6 dB` on Cloud III S Wireless).
- Added safe read-only and guarded sidetone probing support to `Ungenuity.Probe`.

### Fixed
- Persisted **EQ Bypass** state reliably across application restarts and profile switches.

## [1.1.0] - 2026-12-13

### Added
- Added USB HID support for **HyperX Cloud III Wireless** (`0x03F0:0x05B7`, `0x03F0:0x0C9D`) and **HyperX Cloud III S Wireless** (`0x03F0:0x06BE`, `0x03F0:0x02CC`), including live battery percentage, charging state, dongle Standby/Connected detection, auto power-off timer, voice prompts toggle (3 S), hardware mic-mute badge, and 10-band On-Device Hardware EQ (`±8 dB` on 3 S).
- Added shared Feature + Interrupt HID transport (`HidInterruptSession`) and driver-scoped `HeadsetAudioTarget` endpoint matching using immutable Core Audio `PKEY_DeviceInterface_FriendlyName` and dynamic `{ENDPOINT_GUID}` Equalizer APO scoping.
- Added opt-in HID packet trace logging (`--hid-trace`) and read-only `Ungenuity.Probe --dump` diagnostics.

## [1.0.0] - 2026-12-11

### Added
- Initial public Windows release supporting **HyperX Cloud III Wired** (`0x03F0:0x089D`) USB HID sidetone toggle and gain control.
- Fluent WPF-UI desktop dashboard with 10-band Equalizer APO playback EQ, RNNoise VST2 AI noise suppression, High-Pass filter, 3-band voice tone EQ, Windows Spatial Audio / HeSuVi switching, and atomic JSON profile persistence.
