# Ungenuity

A lightweight, open-source **Windows & Linux** desktop utility for **HyperX USB & wireless headsets** built with C#, .NET 10, and **Avalonia 12** — replacing HyperX NGENUITY with native USB HID hardware controls, 10-band software EQ (**Equalizer APO** on Windows / **PipeWire** on Linux), RNNoise AI microphone noise cancellation, spatial audio & HeSuVi, global custom keybinds (Windows), and instant profile management.

Official **Windows `x64`** builds ship as an Inno Setup installer (`.exe`), and **Linux `x64`** builds ship as native `.deb`, `.rpm`, and `.pkg.tar.zst` packages on the [Releases](../../releases) page (with bundled RNNoise LADSPA plugin and automatic udev rules).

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

All 6 supported headsets work on **both Windows and Linux** with native USB HID controls, 10-band software EQ, microphone DSP (RNNoise, high-pass filter, 3-band voice EQ, live metering), and HeSuVi spatial audio — plus DTS Headphone:X / Windows Sonic and global custom keybinds on Windows:

| Model | VID:PID | Since | Native USB HID Controls |
|---|---|---|---|
| **HyperX Cloud III Wired** (USB Dongle) | `0x03F0:0x089D`, `0x03F0:0x03CC`, `0x03F0:0x0ACE` *(experimental)* | `v1.0.0` | Sidetone toggle, Sidetone gain (`-60` to `-6 dB`, perceptual curve) |
| **HyperX Cloud III Wireless** | `0x03F0:0x05B7`, `0x03F0:0x0C9D`, `0x03F0:0x0FCC` | `v1.1.0` | Live battery %, charging state, Standby/Connected detection, Sidetone toggle & gain (`0–5` steps), Auto Power-Off (`Off / 10 / 20 / 30 min`), hardware mic-mute status |
| **HyperX Cloud III S Wireless** | `0x03F0:0x06BE`, `0x03F0:0x02CC` | `v1.1.0` | Live battery %, charging state, Standby/Connected detection, Sidetone toggle & gain (`-6` to `+6 dB`), Auto Power-Off (`Off / 10 / 20 / 30 min`), Voice Prompts toggle, hardware mic-mute status, **10-band On-Device Hardware EQ (`±8 dB`)** |
| **HyperX Cloud Alpha Wireless** | `0x03F0:0x098D` | `v2.2.0` | Live battery % & USB-C charging state, Standby/Connected detection, Sidetone toggle (with wake restore), Auto Power-Off (`10 / 20 / 30 min`), Voice Prompts toggle, hardware mic-mute status, boom-mic attach/detach detection |
| **HyperX Cloud II Wireless (Kingston)** | `0x0951:0x1718` | `v2.4.0` | Live battery % & charging state, firmware version, Standby/Wake reconnect, interactive Sidetone ON/OFF, Auto Power-Off (`Off / 10 / 20 / 30 min`), live read-only hardware mic-mute & 7.1 Surround status indicators |
| **HyperX Cloud II Wireless (HP)** | `0x03F0:0x018B` | `v3.2.0` | Live battery % & charging state, Standby/Wake reconnect, interactive Sidetone ON/OFF with earcup sync, Auto Power-Off (`Off / 10 / 20 / 30 min`), live hardware mic-mute status, boom-mic attach/detach detection |

