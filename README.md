# Ungenuity

A lightweight, open-source desktop utility for **HyperX USB & wireless headsets** built with C#, .NET 10, and **Avalonia 12** — replacing HyperX NGENUITY with native USB HID hardware controls, 10-band Equalizer APO DSP, RNNoise AI microphone noise cancellation, spatial audio switching, and instant profile management.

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

All supported headsets include software 10-band EQ, mic DSP, and spatial audio on Windows (via Equalizer APO & SoundVolumeView) alongside native USB HID controls:

| Model | VID:PID | Since | Native USB HID Controls |
|---|---|---|---|
| **HyperX Cloud III Wired** (USB Dongle) | `0x03F0:0x089D` | `v1.0.0` | Sidetone toggle, Sidetone gain (`-60` to `-6 dB`, perceptual curve) |
| **HyperX Cloud III Wireless** | `0x03F0:0x05B7`, `0x03F0:0x0C9D` | `v1.1.0` | Live battery %, charging state, Standby/Connected detection, Sidetone toggle & gain (`0–5` steps), Auto Power-Off (`Off / 10 / 20 / 30 min`), hardware mic-mute status |
| **HyperX Cloud III S Wireless** | `0x03F0:0x06BE`, `0x03F0:0x02CC` | `v1.1.0` | Live battery %, charging state, Standby/Connected detection, Sidetone toggle & gain (`-6` to `+6 dB`), Auto Power-Off (`Off / 10 / 20 / 30 min`), Voice Prompts toggle, hardware mic-mute status, **10-band On-Device Hardware EQ (`±8 dB`)** |
| **HyperX Cloud Alpha Wireless** | `0x03F0:0x098D` | `v2.2.0` | Live battery % & USB-C charging state, Standby/Connected detection, Sidetone toggle (with wake restore), Auto Power-Off (`10 / 20 / 30 min`), Voice Prompts toggle, hardware mic-mute status, boom-mic attach/detach detection |

**Hardware Notes:**
- **Cloud III Wired:** The inline mic-mute switch and volume wheel on the 3.5 mm cable are analog and do not emit USB HID events.
- **Cloud III S Wireless:** Enabling **On-Device Hardware EQ** stores the 10-band curve in headset flash and automatically pauses Equalizer APO's software playback EQ (leaving Spatial Audio / HeSuVi and Mic DSP active) so EQ is never doubled.
- **Cloud Alpha Wireless:** Hardware sidetone is toggle-only over USB HID (`ON` / `OFF`, no hardware gain slider) and is automatically re-applied after headset power cycles.

## Features

- **10-Band Parametric Equalizer:** Interactive frequency curve and vertical sliders (`32 Hz – 16 kHz`), automatic negative preamp headroom to prevent clipping, and persistent **EQ Bypass** across restarts and profile switches.
- **Optional Equalizer APO:** Completely optional if you only need hardware HID controls or **On-Device Hardware EQ** (e.g., Cloud III S Wireless). Ungenuity runs cleanly without Equalizer APO installed and only notifies you if you turn on Software EQ, Mic DSP, or HeSuVi.
- **Microphone DSP & Live Metering (Windows):** Master mic gain, **RNNoise** AI noise suppression, configurable High-Pass rumble filter (`60–160 Hz`), 3-band voice tone EQ, mic preamp, and scoped live peak metering (active only while the Microphone tab is open to keep idle CPU near zero).
- **Spatial Audio Switching (Windows):** Switch between **Off**, **DTS Headphone:X**, **Windows Sonic**, and **HeSuVi** custom HRTF profiles. Audio endpoints match by hardware interface ID and endpoint GUID, so settings survive Windows display-language differences, `Headphones` vs. `Speakers` naming, and USB port changes.
- **Profiles, System Tray & Silent Startup:** Includes `Flat`, `Competitive FPS`, `Music`, and `Voice / Calls` presets plus custom profiles, automatic re-apply on USB reconnect/wake, hot-plug detection via **Reconnect**, single-instance window focus, and optional **Launch on Startup** with **Start minimized to system tray** (`--minimized`).
- **Built-In Updater:** Checks GitHub Releases automatically (toggleable, with **Skip** support). Installed Windows builds download and verify installers against `SHA256SUMS.txt` before performing a silent in-place upgrade; portable and Linux builds open the release page in your browser.

## Installation

### Option A — Windows Installer (Recommended)

1. Download and run **`Ungenuity-Setup-v2.2.0-win-x64.exe`** from the [Releases](../../releases) page.
2. Follow the setup wizard. It installs a single-file `Ungenuity.exe` and can optionally download and configure the companion Windows audio tools automatically:
   - **Equalizer APO** *(Software EQ & Mic DSP)* — Check your headset's **Playback** and **Microphone** devices when its Device Selector opens, then reboot if prompted.
   - **SoundVolumeView** *(Spatial Audio switching)* — Configured automatically.
   - **RNNoise** *(AI mic noise cancellation)* — Configured automatically.
3. Future upgrades and uninstalls keep your saved profiles in `%AppData%\Ungenuity\` intact.

### Option B — Portable ZIP

1. Download **`Ungenuity-v2.2.0-win-x64-portable.zip`** from the [Releases](../../releases) page.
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
Get-FileHash .\Ungenuity-Setup-v2.2.0-win-x64.exe, .\Ungenuity-v2.2.0-win-x64-portable.zip -Algorithm SHA256
