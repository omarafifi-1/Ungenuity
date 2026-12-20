# Ungenuity

A lightweight, open-source cross-platform desktop utility (`v2.2.0`) for **HyperX USB & wireless headsets** built with C#, .NET 10, and **Avalonia 12** (with the legacy WPF-UI client retained as a Windows fallback) — replacing HyperX NGENUITY with full native USB HID controls across **HyperX Cloud III** (**Cloud III Wired**, **Cloud III Wireless**, **Cloud III S Wireless**) and **Cloud Alpha Wireless**, Equalizer APO DSP, RNNoise AI microphone noise cancellation, and instant profile switching.

`v2.2.0` ships official **Windows `x64`** release artifacts (`Ungenuity-Setup-v2.2.0-win-x64.exe` installer and `Ungenuity-v2.2.0-win-x64-portable.zip`), while **Linux `x64`** builds from source with native Avalonia UI and HidSharp USB HID controls using safe no-op host audio/DSP fallbacks ahead of Linux DSP packaging in `v2.x`.

## Screenshots

| Dashboard (Wireless) | Dashboard (Wired) |
|---|---|
| ![Ungenuity Wireless Dashboard](docs/screenshots/dashboard-wireless.png) | ![Ungenuity Wired Dashboard](docs/screenshots/dashboard-wired.png) |

<details>
<summary>More Screenshots (Equalizer, Microphone, Spatial Audio &amp; Headset)</summary>

| 10-Band Equalizer | Microphone &amp; Live Metering |
|---|---|
| ![10-Band Equalizer](docs/screenshots/sound-eq.png) | ![Microphone and Live Metering](docs/screenshots/microphone.png) |

| Spatial Audio (DTS:X / Sonic / HeSuVi) | Headset, Battery &amp; Sidetone |
|---|---|
| ![Spatial Audio](docs/screenshots/spatial-audio.png) | ![Headset and Sidetone](docs/screenshots/headset-sidetone.png) |

</details>

## Supported Headsets

All **HyperX Cloud III models** (**Cloud III Wired**, **Cloud III Wireless**, and **Cloud III S Wireless**) and **HyperX Cloud Alpha Wireless** are supported with full native USB HID controls:

| Model | VID:PID | Status | Hardware HID Controls |
|---|---|---|---|
| **HyperX Cloud III Wired** (USB Dongle) | `0x03F0:0x089D` | **Supported** (`v1.0.0+`) | Sidetone toggle, Sidetone gain (`-60` to `-6 dB`, `0–100%` perceptual curve) |
| **HyperX Cloud III Wireless** | `0x03F0:0x05B7`, `0x03F0:0x0C9D` | **Supported** (`v1.1.0+`) | Live battery %, charging state, dongle Standby/Connected detection, Sidetone toggle, Sidetone gain (`0–5` discrete hardware steps), Auto Power-Off timer, hardware mic-mute status badge |
| **HyperX Cloud III S Wireless** | `0x03F0:0x06BE`, `0x03F0:0x02CC` | **Supported** (`v1.1.0+`) | Live battery %, charging state, dongle Standby/Connected detection, Sidetone toggle, Sidetone gain (`-6` to `+6 dB`), Auto Power-Off timer, Voice Prompts toggle, hardware mic-mute status badge, 10-band On-Device Hardware EQ (`±8 dB`) |
| **HyperX Cloud Alpha Wireless** | `0x03F0:0x098D` | **Supported** (`v2.2.0+`) | Live battery % & USB-C charging state, dongle Standby/Connected detection, Sidetone toggle (with wake restore), Auto Power-Off timer (`10 / 20 / 30 min`), Voice Prompts toggle, physical mic-mute status badge, boom-mic attach/detach detection, software EQ & Spatial Audio via Equalizer APO |

