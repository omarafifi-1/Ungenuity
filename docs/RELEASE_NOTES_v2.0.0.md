# Ungenuity v2.0.0

**Ungenuity `v2.0.0`** introduces a ground-up **Avalonia 12 Studio Dark Bento UI** redesign, scoped live WASAPI microphone metering, single-file `Ungenuity.exe` packaging, and a native dark-mode Windows installer across the full **HyperX Cloud III** lineup.

## Highlights

- **Avalonia 12 Bento UI Redesign:** Modern Studio Dark interface (`Dashboard`, `Equalizer`, `Microphone`, `Spatial Audio`, `Headset & Sidetone`, and `Settings & Setup`) powered by shared `Ungenuity.Presentation` ViewModels, `PerMonitorV2` DPI awareness, and a monochrome 3-bar system tray icon. *(The legacy WPF client in `src/Ungenuity.App` remains in the repository as a Windows fallback.)*
- **Scoped Live Mic Metering:** Real-time WASAPI microphone peak meter (`MicLevelMeterControl`) that activates only while the **Microphone** tab is open, keeping idle background CPU and audio overhead near zero.
- **Dynamic Wireless Battery Telemetry:** Proportional `BatteryIconControl` with live fill and charging state indicator in the top status bar for wireless models.
- **Full HyperX Cloud III Lineup Support:**
  - **Cloud III Wired** (`0x03F0:0x089D`): Sidetone toggle and perceptual gain curve (`-60` to `-6 dB`).
  - **Cloud III Wireless** (`0x03F0:0x05B7`, `0x03F0:0x0C9D`): Live battery, charging, standby/connected detection, sidetone toggle + `0–5` discrete gain steps, auto power-off timer, and hardware mic-mute status.
  - **Cloud III S Wireless** (`0x03F0:0x06BE`, `0x02CC`): Live battery, charging, standby/connected detection, sidetone toggle + `-6` to `+6 dB` gain, auto power-off, voice prompts, hardware mic-mute status, and 10-band On-Device Hardware EQ (`±8 dB`, automatically pausing software Equalizer APO EQ while active).
- **Single-File `Ungenuity.exe` & Dark-Mode Installer:** Zero loose runtime DLL clutter, plus an Inno Setup installer (`Ungenuity-Setup-v2.0.0-win-x64.exe`) that optionally downloads unmodified **Equalizer APO `1.4.2`**, **NirSoft SoundVolumeView (`x64`)**, and **RNNoise VST2 `v1.22`** on demand and auto-configures `Tools\SoundVolumeView\SoundVolumeView.exe`.
- **Seamless `v1.1.1` Upgrade Compatibility:** Running the `v2.0.0` installer cleanly closes any active tray instance, preserves existing `%AppData%\Ungenuity\` profiles (safely defaulting newer fields like `EqBypassed`), and cleans up legacy `CloudControl` / WPF Windows startup registry entries.

---

## What to Download

| Artifact | Size | Description |
|---|---|---|
| **`Ungenuity-Setup-v2.0.0-win-x64.exe`** | ~42.5 MB | **Recommended (Windows x64).** Dark-mode Inno Setup installer for single-file `Ungenuity.exe` with optional on-demand downloads for Equalizer APO `1.4.2`, SoundVolumeView (`x64`), and RNNoise VST2 `v1.22`. |
| **`Ungenuity-v2.0.0-win-x64-portable.zip`** | ~56.6 MB | **Portable archive (Windows x64).** Contains `Ungenuity.exe`, `LICENSE`, and `PORTABLE.txt` — extract to any writable folder. |
| **`SHA256SUMS.txt`** | 207 B | Official SHA-256 checksums for verifying release downloads. |

---

## Windows SmartScreen & Download Verification

Because Ungenuity is an independent, unsigned open-source Windows release, **Windows Defender SmartScreen** may show an *"Unknown publisher"* warning until download reputation builds. You can verify downloaded files against `SHA256SUMS.txt` in PowerShell before running them:

```powershell
Get-FileHash .\Ungenuity-Setup-v2.0.0-win-x64.exe, .\Ungenuity-v2.0.0-win-x64-portable.zip -Algorithm SHA256
```

Confirm each printed SHA-256 hash matches the corresponding entry in `SHA256SUMS.txt`.

---

## Platform Scope

- **Windows `x64`:** Official release binaries (`Setup .exe` and `portable.zip`) provide the full USB HID, Core Audio, Equalizer APO, RNNoise VST2, and Spatial Audio (`DTS:X` / `Windows Sonic` / `HeSuVi`) experience.
- **Linux `x64`:** Builds from source (`net10.0`, `linux-x64`) with native Avalonia UI and HidSharp USB HID controls using safe no-op host audio/DSP fallbacks. PipeWire / EasyEffects DSP integration and `.deb` / AppImage packaging are planned for `v2.x`.

---

## Third-Party Components & Changelog

Ungenuity does **not** bundle or redistribute third-party binaries inside its repository or release archives. When selected in the installer, unmodified upstream packages are downloaded directly from Equalizer APO (`GPL-2.0-or-later`), RNNoise VST / `noise-suppression-for-voice` (`GPL-3.0-only`), and NirSoft SoundVolumeView (Freeware).

See the full [CHANGELOG](https://github.com/omarafifi-1/Ungenuity/blob/main/CHANGELOG.md) for version history since `v1.0.0`.
