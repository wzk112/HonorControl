# Honor Control

[简体中文](README.md) · [Downloads](https://github.com/wzk112/HonorControl/releases) · [Installation](INSTALL.en-US.md) · [Changelog](CHANGELOG.md)

Independent WinUI 3 device controls for **HONOR MagicBook Pro 16 DRA-XX / BIOS 1.13** and **DRB-P / BIOS 3.04**, without running HONOR PC Manager. Chinese and English UI are included.

**Source available for noncommercial personal use and personal research only. Commercial use is prohibited.** See the [Honor Control Personal Research License 1.0](LICENSE). This is not an OSI open-source license. This project is independent of HONOR.

![Performance and cooling](docs/screenshots/performance.zh-CN.png)
![Audio settings](docs/screenshots/audio.zh-CN.png)
![English About page](docs/screenshots/about.en-US.png)

## Features

- Smart, Performance and HUNTER modes; five HUNTER fan presets; firmware mode, level, temperature and RPM readback.
- Automatic performance retains a recognized game across focus changes, with a 45-second grace period when processes disappear. Successful manual changes disable automatic mode.
- OS Turbo coordinates Windows EPP, Intel DTT PL1 requests, EPO, fan tables and NVIDIA offsets. Process scheduling provides HighQoS / EcoQoS and selected game affinity rules. Changes have recovery journals.
- GPU policy follows the performance mode: Smart selects integrated graphics and HUNTER selects both GPUs, while switching to Performance leaves the current GPU mode unchanged. Separate dual-GPU, integrated-only and automatic-by-power policies remain available; switching waits for GPU idle and respects GPU use. Forced integrated switching still asks for confirmation. Charging thresholds, internal refresh rate selection, native plus 12 gamut modes (sRGB / P3 / P3-D65 / P3-DCI / P3-D50 / HDTV / SDTV / photo printing / game / MagicP3) with hardware LUTs and ICC, SDR display effects and cyclic brightness are also covered.
- Histen speaker / headphone spatial audio presets and single-person, group and ambient microphone pickup (Fortemedia on DRA-XX, the Realtek Audio Universal Service on DRB-P; available modes depend on the array driver).
- Fn+P, Fn+R, live F1–F12 behavior (nothing written at start), customizable alternative shortcuts and function-specific notifications. Brightness and volume remain with Windows.
- Outbound DSCP priorities, background upload limits, saved WLAN selection / reconnection and an internal parallel downloader.
- A Home overview with an editable card layout, Program Files installation, sign-in startup, tray operation, background recovery, tutorial, changelog and About page.

## Install

Download `HonorControl-0.16.7-Setup-x64.exe` from [Releases](https://github.com/wzk112/HonorControl/releases), double-click it and approve UAC once. The installer handles files, the Start menu and sign-in tasks. No manual PowerShell step is required.

The target is `C:\Program Files\HonorControl` with two sign-in tasks, `HonorControl.Agent` and `HonorControl.UI`. Start from the Start menu. Closing the window keeps the tray active. Exiting from the tray pauses until next sign-in or manual launch. Upgrades preserve preferences.

Setup can import factory ICC and LUT data from the Windows color directory on DRA-XX and DRB-P systems. Automatic import requires the verified TMA2024 internal panel and a complete set of files matching the device serial number. If files are missing or the panel has been replaced, use `Import-Calibration.ps1` with a backup for that physical panel. Public packages omit OEM DLLs, drivers and calibration data; a private build embeds the device calibration in the backend so every color mode is available after installation.

Uninstall HONOR PC Manager, separate OSD, HUNTERCAMP, Magic Animation and YOYO software if replacing their controls. Keep Intel, NVIDIA, Realtek, Fortemedia, Histen, ACPI and other hardware drivers, audio services and calibration folders. The cleanup script previews its exact scope by default and only applies with `-Apply`. See the [migration guide](INSTALL.en-US.md).

## Compatibility and limitations

The verified devices are DRA-XX, BIOS 1.13, Core Ultra 5 125H / RTX 4060 and DRB-P, BIOS 3.04, Core Ultra 5 225H / RTX 5060 Laptop GPU. Both configurations enable scene DTT writes and NVIDIA offsets, verified through per-model policy tables, firmware read-back and NVML read-back. Firmware writes are guarded per model and BIOS. Performance needs AC and at least 20% battery; HUNTER requires barrel-jack power or at least 135 W PD. Levels 4–5 require a supported 200 W adapter.

Other configurations of the same model need feature-specific validation. Scene DTT writes and NVIDIA offsets are enabled only on the verified CPU / GPU combinations above; other CPU or GPU configurations stay disabled. Selected affinity rules cover 125H and 155H. Performance modes, fan levels, charge thresholds, Fn defaults, touchpad state, microphone indicator, firmware GPU switching, Histen audio and color entry points open after per-model and per-BIOS checks, which is not proof of full compatibility. Different laptop models are unsupported even with the same CPU / GPU.

There are 476 game-category executable rules, including multiple processes for some games. Launchers and common helpers are excluded from automatic game sessions. Examples include CS2, League of Legends, PUBG, CrossFire, Chinese Genshin Impact and Star Rail builds, Zenless Zone Zero, Black Myth, Cyberpunk 2077, GTA V, RDR2, Elden Ring, Sekiro, BG3, Overwatch, Valorant and Apex. Filename matching is not per-title benchmark validation. Region and updates can change process names. See the [rules](App/Assets/DarwinAScenes.tsv).

Automatic performance, process scheduling and OS Turbo start disabled on a fresh install. HUNTER retains firmware power control and the selected fan preset; scene EPP pauses in HUNTER as expected.

OEM fixed 2200 MHz integrated-GPU clocks, 1% / 10% background CPU hard quotas and game configuration editing are not implemented. The Intel driver reports its GPU frequency domain cannot be controlled. This is not a complete reproduction of all OEM policies. Twenty-eight AC DTT policies, both NVIDIA offset presets and recovery, and all three microphone RPC modes were verified on DRA-XX. On DRB-P the ODV5 / ODV8 / fan-selector writes and read-back, the ACPI DTT path, and RTX 5060 NVML offset set / restore were probed and verified. DRB-P pickup modes are read through the Realtek audio service; the tested array driver accepts only the single-person scene, so group / ambient selections are rejected by the driver with an explicit reason. Battery policies have not each been tested unplugged. Headphone listening, multi-path aggregation and latency benefits are not fully tested.

Color supports the calibrated internal panel in SDR. HDR, automatic color management, direct discrete-GPU display output and external multi-display color are not fully validated. Audio needs the corresponding installed driver and endpoint. DSCP handling depends on the router and network. WLAN respects Windows privacy permissions. Phone collaboration and browser download interception are excluded.

## Build and data

Windows x64, .NET 8 SDK and Windows desktop build prerequisites:

```powershell
.\Build.ps1 -OutputDirectory .\artifacts\HonorControl -WithoutCalibration
```

`App` contains WinUI, `Broker` the privileged allowlisted commands and controllers, `Shared` the protocol / scene tables, and `BackendSource` the installed-driver interfaces. Output includes .NET and Windows App SDK runtimes. When `BackendSource\Calibration` (a git-ignored `modes.tsv`, `mode-*.lut` and ICC set) exists, `Build.ps1` embeds the device calibration in `HonorStandalone.exe`; `-WithoutCalibration` produces a public package without it. Supply local calibration with `-CalibrationDirectory` in a fresh output directory, or import it into an extracted package.

Preferences, logs and recovery records stay in `%LOCALAPPDATA%\HonorControl`. There is no automatic log upload or update check. Documentation links open a browser; network features access the network when used. Personal state, user SIDs, registry / recovery backups, OEM binaries and calibration data are excluded from the repository. Dependencies retain their own licenses; see [third-party notices](THIRD-PARTY-NOTICES.md).

Build the installer with Build-Installer.ps1 -PackageDirectory .\artifacts\HonorControl. Uninstall through Windows Installed apps. Preferences, logs, calibration and hardware drivers are retained.

Runtime logs rotate at 2 MiB with three files per stream. Logs not updated for 14 days are removed. Recovery records, preferences and calibration backups are retained.
