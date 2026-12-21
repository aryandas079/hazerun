# Codex implementation prompt — Fix and validate the entire HazeRun app

Work directly in the existing `aryandas079/hazerun` repository. You are responsible for implementing, testing and documenting the fixes below. Start by inspecting the checkout, then make actual changes to the application, core services, helper, tooling, tests and packaging wherever necessary. A plan, another audit, a redesigned mockup or a documentation-only change does not complete this assignment.

This prompt contains the full work order. It does not require a previous chat or a separate audit report. The reference revision is `040e8b44d22af106092f446eecb6b6f09e7b4756`. Treat the current checkout as the source of truth. If the code has moved, find the equivalent functions. If a finding is already fixed, verify it with a test and preserve the fix.

## What a user must be able to do

1. Open HazeRun offline without an account. See Home immediately, search a local catalog, understand which actions are possible and configure only the required engine. Select Ubuntu, review version, architecture, source, disk, network and resources, then download, pause, restart the app, resume, verify and boot the installer. After installation, eject the ISO and boot the same disk twice. Launch the VM from Home and demonstrate persistent guest data.
2. Choose a specific virtual target in Applications, list its installed apps, open one, pin it and create a shortcut. Stop the target. Launch the pin and the shortcut in separate tests. Start only the intended target, wait for guest readiness, launch the correct app and focus its display. Offer setup and retain the original selection if something is missing. Never substitute a host application.
3. Manage machines, downloads, provider setup, guest pairing, remote Apple devices, appearance and storage with understandable status and recovery. Close and reopen the GUI during a guest session without losing control or data. A failure on one provider must leave unrelated functionality usable.

## Preserve the product

- Keep HazeRun, C#, .NET, WinUI 3, the existing solution and package identity `AryanDas.HazeRun`, publisher, Run artwork, icons, custom title bar and Mica default. Retain the displayed 1.0.0 product version unless a version change is authorized. Inspect the existing MSIX version before packaging. Never downgrade it or reuse an installed identity for different bytes.
- Keep Home as the default with empty back history, centered 1274 × 855 within the work area, compact 640 × 480, Ctrl+K, Alt+Left, the collapsible menu, and Settings and About in the footer. Keep Home, Operating Systems, Applications, My Machines, Downloads and Remote Devices. Retain the five platform marks and plain “OS” text for Other.
- Keep Installed, pinned-app surfaces and Home search restricted to virtual targets. Do not enumerate the host Start menu at startup. Keep explicit Windows host discovery and installation separate and clearly labeled. Preserve existing saved data and provide a deliberate migration path for legacy shortcuts.
- Preserve all working flows and user edits. Do not replace the repository, reset Git history, discard local changes, push, publish, or sign a release without authorization. Do not introduce a second UI stack or replace working services with fixtures.
- Keep the normal app unelevated. Obtain explicit consent before installing dependencies or host software, enabling Windows features, accepting terms, changing trust settings, rebooting, replacing files or deleting data. Never interrupt a real VM or use personal guests, phones, WSL distributions or remote Macs for tests. Use approved disposable targets only. Do not bypass Windows requirements, activation, device permissions or Apple licensing.

## How to execute

1. Read applicable repository instructions, inspect Git status, identify prior user changes and inventory the actual solution, tools, dependencies and supported host capabilities. Record the starting commit and run the baseline commands below. No need to wait for routine coding approvals.
2. Follow the phases in order. For each ID, reproduce the issue or write a focused regression test first where feasible. Implement the behavior in the owning service, wire it into WinUI, test failure and cancellation paths, then run the relevant checks. Do not simply change a label when the underlying operation is wrong.
3. Keep the UI responsive. Use typed results and cancellable services injected into view models. Use supported SDKs and fresh primary documentation for changing provider interfaces. Keep production logic out of test harnesses. Use fakes only to test isolated behavior and failure conditions. A fake is never evidence of a real guest boot, install or launch.
4. After each phase, build x64 Release and run the applicable tests. Fix regressions before proceeding. If a device, license, permission or provider is unavailable, record the exact block and continue all independent work. For long sessions maintain a concise progress record by ID so a later run can resume without repeating completed work.
5. Treat B1–B6 as release blockers. Complete R1–R18 as well. Keep features unavailable with a clear explanation when a prerequisite is absent. Hiding a broken feature does not count as implementing it. Do not claim production readiness until the release checks and the evidence for the advertised features pass.

