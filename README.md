# Ungenuity

A lightweight, open-source desktop utility for **HyperX USB & wireless headsets** built with C#, .NET 10, and **Avalonia 12** — replacing HyperX NGENUITY with native USB HID hardware controls, 10-band Equalizer APO DSP, RNNoise AI microphone noise cancellation, spatial audio switching, global custom keybinds, and instant profile management.

Official **Windows `x64`** builds ship as an installer and portable ZIP on the [Releases](../../releases) page. **Linux `x64`** builds from source with the native Avalonia UI and USB HID controls (host audio/DSP integrations are planned).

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

All supported headsets include software 10-band EQ, mic DSP, spatial audio, and global custom keybinds on Windows (via Equalizer APO, Core Audio & SoundVolumeView) alongside native USB HID controls:

| Model | VID:PID | Since | Native USB HID Controls |
|---|---|---|---|
| **HyperX Cloud III Wired** (USB Dongle) | `0x03F0:0x089D` | `v1.0.0` | Sidetone toggle, Sidetone gain (`-60` to `-6 dB`, perceptual curve) |
| **HyperX Cloud III Wireless** | `0x03F0:0x05B7`, `0x03F0:0x0C9D` | `v1.1.0` | Live battery %, charging state, Standby/Connected detection, Sidetone toggle & gain (`0–5` steps), Auto Power-Off (`Off / 10 / 20 / 30 min`), hardware mic-mute status |
| **HyperX Cloud III S Wireless** | `0x03F0:0x06BE`, `0x03F0:0x02CC` | `v1.1.0` | Live battery %, charging state, Standby/Connected detection, Sidetone toggle & gain (`-6` to `+6 dB`), Auto Power-Off (`Off / 10 / 20 / 30 min`), Voice Prompts toggle, hardware mic-mute status, **10-band On-Device Hardware EQ (`±8 dB`)** |
| **HyperX Cloud Alpha Wireless** | `0x03F0:0x098D` | `v2.2.0` | Live battery % & USB-C charging state, Standby/Connected detection, Sidetone toggle (with wake restore), Auto Power-Off (`10 / 20 / 30 min`), Voice Prompts toggle, hardware mic-mute status, boom-mic attach/detach detection |
| **HyperX Cloud II Wireless (Kingston)** | `0x0951:0x1718` | `v2.4.0` | Live battery % & charging state, firmware version, Standby/Wake reconnect, interactive Sidetone ON/OFF, Auto Power-Off (`Off / 10 / 20 / 30 min`), live read-only hardware mic-mute & 7.1 Surround status indicators |

**Hardware Notes:**
- **Cloud III Wired:** The inline mic-mute switch and volume wheel on the 3.5 mm cable are analog and do not emit USB HID events.
- **Cloud III S Wireless:** Enabling **On-Device Hardware EQ** stores the 10-band curve in headset flash and automatically pauses Equalizer APO's software playback EQ (leaving Spatial Audio / HeSuVi and Mic DSP active) so EQ is never doubled.
- **Cloud Alpha Wireless:** Hardware sidetone is toggle-only over USB HID (`ON` / `OFF`, no hardware gain slider) and is automatically re-applied after headset power cycles.
- **Cloud II Wireless (Kingston `0951:1718`):** Covers the **Kingston `0951:1718`** revision (newer HP `03F0` DTS revisions use a different protocol). Hardware sidetone is binary `ON` / `OFF` over USB HID (no hardware gain slider), while 7.1 Surround and hardware mic mute are live read-only status indicators driven by the earcup buttons.

## Features