**Model-Specific Hardware Notes:**
- **Cloud III Wired (`0x03F0:0x089D`):** The earcup mic-mute button and volume wheel are inline analog switches on the 3.5 mm cable rather than USB HID reports, so they do not emit HID state events.
- **Cloud III Wireless (`0x05B7` / `0x0C9D`):** Sidetone gain maps cleanly to discrete hardware steps `0–5` (`0x00..0x05`), confirmed on hardware alongside live battery, charging, standby, auto power-off, and mic-mute notifications.
- **Cloud III S Wireless (`0x06BE` / `0x02CC`):** Supports `-6` to `+6 dB` sidetone gain, voice prompts, and 10-band On-Device Hardware EQ (`±8 dB`). When **On-Device Hardware EQ** is enabled and connected, Ungenuity automatically pauses Equalizer APO's software playback 10-band EQ (leaving Spatial Audio / HeSuVi and Mic DSP active) so EQ is never applied twice.
- **Cloud Alpha Wireless (`0x03F0:0x098D`):** Supports live battery % and USB-C charging telemetry, toggle-only sidetone (automatically restored on headset wake), `10 / 20 / 30 min` auto power-off timer, voice prompts toggle, physical mic-mute status badge, and boom-mic attach/detach detection. Playback EQ and Spatial Audio are provided via Equalizer APO.

## Features (`v2.2.0`)