## Phase 0 — Establish a recoverable baseline

Use Developer PowerShell in the repository root with the .NET 8 targeting pack, Visual Studio WinUI and MSIX tools and the Windows SDK. Restore for each architecture. Do not depend on a developer-specific Visual Studio path, drive or certificate.

```powershell
git status --short --branch
git rev-parse HEAD
dotnet run --project tests/HazeRun.Checks -c Release
python -B tests/guest.py
dotnet build HazeRun.sln -c Release -p:Platform=ARM64
dotnet build HazeRun.sln -c Release -p:Platform=x64
```

Check each exit code. For isolated Windows UI tests use a new process with a unique absolute `HAZERUN_HOME` under ignored test output. Confirm that the app and its workers actually use it. This variable does not isolate SDK tools, Hyper-V, WSL, ADB, host installers, credentials or remote profiles. Isolate those separately. Do not copy production secrets into fixtures.

At the reference revision the default C# suite passed 28 checks and the Python test used mocked desktop activation. Both Release targets compiled and an unsigned x64 package built. That baseline did not validate the current signed installation. An earlier build failed in a Windows high-contrast event subscription. Check the current startup path before assuming that fault is still present. Verify startup in a real packaged window rather than relying on a PID.

## Phase 1 — Protect startup, data and user decisions

Keep the existing library usable throughout the migration. Apply these safety fixes before exercising installation or destructive lifecycle paths. Test recovery with generated data only.

### R1. Startup

App (`src/HazeRun/App.xaml.cs`) constructs SQLite and the window before providing recovery. Library (`src/HazeRun.Core/Library.cs`) deserializes whole query results. A malformed entry can block Home. The exception logger writes to the default profile even with a test root.

- **Implement** — Initialize in stages, validate stored records, isolate bad rows, report an unsupported schema without resetting data and provide read-only recovery. Use bounded, redacted logging under the actual root. A failed diagnostic write must not throw another exception.
- **Acceptance test** — Launch with an invalid preference, corrupt VM row, locked database, newer schema, read-only storage and missing catalog. Preserve originals, show recovery and leave the real profile untouched.

### R2. Migration and backup

SQLite uses WAL and schema version 1 with JSON payloads. Updates across files and rows have no tested restore procedure.

