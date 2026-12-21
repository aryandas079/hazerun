# HazeRun

> **Working tree after the December 21 fixes**
> Hold distribution. The build policy keeps product 1.0.0 and targets unsigned MSIX 1.0.4.0. See the [current evidence and open gates](docs/FIX-VALIDATION.md) and [test guide](docs/TESTING.md). The audit and work order below describe the earlier 040e8b4 checkout.
>
> Start offline on Home and choose a trusted QEMU folder in Settings. WinGet instructions require manual review and installation in Terminal. The local catalog separates ISO downloads, licensed media, SDK tools, official guides and Mac connections. New virtual disks use the global machine folder and images use its Images subfolder. The disk limit applies per new machine. No space is reserved.
>
> The library defaults to `%USERPROFILE%\HazeRun`. Before a schema 1 upgrade HazeRun backs up SQLite and a disk manifest under Backups. Back up disks separately while stopped. Backups may contain old secrets. Never share them. If recovery appears, leave the original profile intact and follow the restore procedure in the test guide. Diagnostics exports are optional.
>
> Existing host shortcuts cannot start Windows apps. Remove legacy pins in Applications and recreate shortcuts from a selected virtual target. Re-pin Android and Simulator apps to record their image or runtime. Choose an exact simulator in Remote Devices first. WSL inventory requires Python 3 inside WSL 2. The updated helper requires a new pairing, Python with SSL and OpenSSL in the guest. See [pairing and recovery](docs/TESTING.md#current-pairing-and-recovery).

HazeRun is a Windows desktop library for operating systems, virtual machines and guest applications. It uses WinUI 3, .NET 8, SQLite and MSIX. Home and the bundled catalog work offline. No HazeRun account is required.

**Release decision for [040e8b4](https://github.com/aryandas079/hazerun/commit/040e8b4) — hold public release.** The most urgent problems involve what HazeRun promises to install, which device it chooses, and what happens when an operation fails midway. A successful build cannot answer those questions.

[Try HazeRun](#try-hazerun) · [Audit evidence](#audit-evidence) · [Release blockers](#release-blockers) · [Reliability and usability](#reliability-and-usability) · [Release checks](#release-checks) · [Copy the Codex prompt](#codex-prompt)

## Try HazeRun

Use a disposable library and test guests while evaluating this revision. Keep backups of important machines. The app starts on **Home** at 1274 × 855 when space permits. **Ctrl+K** opens Home search. **Alt+Left** goes back.

1. On Windows 11 x64, use a trusted build with the matching .NET 8 Desktop Runtime and Windows App SDK runtime. For development, see [Build and test](#build-and-test).
2. In **Settings → App setup**, choose a trusted [QEMU for Windows](https://www.qemu.org/download/#windows) folder containing `qemu-system-x86_64.exe`, `qemu-img.exe`, BIOS files and a graphical display backend. Prefer manual configuration while the installer consent issues below are open. Check the actual paths even if a badge says Ready.
3. Select durable machine storage. Allow space for the ISO, virtual disk growth and snapshots. [WHPX](https://www.qemu.org/docs/master/system/whpx.html) is the accelerated x64 path. Choose slower TCG under Advanced resources if needed. Full Hyper-V is a separate Windows 11 path.
4. Try **Alpine Linux → alpine-virt → Quick live boot** for a disposable session. To keep changes, choose **Install to persistent disk**, complete the installer inside the guest, shut it down, eject the ISO in My Machines and restart. Check a saved file after reopening HazeRun. Booting an ISO alone does not install Linux.
5. In **Applications → Installed → Choose target**, select an emulator, WSL 2 distribution, paired VM or remote Simulator. Selecting a target may start it. Host Start apps stay out of Installed and Home. **Discover** is separate. WinGet installs on this Windows PC, Flathub targets a selected distribution, and F-Droid and Apple listings open external pages.
6. Pin a guest app to Home. Desktop shortcuts use `hazerun://open/<pin-id>` and require an installed package. Check the destination before confirming. An unpaired VM supports manual use through its display.

### Provider boundaries

| Target | Available path | What to verify first |
| --- | --- | --- |
| QEMU | x86 BIOS guest, local ISO 9660/UDF or catalog ISO, QCOW2, clone, one internal checkpoint | Verify local media independently. No arbitrary disk import or external backing chains. Keep legacy guests offline. |
| Windows 11 | Generation 2 Hyper-V, Secure Boot, local key protector, vTPM, VMConnect | Use licensed media, [supported hardware](https://learn.microsoft.com/en-us/windows/whats-new/windows-11-requirements) and authorized management access. Use the Windows 11 profile. |
| Android | Android Emulator, SDK images, ADB, local signed APKs, F-Droid search | Use [Android Studio](https://developer.android.com/studio), Emulator, Platform Tools, Command-line Tools, Build Tools and a compatible image. Verify API, ABI and variant manually. F-Droid checks its signed manifest with JBR or JDK 17+ and checks the index digest. |
| Linux desktop | [WSLg](https://learn.microsoft.com/en-us/windows/wsl/tutorials/gui-apps), desktop entries, Flatpak | Requires WSL 2, GUI support, `gtk-launch` or Flatpak and a configured user Flathub remote for installs. |
| Full desktop guests | Optional Python helper inside the interactive guest | Use only an isolated test network. The current pairing transport lacks confidentiality. See B5. |
| macOS and iOS | Remote Devices, Windows OpenSSH, TigerVNC and a Mac you control | Verify the SSH host key independently. Enable Remote Login and [Screen Sharing](https://support.apple.com/guide/mac-help/turn-screen-sharing-on-or-off-mh11848/mac) on that Mac. Use [Xcode](https://developer.apple.com/xcode/system-requirements) there for Simulator-compatible builds. No local Apple OS installation or arbitrary IPA execution. |

### Data, recovery and catalog refresh

- The default library is `%USERPROFILE%\HazeRun`. Set `HAZERUN_HOME` to a new absolute directory **before** launching an isolated test process. This isolates the library only. SDKs, host installs, WSL, external hypervisors and remote machines can still be shared.
- `library.db` stores preferences, machines, transfers, pins, searches, profiles and pairing material. The default disk path is `Machines\<id>\disk.qcow2`. Images are under `<configured storage>\Images`. Changing storage does not move existing disks. Shut down guests and close all app and worker processes before taking a cold backup of the complete library, external machine folders and needed media. Keep backups private. A checkpoint shares the disk it protects.
- **Downloads** supports resuming an image alone or reviewing saved setup before creation, when the release still matches. Verification checks size and SHA-256. A bad cache can be retained while a fresh copy downloads elsewhere. Keep your original ISO.
- **Settings → Maintenance → Operating system catalog → Refresh** updates the local cache. `dotnet run --project tools/Catalog -c Release` rewrites the tracked snapshot. Review source failures and the diff before committing. See [reviewed profiles](src/HazeRun/Data/reviewed.txt), [importer](src/HazeRun.Core/Catalog.cs) and [notices](src/HazeRun/Data/NOTICES.md).
- For a test pairing, stop a NAT guest, enable **Guest app pairing**, choose an unused loopback port and run `python hazerun.py` from a copy of the [helper](guest/hazerun.py) inside a signed-in guest. Enter the key privately. Linux needs `gtk-launch`. Keep clocks aligned. Close the helper and unpair when finished. Never expose guest port 19967 to an untrusted network.

## Audit evidence

This is a source, data, build and packaging review of the commit above. The evidence below distinguishes current checks, earlier observations and scenarios still requiring a real device. The proposed fixes have not been applied by this README.

| Check | Result |
| --- | --- |
| Windows x64 Release | Built with zero warnings and errors. |
| ARM64 Release | Cross-compiled with zero warnings and errors. An initial no-restore attempt used x64-only assets and failed with NETSDK1047. Restoring for ARM64 resolved it. No ARM64 runtime test. |
| [Default C# checks](tests/HazeRun.Checks/Program.cs) | 28 passed, including transfer resume, invalid ranges, SQLite reopen, stale process state, catalog fallback, guest-only filtering and target routing. |
| [Python helper checks](tests/guest.py) | Passed local HTTP authentication, nonce replay rejection, inventory and allowed IDs. Desktop process creation was mocked. |
| Unsigned x64 MSIX | Built and inspected. Identity `AryanDas.HazeRun`, version `1.0.1.0`. Core DLL, catalog, reviewed data, licenses, helper, Java verifier, Hyper-V script and 93 platform SVGs were present. No signing, installation or launch in this audit. |
| Earlier development runs | [Validation record](docs/VALIDATION.md) documents Alpine live and persistent boots, QMP, a disposable Android emulator and APK, and an older signed package. Its package hash, UI size and host-inventory observations belong to earlier builds. |
| Outstanding | Current signed startup and upgrade, end-to-end guest launches, live providers, Windows and Ubuntu installations, authorized Mac, physical ARM64, accessibility, CI execution and dependency advisory review. No claim of security certification or complete hardware coverage. |

### What the catalog actually offers

I loaded the checked-in snapshot and reviewed profiles through `Catalog.Load` and counted the computed routes. These counts describe the bundled data. They do not certify URL availability, licensing, compatibility or a successful boot.

| Source | Records | Image definitions |
| --- | ---: | ---: |
| osinfo-db | 1,890 | 0 |
| Apple | 182 | 0 |
| Reviewed profiles | 47 | 0 |
| AOSP | 38 | 0 |
| Parrot | 28 | 0 |
| Ubuntu | 16 | 15 |
| Kali | 4 | 2 |
| Alpine | 2 | 2 |
| **Total** | **2,207** | **19** |

The runtime selects QEMU for **1,345** records. **18** have image metadata and **1,327** need media. The remaining image is Kali ARM64, routed to details. Other routes total 621 details, 192 remote Apple, 44 Android SDK and 5 Hyper-V. Among QEMU records, 421 omit an architecture. Treat those as unknown. Overlapping sources, versions and architectures contribute separate records.

The raw JSON stores a stale `QEMU` route for `db:http://microsoft.com/win/11:x86_64`. The C# getter correctly recalculates **Hyper-V**. This is a data consistency defect, not evidence of a Windows 11 bypass.

## Release blockers

Each entry gives the source, the change to make and the evidence required to close it. **B** items block the affected feature from shipping. A feature that cannot be verified should be visibly unavailable in the release build. Data integrity and startup checks apply to every build.

### B1. Setup reports success without proving readiness

[StartOsEnvironmentSetup](src/HazeRun/MainWindow.Settings.cs#L434) creates folders, catches installer errors as notes, raises global resource limits and then saves `Ready` and displays success. The selected size is described as reserved. [Host.Check](src/HazeRun.Core/Host.cs#L32) does not enforce `Cap.Disk`, and [Session](src/HazeRun.Core/Session.cs) still puts images and machines under the global storage root. A failed or skipped install can therefore look complete.

- **Fix** — Model missing, configuring, ready, failed, cancelled and restart-required states per provider. Recheck required capabilities after every change and on restart. Persist Ready only after those checks pass. Keep optional components separate. Preserve manual limits. Either honor the selected folder and enforce a documented quota or remove the reservation claim and label the number an estimate. Remove local virtual disk requirements for remote Apple setup.
- **Prove** — Simulate no WinGet, failed install, missing firmware, denied access, cancellation, missing SDK and zero free space. None may report success. Set a small custom CPU/RAM cap, run setup and restart. Confirm the cap is unchanged and the created disk lands at the reviewed path.

### B2. Setup can accept agreements and overwrite files

[Settings](src/HazeRun/MainWindow.Settings.cs#L107) and [machine creation](src/HazeRun/MainWindow.Machines.cs#L255) pass both WinGet agreement flags. The environment installer defaults to checked. The PC check can silently save a different QEMU path. [Helper export](src/HazeRun/MainWindow.Settings.cs#L344) writes with `overwrite: true` in both destinations.

- **Fix** — Centralize installer review. Default optional installs off. Show exact ID, source, publisher, version, destination, changes and terms before any host change. Remove automatic agreement acceptance. Use the [WinGet review flow](https://learn.microsoft.com/en-us/windows/package-manager/winget/install) or guide the user to complete it. Keep detection read-only until confirmed. Use create-new for exports, offer Save As, and require explicit replacement confirmation with the full path.
- **Prove** — Cancel each step and compare configuration, files and launched processes. No new installer starts, no existing helper changes and no agreement is accepted. Check that a missing or ambiguous runtime cannot silently become the configured executable.

### B3. Catalog actions promise installations they cannot perform

[ReleaseRow](src/HazeRun/MainWindow.Library.cs#L228) labels every route except Details “Download & install”. [ShowAppleInstallDialog](src/HazeRun/MainWindow.Machines.cs#L383) estimates sizes and time, creates a Windows folder and opens the source URL. Windows requires licensed media. Reviewed Android variants lead to a website. The label hides those differences.

- **Fix** — Create a testable capability resolver shared by rows, dialogs, setup and resume. Return an action, reason, target, required tools, known size and evidence. Use **Download verified image**, **Provide ISO**, **Check Hyper-V**, **Choose SDK image**, **Connect Mac**, **Open official guide** or **Details** as appropriate. Show estimates separately. Remove the Apple folder creation and invented transfer progress expectations. Keep manual ISO import available when a feed fails.
- **Prove** — Run every catalog row through the resolver. On this snapshot only 18 records can offer the current QEMU image path before host checks. No Apple row should present a local installer, write a folder or report an install. No custom media should be called publisher-verified.

### B4. Android can start the wrong release or reuse an unrelated device

[InstallAndroidRelease](src/HazeRun/MainWindow.Machines.cs#L272) falls back to the first installed image, then an arbitrary x86_64 or first available image. Its regex drops minor API components. Generated AVD names use only the display name. The snapshot produces five duplicate name groups. Android 12 API 31 and 32 both become `HazeRun_Android_12`. The code reuses a matching name without checking its configuration.

- **Fix** — Match a structured release identity to a supported SDK package including API, extension, ABI, image variant and device type. Separate Android-x86/custom media from SDK images. Display the exact choice, size and destination before installation. If no match exists, stop and offer explicit alternatives. Persist the selected image and AVD identity and validate both before reuse. Restore a visible SDK folder picker. `ChooseAndroidSdk` exists but the current Settings controls do not call it.
- **Prove** — Test API 31 vs 32, 37 vs 37.2, an incompatible ABI, a missing image, a custom SDK path, two similarly named devices and a pre-existing personal AVD. Confirm no substitute boots or receives an APK. Use disposable targets and simulated unrelated devices in automation.

### B5. Guest pairing needs a safer lifecycle

[Pairing](src/HazeRun.Core/Pairing.cs), [machine actions](src/HazeRun/MainWindow.Machines.cs#L236) and the [guest helper](guest/hazerun.py) authenticate messages and restrict commands. However, the key is serialized in SQLite and displayed again, the guest listens on all interfaces over HTTP, and replay state lives in memory. [Guest launch](src/HazeRun.Core/Applications.cs#L59) retries the open request after a lost reply, which can launch twice. A successful process spawn gives little evidence that the requested app opened.

- **Fix** — Protect secrets with [Windows user-scoped data protection](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection) or Credential Manager. Migrate existing pairings with recovery, rotate on re-pair and revoke on removal. Use a maintained authenticated encrypted transport bound to the intended guest connection. Replace the development [HTTP server](https://docs.python.org/3/library/http.server.html) for production. Keep the command allowlist. Reserve ports uniquely. Give each open operation an idempotency ID and distinguish readiness, accepted launch and confirmed foreground.
- **Prove** — Test wrong identity, stale requests, restart, duplicate delivery, lost acknowledgments, port conflicts, unpair and expired sessions. One intended launch occurs. No cleartext keys appear in new records, normal UI, diagnostics or support bundles. Verify both Linux and Windows interactive guests.

### B6. Disk operations need recoverable ownership and locking

[Machines.Create, Change, Remove and Start](src/HazeRun.Core/Virtualization.cs#L56) use useful checks and locks, but some state is read before locking. Removal releases the folder lock before deleting database records. Creation can leave folders or disks when a tool or database write fails. Removing the library entry keeps the disk without an in-app reattach flow. [Tools.Child](src/HazeRun.Core/Host.cs#L80) checks the final component, not every storage ancestor.

- **Fix** — Persist immutable ownership and the approved storage root at creation. Validate resolved paths, reparse points and file identity immediately before mutations. Serialize operations per machine across instances. Re-read state under lock. Journal file and database phases, including pairing and pin cleanup, and reconcile unfinished work on startup. Offer safe reattachment for recognized standalone disks. Preserve user ISOs, shared images and unrecognized files. Follow [QEMU disk operation guidance](https://www.qemu.org/docs/master/tools/qemu-img.html).
- **Prove** — In disposable directories, interrupt creation, clone, restore and deletion at each phase. Race start against removal from two instances. Verify every retained disk is recoverable, unrelated files have identical hashes, and no duplicate writer or stale running entry survives.

## Reliability and usability

**R** items are required for the listed features to be dependable. These are source observations and failure scenarios to test. A risk described here does not mean a user has already lost data or experienced a crash.

### Startup, state and VM control

| ID and evidence | Required fix | Acceptance test |
| --- | --- | --- |
| **R1 · Startup** — [App](src/HazeRun/App.xaml.cs) constructs SQLite and the window before providing recovery. [Library](src/HazeRun.Core/Library.cs) deserializes whole query results. A malformed entry can block Home. The exception logger writes to the default profile even with a test root. | Initialize in stages, validate stored records, isolate bad rows, report an unsupported schema without resetting data and provide read-only recovery. Use bounded, redacted logging under the actual root. A failed diagnostic write must not throw another exception. | Launch with an invalid preference, corrupt VM row, locked database, newer schema, read-only storage and missing catalog. Preserve originals, show recovery and leave the real profile untouched. |
| **R2 · Migration and backup** — SQLite uses WAL and schema version 1 with JSON payloads. Updates across files and rows have no tested restore procedure. | Version stored payloads, run transactional migrations with backup and rollback, and explicitly dispose DB handles after operations finish. Use a [consistent SQLite backup](https://www.sqlite.org/backup.html) plus a disk manifest. | Restore an older library into an empty test profile, migrate twice, interrupt once and reopen. Verify all machine IDs, attachments, pins, preferences and revoked pairings. |
| **R3 · Worker ownership** — [Worker](src/HazeRun.Core/Virtualization.cs#L210) starts QEMU before recording its PID and start time. A worker can disappear in this gap. A surviving display can lose QMP control. [App](src/HazeRun/App.xaml.cs) runs the worker through the WinUI entry point. | Record a durable start intent and session ID, handle interrupted handoff, verify process identity and held disks before retrying. Distinguish GUI, worker and guest processes in update checks. Defer upgrades while managed sessions are active. | Close and reopen the GUI during startup and while paused. Simulate worker loss before and after PID persistence. Preserve the guest and refuse duplicate starts. Verify safe update deferral. |
| **R4 · Lifecycle** — QMP events overwrite one event field. [Machine actions](src/HazeRun/MainWindow.Machines.cs#L201) issue reset and power commands then wait 350 ms. [Tools.Run](src/HazeRun.Core/Host.cs#L52) kills the process tree on cancellation or timeout even for state-changing operations. | Track acknowledged, pending, completed and failed states. Surface disk I/O and panic events. Give shutdown a bounded wait and a separate force-off confirmation. Use tool-specific cancellation and reconciliation for installers and disk operations. Bound output and distinguish timeout from user cancellation. | Exercise ignored ACPI, paused shutdown, slow startup, process exit, timeout and interrupted checkpoint. Never report shutdown on request alone or force power-off automatically. |
| **R5 · Resource checks** — [Host](src/HazeRun.Core/Host.cs) checks disk capacity and image downloads separately. [Machines](src/HazeRun.Core/Virtualization.cs) probes the current global folder even for older disks. Hyper-V and Android are outside QEMU reservations. | Calculate combined peak requirements per actual volume, including partial files, free-space margin and temporary copies. Refresh immediately before allocation. Validate finite integer input and provider minimums. State precisely which resources are governed. | Test separate volumes, changed storage, nearly full cache, concurrent starts, null or invalid inputs and a low-memory host. Fail before a costly transfer when completion is impossible. |
| **R6 · Windows guests** — [Session.Windows11](src/HazeRun.Core/Session.cs#L51) saves the VM after the multi-step [Hyper-V script](src/HazeRun/Scripts/HyperV.ps1) completes. Partial failure can leave an unmanaged VM. Status is queried on demand and unsupported states fall through to generic controls. | Record creation intent and actual Hyper-V ID. Verify permissions, configuration, switch, firmware, TPM and media. Recover partial creation by identity. Expose valid actions per state, include the VM in session status and explain external management. | With an authorized test host and licensed ISO, validate Gen 2, Secure Boot and TPM, boot, eject and restart. Test denied access, failure after VM creation, a missing switch and external rename/removal. Never bypass requirements. |

### Catalog, transfers and providers

| ID and evidence | Required fix | Acceptance test |
| --- | --- | --- |
| **R7 · Catalog accuracy** — [Refresh](src/HazeRun.Core/Catalog.cs#L67) appends the entire prior set even after successful feeds. Missing builds can retain stale image actions. Derived route and lifecycle values are serialized. [Sorting](src/HazeRun/LibraryViewModel.cs) compares version strings. | Separate historical identity from current availability. Mark retired or unconfirmed images, retain last-good records on failure, omit computed fields from storage and use release-aware version ordering. Validate feed-specific schemas, stable IDs and official links. Never infer tested compatibility from a missing architecture. | Use recorded feed fixtures with removals, changed hashes, partial results, malformed rows, archive limits and conflicting IDs. Verify release 10 sorts after 9, historical records stay searchable, and stale downloads lose their primary action. |
| **R8 · Transfer state** — [Transfers](src/HazeRun.Core/Transfers.cs) keys progress and setup by digest while file locks are directory-specific. [Downloads](src/HazeRun/MainWindow.Machines.cs#L34) joins records by exact media equality and infers interruption from the window's current operation. | Separate content identity from transfer, destination and setup IDs. Persist owner and heartbeat, use one writer per destination, reconcile stale locks and preserve drafts across catalog or storage changes. Revalidate changed metadata and the bytes used at boot. Provide a clear timeout and retry path. | Resume after abrupt exit and storage change. Test two drafts for the same ISO, changed URL, full disk, response without range support, bad checksum and cancel during verification. Never mix drafts or overwrite a good image. |
| **R9 · Android launch** — [Android](src/HazeRun.Core/Android.cs) resolves a launcher component but confirms foreground with substring matching and focuses windows by title. APK reinspection compares identity and certificate metadata without binding review to the exact file digest. | Validate the exact AVD, serial and package/component at launch. Bind the install confirmation to file hash, version, signer and target. Recheck before install. Report ABI, API, profile and service errors separately. Keep [ADB commands scoped to the selected emulator](https://developer.android.com/tools/adb). | Use multiple disposable emulators, overlapping names and a simulated phone. Test offline startup, serial changes, same-signer file replacement and a cold pin launch. No unrelated device receives a command that changes state. |
| **R10 · App routing** — [Applications UI](src/HazeRun/MainWindow.Applications.cs) defaults Discover to WinGet. Launchable filtering uses `IsVirtualApp` even for store results. Hidden old host pins still resolve via [protocol activation](src/HazeRun/App.xaml.cs). The pending selection is one shared record. | Keep Installed and Home guest-only. Label host actions explicitly and separate them from guest discovery. Hide inapplicable filters. Validate protocol IDs, target existence and eligibility before opening. Offer migration or removal of legacy pins. Save pending selections by provider, source ID and destination. | Start with old Windows pins, remove a VM, use a stale shortcut, switch sources mid-search and resume an Android request after setup. No host inventory appears or launches as a guest. |
| **R11 · Discovery and WSLg** — [Applications](src/HazeRun.Core/Applications.cs) parses WinGet column positions and WSL text with a regex. WSL inventory lists desktop filenames without checking launch metadata. F-Droid loads the full index on each query. | Prefer structured output where supported. Test locale, Unicode and truncated columns. Resolve the exact reviewed package version at install time. Respect desktop entry visibility and user entries. Cache authenticated indexes with size, age and refresh limits. Distinguish provider errors from no matches. | Test changed CLI formats, WSL 1 vs 2, missing WSLg, no Flatpak, hidden entries, offline queries, stale metadata and invalid signatures. Verify a real disposable WSLg launch and destination. |
| **R12 · Remote sessions** — [RemoteMac](src/HazeRun.Core/RemoteMac.cs) uses the currently booted simulator. Pins identify the Mac but omit a simulator identifier. Viewer cleanup depends on a continuation. The target picker exposes Simulator only, although core code supports Mac bundles. | Persist a selected simulator UDID and runtime with the Mac ID, check availability and wait for readiness. Validate profile fields before saving. Manage tunnel exit on errors, app close and viewer close. Keep strict SSH host verification. Expose native Mac actions only within Remote Devices if supported. | With an authorized Mac, switch between two simulators with the same app. Verify the correct target or an explicit error. Test denied SSH, missing Xcode, viewer failure, reconnect and tunnel cleanup. |
| **R13 · Pairing and inventory** — The [helper](guest/hazerun.py) captures inventory at startup. Guest readiness and a launcher process can be mistaken for application readiness. | Rescan on demand, remove stale IDs, handle guest sign-out and show manual display fallback. Require explicit pairing for guest app commands. Keep the helper restricted to readiness, listing and known IDs. | Install or remove a guest app after pairing, sign out and reconnect. Confirm a removed ID is rejected and the intended window opens after a new login. |

### Interface, engineering and distribution

| ID and evidence | Required fix | Acceptance test |
| --- | --- | --- |
| **R14 · Appearance and navigation** — [ApplyNavMode](src/HazeRun/MainWindow.Appearance.cs) opens Expanded, then [Go](src/HazeRun/MainWindow.Library.cs#L120) always closes the pane. [SettingsView](src/HazeRun/SettingsView.xaml.cs) rebuilds controls after appearance changes. Some rows use fixed colors. | Respect the selected mode across navigation. Reapply filters and preserve keyboard focus and scroll after changes. Use theme resources and accessible selected states. Keep Home as the root, 1274 × 855 by default, 640 × 480 compact, the Run logo, Mica default and existing menu. Restore plain **OS** for Other, which currently uses a [disc image](src/HazeRun/Assets/Platforms/Other.svg). | Restart with every theme, accent, backdrop, navigation and density option. Switch the OS theme while a solid background is selected. Check high contrast, Narrator, keyboard navigation, text scaling and multiple DPI settings. |
| **R15 · UI responsiveness** — [Draw](src/HazeRun/MainWindow.Library.cs#L147) rebuilds rows and SVG sources on each keystroke. [Session](src/HazeRun.Core/Session.cs) repeatedly resolves settings and may repeat host probing. Settings has a second operation wrapper. Busy commands can silently return. | Debounce searches, discard stale replies, cache reusable icons and host results, move slow work off the UI thread and update changed rows only. Share operation status, cancellation and failure handling across pages. Extract setup, routing and install decisions into injectable services. | Search the full catalog rapidly, navigate during a transfer and refresh while offline. Verify current results, visible progress, keyboard focus and cancellation. Record startup time, UI stalls and memory growth on a named test PC. |
| **R16 · Diagnostics and privacy** — [About](src/HazeRun/AboutView.xaml.cs) describes local data. Some handlers display raw tool errors while Diagnostics stores only the last error type. Recent searches and pairing material share the database. | Provide opt-in, size-limited diagnostic export with operation IDs and versions. Redact credentials, paths, usernames, queries and remote identities. Explain provider-specific network use, local retention and backup behavior. Keep secrets out of logs and CI artifacts. | Seed fake sensitive values and verify they are absent from errors and exports. Clear searches, reopen and check suggestions. Verify offline Home makes no provider request. |
| **R17 · Version and distribution** — [Project](src/HazeRun/HazeRun.csproj) and About use 1.0.0. [Manifest](src/HazeRun/Package.appxmanifest) and built package use 1.0.1.0. [Notices](src/HazeRun/Data/NOTICES.md) identify only a subset of 93 SVGs. | Define product and package versions explicitly in one build policy. Preserve publisher and package identity, display both in diagnostics, and require monotonic upgrades. Inventory each asset's source, author, modifications and redistribution terms. Review third-party data, runtime dependencies and full-trust packaging before publishing. | Compare About, executable, generated manifest and release notes. Verify all shipped assets and licenses against a manifest. Test signed clean install, upgrade, uninstall and recovery on a disposable account. |
| **R18 · Test and release coverage** — [CI](.github/workflows/build.yml) runs default checks and unsigned builds. The Apple assertion checks a route, the offline refresh check starts already cancelled, and Android smoke uses a handmade AVD. [Tests](tests/HazeRun.Checks/Program.cs) sometimes accept broad exception types. | Assert exact failure causes and observable outcomes. Add independent feed, provider, concurrency, UI activation and installer tests. Pin reviewed build tools and actions, lock dependencies, scan advisories, inventory components, and separate untrusted PR builds from approved signing. | Require passing checks on a clean checkout and archived results for each claimed platform. Verify the actual package contents and installed executable. Unavailable hardware is recorded as blocked, never passed. |

## Build and test

Use a Visual Studio Developer PowerShell with the .NET 8 targeting pack, Windows SDK, WinUI and MSIX build tools installed. Run from the repository root. Restore each platform separately. Do not reuse x64-only assets for ARM64.

```powershell
dotnet run --project tests/HazeRun.Checks -c Release
python -B tests/guest.py
dotnet build HazeRun.sln -c Release -p:Platform=ARM64
dotnet build HazeRun.sln -c Release -p:Platform=x64
msbuild src\HazeRun\HazeRun.csproj /restore /t:Build /p:Configuration=Release /p:Platform=x64 /p:GenerateAppxPackageOnBuild=true /p:AppxBundle=Never /p:UapAppxPackageBuildMode=SideloadOnly /p:AppxPackageSigningEnabled=false
```

These are separate checks. Stop on any failing exit code. The MSIX command produces an unsigned test artifact. Use controlled signing for distribution. Never commit keys, test certificates, VM disks, downloaded images, personal libraries or logs. For an unpackaged UI build, add `-p:WindowsPackageType=None` to the x64 solution build and launch its executable with a separate test root.

### Release checks

Use the [smoke-test guide](docs/TESTING.md) for prerequisites, isolated directories, optional downloads and hardware-specific commands. Its 1140 × 720 size is useful as an intermediate layout test. The current default is 1274 × 855. Record commit, package hash, host architecture, runtime versions, test ID, expected result, observed result and sanitized evidence for each check.

- [ ] **G1 — Core and packaging.** Run the commands above from a clean checkout. Run the portable suite on Linux CI. Verify the generated x64 and ARM64 manifests, dependency versions, scripts, catalog and assets. Run the signed app on supported hardware, including actual ARM64 before claiming ARM64 runtime support.
- [ ] **G2 — Startup and upgrade.** Launch offline from Start with a new profile, an upgraded library and malformed preferences. Verify Home, Settings, About, shortcuts, theme persistence and compact layout. Exercise a running worker during a staged update without interrupting its guest. Restore a backup on an isolated profile.
- [ ] **G3 — Linux.** Run the real QEMU disk and worker checks, then `tests/alpine.py` under TCG and WHPX. Include the installed-disk mode. In the packaged UI download Ubuntu, pause, restart HazeRun, resume, install to a new disk, eject the ISO and boot twice. Read a guest-written marker and confirm QMP state, display focus and shutdown. A screenshot alone cannot prove persistent installation.
- [ ] **G4 — Android.** Run both `tests/android.ps1` variants including `-WithApk`. Separately exercise real SDK Manager and AVD Manager setup with approved licenses. Pin the test APK, stop the selected AVD, reopen from Home and confirm the serial and foreground activity. Exercise B4 and R9.
- [ ] **G5 — Windows and WSL.** Test denied and authorized Hyper-V paths, licensed media, virtual TPM, Secure Boot, reboot and recovery. Test WSLg and Flatpak in a disposable distribution. Verify that host inventory never appears on Home or Installed. Review host install cancellation without changing the test PC.
- [ ] **G6 — Guest and remote.** Exercise real graphical helper sessions on Linux and Windows. Verify pairing, revocation and duplicate-request behavior. Use an authorized Mac for SSH, VNC and a specific Simulator. With no Mac available, verify honest setup guidance.
- [ ] **G7 — Failure and release.** Exercise all B and R acceptance tests, accessibility and low-space checks. Verify signed package identity, upgrade behavior, artifact hashes, notices and recovery instructions. Record failures and skipped tests separately. Disable unsupported features before shipment and document limitations with the release.

## Codex prompt

Copy the block below into Codex with the HazeRun repository open. The finding IDs above supply source locations, examples and acceptance tests. This is a future implementation task. The audit itself changes documentation only.

```text
Work in the current aryandas079/hazerun checkout. Read README.md completely, especially B1–B6, R1–R18 and G1–G7. Read docs/TESTING.md, docs/VALIDATION.md and applicable repository instructions. The audit baseline was 040e8b4. Check what changed before applying any recommendation. Reproduce each issue with a focused test where possible. If already fixed, give the current code and test evidence.

Implement the fixes, including real backend behavior and tests. Preserve existing user changes, C#, WinUI 3, the custom title bar, Run branding, Mica default, navigation, Home startup, centered 1274 × 855 size, compact mode, MSIX identity and publisher. Preserve guest-only Installed and Home. Do not delete personal data, use personal guests as test targets, force-stop workers, enable Windows features, install host software, accept agreements, reboot, sign, publish or push without specific authorization. Use isolated libraries, disposable guests and local test fixtures. Keep the UI unelevated. Do not remove working functionality to make tests pass.

1. Baseline and recovery (R1–R3, R17–R18). Capture status and baseline builds. Add regression tests, safe startup, redacted diagnostics, database validation, versioned migrations, consistent backup/restore and worker-aware upgrades. Align version reporting through a documented policy. Verify failures without resetting user data.

2. Setup and consent (B1–B3, R5). Extract a shared capability resolver and setup service. Replace unconditional Ready and generic Download & install with actual provider states and accurate actions. Verify required tools, version, firmware, permissions and paths. Remove silent limits changes, automatic terms acceptance, silent overwrites and fake reservations. Use correct storage roots, per-volume capacity checks and explicit review of every host change.

3. VM integrity (B6, R3–R6). Add stable ownership, cross-process locking, durable operation records and recovery for create, clone, snapshot, restore, start, eject, delete and Hyper-V provisioning. Validate paths and standalone disks. Preserve user ISOs. Make shutdown graceful, force-off separately confirmed and cancellation operation-specific. Surface QMP errors and lost-monitor recovery. Prove Alpine persistence and the complete Ubuntu installer journey. Preserve Windows 11 hardware checks.

4. Catalog and downloads (R7–R8). Separate release identity, historical records and actionable media. Validate source schemas, provenance and hashes. Prevent stale route serialization and stale download actions. Preserve last-good data on errors. Separate content from transfer and draft identity. Test real interruption, destination changes, multiple windows, failed verification and recovery.

5. Android and application routing (B4, R9–R11). Restore the SDK picker. Match explicit API, extension, variant and ABI. Never reuse a same-name device without identity checks. Bind reviewed APK bytes to the selected emulator. Verify the foreground package after cold launch. Enforce guest-only inventory and safe shortcut migration. Fix filters, pending app setup, destination labels, stale responses, WinGet parsing, WSLg entries and authenticated provider caching. Keep host installs explicit and separate.

6. Guest and remote connections (B5, R12–R13). Protect pairing keys with supported Windows storage, migrate or rotate existing keys, use a maintained encrypted transport, reserve ports, revoke on unpair and prevent duplicate launches. Retain the limited guest protocol. Refresh inventory, verify real guest launches and provide manual fallback. Remove local Apple installation claims. Bind Simulator actions to a Mac and UDID. Verify tunnel cleanup and strict host identity checks.

7. UI and release quality (R14–R18). Correct expanded navigation, OS text for Other, filtering, focus, high contrast, compact layout, DPI and theme persistence. Reduce repeated database and icon work. Centralize cancellable async commands. Finish privacy controls, asset attribution, version checks, CI, dependency review and signed-release verification instructions.

After each phase, run its acceptance tests and rebuild affected targets. Continue independent work if hardware, approved media or credentials are unavailable. Never simulate successful installation, guest readiness or hardware results. Keep fixtures out of shipping packages. Run G1–G7 where authorized. Mark every B and R item fixed, already verified, blocked or open, with files, test commands and observed outcomes. Update instructions and validation evidence. Report any unsupported paths, recovery procedure and remaining release blockers. Do not call the product production-ready while a blocker remains or an advertised feature lacks acceptance evidence.
```

[Apache License 2.0](LICENSE) · [Third-party notices](src/HazeRun/Data/NOTICES.md) · [Test guide](docs/TESTING.md) · [Historical validation](docs/VALIDATION.md)
