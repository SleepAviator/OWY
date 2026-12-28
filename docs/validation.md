# Windows validation

The 2026-12-28 checks covered a Windows 11 x64 build host and a Windows 11 ARM64 test device. The public project was built separately from the installed copies.

## Public builds

- Both self-contained WinUI packages built using locked restores. The x64 and ARM64 packages contain native executables for both OWY and its Python worker. The installer verified both packages with `-VerifyOnly`.
- The C# regression suite passed natively on both architectures. It covers receipt and history conservation, interrupted writes, ten chart ranges, IPC bounds, compact taskbar placement, power domains, GPU selection, EcoQoS and Low priority. It includes 23 NVIDIA checks and 42 direct-device checks.
- Taskbar tests verify that both watts and t/s remain visible in a narrow gap, unavailable readings preserve the layout, hidden metrics stay hidden and network rates return when space permits.
- On Windows, all **17 worker and configuration tests** and **130 collector tests** passed. These cover deduplication, timing, receipt expiry, missing coverage, subagents, native logs and side-chat telemetry.
- The WinUI demo exported the three fictional views. Its status reported that neither the token worker nor hardware monitoring started. The exports include only app content.

## Installed app observations

- On a Razer Blade 14 (2025), Windows attributed OWY graphics memory to the integrated Radeon GPU and reported zero dedicated and shared NVIDIA memory for OWY after opening the popup. Both fans showed current RPM and the active profile maximum.
- On a Surface Laptop (7th Edition), both processes ran natively on ARM64. The popup showed the Adreno GPU and the AC system power meter. A live meter test checked suspension and recovery. Fan RPM was unavailable.
- On both PCs, the running app and worker reported Low priority and EcoQoS. These checks establish process state. They do not quantify battery savings or establish that a discrete GPU is physically asleep.

## Release packaging

- **16 release-packaging checks passed** under Windows PowerShell 5.1. They
  cover changed source during a build, dependency-version drift, altered
  notices, absent corresponding source, unsafe manifest paths, incomplete
  source archives, collector-provenance drift, verification without installation, declined terms and
  minimal consent receipts. Consent tests use fictional documents; they do
  not accept vendor agreements or install an app.
- The existing local package inventory confirmed that WebView2 and Windows
  ML binaries ship. Their exact cached package licences/notices were added,
  together with a hashed inventory of all **16 locked NuGet packages**.
  Identical licence texts share one copy. Build-only SDK tools are distinguished
  from runtime dependencies; the SDK BuildTools package declares a licence URL.
- The source and test hashes in PROVENANCE.json match the bundled MIT collectors, including local changes for combined workloads.
- Public builds now package a verified corresponding-source archive and the
  full notice inventory. Output folders must be empty, preserving earlier
  packages. `install.ps1 -VerifyOnly` does not install, launch or record consent.
- Transfer-only macOS metadata is excluded from source snapshots. Test fixtures
  are created in a unique temporary directory and removed after the checks.

Run the release checks with `tests/ReleasePackaging.Tests.ps1`. They exercise
the packaging rules without starting sensor readers or a Codex worker.

The efficiency measurement is a separate 60.53-second sample of an earlier x64 build on AC. It covers OWY and its worker. Electrical power and battery runtime remain unmeasured.
The preview screenshots are raster exports of OWY's own native WinUI content,
including scrollable content. The surrounding desktop is excluded.