- **Studio Dark Bento UI (Avalonia 12) & Dynamic Battery Telemetry:** Interactive 10-band parametric EQ curve and vertical sliders (`32 Hz – 16 kHz`), automatic negative preamp headroom, persistent **EQ Bypass** state across restarts and profile switches, and a dynamic proportional `BatteryIconControl` with charging indicator in the top status bar for wireless models — with reliable in-band reconnect recovery when switching between Bluetooth and 2.4 GHz Adapter mode.
- **Optional Equalizer APO for Hardware-EQ Headsets:** Equalizer APO is completely optional when using onboard **On-Device Hardware EQ** (e.g., Cloud III S Wireless) or non-APO profiles. When APO isn't installed and no APO-dependent feature is enabled, Ungenuity silently skips APO writes, shows a neutral **`Not Installed (Optional)`** status, and only displays a non-spammy inline notice if you actively enable Software EQ, RNNoise/Mic DSP, or HeSuVi.
- **Scoped Live Mic Metering & AI DSP (Windows):** Master mic volume, **RNNoise** VST2 noise suppression, configurable High-Pass rumble filter (`60–160 Hz`), 3-band voice tone EQ, mic preamp, and **scoped WASAPI live peak metering** (active only while the Microphone tab is open to minimize idle CPU/audio overhead).
- **Spatial Audio Switching (Windows):** Switch between **Off**, **DTS Headphone:X**, **Windows Sonic**, and **HeSuVi** custom HRTF convolution profiles using immutable Core Audio `PKEY_DeviceInterface_FriendlyName` matching and dynamic Equalizer APO `Device: {ENDPOINT_GUID}` scoping — immune to `Speakers` vs. `Headphones` naming, display language, or USB port changes.
- **Profiles, Silent Auto-Startup & Single-Instance Guard:** Ships with `Flat`, `Competitive FPS`, `Music`, and `Voice / Calls` presets, custom profile CRUD, automatic re-apply on USB reconnect/wake, native tray icon (3-bar monochrome silhouette), cross-platform single-instance focus restoration (Windows `Mutex` + `EventWaitHandle`; Linux exclusive lock file + Unix domain socket IPC), `PerMonitorV2` DPI awareness, and optional **Launch on Startup** with a **`Start minimized to system tray`** (`--minimized`) toggle that launches silently without flashing a window or taskbar icon.
- **Built-In Update Checker & Safe In-App Updater:** Checks GitHub Releases automatically ~10 seconds after startup (toggleable) or manually in **Settings & Setup**, with persisted **Skip** support. Installed Windows builds download and verify `Ungenuity-Setup-vX.Y.Z-win-x64.exe` against `SHA256SUMS.txt` with a live progress bar and phase labels, then run a silent in-place upgrade and relaunch automatically; portable and Linux builds open the release page in your default browser.
- **Single-File Distribution & Zero-Config Tool Detection:** Ships as a single-file self-contained `Ungenuity.exe` (zero loose runtime DLL clutter) with a native dark-mode Inno Setup installer, automatic zero-config detection of installer-placed `Tools\SoundVolumeView\SoundVolumeView.exe`, Equalizer APO, and RNNoise VST2 plugins, and seamless upgrades that preserve `%AppData%\Ungenuity\` profiles and cleanly replace legacy `CloudControl` / WPF Windows startup entries.
- **Cross-Platform Behavior (Windows & Linux):** On Windows, Ungenuity runs the full HID + Core Audio + Equalizer APO + Spatial Audio stack. On Linux (`WmClass = ungenuity`), the native Avalonia UI and HidSharp USB HID drivers run directly with safe no-op host audio/DSP fallbacks.

## Roadmap

Ungenuity is architected around capability-gated drivers (`IHeadsetDriver`, `HeadsetCapabilities`), shared Feature + Interrupt HID transports (`HidInterruptSession`), shared `Ungenuity.Presentation` ViewModels, and driver-scoped `HeadsetAudioTarget` endpoints—so new headsets and host audio backends can be added without modifying UI code.

- **Phase 1 — Linux Host DSP & Packaging (`v2.x`):**
  Explore PipeWire / EasyEffects integration for host-side EQ and RNNoise mic DSP on Linux alongside `.deb` / AppImage packaging.
- **Phase 2 — High-Demand HyperX USB / Wireless Headsets:**
  Prioritize models that have documented open-source USB HID protocols (e.g., via `HeadsetControl`, Linux `hid`, `HyperHeadset`, and community captures):
  - HyperX Cloud II Wireless & Cloud II Core Wireless
  - HyperX Cloud Flight & Cloud Flight S
  - HyperX Cloud Stinger Core Wireless & Cloud Stinger 2 Wireless
  - HyperX Cloud II Wired (USB DAC) & Cloud Revolver S (where USB HID controls exist)
- **Phase 3 — Any Other USB HyperX Headset (Community-Driven):**
  Because the maintainer only owns the Cloud III Wired, adding other models depends on real hardware dumps and testers—any USB or wireless HyperX headset can be supported once its `VID:PID`, HID report descriptors, and opcodes are captured.
- **Pure 3.5 mm Analog Headsets (Out of Scope for HID):**
  Headsets connected purely over 3.5 mm analog jacks without a USB DAC or wireless dongle expose no USB HID interface, so hardware battery, sidetone, and auto power-off cannot be controlled in software.

## Help Test or Request Your HyperX Model

All Cloud III models are supported; if you encounter a firmware revision quirk or want to add another HyperX USB/wireless headset:

1. **Run the Read-Only Diagnostic Dump:**
   Run `Ungenuity.Probe.exe --dump` (alias `--diagnose`) with your headset/dongle connected and paste the output into a GitHub Issue. It is strictly **read-only** and prints:
   - Detected HP/HyperX (`VID 0x03F0`) HID interfaces (`PID`, `UsagePage`, `Usage`, report lengths, and declared Report IDs). *(Note: `Ungenuity.Probe` currently scans `0x03F0`; for older Kingston-era `VID 0x0951` headsets, please also include the `VID:PID` from Device Manager.)*
   - Active Windows playback & capture endpoints matching `HyperX` or `Cloud` (`FriendlyName`, `InterfaceName` from `PKEY_DeviceInterface_FriendlyName`, and extracted `EndpointGuid`).
   - Safe read-only `GET` TX/RX hex replies for attached Cloud III models.
2. **Capture Trace Logs (Troubleshooting):**
   Launch Ungenuity with `--hid-trace` (or toggle **Settings & Setup → HID packet trace logging**) to record timestamped `TX ->` / `RX <-` / `TIMEOUT` hex frames to `%AppData%\Ungenuity\hid-trace.log` (disabled by default).
3. **Capture Unknown Protocols (Unsupported Models):**
   For models without existing public protocol documentation, a short Wireshark/USBPcap capture taken while toggling settings in HyperX NGENUITY is usually enough to build and test a new driver.

## Troubleshooting

- **Wireless headset stuck in `Standby` while playing audio:** After PC sleep or Windows Fast Startup, some wireless receivers can occasionally stay in a stale state. Unplugging and replugging the USB wireless dongle for 5 seconds resets the receiver.

## Installation & Prerequisites

### Option A — Windows Installer (Recommended)

1. Download and run **`Ungenuity-Setup-v2.2.0-win-x64.exe`** from the [Releases](../../releases) page.
2. Follow the setup wizard — it installs Ungenuity and offers to automatically download and set up the optional audio tools for you:
   - **Equalizer APO** *(EQ & Mic DSP)* — When its Device Selector opens at the end, check your headset's **Playback** and **Microphone** devices and reboot if prompted.
   - **SoundVolumeView** *(Spatial Audio switching)* — Set up automatically.
   - **RNNoise** *(AI mic noise cancellation)* — Set up automatically.
3. Upgrading or uninstalling later keeps all your saved profiles intact.

### Option B — Portable ZIP

1. Download **`Ungenuity-v2.2.0-win-x64-portable.zip`** from the [Releases](../../releases) page (contains `Ungenuity.exe`, `LICENSE`, and `PORTABLE.txt`).
2. Extract the archive to any user-writable folder (e.g., `C:\Tools\Ungenuity\`) and run `Ungenuity.exe`.

### Manual Prerequisite Setup (Portable / Offline Users)

If you use the portable archive or install prerequisites manually:

1. **Equalizer APO (Windows — Required for Software EQ, HeSuVi & Mic DSP):**
   - Install [Equalizer APO 1.4.2](https://sourceforge.net/projects/equalizerapo/files/1.4.2/) and attach it in its Device Selector to your headset's playback (**Headphones** or **Speakers**) and **Microphone** endpoints (e.g., `HyperX Cloud III`, `HyperX Cloud III Wireless`, `HyperX Cloud III S Wireless`, or `HyperX Cloud Alpha Wireless`), then reboot.
   - In Windows Sound settings (`mmsys.cpl`), ensure **Audio Enhancements → Device Default Effects** is enabled on both devices, and set both Playback (**24-bit, 48,000 Hz**) and Microphone (**48,000 Hz**) formats for full Spatial Audio and RNNoise compatibility.
   - Launch Ungenuity → **Settings & Setup** → click **Fix Includes** (if prompted) to link `ungenuity_playback.txt` and `ungenuity_mic.txt`.
2. **RNNoise VST2 Plugin (Windows, Optional — AI Noise Suppression):**
   - Download `win-rnnoise.zip` (`v1.22`) from [werman/noise-suppression-for-voice](https://github.com/werman/noise-suppression-for-voice/releases/tag/v1.22).
   - Copy the 64-bit VST2 DLL (`rnnoise_mono.dll`, or `rnnoise_stereo.dll` if your mic is set to 2-channel) into `C:\Program Files\EqualizerAPO\VSTPlugins\`.
3. **SoundVolumeView & DTS Sound Unbound (Windows, Optional — In-App Spatial Audio Switching):**
   - Download 64-bit `soundvolumeview-x64.zip` from [NirSoft](https://www.nirsoft.net/utils/sound_volume_view.html).
   - Extract the package into `Tools\SoundVolumeView\` next to `Ungenuity.exe` (`<folder>\Tools\SoundVolumeView\SoundVolumeView.exe`), or browse to `SoundVolumeView.exe` in **Settings & Setup**.
   - For DTS Headphone:X, install **DTS Sound Unbound** from the Microsoft Store once with the headset plugged in to activate your headset's hardware license.

### Verify Downloads & Windows SmartScreen Notice

Because Ungenuity is an independent, unsigned open-source Windows release, **Windows Defender SmartScreen** may display an *"Unknown publisher"* warning on initial release until download reputation builds. You can verify every release file against `SHA256SUMS.txt` from the [Releases](../../releases) page using PowerShell:

```powershell
Get-FileHash .\Ungenuity-Setup-v2.2.0-win-x64.exe, .\Ungenuity-v2.2.0-win-x64-portable.zip -Algorithm SHA256
```

Compare the output hashes (case-insensitive) against the matching lines in `SHA256SUMS.txt`.

## Building, Testing & Packaging from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/) on Windows 10/11 (`x64`) or Linux (`x64`).

```powershell
git clone https://github.com/omarafifi-1/Ungenuity.git
cd Ungenuity
dotnet build Ungenuity.sln
dotnet vstest tests/Ungenuity.Tests/bin/Debug/net10.0-windows/Ungenuity.Tests.dll
dotnet run --project src/Ungenuity.App.Avalonia
```

*(Pass `--gallery` to inspect the standalone Design System Gallery, or run `dotnet run --project src/Ungenuity.App` for the legacy Windows WPF fallback.)*

### Automated Release Build (Windows `x64`)

```powershell
# Full gated release build (runs tests, single-file publish, portable ZIP, Inno Setup installer, SHA256SUMS.txt)
# Requires Inno Setup 6.6+ / 7 (ISCC.exe)
.\scripts\build-release.ps1 -Version 2.2.0
```

### Manual Publish Targets

```powershell
# Windows x64 (single-file self-contained Ungenuity.exe)
dotnet publish src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release -f net10.0-windows -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=none

