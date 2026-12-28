<img align="right" src="assets/owy-owl.png" width="88" alt="OWY pixel owl">

# OWY — Owl's Watching You

OWY shows **network traffic, AI output speed and power** beside the Windows 11 system tray. It monitors local Codex sessions and Claude Code traffic through CC-Switch. Both the app and its token worker run natively on **x64 and ARM64**. No OWY account is required.

**[Download for Windows 11](https://github.com/SleepAviator/OWY/releases/latest)** · [Intel / AMD x64](https://github.com/SleepAviator/OWY/releases/download/v1.0.0/OWY-1.0.0-win-x64-Setup.exe) · [Snapdragon / ARM64](https://github.com/SleepAviator/OWY/releases/download/v1.0.0/OWY-1.0.0-win-arm64-Setup.exe)

![Two-row taskbar example. Upload 14 KB/s and download 3.2 MB/s above 48 tokens per second and 26 watts.](docs/taskbar.svg)

**↑ Upload · ↓ Download** — The top row shows bytes per second. Uppercase `B` means bytes. OWY chooses decimal `B`, `KB`, `MB` or `GB` and can share one unit between the arrows when space is tight. The popup spells out each rate in full.

**t/s · W** — The bottom row shows estimated output across contributing sessions and rounded watts. Open the popup to see the power source and more precision.

| Available space | Top row | Bottom row |
| --- | --- | --- |
| Full | `↑14KB ↓3.2MB` | `48 t/s   26 W` |
| Narrow | `48 t/s` | `26 W` |
| Rate only | `48t/s` | |

OWY measures the gap beside the tray, restores readings as space returns and keeps Windows buttons accessible. When even the rate cannot fit, click the owl tray icon to open the popup.

## Install

1. Choose your PC’s architecture under **Settings → System → About → System type**. Download the matching Setup file above. To check the download, run `Get-FileHash .\OWY-1.0.0-win-x64-Setup.exe` in PowerShell with your filename and compare the result with `SHA256SUMS.txt` on the release page.
2. If OWY is running, select **Stop and quit**. Run Setup, review the terms and select **Install OWY** if you agree.
3. OWY opens beside the system tray. You can reopen it from Start. Settings, history and previous builds remain under `%LOCALAPPDATA%\OWY`.

Setup requires Windows 11 24H2 or later, .NET Framework 4.8.1, an internet connection and about 1 GB free. No compiler or admin access is required. The installers are unsigned. Windows may block them. Keep Windows protection enabled.

The small installer carries the compiled OWY app, worker scripts, matching source and notices. It downloads architecture-specific runtime files from NuGet and Python.org and checks SHA-256 hashes before installation. For diagnostics, `--verify` checks the same downloads in a temporary folder without installing, running OWY or accepting terms.

## Inside the popup

Click the readings or the owl tray icon. **Combined** shows both workloads. Hover over it or choose **By source** to see the split. In this example, Codex contributes 36 t/s and CC-Switch contributes 12 t/s, giving 48 t/s across three sessions.

| Combined | By source |
| --- | --- |
| ![Combined popup with three active sessions, the received output chart and hardware readings](docs/preview-collapsed.png) | ![Stacked Codex and CC-Switch charts with generation, per-session and five-minute rates](docs/preview-sources.png) |

<details>
<summary><strong>See the expanded sensor details</strong></summary>

![Expanded WinUI popup with processor and graphics temperatures, fan speeds, storage and battery details](docs/preview-expanded.png)

</details>

The taskbar illustration and all three native WinUI screenshots use fictional readings. The screenshots come from `--demo` and include scrollable content.

- **Choose a range** from 10 minutes to 28 days. One selector controls the combined and per-source charts. Hover over a bar for its interval, token count and rate. Live headings keep updating independently.
- **Expand Sessions** for contributing models and providers. Routed Codex stays under Codex. Claude and other supported proxy traffic appear under CC-Switch.
- **Check Hardware** for CPU, memory, network, battery, GPU and supported fans. A reading like `2,400 / 5,700 RPM` means current speed and the maximum for the active fan profile. Expand **Sensor details** for additional temperatures, frequencies and device health.
- **Open Settings** to hide the strip, network rates or watts, or enable launch at sign-in. Launch at sign-in defaults off.
- **Close the popup** to keep monitoring. **Stop and quit** flushes pending history and closes the worker.

The strip follows the taskbar theme and the popup follows the app theme. Both respect high contrast.

## Reading the token numbers

| Reading | Calculation |
| --- | --- |
| **Generation · 5 s** | Spread each response's output evenly across its recorded generation interval. Sum the portion overlapping the last five seconds and divide by five. |
| **Per session · 5 s** | Divide that generation total by the number of sessions contributing to the same window. |
| **Received · 5 min** | Divide the deduplicated output reported in the last 300 seconds by 300, including idle time. |
| **Received output** | Each bar uses reported output divided by the interval length. The count above the chart covers the selected range. |

A client can report a response in one batch after generation ends. That can produce a tall receipt bar while the live generation reading is low. Completed bars refresh every five seconds. The five-minute average includes the current partial second. A gap means observations were missing. An observed idle interval shows zero.

Input and cache tokens are excluded. Reasoning already included in output counts once. OWY excludes tool waits when the log supplies boundaries and checks for duplicate responses, copied logs and inherited subagent history.

## Sensors and compatibility

| Tested hardware | Native build | Hardware-specific readings |
| --- | --- | --- |
| Razer Blade 14 (2025), RZ09-0530 | x64 | Ryzen AI 9 365 package, Radeon 880M, GeForce RTX 5070 Laptop GPU and two fans |
| Surface Laptop (7th Edition) | ARM64 | Adreno graphics and the Windows system power meter on AC. Fan RPM is unavailable. |

Other Windows 11 laptops can use the standard Windows counters. Additional sensors depend on the device, firmware and installed drivers.

| Reading | Source |
| --- | --- |
| CPU load, RAM usage, Ethernet and Wi-Fi rates, disk activity and battery status | Windows APIs |
| APU power, temperature, available clocks, integrated graphics and NPU details | Installed AMD driver |
| NVIDIA board power, temperature, clocks and utilization | NVML, with recent Windows evidence of GPU activity |
| NVIDIA memory temperature and voltage | Read-only NVAPI calls on supported drivers |
| Chassis fan speeds and profile maximum | Read-only USB HID queries on the supported Blade model, only while the popup is open |
| AC system power | Windows Energy Meter `SYS` on ARM64 when available |
| NVMe temperature and health, detailed battery readings | Windows storage and battery device queries |

### What the watts mean

- **On battery**, OWY uses valid battery discharge power first.
- **On AC with a supported ARM64 system meter**, OWY shows the `SYS` rail in watts. It needs two samples to establish a reading. The value can be temporarily unavailable at startup or after resume.
- **On supported x64 systems without a system reading**, the popup names the measured components, such as **AMD + NVIDIA subtotal**. The AMD package already includes integrated graphics, so OWY counts that power once. The subtotal can omit the screen, fans and power conversion.

Charging rate never substitutes for consumption. A missing reading appears as `— W`. OWY installs no GPU drivers, requires no Synapse service and changes no fan settings.

## Power efficiency and storage

The installer defaults to the Windows **Power saving** graphics preference for each new OWY executable. On hybrid laptops this favors the integrated GPU. You can change the preference in **Settings → System → Display → Graphics**. The GPU named in Hardware reflects system activity, so it can show NVIDIA while the integrated GPU draws OWY.

Both OWY and the token worker request Windows **Efficiency mode** at launch using Low priority and EcoQoS. Windows still chooses the CPU cores. OWY skips NVIDIA sensor calls without recent evidence of activity. Activity counters alone cannot establish physical GPU sleep.

![OWY sampling cadence, journal writes and the measured app and worker CPU share](docs/efficiency.svg)

An earlier x64 build used **0.62% of one logical core** in a **60.53-second** run on AC with the popup closed. The app and token worker together averaged **199.5 MiB** of working memory. That sample predates the new graphics preference and process-wide Efficiency mode. Battery-life savings have not been measured. See the [aggregate measurements](docs/efficiency-measurement.json).

The worker watches for file changes and reconciles the log folders every minute. It falls back to five-second discovery if notifications are unavailable. Active log tails still refresh every second. OWY reuses GPU counter buffers and skips component power queries when the popup is closed and valid battery discharge is available.

While the popup is open, supported fans refresh every five seconds, or every ten seconds in Battery Saver. The profile maximum refreshes once a minute. Closing the popup stops fan queries.

The last ten minutes of detailed readings stay in RAM. OWY appends numeric minute summaries to daily files every 15 minutes and on clean quit, keeping 28 days. History uses no database or one-second exports.

## Privacy

OWY reads local session logs incrementally and opens the existing CC-Switch database read-only for recent proxy records. Session labels can include provider and model names. The numeric history excludes prompts, responses and credentials.

Codex desktop side chats can report usage to `127.0.0.1:4319/v1/logs`. The optional setup backs up the Codex configuration, merges the local exporter settings and keeps `log_user_prompt = false`. Restart Codex after saving your work. A port conflict produces a coverage warning. OWY leaves provider routing alone.

OWY has no upload service or external analytics. Settings and history live in `%LOCALAPPDATA%\OWY`. Diagnostic files may include local paths. Review them before sharing. The build downloads pinned dependencies.

## Build from source

Build on **Windows x64** using PowerShell from the source folder. The scripts pin .NET SDK **10.0.401**, Windows App SDK **2.5.1** and embedded Python **3.13.9**. Choose the target that matches the PC where OWY will run.

```powershell
.\scripts\bootstrap.ps1
.\scripts\build.ps1                       # x64   -> artifacts\package
.\scripts\build.ps1 -Architecture arm64   # ARM64 -> artifacts\package-arm64
```

The x64 build runs its C# tests. For ARM64, copy the entire `artifacts\tests-arm64` folder to the ARM64 PC and run `OWY.Core.Tests.exe` there. The ARM64 package includes the native app and Python worker.

Copy the complete matching package to the target PC. From **inside the package folder**, check the files, review the terms and try the fictional preview before installing.

```powershell
.\install.ps1 -VerifyOnly
.\install.ps1 -ShowThirdPartyTerms
# After reviewing the terms, try the demo or export its three views
.\OWY.exe --demo
.\OWY.exe --demo --screenshots "$env:TEMP\OWY-preview"
# Quit any running OWY instance before installing
.\install.ps1
```

Preview mode opens no sensors, token worker, telemetry port or taskbar strip. It leaves private settings untouched. Installation preserves previous builds and private history. Unsigned builds may be blocked by Windows security policy. OWY makes no security-policy changes.

The offline PowerShell installer asks for agreement to the separate Microsoft runtime terms
before copying or launching anything. `-AcceptThirdPartyTerms` supports an
unattended installation only after the recipient has reviewed and agreed to
them. `-VerifyOnly` checks package integrity, notices and source without
installation or acceptance. See [bundled runtime terms](THIRD_PARTY_TERMS.md).

Every package includes **OWY-source.zip**, containing its matching source,
tests, build scripts, lockfiles, artwork and documentation, plus a source hash
in `release-info.json`. Keep the archive and licence files with any binary
redistribution. The archive can be extracted and rebuilt without Git; pinned
SDK/runtime dependencies are downloaded separately under their own terms.
Use `build.ps1 -OutputDirectory <new-folder>` for another build. Existing
nonempty output directories are preserved. Checksums detect changed files. The build is unsigned.

### Build the lightweight installers

After both builds above, run these commands from the same Windows x64 checkout. The packaging step uses the cached NuGet packages and the pinned SDK. It fails if it cannot match the installed runtime files byte for byte. The setup launcher uses the Windows .NET Framework in the native process architecture.

```powershell
.\scripts\setup\build.ps1 -Package .\artifacts\package -Version 1.0.0
.\scripts\setup\build.ps1 -Package .\artifacts\package-arm64 -Version 1.0.0
# Run on the matching PC with the corresponding setup filename
.\tests\Setup.Tests.ps1 -Installer .\artifacts\setup\OWY-1.0.0-win-x64-Setup.exe -CheckDownloads
```

Run the Python worker tests from the source folder after the x64 build.

```powershell
.\.tools\python3139\python.exe -B -m unittest discover -s worker -p "test_*.py"
.\.tools\python3139\python.exe -B -m unittest discover -s worker/tokenscope -p "test_*.py"
```

See the [validation notes](docs/validation.md) for build results and device checks.
Release packaging checks run independently with `tests/ReleasePackaging.Tests.ps1`.

## Licence and paid licensing

OWY-specific code is **AGPL-3.0-only with a narrow Windows runtime linking
exception**. Free personal and commercial use is allowed under those terms.
Covered redistribution and qualifying modified network deployments carry
source-sharing duties. Private use alone does not require publication.
Imported TokenScope collectors remain MIT. See [LICENSING.md](LICENSING.md),
[LICENSE](LICENSE), [LICENSE-EXCEPTION](LICENSE-EXCEPTION) and
[third-party notices](THIRD_PARTY_NOTICES.md).

For a separately negotiated paid licence that permits keeping covered source
closed, contact [SleepAviator](https://github.com/SleepAviator). An executed
agreement is required. Third-party obligations remain in effect.

OWY is independent and is not endorsed by Razer, AMD, NVIDIA, Microsoft or
OpenAI. Product names identify compatibility. See the
[release review](docs/release-review.md) for the remaining interface, ownership
and licensing limits, and [CONTRIBUTING.md](CONTRIBUTING.md) before submitting code.