- **Global Custom Keybinds (Windows):** Background shortcuts powered by passive Win32 Raw Input (`RIDEV_INPUTSINK`) that work across apps and games without polling overhead. Bind single keys, up to two modifiers + one key (e.g., `Ctrl + Alt + D`), or universal mouse buttons (`Middle Click`, `Mouse4`, `Mouse5`) to **Toggle Mic Mute** (Core Audio endpoint), **Push-to-Mute Mic** (hold mode), **Toggle Sidetone**, **Toggle EQ Bypass**, **Toggle RNNoise**, and **Toggle Spatial Audio**. All shortcuts ship unbound by default and include a master/tray pause toggle plus optional synthesized PCM audio confirmation cues.
- **10-Band Parametric Equalizer:** Interactive frequency curve and vertical sliders (`32 Hz – 16 kHz`), automatic negative preamp headroom to prevent clipping, and persistent **EQ Bypass** across restarts and profile switches.
- **Optional Equalizer APO:** Completely optional if you only need hardware HID controls, global Mic Mute / Sidetone keybinds, or **On-Device Hardware EQ** (e.g., Cloud III S Wireless). Ungenuity runs cleanly without Equalizer APO installed and only notifies you if you turn on Software EQ, Mic DSP, or HeSuVi.
- **Microphone DSP & Live Metering (Windows):** Master mic gain, **RNNoise** AI noise suppression, configurable High-Pass rumble filter (`60–160 Hz`), 3-band voice tone EQ, mic preamp, and scoped live peak metering (active only while the Microphone tab is open to keep idle CPU near zero).
- **Spatial Audio Switching (Windows):** Switch between **Off**, **DTS Headphone:X**, **Windows Sonic**, and **HeSuVi** custom HRTF profiles. Audio endpoints match by hardware interface ID and endpoint GUID, so settings survive Windows display-language differences, `Headphones` vs. `Speakers` naming, and USB port changes.
- **Profiles, System Tray & Silent Startup:** Includes `Flat`, `Competitive FPS`, `Music`, and `Voice / Calls` presets plus custom profiles, automatic re-apply on USB reconnect/wake, hot-plug detection via **Reconnect**, single-instance window focus, a system-tray pause toggle for keybinds, and optional **Launch on Startup** with **Start minimized to system tray** (`--minimized`).
- **Built-In Updater:** Checks GitHub Releases automatically (toggleable, with **Skip** support). Installed Windows builds download and verify installers against `SHA256SUMS.txt` before performing a silent in-place upgrade; portable and Linux builds open the release page in your browser.

## Installation

### Option A — Windows Installer (Recommended)

1. Download and run **`Ungenuity-Setup-v2.4.0-win-x64.exe`** from the [Releases](../../releases) page.
2. Follow the setup wizard. It installs a single-file `Ungenuity.exe` and can optionally download and configure the companion Windows audio tools automatically:
   - **Equalizer APO** *(Software EQ & Mic DSP)* — Check your headset's **Playback** and **Microphone** devices when its Device Selector opens, then reboot if prompted.
   - **SoundVolumeView** *(Spatial Audio switching)* — Configured automatically.
   - **RNNoise** *(AI mic noise cancellation)* — Configured automatically.