# Linux x64 (framework-dependent)
dotnet publish src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release -f net10.0 -r linux-x64 --self-contained false
```

## Architecture & Project Layout

- `src/Ungenuity.Core` — Zero-dependency domain models, `HeadsetCapabilities`, `HeadsetAudioTarget`, and driver/service contracts.
- `src/Ungenuity.Presentation` — Cross-platform MVVM ViewModels and presentation services shared across UI frontends.
- `src/Ungenuity.Hardware.Hid` — HidSharp Feature & Interrupt transports (`HidInterruptSession`), `FileHidTraceLogger`, `HeadsetDriverRegistry`, `Cloud3WiredDriver`, `Cloud3WirelessDriver`, `Cloud3SWirelessDriver`, and `CloudAlphaWirelessDriver`.
- `src/Ungenuity.Audio.Windows` — Atomic Equalizer APO writer with dynamic `{ENDPOINT_GUID}` scoping, dedicated MTA COM dispatcher for NAudio, `PKEY_DeviceInterface_FriendlyName`-backed `HeadsetEndpointMatcher`, `SpatialAudioService`, and JSON profile persistence.
- `src/Ungenuity.App.Avalonia` — Flagship cross-platform Avalonia 12 MVVM desktop client (`win-x64` & `linux-x64`), native system tray, brand icon assets, and single-instance coordinator.
- `src/Ungenuity.App` — Legacy WPF-UI 4.3.0 Windows desktop client retained as a fallback.
- `tools/Ungenuity.Probe` — CLI diagnostic tool for enumerating HID collections, probing vendor reports, and generating read-only `--dump` community reports.
- `tools/Ungenuity.UiSnapshots` — Headless Skia UI snapshot renderer and multi-resolution brand icon generator.
- `tests/Ungenuity.Tests` — Unit, architecture-boundary, single-instance, and STA/MTA COM regression tests.
- `installer/Ungenuity.iss` — Native dark-mode Inno Setup download-on-demand Windows installer.
- `scripts/build-release.ps1` — Automated test-gated release packager (single-file publish, portable ZIP, Inno Setup build, and `SHA256SUMS.txt`).

## Third-Party Components & Licenses

Ungenuity does **not** bundle or redistribute third-party binaries inside this repository or its release archives. When you opt into optional audio dependencies during installation, the Inno Setup installer downloads unmodified official upstream packages directly from their maintainers:

- **Equalizer APO** — Licensed under [`GPL-2.0-or-later`](https://sourceforge.net/projects/equalizerapo/)
- **RNNoise VST (`noise-suppression-for-voice`)** — Licensed under [`GPL-3.0-only`](https://github.com/werman/noise-suppression-for-voice)
- **NirSoft SoundVolumeView** — Freeware ([nirsoft.net](https://www.nirsoft.net/utils/sound_volume_view.html))

## Protocol Attribution

USB HID protocol constants and packet specifications documented in [docs/PROTOCOL.md](docs/PROTOCOL.md) incorporate community reverse-engineering from:
- [HyperHeadset](https://github.com/LennardKittner/HyperHeadset) (MIT)
- [HyperXWM](https://github.com/Icosane/HyperXWM) (MIT)
- [HaloBattery](https://github.com/HeyOkay/HaloBattery) (MIT)
- [cloud3s-web-control](https://github.com/nicolai-b/cloud3s-web-control) (MIT / Public Domain)
- [HeadsetControl #486](https://github.com/Sapd/HeadsetControl/issues/486)

## Disclaimer

Ungenuity is an independent open-source project and is not affiliated with, endorsed by, or sponsored by HP Inc. or HyperX.

## License

Licensed under the [GNU General Public License v3.0 (GPL-3.0)](LICENCE).