- **Implement** — Version stored payloads, run transactional migrations with backup and rollback, and explicitly dispose DB handles after operations finish. Use a [consistent SQLite backup](https://www.sqlite.org/backup.html) plus a disk manifest.
- **Acceptance test** — Restore an older library into an empty test profile, migrate twice, interrupt once and reopen. Verify all machine IDs, attachments, pins, preferences and revoked pairings.

### B2. Setup can accept agreements and overwrite files

Settings (`src/HazeRun/MainWindow.Settings.cs:107`) and machine creation (`src/HazeRun/MainWindow.Machines.cs:255`) pass both WinGet agreement flags. The environment installer defaults to checked. The PC check can silently save a different QEMU path. Helper export (`src/HazeRun/MainWindow.Settings.cs:344`) writes with `overwrite: true` in both destinations.

- **Implement** — Centralize installer review. Default optional installs off. Show exact ID, source, publisher, version, destination, changes and terms before any host change. Remove automatic agreement acceptance. Use the [WinGet review flow](https://learn.microsoft.com/en-us/windows/package-manager/winget/install) or guide the user to complete it. Keep detection read-only until confirmed. Use create-new for exports, offer Save As, and require explicit replacement confirmation with the full path.
- **Acceptance test** — Cancel each step and compare configuration, files and launched processes. No new installer starts, no existing helper changes and no agreement is accepted. Check that a missing or ambiguous runtime cannot silently become the configured executable.

### R16. Diagnostics and privacy

About (`src/HazeRun/AboutView.xaml.cs`) describes local data. Some handlers display raw tool errors while Diagnostics stores only the last error type. Recent searches and pairing material share the database.

- **Implement** — Provide opt-in, size-limited diagnostic export with operation IDs and versions. Redact credentials, paths, usernames, queries and remote identities. Explain provider-specific network use, local retention and backup behavior. Keep secrets out of logs and CI artifacts.
- **Acceptance test** — Seed fake sensitive values and verify they are absent from errors and exports. Clear searches, reopen and check suggestions. Verify offline Home makes no provider request.

## Phase 2 — Make setup and catalog actions truthful

Use the same capability decision for every entry point. Keep OS catalog membership, media availability, host compatibility, configured runtime and proven guest readiness as separate facts. Move these decisions out of the window code so they are independently testable.

The reference snapshot contains 2,207 records from osinfo-db (1,890), Apple (182), reviewed profiles (47), AOSP (38), Parrot (28), Ubuntu (16), Kali (4) and Alpine (2). Only 19 contain image definitions and 18 use the supported QEMU route. A Kali ARM64 image is details-only. The runtime recomputes the Windows 11 x64 route as Hyper-V despite a stale QEMU field in the JSON. Count current data dynamically and test both import and runtime routing. Do not hard-code counts or erase historical entries to pass tests.

### B1. Setup reports success without proving readiness

StartOsEnvironmentSetup (`src/HazeRun/MainWindow.Settings.cs:434`) creates folders, catches installer errors as notes, raises global resource limits and then saves `Ready` and displays success. The selected size is described as reserved. Host.Check (`src/HazeRun.Core/Host.cs:32`) does not enforce `Cap.Disk`, and Session (`src/HazeRun.Core/Session.cs`) still puts images and machines under the global storage root. A failed or skipped install can therefore look complete.

- **Implement** — Model missing, configuring, ready, failed, cancelled and restart-required states per provider. Recheck required capabilities after every change and on restart. Persist Ready only after those checks pass. Keep optional components separate. Preserve manual limits. Either honor the selected folder and enforce a documented quota or remove the reservation claim and label the number an estimate. Remove local virtual disk requirements for remote Apple setup.
- **Acceptance test** — Simulate no WinGet, failed install, missing firmware, denied access, cancellation, missing SDK and zero free space. None may report success. Set a small custom CPU/RAM cap, run setup and restart. Confirm the cap is unchanged and the created disk lands at the reviewed path.

### B3. Catalog actions promise installations they cannot perform

ReleaseRow (`src/HazeRun/MainWindow.Library.cs:228`) labels every route except Details “Download & install”. ShowAppleInstallDialog (`src/HazeRun/MainWindow.Machines.cs:383`) estimates sizes and time, creates a Windows folder and opens the source URL. Windows requires licensed media. Reviewed Android variants lead to a website. The label hides those differences.

- **Implement** — Create a testable capability resolver shared by rows, dialogs, setup and resume. Return an action, reason, target, required tools, known size and evidence. Use **Download verified image**, **Provide ISO**, **Check Hyper-V**, **Choose SDK image**, **Connect Mac**, **Open official guide** or **Details** as appropriate. Show estimates separately. Remove the Apple folder creation and invented transfer progress expectations. Keep manual ISO import available when a feed fails.
- **Acceptance test** — Run every catalog row through the resolver. On the reference snapshot only 18 records can offer the current QEMU image path before host checks. No Apple row should present a local installer, write a folder or report an install. No custom media should be called publisher-verified.

### R5. Resource checks

Host (`src/HazeRun.Core/Host.cs`) checks disk capacity and image downloads separately. Machines (`src/HazeRun.Core/Virtualization.cs`) probes the current global folder even for older disks. Hyper-V and Android are outside QEMU reservations.

- **Implement** — Calculate combined peak requirements per actual volume, including partial files, free-space margin and temporary copies. Refresh immediately before allocation. Validate finite integer input and provider minimums. State precisely which resources are governed.
- **Acceptance test** — Test separate volumes, changed storage, nearly full cache, concurrent starts, null or invalid inputs and a low-memory host. Fail before a costly transfer when completion is impossible.

### R7. Catalog accuracy

Refresh (`src/HazeRun.Core/Catalog.cs:67`) appends the entire prior set even after successful feeds. Missing builds can retain stale image actions. Derived route and lifecycle values are serialized. Sorting (`src/HazeRun/LibraryViewModel.cs`) compares version strings.

- **Implement** — Separate historical identity from current availability. Mark retired or unconfirmed images, retain last-good records on failure, omit computed fields from storage and use release-aware version ordering. Validate feed-specific schemas, stable IDs and official links. Never infer tested compatibility from a missing architecture.
- **Acceptance test** — Use recorded feed fixtures with removals, changed hashes, partial results, malformed rows, archive limits and conflicting IDs. Verify release 10 sorts after 9, historical records stay searchable, and stale downloads lose their primary action.

### R8. Transfer state

Transfers (`src/HazeRun.Core/Transfers.cs`) keys progress and setup by digest while file locks are directory-specific. Downloads (`src/HazeRun/MainWindow.Machines.cs:34`) joins records by exact media equality and infers interruption from the window's current operation.

- **Implement** — Separate content identity from transfer, destination and setup IDs. Persist owner and heartbeat, use one writer per destination, reconcile stale locks and preserve drafts across catalog or storage changes. Revalidate changed metadata and the bytes used at boot. Provide a clear timeout and retry path.
- **Acceptance test** — Resume after abrupt exit and storage change. Test two drafts for the same ISO, changed URL, full disk, response without range support, bad checksum and cancel during verification. Never mix drafts or overwrite a good image.

## Phase 3 — Prove VM lifecycle and disk integrity

Keep the QEMU window interactive, use WHPX when supported and make TCG performance limitations visible. Preserve the private QMP channel and the existing restrictions on backing files. Keep NAT optional, leave unsupported legacy guests isolated and require opt-in for sharing and port forwarding. Protect the user's original ISO at every step. Make the Linux journey work first, then verify the Windows branch.

### B6. Disk operations need recoverable ownership and locking

Machines.Create, Change, Remove and Start (`src/HazeRun.Core/Virtualization.cs:56`) use useful checks and locks, but some state is read before locking. Removal releases the folder lock before deleting database records. Creation can leave folders or disks when a tool or database write fails. Removing the library entry keeps the disk without an in-app reattach flow. Tools.Child (`src/HazeRun.Core/Host.cs:80`) checks the final component, not every storage ancestor.

- **Implement** — Persist immutable ownership and the approved storage root at creation. Validate resolved paths, reparse points and file identity immediately before mutations. Serialize operations per machine across instances. Re-read state under lock. Journal file and database phases, including pairing and pin cleanup, and reconcile unfinished work on startup. Offer safe reattachment for recognized standalone disks. Preserve user ISOs, shared images and unrecognized files. Follow [QEMU disk operation guidance](https://www.qemu.org/docs/master/tools/qemu-img.html).
- **Acceptance test** — In disposable directories, interrupt creation, clone, restore and deletion at each phase. Race start against removal from two instances. Verify every retained disk is recoverable, unrelated files have identical hashes, and no duplicate writer or stale running entry survives.

### R3. Worker ownership

Worker (`src/HazeRun.Core/Virtualization.cs:210`) starts QEMU before recording its PID and start time. A worker can disappear in this gap. A surviving display can lose QMP control. App (`src/HazeRun/App.xaml.cs`) runs the worker through the WinUI entry point.

- **Implement** — Record a durable start intent and session ID, handle interrupted handoff, verify process identity and held disks before retrying. Distinguish GUI, worker and guest processes in update checks. Defer upgrades while managed sessions are active.
- **Acceptance test** — Close and reopen the GUI during startup and while paused. Simulate worker loss before and after PID persistence. Preserve the guest and refuse duplicate starts. Verify safe update deferral.

### R4. Lifecycle

QMP events overwrite one event field. Machine actions (`src/HazeRun/MainWindow.Machines.cs:201`) issue reset and power commands then wait 350 ms. Tools.Run (`src/HazeRun.Core/Host.cs:52`) kills the process tree on cancellation or timeout even for state-changing operations.

- **Implement** — Track acknowledged, pending, completed and failed states. Surface disk I/O and panic events. Give shutdown a bounded wait and a separate force-off confirmation. Use tool-specific cancellation and reconciliation for installers and disk operations. Bound output and distinguish timeout from user cancellation.
- **Acceptance test** — Exercise ignored ACPI, paused shutdown, slow startup, process exit, timeout and interrupted checkpoint. Never report shutdown on request alone or force power-off automatically.

### R6. Windows guests

Session.Windows11 (`src/HazeRun.Core/Session.cs:51`) saves the VM after the multi-step Hyper-V script (`src/HazeRun/Scripts/HyperV.ps1`) completes. Partial failure can leave an unmanaged VM. Status is queried on demand and unsupported states fall through to generic controls.

- **Implement** — Record creation intent and actual Hyper-V ID. Verify permissions, configuration, switch, firmware, TPM and media. Recover partial creation by identity. Expose valid actions per state, include the VM in session status and explain external management.
- **Acceptance test** — With an authorized test host and licensed ISO, validate Gen 2, Secure Boot and TPM, boot, eject and restart. Test denied access, failure after VM creation, a missing switch and external rename/removal. Never bypass requirements.

## Phase 4 — Fix Android and application routing

Keep the SDK Manager, AVD Manager, Emulator and ADB roles distinct. For discovery, inventory, installation and launch use explicit provider and target identities rather than display names. Revalidate the destination at execution time. Surface target-specific setup and recovery without discarding the original app selection.

### B4. Android can start the wrong release or reuse an unrelated device

InstallAndroidRelease (`src/HazeRun/MainWindow.Machines.cs:272`) falls back to the first installed image, then an arbitrary x86_64 or first available image. Its regex drops minor API components. Generated AVD names use only the display name. The reference snapshot produces five duplicate name groups. Android 12 API 31 and 32 both become `HazeRun_Android_12`. The code reuses a matching name without checking its configuration.

- **Implement** — Match a structured release identity to a supported SDK package including API, extension, ABI, image variant and device type. Separate Android-x86/custom media from SDK images. Display the exact choice, size and destination before installation. If no match exists, stop and offer explicit alternatives. Persist the selected image and AVD identity and validate both before reuse. Restore a visible SDK folder picker. `ChooseAndroidSdk` exists but the current Settings controls do not call it.
- **Acceptance test** — Test API 31 vs 32, 37 vs 37.2, an incompatible ABI, a missing image, a custom SDK path, two similarly named devices and a pre-existing personal AVD. Confirm no substitute boots or receives an APK. Use disposable targets and simulated unrelated devices in automation.

### R9. Android launch

Android (`src/HazeRun.Core/Android.cs`) resolves a launcher component but confirms foreground with substring matching and focuses windows by title. APK reinspection compares identity and certificate metadata without binding review to the exact file digest.

- **Implement** — Validate the exact AVD, serial and package/component at launch. Bind the install confirmation to file hash, version, signer and target. Recheck before install. Report ABI, API, profile and service errors separately. Keep [ADB commands scoped to the selected emulator](https://developer.android.com/tools/adb).
- **Acceptance test** — Use multiple disposable emulators, overlapping names and a simulated phone. Test offline startup, serial changes, same-signer file replacement and a cold pin launch. No unrelated device receives a command that changes state.

### R10. App routing

Applications UI (`src/HazeRun/MainWindow.Applications.cs`) defaults Discover to WinGet. Launchable filtering uses `IsVirtualApp` even for store results. Hidden old host pins still resolve via protocol activation (`src/HazeRun/App.xaml.cs`). The pending selection is one shared record.

- **Implement** — Keep Installed and Home guest-only. Label host actions explicitly and separate them from guest discovery. Hide inapplicable filters. Validate protocol IDs, target existence and eligibility before opening. Offer migration or removal of legacy pins. Save pending selections by provider, source ID and destination.
- **Acceptance test** — Start with old Windows pins, remove a VM, use a stale shortcut, switch sources mid-search and resume an Android request after setup. No host inventory appears or launches as a guest.

### R11. Discovery and WSLg

Applications (`src/HazeRun.Core/Applications.cs`) parses WinGet column positions and WSL text with a regex. WSL inventory lists desktop filenames without checking launch metadata. F-Droid loads the full index on each query.

- **Implement** — Prefer structured output where supported. Test locale, Unicode and truncated columns. Resolve the exact reviewed package version at install time. Respect desktop entry visibility and user entries. Cache authenticated indexes with size, age and refresh limits. Distinguish provider errors from no matches.
- **Acceptance test** — Test changed CLI formats, WSL 1 vs 2, missing WSLg, no Flatpak, hidden entries, offline queries, stale metadata and invalid signatures. Verify a real disposable WSLg launch and destination.

## Phase 5 — Secure guest apps and remote devices

Retain the existing pairing protocol's narrow scope. Do not add arbitrary remote commands or a general-purpose shell. Use maintained security libraries, authenticated connections and explicit trust decisions. Keep Apple workflows on a Mac the user controls.

### B5. Guest pairing needs a safer lifecycle

Pairing (`src/HazeRun.Core/Pairing.cs`), machine actions (`src/HazeRun/MainWindow.Machines.cs:236`) and the guest helper (`guest/hazerun.py`) authenticate messages and restrict commands. However, the key is serialized in SQLite and displayed again, the guest listens on all interfaces over HTTP, and replay state lives in memory. Guest launch (`src/HazeRun.Core/Applications.cs:59`) retries the open request after a lost reply, which can launch twice. A successful process spawn gives little evidence that the requested app opened.

- **Implement** — Protect secrets with [Windows user-scoped data protection](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection) or Credential Manager. Migrate existing pairings with recovery, rotate on re-pair and revoke on removal. Use a maintained authenticated encrypted transport bound to the intended guest connection. Replace the development [HTTP server](https://docs.python.org/3/library/http.server.html) for production. Keep the command allowlist. Reserve ports uniquely. Give each open operation an idempotency ID and distinguish readiness, accepted launch and confirmed foreground.
- **Acceptance test** — Test wrong identity, stale requests, restart, duplicate delivery, lost acknowledgments, port conflicts, unpair and expired sessions. One intended launch occurs. No cleartext keys appear in new records, normal UI, diagnostics or support bundles. Verify both Linux and Windows interactive guests.

### R13. Pairing and inventory

The helper (`guest/hazerun.py`) captures inventory at startup. Guest readiness and a launcher process can be mistaken for application readiness.

- **Implement** — Rescan on demand, remove stale IDs, handle guest sign-out and show manual display fallback. Require explicit pairing for guest app commands. Keep the helper restricted to readiness, listing and known IDs.
- **Acceptance test** — Install or remove a guest app after pairing, sign out and reconnect. Confirm a removed ID is rejected and the intended window opens after a new login.

### R12. Remote sessions

RemoteMac (`src/HazeRun.Core/RemoteMac.cs`) uses the currently booted simulator. Pins identify the Mac but omit a simulator identifier. Viewer cleanup depends on a continuation. The target picker exposes Simulator only, although core code supports Mac bundles.

- **Implement** — Persist a selected simulator UDID and runtime with the Mac ID, check availability and wait for readiness. Validate profile fields before saving. Manage tunnel exit on errors, app close and viewer close. Keep strict SSH host verification. Expose native Mac actions only within Remote Devices if supported.
- **Acceptance test** — With an authorized Mac, switch between two simulators with the same app. Verify the correct target or an explicit error. Test denied SSH, missing Xcode, viewer failure, reconnect and tunnel cleanup.

## Phase 6 — Finish Windows UX and accessibility

Review every page, dialog and empty state, including first launch, offline, loading, busy, failed, cancelled and retry states. Use native WinUI controls, concise actions, consistent spacing and accessible keyboard focus. Keep Settings organized into Appearance, App setup, Operating systems, Connections and Maintenance. Preserve Windows, Light and Dark themes, accent palette, Mica, Mica Alt, Acrylic and Solid options, navigation mode, density and reset. Apply changes immediately and verify persistence on restart. Restore defaults without resetting any machine configuration.

### R14. Appearance and navigation

ApplyNavMode (`src/HazeRun/MainWindow.Appearance.cs`) opens Expanded, then Go (`src/HazeRun/MainWindow.Library.cs:120`) always closes the pane. SettingsView (`src/HazeRun/SettingsView.xaml.cs`) rebuilds controls after appearance changes. Some rows use fixed colors.

- **Implement** — Respect the selected mode across navigation. Reapply filters and preserve keyboard focus and scroll after changes. Use theme resources and accessible selected states. Keep Home as the root, 1274 × 855 by default, 640 × 480 compact, the Run logo, Mica default and existing menu. Restore plain **OS** for Other, which currently uses a disc image (`src/HazeRun/Assets/Platforms/Other.svg`).
- **Acceptance test** — Restart with every theme, accent, backdrop, navigation and density option. Switch the OS theme while a solid background is selected. Check high contrast, Narrator, keyboard navigation, text scaling and multiple DPI settings.

### R15. UI responsiveness

Draw (`src/HazeRun/MainWindow.Library.cs:147`) rebuilds rows and SVG sources on each keystroke. Session (`src/HazeRun.Core/Session.cs`) repeatedly resolves settings and may repeat host probing. Settings has a second operation wrapper. Busy commands can silently return.

- **Implement** — Debounce searches, discard stale replies, cache reusable icons and host results, move slow work off the UI thread and update changed rows only. Share operation status, cancellation and failure handling across pages. Extract setup, routing and install decisions into injectable services.
- **Acceptance test** — Search the full catalog rapidly, navigate during a transfer and refresh while offline. Verify current results, visible progress, keyboard focus and cancellation. Record startup time, UI stalls and memory growth on a named test PC.

## Phase 7 — Harden distribution and prove the result

Keep unsigned PR builds separate from trusted release signing. Make the workflow verify what actually ships. Document minimum supported Windows and runtime versions based on observed compatibility. Provide clear guidance for clean installation, in-place updates, recovery and uninstall while preserving user data.

### R17. Version and distribution

Project (`src/HazeRun/HazeRun.csproj`) and About use 1.0.0. Manifest (`src/HazeRun/Package.appxmanifest`) and built package use 1.0.1.0. Notices (`src/HazeRun/Data/NOTICES.md`) identify only a subset of 93 SVGs.

- **Implement** — Define product and package versions explicitly in one build policy. Preserve publisher and package identity, display both in diagnostics, and require monotonic upgrades. Inventory each asset's source, author, modifications and redistribution terms. Review third-party data, runtime dependencies and full-trust packaging before publishing.
- **Acceptance test** — Compare About, executable, generated manifest and release notes. Verify all shipped assets and licenses against a manifest. Test signed clean install, upgrade, uninstall and recovery on a disposable account.

### R18. Test and release coverage

CI (`.github/workflows/build.yml`) runs default checks and unsigned builds. The Apple assertion checks a route, the offline refresh check starts already cancelled, and Android smoke uses a handmade AVD. Tests (`tests/HazeRun.Checks/Program.cs`) sometimes accept broad exception types.

- **Implement** — Assert exact failure causes and observable outcomes. Add independent feed, provider, concurrency, UI activation and installer tests. Pin reviewed build tools and actions, lock dependencies, scan advisories, inventory components, and separate untrusted PR builds from approved signing.
- **Acceptance test** — Require passing checks on a clean checkout and archived results for each claimed platform. Verify the actual package contents and installed executable. Unavailable hardware is recorded as blocked, never passed.

## Phase 8 — Run the end-to-end release checks

Repeat the baseline commands on the final revision. Run the following Windows checks individually as prerequisites and authorization permit. Inspect the current test harnesses first and adjust paths to verified test tools. Keep tests serial when they share output, guest names or devices.

### Local and provider checks

```powershell
dotnet run --project tests/HazeRun.Checks -c Release -- qemu out/lab/qemu
dotnet run --project tests/HazeRun.Checks -c Release -- providers
dotnet run --project tests/HazeRun.Checks -c Release -- download
```

The last two checks contact external services. Record the provider, result and verification outcome. Do not install provider apps on the host during discovery tests. Test failed refresh and unavailable services with deterministic local fixtures as well.

### Linux boot and controller checks

Use verified QEMU and qemu-img, Python 3 and 7-Zip. Confirm the scripts attach only a fresh disposable disk. The install test writes to that disk and contacts the Alpine repository. Use a dedicated test shell. The Ubuntu check downloads a large ISO and produces installer captures for review. It does not complete a full Ubuntu installation.

```powershell
$env:HAZERUN_ACCEL = 'tcg'
python tests/alpine.py out/lab/qemu
$env:HAZERUN_ACCEL = 'whpx'
python tests/alpine.py out/lab/qemu
dotnet run --project tests/HazeRun.Checks -c Release -- worker out/lab/qemu out/lab/alpine.iso
$env:HAZERUN_INSTALL_TEST = '1'
python tests/alpine.py out/lab/qemu
Remove-Item Env:HAZERUN_INSTALL_TEST
dotnet run --project tests/HazeRun.Checks -c Release -- ubuntu out/lab/qemu
```

If WHPX is unavailable, report it and run the supported software-emulation tests. Complete the real packaged Ubuntu journey separately with adequate space and approved media.

### Android checks

Use a disposable AVD home and an authorized SDK image. Confirm the test identity is unused and the correct serial is selected before any installation, launch or shutdown. Use a dedicated test process and verify the cleanup affects only the test emulator.

```powershell
pwsh -NoProfile -File tests/android.ps1
pwsh -NoProfile -File tests/android.ps1 -WithApk
```

### Packaging

```powershell
msbuild src\HazeRun\HazeRun.csproj /restore /t:Build /p:Configuration=Release /p:Platform=x64 /p:GenerateAppxPackageOnBuild=true /p:AppxBundle=Never /p:UapAppxPackageBuildMode=SideloadOnly /p:AppxPackageSigningEnabled=false
```

Repeat with Platform=ARM64. Inspect package identity, version, architecture, runtime dependencies, icons, notices, catalog, guest helper, Java index verifier, Hyper-V script and core library. Verify private keys, personal data, credentials, VM disks and test artifacts are excluded. A signed test on an authorized machine is a separate gate. If signing or installation is unavailable, explicitly report that limitation.

### Required evidence

- [ ] **G1 — Core and packaging.** Run the commands above from a clean checkout. Run the portable suite on Linux CI. Verify the generated x64 and ARM64 manifests, dependency versions, scripts, catalog and assets. Run the signed app on supported hardware, including actual ARM64 before claiming ARM64 runtime support.
- [ ] **G2 — Startup and upgrade.** Launch offline from Start with a new profile, an upgraded library and malformed preferences. Verify Home, Settings, About, shortcuts, theme persistence and compact layout. Exercise a running worker during a staged update without interrupting its guest. Restore a backup on an isolated profile.
- [ ] **G3 — Linux.** Run the real QEMU disk and worker checks, then `tests/alpine.py` under TCG and WHPX. Include the installed-disk mode. In the packaged UI download Ubuntu, pause, restart HazeRun, resume, install to a new disk, eject the ISO and boot twice. Read a guest-written marker and confirm QMP state, display focus and shutdown. A screenshot alone cannot prove persistent installation.
- [ ] **G4 — Android.** Run both `tests/android.ps1` variants including `-WithApk`. Separately exercise real SDK Manager and AVD Manager setup with approved licenses. Pin the test APK, stop the selected AVD, reopen from Home and confirm the serial and foreground activity. Exercise B4 and R9.
- [ ] **G5 — Windows and WSL.** Test denied and authorized Hyper-V paths, licensed media, virtual TPM, Secure Boot, reboot and recovery. Test WSLg and Flatpak in a disposable distribution. Verify that host inventory never appears on Home or Installed. Review host install cancellation without changing the test PC.
- [ ] **G6 — Guest and remote.** Exercise real graphical helper sessions on Linux and Windows. Verify pairing, revocation and duplicate-request behavior. Use an authorized Mac for SSH, VNC and a specific Simulator. With no Mac available, verify honest setup guidance.
- [ ] **G7 — Failure and release.** Exercise all B and R acceptance tests, accessibility and low-space checks. Verify signed package identity, upgrade behavior, artifact hashes, notices and recovery instructions. Record failures and skipped tests separately. Disable unsupported features before shipment and document limitations with the release.

## Final deliverables

- Working changes in the existing repository, including automated regression tests and updated CI. Keep the changes reviewable. Remove any temporary production logging or diagnostic code that does not belong in the product.
- Updated README, test guide and validation record reflecting the exact final build. Identify actual supported features, required software, storage locations, guest pairing boundaries, startup recovery and upgrade behavior. Keep historical evidence distinct from new results.
- A completion table with one row for each of B1–B6, R1–R18 and G1–G7. Include the outcome, changed files, test or observation, and remaining dependency. Use “verified”, “implemented but unverified”, “blocked” or “open” accurately. Do not mark a test passed because it compiled, a process started or a command returned zero without the expected outcome.
- A release decision explaining whether the current artifacts are safe to distribute, which configurations were exercised, which need hardware or authorization and exactly how to finish any blocked checks. Include artifact paths, hashes, signing status, known limitations and rollback instructions. Keep sensitive values out of the report.

Start now with the real checkout and the baseline. Continue through all feasible implementation and verification work. Leave no independent tasks unfinished just because another platform is unavailable.