3. Future upgrades and uninstalls keep your saved profiles and keybinds in `%AppData%\Ungenuity\` intact.

### Option B — Portable ZIP

1. Download **`Ungenuity-v2.4.0-win-x64-portable.zip`** from the [Releases](../../releases) page.
2. Extract to any user-writable folder (e.g., `C:\Tools\Ungenuity\`) and run `Ungenuity.exe`.

<details>
<summary>Manual Prerequisite Setup (Portable / Offline Windows Users)</summary>

1. **Equalizer APO (Optional — Required for Software EQ, HeSuVi & Mic DSP):**
   - Install [Equalizer APO 1.4.2](https://sourceforge.net/projects/equalizerapo/files/1.4.2/) and attach it in its Device Selector to your headset's playback and microphone devices, then reboot.
   - In Windows Sound settings (`mmsys.cpl`), ensure **Audio Enhancements → Device Default Effects** is enabled on both devices, and set Playback (**24-bit, 48,000 Hz**) and Microphone (**48,000 Hz**) for full Spatial Audio and RNNoise compatibility.
   - Open Ungenuity → **Settings & Setup** → click **Fix Includes** (if prompted) to link `ungenuity_playback.txt` and `ungenuity_mic.txt`.
2. **RNNoise VST2 Plugin (Optional — AI Noise Suppression):**
   - Download `win-rnnoise.zip` (`v1.22`) from [werman/noise-suppression-for-voice](https://github.com/werman/noise-suppression-for-voice/releases/tag/v1.22).
   - Copy `rnnoise_mono.dll` (or `rnnoise_stereo.dll` if your mic runs in 2-channel mode) into `C:\Program Files\EqualizerAPO\VSTPlugins\`.
3. **SoundVolumeView & DTS Sound Unbound (Optional — In-App Spatial Audio Switching):**
   - Download 64-bit `soundvolumeview-x64.zip` from [NirSoft](https://www.nirsoft.net/utils/sound_volume_view.html) and extract it into `Tools\SoundVolumeView\` next to `Ungenuity.exe` (or browse to it in **Settings & Setup**).
   - For DTS Headphone:X, install **DTS Sound Unbound** from the Microsoft Store once with your headset connected to activate its hardware license.

</details>

### Verify Downloads & Windows SmartScreen

Because Ungenuity is an unsigned independent open-source release, **Windows Defender SmartScreen** may show an *"Unknown publisher"* prompt. You can verify every download against `SHA256SUMS.txt` on the [Releases](../../releases) page:

```powershell
Get-FileHash .\Ungenuity-Setup-v2.4.0-win-x64.exe, .\Ungenuity-v2.4.0-win-x64-portable.zip -Algorithm SHA256
```

## Troubleshooting

- **Close HyperX NGENUITY completely:** Running NGENUITY alongside Ungenuity causes USB HID packet collisions and timeouts. Exit NGENUITY from the system tray and check Task Manager → **Details** to ensure `hxn-srv-communication-hub.exe` is not still running in the background.
- **Wireless headset stuck in `Standby` while audio plays:** After PC sleep or Windows Fast Startup, a wireless receiver's HID telemetry can occasionally stall. Unplugging and replugging the USB dongle for 5 seconds cold-resets the receiver.
- **Headset plugged in after launching Ungenuity:** Click **Reconnect** on the **Headset & Sidetone** page to re-scan USB devices without restarting the app.
- **Global Custom Keybinds not triggering:** All shortcuts ship unbound by default—confirm the action has a key or mouse button assigned, check that keybinds are not paused via the master or system-tray toggle, and verify your headset's microphone endpoint is detected for Mic Mute / Push-to-Mute.
- **Software EQ, Spatial Audio, or RNNoise has no effect:** Confirm Equalizer APO is attached to your headset's Playback and Microphone devices in its Device Selector, **Audio Enhancements** are enabled in `mmsys.cpl`, and **Settings & Setup** shows no missing includes.

## Help Test or Request Your HyperX Model

Want to report a firmware quirk or help add support for another HyperX USB/wireless headset?

1. **Open a GitHub Issue:**
   Share your exact HyperX headset model (and USB `VID:PID` from Device Manager, if known) in a GitHub Issue so we can coordinate a read-only diagnostic check or protocol verification.
2. **Capture HID Trace Logs:**
   Enable **Settings & Setup → HID Trace Logging** (or launch with `--hid-trace`) to record timestamped `TX` / `RX` / `TIMEOUT` hex frames to `%AppData%\Ungenuity\hid-trace.log` (created immediately when enabled; off by default).
3. **Unsupported Models:**
   For headsets without public protocol docs, a short Wireshark/USBPcap capture taken while toggling settings in HyperX NGENUITY is usually enough to build and test a new driver.

## Roadmap

- **Additional HyperX USB & Wireless Headsets (Community-Driven):** Adding new models depends on real hardware dumps and testers—priority targets include **Cloud II Wireless (HP `03F0` DTS revision)**, Cloud Core Wireless, Cloud Flight / Flight S, Cloud Stinger Core / Stinger 2 Wireless, and Cloud II Wired (USB DAC).
- **Linux Host DSP & Packaging:** PipeWire / EasyEffects integration for host-side EQ and RNNoise mic DSP alongside `.deb` / AppImage releases.
- **Out of Scope:** Pure 3.5 mm analog headsets without a USB DAC or wireless dongle expose no USB HID interface and cannot be controlled over HID.

## Building & Packaging from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/) on Windows 10/11 (`x64`) or Linux (`x64`).

```powershell
git clone [https://github.com/omarafifi-1/Ungenuity.git](https://github.com/omarafifi-1/Ungenuity.git)
cd Ungenuity
dotnet build Ungenuity.sln
dotnet vstest tests/Ungenuity.Tests/bin/Debug/net10.0-windows/Ungenuity.Tests.dll
dotnet run --project src/Ungenuity.App.Avalonia
```

### Automated Release Build (Windows `x64`)

Versions are managed centrally in `Directory.Build.props` and picked up by the app, Inno Setup installer, and release packager:

```powershell
# Runs unit tests, single-file publish, portable ZIP, Inno Setup installer, and SHA256SUMS.txt
# Requires Inno Setup 6.6+ / 7 (ISCC.exe)
.\scripts\build-release.ps1 -Version 2.4.0
```

<details>
<summary>Manual Publish Commands &amp; Project Layout</summary>

```powershell
# Windows x64 (single-file self-contained Ungenuity.exe)
dotnet publish src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release -f net10.0-windows -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=none

# Linux x64 (framework-dependent)
dotnet publish src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release -f net10.0-windows -r linux-x64 --self-contained false
```

- `Directory.Build.props` — Single-source-of-truth MSBuild version metadata shared across projects, installer, and release scripts.
- `src/Ungenuity.Core` — Domain models, `HeadsetCapabilities`, `HeadsetAudioTarget`, keybind contracts, and driver/service interfaces.
- `src/Ungenuity.Presentation` — Shared cross-platform MVVM ViewModels and presentation services.
- `src/Ungenuity.Hardware.Hid` — HidSharp Feature & Interrupt transports (`HidInterruptSession`), Windows overlapped single-handle HID transport (`KingstonHidSession`), `FileHidTraceLogger`, `HeadsetDriverRegistry`, and HyperX drivers (`Cloud3Wired`, `Cloud3Wireless`, `Cloud3SWireless`, `CloudAlphaWireless`, `Cloud2WirelessKingston`).
- `src/Ungenuity.Audio.Windows` — Atomic Equalizer APO writer (`{ENDPOINT_GUID}` scoping), NAudio MTA COM dispatcher, synthesized PCM confirmation cues, locale-independent endpoint matching, `SpatialAudioService`, and JSON profile storage.
- `src/Ungenuity.App.Avalonia` — Primary cross-platform Avalonia 12 desktop client (`win-x64` & `linux-x64`), passive Win32 Raw Input (`RIDEV_INPUTSINK`) global keybinds, system tray, and single-instance coordinator.
- `src/Ungenuity.App` — Legacy WPF Windows client retained as a fallback.
- `tests/Ungenuity.Tests` — Unit, architecture-boundary, version-invariant, keybind, single-instance, and COM regression tests.
- `installer/Ungenuity.iss` & `scripts/build-release.ps1` — Inno Setup installer and test-gated release packager.

</details>

## Third-Party Components & Attribution

Ungenuity does **not** bundle third-party binaries in this repository or its release archives. Optional companion tools installed via the Windows setup wizard are downloaded directly from their official maintainers:

- **Equalizer APO** — [`GPL-2.0-or-later`](https://sourceforge.net/projects/equalizerapo/)
- **RNNoise VST (`noise-suppression-for-voice`)** — [`GPL-3.0-only`](https://github.com/werman/noise-suppression-for-voice)
- **NirSoft SoundVolumeView** — Freeware ([nirsoft.net](https://www.nirsoft.net/utils/sound_volume_view.html))

USB HID protocol constants in Ungenuity incorporate community reverse-engineering from [HyperHeadset](https://github.com/LennardKittner/HyperHeadset) (MIT), [HyperXWM](https://github.com/Icosane/HyperXWM) (MIT), [HaloBattery](https://github.com/HeyOkay/HaloBattery) (MIT), [cloud3s-web-control](https://github.com/nicolai-b/cloud3s-web-control) (MIT / Public Domain), and [HeadsetControl #486](https://github.com/Sapd/HeadsetControl/issues/486).

[![Sponsor](https://img.shields.io/badge/Sponsor-GitHub_Sponsors-ea4aaa?logo=githubsponsors&logoColor=white)](https://github.com/sponsors/omarafifi-1)

## Disclaimer & License

Ungenuity is an independent open-source project and is not affiliated with, endorsed by, or sponsored by HP Inc. or HyperX.

Licensed under the [GNU General Public License v3.0 (GPL-3.0)](LICENCE).
