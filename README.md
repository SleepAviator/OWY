<img align="right" src="assets/owy-owl.png" width="88" alt="OWY pixel owl">

# OWY — Owl's Watching You

OWY puts network traffic, AI output speed and power beside the Windows 11 system tray. It tracks **Codex and Claude Code / CC-Switch on this PC**. The monitor runs locally without an OWY account.

![Two-row taskbar example. Upload 14 KB/s and download 3.2 MB/s above 48 tokens per second and 26 watts.](docs/taskbar.svg)

**↑ Upload · ↓ Download** — Uppercase **B** means bytes. The taskbar switches among `B`, `KB`, `MB` and `GB` using decimal units per second. When space is tight and both rates use the same unit, OWY can show it once, as in `↑140 ↓320 KB`. The popup spells out both rates in full.

**t/s · W** — The lower row pairs the estimated output rate across contributing sessions with rounded watts. The popup gives the power source and more precision. On AC, component watts can be substantially lower than whole-system consumption.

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
- **Expand Sensor details** for available temperatures, frequencies, fan speeds and device health. Settings let you hide the strip, network rates or watts, and enable launch at sign-in. It defaults off.
- **Close the popup** to keep monitoring. **Stop and quit** flushes pending history and closes the worker.

OWY uses its own window and measures free space before drawing. It keeps the strip to two rows and leaves Windows buttons accessible. If there's too little room, the tray icon still opens the popup. The strip follows the taskbar theme and the popup follows the app theme. Both respect high contrast.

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

Tested on **Razer Blade 14 (2025), RZ09-0530**, with Ryzen AI 9 365, Radeon 880M and GeForce RTX 5070 Laptop GPU. Other Ryzen and NVIDIA laptops may expose some of the same sensors. Availability depends on the hardware and installed drivers.

| Reading | Source |
| --- | --- |
| CPU load, RAM usage, Ethernet and Wi-Fi rates, disk activity and battery status | Windows APIs |
| APU power, temperature, available clocks, integrated graphics and NPU details | Installed AMD driver |
| NVIDIA board power, temperature, clocks and utilization | NVML, with recent Windows evidence of GPU activity |
| NVIDIA memory temperature and voltage | Read-only NVAPI calls on supported drivers |
| Chassis fan speed | Read-only USB HID query for the supported Blade model |
| NVMe temperature and health, detailed battery readings | Windows storage and battery device queries |

A valid battery discharge reading takes priority. Otherwise OWY uses the measured AMD package and active NVIDIA board when available. It avoids counting integrated graphics twice. Component power excludes uncovered loads such as the screen, fans and power conversion. Charging rate never substitutes for consumption. Missing power shows `— W`.

OWY installs no GPU drivers, requires no Synapse service and changes no fan settings. It skips NVIDIA sensor calls without recent evidence of activity. Windows activity counters alone cannot establish physical GPU sleep.

## CPU and storage

![OWY sampling cadence, journal writes and the measured app and worker CPU share](docs/efficiency.svg)

In a **60.53-second** run on AC with the popup closed, OWY used **0.62% of one logical core**. The app and token worker together averaged **199.5 MiB** of working memory. This is a short resource sample. Power draw and battery-life impact remain unmeasured. See the [aggregate measurements](docs/efficiency-measurement.json).

Background collection uses EcoQoS. The worker watches for file changes and reconciles the log folders every minute. It falls back to five-second discovery if notifications are unavailable. Active log tails still refresh every second. OWY reuses GPU counter buffers and skips component power queries when the popup is closed and valid battery discharge is available.

The last ten minutes of detailed readings stay in RAM. OWY appends numeric minute summaries to daily files every 15 minutes and on clean quit, keeping 28 days. History uses no database or one-second exports.

## Privacy

OWY reads local session logs incrementally and opens the existing CC-Switch database read-only for recent proxy records. Session labels can include provider and model names. The numeric history excludes prompts, responses and credentials.

Codex desktop side chats can report usage to `127.0.0.1:4319/v1/logs`. The optional setup backs up the Codex configuration, merges the local exporter settings and keeps `log_user_prompt = false`. Restart Codex after saving your work. A port conflict produces a coverage warning. OWY leaves provider routing alone.

OWY has no upload service or external analytics. Settings and history live in `%LOCALAPPDATA%\OWY`. Diagnostic files may include local paths. Review them before sharing. The build downloads pinned dependencies.

## Build and try

Windows x64 is required. The pinned versions are .NET SDK **10.0.401**, Windows App
SDK **2.5.1**, Python **3.13.9**. Run these commands in PowerShell from the source folder.

```powershell
.\scripts\bootstrap.ps1
.\scripts\build.ps1
# Review bundled runtime terms before installing or running the binaries
.\scripts\install.ps1 -ShowThirdPartyTerms
.\scripts\install.ps1 -VerifyOnly
.\artifacts\package\OWY.exe --demo
# Export the combined, expanded and by-source views with fictional readings
.\artifacts\package\OWY.exe --demo --screenshots "$PWD\artifacts\preview"
# Start the local monitor
.\artifacts\package\OWY.exe --show
```

Preview mode opens no sensors, Codex worker, telemetry port or taskbar strip,
and cannot change private settings. Install the normal package with
`scripts/install.ps1` after quitting an existing OWY instance; versions and
private history are preserved. Unsigned builds may be blocked by Windows
security policy. No security-policy changes or certificate are bundled.

The installer asks for agreement to the separate Microsoft runtime terms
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

The build runs the C# regressions. Run the Python worker tests separately.

```powershell
.\.tools\python3139\python.exe -B -m unittest discover -s worker -p "test_*.py"
.\.tools\python3139\python.exe -B -m unittest discover -s worker/tokenscope -p "test_*.py"
```

See [validation notes](docs/validation.md) for the checks run on this source preparation.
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
