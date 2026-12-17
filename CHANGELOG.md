# Changelog

All notable changes to **Ungenuity** are documented in this file.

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