**Hardware Notes:**
- **Cloud III Wired:** The inline mic-mute switch and volume wheel on the 3.5 mm cable are analog and do not emit USB HID events. The 2026 revision (`0x03CC` / `0x0ACE`) does not include a bundled DTS:X hardware license (while HeSuVi, Windows Sonic, EQ, RNNoise, and personal Microsoft Store DTS Sound Unbound licenses all work).
- **Cloud III S Wireless:** Enabling **On-Device Hardware EQ** stores the 10-band curve in headset flash and automatically pauses software playback EQ (Equalizer APO on Windows / PipeWire playback EQ on Linux), leaving Spatial Audio / HeSuVi and Mic DSP active so EQ is never doubled. Because preamp isn't supported in Hardware EQ mode, the Preamp control locks without losing your saved Software EQ preamp value, and a one-click **Normalize EQ** button lowers all bands equally so the highest peak sits at `0.0 dB` (`-8.0 dB` limit).
- **Cloud Alpha Wireless:** Hardware sidetone is toggle-only over USB HID (`ON` / `OFF`, no hardware gain slider) and is automatically re-applied after headset power cycles.
- **Cloud II Wireless (Kingston `0951:1718` & HP `03F0:018B`):** Both revisions use binary toggle-only sidetone (`ON` / `OFF`, no hardware gain slider) and live hardware mic-mute status. **Kingston (`0951:1718`)** exposes firmware version and read-only 7.1 Surround status over USB HID; **HP (`03F0:018B`)** adds boom-mic attach/detach detection and earcup sidetone hold sync, with no hardware 7.1 HID toggle. Other unverified HP `03F0` sister PIDs are not enabled yet.
- **Firmware Updates:** Ungenuity intentionally does not perform headset or USB dongle firmware updates for safety. If HyperX releases a firmware update for your model, install HyperX NGENUITY (or HyperX's standalone updater) once to apply it, then uninstall it.

## Features

- **Cross-Platform Audio DSP (Windows & Linux):**
  - **Windows:** Powered by **Equalizer APO**, Core Audio, and SoundVolumeView — completely optional if you only need hardware HID controls, global Mic Mute / Sidetone keybinds, or **On-Device Hardware EQ**. Ungenuity runs cleanly without Equalizer APO installed and only notifies you if you enable Software EQ, Mic DSP, or HeSuVi.
  - **Linux:** Powered natively by **PipeWire + WirePlumber** via standalone managed `pipewire -c` filter-chain processes with live `pw-cli` parameter updates and zero-pause playback handoff — never modifies or restarts your system audio daemon.
- **10-Band Parametric Equalizer (Windows & Linux):** Interactive frequency curve and vertical sliders (`32 Hz – 16 kHz`) with smooth **`0.1 dB` fine-tuning**, click-to-type exact dB values (for bands and software preamp), double-click reset to `0.0 dB`, automatic negative preamp headroom to prevent clipping, and persistent **EQ Bypass** across restarts and profile switches.
- **Microphone DSP & Live Metering (Windows & Linux):** Master mic gain, **RNNoise** AI noise suppression (VST2 on Windows; bundled `librnnoise_ladspa.so` on Linux), configurable High-Pass rumble filter (`60–160 Hz`), 3-band voice tone EQ, mic preamp, and scoped live peak metering (active only while the Microphone tab is open to keep idle CPU near zero).
- **Spatial Audio & HeSuVi (Windows & Linux):** On Windows, switch between **Off**, **DTS Headphone:X**, **Windows Sonic**, and **HeSuVi** custom HRTF profiles. On Linux, toggle between **Off** and **HeSuVi** virtual surround via PipeWire convolution (`14-channel` or stereo `.wav` HRIRs). Audio endpoints match by hardware ID so settings survive display-language differences and USB port changes.
- **Global Custom Keybinds (Windows Only):** Background shortcuts powered by passive Win32 Raw Input (`RIDEV_INPUTSINK`) that work across apps and games without polling overhead. Bind single keys, up to two modifiers + one key (e.g., `Ctrl + Alt + D`), or universal mouse buttons (`Middle Click`, `Mouse4`, `Mouse5`) to **Toggle Mic Mute**, **Push-to-Mute Mic** (hold mode), **Toggle Sidetone**, **Toggle EQ Bypass**, **Toggle RNNoise**, and **Toggle Spatial Audio**. All shortcuts ship unbound by default and include a master/tray pause toggle plus optional synthesized PCM audio confirmation cues. *(Hidden on Linux.)*
- **Profiles, System Tray & Silent Startup (Windows & Linux):** Includes `Flat`, `Competitive FPS`, `Music`, and `Voice / Calls` presets plus custom profiles, automatic re-apply on USB reconnect/wake, hot-plug detection via **Reconnect**, single-instance window focus, and optional **Launch on Startup** with **Start minimized to system tray** (`--minimized`).
- **Built-In Updater:** Checks GitHub Releases automatically (toggleable, with **Skip** support). Installed Windows builds download and verify installers against `SHA256SUMS.txt` before performing a silent in-place upgrade; Linux and dev builds open the release page in your browser.

## Installation

### Windows `x64` (Inno Setup Installer)

1. Download and run **`Ungenuity-Setup-v3.1.0-win-x64.exe`** from the [Releases](../../releases) page.
2. Follow the setup wizard. It installs a single-file `Ungenuity.exe` and can optionally download and configure the companion Windows audio tools automatically:
   - **Equalizer APO** *(Software EQ & Mic DSP)* — Check your headset's **Playback** and **Microphone** devices when its Device Selector opens, then reboot if prompted.
   - **SoundVolumeView** *(Spatial Audio switching)* — Configured automatically.
   - **RNNoise** *(AI mic noise cancellation)* — Configured automatically.
3. Future upgrades and uninstalls keep your saved profiles and keybinds in `%AppData%\Ungenuity\` intact.

### Linux `x64` (Native Packages — PipeWire)

Download the package for your distribution from the [Releases](../../releases) page and install it:

- **Debian / Ubuntu / Pop!_OS (`.deb`):**
  ```bash
  sudo apt install ./ungenuity_3.1.0_amd64.deb
  ```
- **Fedora / Bazzite / RHEL / openSUSE (`.rpm`):**
  ```bash
  sudo dnf install ./ungenuity-3.1.0-1.x86_64.rpm
  ```
- **Arch Linux / CachyOS / EndeavourOS (`.pkg.tar.zst`):**
  ```bash
  sudo pacman -U ./ungenuity-3.1.0-1-x86_64.pkg.tar.zst
  ```

**Linux package notes:**
- Bundles `librnnoise_ladspa.so` (`v1.22`) under `/usr/lib/ungenuity/ladspa/` so it never conflicts with distro `noise-suppression-for-voice` packages in `/usr/lib/ladspa/`.
- Automatically installs `/usr/lib/udev/rules.d/60-ungenuity.rules` for non-root `/dev/hidraw` access to all 6 supported HyperX headsets (**unplug and replug** your headset or wireless dongle once after installing if it was already connected).
- Uses PipeWire + WirePlumber via standalone managed `pipewire -c` filter-chain processes without modifying or restarting your system daemon.
- User profiles and settings are stored in `~/.config/Ungenuity/` and preserved across package upgrades and removals.
- **Global Custom Keybinds** is currently **Windows-only** and hidden on Linux.

<details>
<summary>Manual Prerequisite Setup (Offline Windows Users)</summary>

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

[![Sponsor](https://img.shields.io/badge/Sponsor-GitHub_Sponsors-ea4aaa?logo=githubsponsors&logoColor=white)](https://github.com/sponsors/omarafifi-1)

### Verify Downloads & Windows SmartScreen

Because Ungenuity is an unsigned independent open-source release, **Windows Defender SmartScreen** may show an *"Unknown publisher"* prompt. You can verify every download against `SHA256SUMS.txt` on the [Releases](../../releases) page:

```powershell
Get-FileHash .\Ungenuity-Setup-v3.1.0-win-x64.exe -Algorithm SHA256
```

```bash
sha256sum -c SHA256SUMS.txt --ignore-missing
```

## Troubleshooting

- **Windows — Close HyperX NGENUITY completely:** Running NGENUITY alongside Ungenuity causes USB HID packet collisions and timeouts. Exit NGENUITY from the system tray and check Task Manager → **Details** to ensure `hxn-srv-communication-hub.exe` is not still running in the background.
- **Linux — Headset not detected after installing:** Unplug and replug your headset or wireless dongle once so `/usr/lib/udev/rules.d/60-ungenuity.rules` grants non-root `/dev/hidraw` access (or run `sudo udevadm control --reload-rules && sudo udevadm trigger`).
- **Linux — EQ, Mic DSP, or RNNoise inactive:** Ensure both PipeWire and WirePlumber are running in your user session (`systemctl --user status pipewire wireplumber`) and check **Settings & Setup** diagnostics (bundled RNNoise resolves automatically from `/usr/lib/ungenuity/ladspa/librnnoise_ladspa.so`).
- **Wireless headset stuck in `Standby` while audio plays:** After PC sleep or Windows Fast Startup, a wireless receiver's HID telemetry can occasionally stall. Unplugging and replugging the USB dongle for 5 seconds cold-resets the receiver.
- **Headset plugged in after launching Ungenuity:** Click **Reconnect** on the **Headset & Sidetone** page to re-scan USB devices without restarting the app.
- **Windows — Global Custom Keybinds not triggering:** All shortcuts ship unbound by default — confirm the action has a key or mouse button assigned, check that keybinds are not paused via the master or system-tray toggle, and verify your headset's microphone endpoint is detected for Mic Mute / Push-to-Mute.
- **Windows — Software EQ, Spatial Audio, or RNNoise has no effect:** Confirm Equalizer APO is attached to your headset's Playback and Microphone devices in its Device Selector, **Audio Enhancements** are enabled in `mmsys.cpl`, and **Settings & Setup** shows no missing includes.

## Help Test or Request Your HyperX Model

Want to report a firmware quirk or help add support for another HyperX USB/wireless headset?

1. **Open a GitHub Issue:**
   Share your exact HyperX headset model and USB `VID:PID` (from **Device Manager** on Windows or `lsusb` on Linux) in a GitHub Issue so we can coordinate a read-only diagnostic check or protocol verification.
2. **Capture HID Trace Logs:**
   Enable **Settings & Setup → HID Packet Trace Logging** (or launch with `--hid-trace`) to record timestamped `TX` / `RX` / `TIMEOUT` hex frames to `%AppData%\Ungenuity\hid-trace.log` (Windows) or `~/.config/Ungenuity/hid-trace.log` (Linux) (created immediately when enabled; off by default).
3. **Unsupported Models:**
   For headsets without public protocol docs, a short Wireshark/USBPcap capture taken while toggling settings in HyperX NGENUITY is usually enough to build and test a new driver.

## Roadmap

- **Additional HyperX USB & Wireless Headsets (Community-Driven):** Adding new models depends on real hardware dumps and testers — priority targets include Cloud Core Wireless, Cloud Flight / Flight S, Cloud Stinger Core / Stinger 2 Wireless, and Cloud II Wired (USB DAC).
- **Linux Global Keybinds (Future):** May be revisited once Wayland `org.freedesktop.portal.GlobalShortcuts` implementations stabilize across GNOME, KDE, and wlroots compositors.
- **Out of Scope:** Pure 3.5 mm analog headsets without a USB DAC or wireless dongle expose no USB HID interface and cannot be controlled over HID.

## Building & Packaging from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/) on Windows 10/11 (`x64`) or Linux (`x64`).

```bash
git clone [https://github.com/omarafifi-1/Ungenuity.git](https://github.com/omarafifi-1/Ungenuity.git)
cd Ungenuity
dotnet build Ungenuity.sln
dotnet test tests/Ungenuity.Tests/Ungenuity.Tests.csproj

# Run on Linux (net10.0)
dotnet run --project src/Ungenuity.App.Avalonia -f net10.0

# Run on Windows (net10.0-windows)
dotnet run --project src/Ungenuity.App.Avalonia -f net10.0-windows
```

*(On Windows, you can also run Windows-specific tests with `dotnet test tests/Ungenuity.Tests.Windows/Ungenuity.Tests.Windows.csproj`.)*

### Automated Release Builds

Versions are managed centrally in `Directory.Build.props` and kept in sync across the app, Inno Setup installer, `nfpm` Linux packaging, and release scripts. Tagged releases (`v*`) build Windows `.exe` and Linux `.deb` / `.rpm` / `.pkg.tar.zst` packages automatically via `.github/workflows/release.yml`.

```powershell
# Local Windows x64 build (unit tests, single-file publish, Inno Setup installer, SHA256SUMS.txt)
# Requires Inno Setup 6.6+ / 7 (ISCC.exe)
.\scripts\build-release.ps1 -Version 3.1.0
```

<details>
<summary>Manual Publish Commands &amp; Project Layout</summary>

```bash
# Windows x64 (single-file self-contained Ungenuity.exe)
dotnet publish src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release -f net10.0-windows -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=none

# Linux x64 (self-contained)
dotnet publish src/Ungenuity.App.Avalonia/Ungenuity.App.Avalonia.csproj -c Release -f net10.0 -r linux-x64 --self-contained true -p:DebugSymbols=false -p:DebugType=none
```

- `Directory.Build.props` — Single-source-of-truth MSBuild version metadata shared across projects, installer, and release scripts.
- `src/Ungenuity.Core` — Domain models, `HeadsetCapabilities`, `HeadsetAudioTarget`, keybind contracts, and driver/service interfaces.
- `src/Ungenuity.Presentation` — Shared cross-platform MVVM ViewModels and presentation services.
- `src/Ungenuity.Hardware.Hid` — HidSharp Feature & Interrupt transports (`HidInterruptSession`), Windows overlapped single-handle HID transport (`KingstonHidSession`), `FileHidTraceLogger`, `HeadsetDriverRegistry`, and HyperX drivers (`Cloud3Wired`, `Cloud3Wireless`, `Cloud3SWireless`, `CloudAlphaWireless`, `Cloud2WirelessKingston`, `Cloud2WirelessHp`).
- `src/Ungenuity.Audio.Windows` — Atomic Equalizer APO writer (`{ENDPOINT_GUID}` scoping), NAudio MTA COM dispatcher, synthesized PCM confirmation cues, locale-independent endpoint matching, `SpatialAudioService`, and JSON profile storage.
- `src/Ungenuity.Audio.Linux` — PipeWire / WirePlumber endpoint matching, standalone `pipewire -c` filter-chain DSP writer, live `pw-cli` updates, bundled RNNoise LADSPA resolver, HeSuVi convolution, and diagnostics.
- `src/Ungenuity.App.Avalonia` — Unified cross-platform Avalonia 12 desktop client (`win-x64` & `linux-x64`), passive Win32 Raw Input (`RIDEV_INPUTSINK`) global keybinds (Windows), system tray, and single-instance coordinator.
- `tests/Ungenuity.Tests` & `tests/Ungenuity.Tests.Windows` — Cross-platform and Windows unit, architecture-boundary, packaging, version-invariant, keybind, single-instance, and COM regression tests.
- `installer/Ungenuity.iss`, `packaging/linux/`, `scripts/build-release.ps1`, & `.github/workflows/release.yml` — Inno Setup Windows installer, `nfpm` Linux packaging (`.deb` / `.rpm` / `.pkg.tar.zst`), udev rules, desktop entry, and automated CI release pipeline.

</details>

## Third-Party Components & Attribution

Windows release builds do **not** bundle third-party binaries; optional companion tools installed via the Windows setup wizard are downloaded directly from their official maintainers. Linux packages (`.deb`, `.rpm`, `.pkg.tar.zst`) bundle the unmodified `librnnoise_ladspa.so` (`v1.22`) binary under `/usr/lib/ungenuity/ladspa/` with attribution in `/usr/share/doc/ungenuity/THIRD-PARTY-LICENSES.txt`:

- **Equalizer APO** — [`GPL-2.0-or-later`](https://sourceforge.net/projects/equalizerapo/)
- **RNNoise (`noise-suppression-for-voice`, VST2 & LADSPA)** — [`GPL-3.0-only`](https://github.com/werman/noise-suppression-for-voice)
- **NirSoft SoundVolumeView** — Freeware ([nirsoft.net](https://www.nirsoft.net/utils/sound_volume_view.html))

USB HID protocol constants in Ungenuity incorporate community reverse-engineering from [HyperHeadset](https://github.com/LennardKittner/HyperHeadset) (MIT), [HyperXWM](https://github.com/Icosane/HyperXWM) (MIT), [HaloBattery](https://github.com/HeyOkay/HaloBattery) (MIT), [cloud3s-web-control](https://github.com/nicolai-b/cloud3s-web-control) (MIT / Public Domain), and [HeadsetControl #486](https://github.com/Sapd/HeadsetControl/issues/486).

## Disclaimer & License

Ungenuity is an independent open-source project and is not affiliated with, endorsed by, or sponsored by HP Inc. or HyperX.

Licensed under the [GNU General Public License v3.0 (GPL-3.0)](LICENCE).
