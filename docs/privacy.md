# OWY privacy policy

OWY displays network speeds, system activity and local coding-tool usage. OWY does not require an account, sell data, serve ads or send readings to its developer.

## What OWY reads

OWY reads network byte counters, hardware sensors and system performance counters. To calculate token usage, its local worker reads usage records from coding-tool logs and opens the CC-Switch database read-only. The underlying records can contain conversation content. OWY extracts usage information locally. The popup can display provider and model names.

OWY listens for usage reports on the local computer at `127.0.0.1:4319`. The optional side-chat setup backs up an existing Codex configuration locally before changing its exporter to that address. Prompt logging is disabled for this configuration. Only use this option if you want to change your Codex settings. To undo it, restore your previous exporter configuration and restart Codex. Removing OWY does not undo edits to Codex.

## California age signals

Starting January 1, 2027 (Pacific time), this version asks whether you live in California on first launch, including after an upgrade. It remembers your yes or no answer in local settings for that Windows profile. Cancel closes OWY without making a request. Choose **Settings → Reset region and quit** to clear the answer. Each edition keeps its own settings.

For a California answer, OWY requests an age range from Windows at startup for California's Digital Age Assurance Act. The Store package declares the Windows account information permission for this purpose. OWY does not request your name, birth date, ID or precise location. It does not save, log or forward the age range. The same local privacy protections apply to all ages. If access is denied or Windows has no range available, OWY treats age as unknown and keeps those protections.

## Storage and control

Detailed samples stay in memory for ten minutes. OWY retains numeric minute history locally for up to 28 days of monitoring. It excludes conversation text and credentials from that history. Settings, diagnostic files and configuration backups can remain longer. Diagnostics can contain file paths. Configuration backups may contain secrets. Keep them private.

The standalone app uses `%LOCALAPPDATA%\OWY`. Store settings and history use the app’s LocalState folder. Windows can redirect writes to the packaged app's private storage. The optional configuration backup is written under OWY’s local telemetry-backups folder. Stop and quit ends monitoring. To delete saved readings, close OWY and remove its history folder or reset the Store app in Windows Settings. Preserve any configuration backup you still need before resetting or uninstalling.

Microsoft handles Store delivery and Windows services under its [privacy statement](https://privacy.microsoft.com/privacystatement). Other applications, including coding tools, follow their own privacy practices.

For questions use [OWY support](https://github.com/SleepAviator/OWY/issues). Do not post configuration files, credentials or private logs in public issues.
