# Historical HazeRun 1.0.0 validation record

For the revised application and unsigned 1.0.4.0 package, see [current validation](FIX-VALIDATION.md). Results below predate these changes.

Windows x64 development run, December 21, 2026. The checkout retains the original WinUI shell, Mica, icons, MSIX identity and the existing 1.0.0 version correction. The tests used a separate library and disposable guests. No Windows features were enabled. No personal VM was used as a test target.

## Observed

| Area | Result |
| --- | --- |
| Baseline | Windows x64 Release compiled before changes. |
| Final compilation | Release x64 and ARM64 each built with zero warnings or errors. ARM64 was cross-compiled on Windows x64. |
| Packaging and installation | Windows rejected different contents with an identical package version. The signed x64 revision 1.0.0.1 (29,225,896 bytes) updated the existing package in place. The displayed version remains 1.0.0. Get-AuthenticodeSignature returned Valid. The installed core DLL hash matched the build. The Start entry, responding HazeRun window and SQLite library were present. Package SHA-256 was 4B03179B15A606DFF83BE92E02A21DE49BCBE20CCF732E93FB86AAD190A97C88. |
| QEMU | Windows QEMU 11.2.0. Verified the portable distribution against its upstream SHA-512 before extracting it under ignored out/lab. Both WHPX and TCG available. |
| Linux live guest | Alpine virt 3.25.1 x86_64 ISO, 71,303,168 bytes. SHA-256 898a1dbca84095f8d154feb34c190d2e7d0c158057bf4013b41b666212d57352 matched the Alpine release manifest. Both TCG and WHPX produced the real Alpine login prompt. QMP stop/continue and guest poweroff passed. A marker written to a new disk survived restart. A separate WHPX boot ran from a prepared hybrid QCOW2 with no ISO. |
| Installed guest | On WHPX, setup-disk installed Alpine into a fresh 2 GiB virtual disk via the official v3.25 repository. After removing the ISO and direct kernel, the guest booted through SYSLINUX twice with Linux 7.3.10-0-virt. The second disk-only boot read the earlier file under /root. Both shut down from the guest. |
| WinUI | Inspected Home and the catalog at 1140 × 720 and Home, navigation, Settings and Applications at 640 × 480 on this display. The Windows Start inventory contained 247 entries. Selected Alpine through the isolated unpackaged app using a prefilled cache and confirmed the WHPX display reached login. The live image ignored an ACPI request. Closing its idle QEMU window recorded Stopped in SQLite. Automatic list reconciliation was added after observing stale display state. |
| Worker | Actual QMP, duplicate start rejection, pause, reopening the same SQLite library from a second instance, resume and show display passed. The worker test uses a console entry point. |
| Recovery | A fixture with a stale worker PID and live display PID retained the machine reservation and rejected a second start. Paused machine settings survived a SQLite reopen. Verification resumed on complete partial bytes without another network request. Malformed JSON, a null release entry and an unknown app target were rejected. |
| Storage and downloads | SQLite migration and reopen, invalid paths, stale PID, resource reservations, interrupted range resume, checksum failure, untrusted image host, existing snapshot protection, QCOW2 backing rejection, clone, restore, ISO preservation and invalid cache fallback passed. The application transfer service also downloaded and verified Alpine from the network. |
| Online discovery | Search returned 11 WinGet, 1 Flathub, 26 macOS and 26 iOS results for VLC, plus 3 F-Droid matches for NewPipe. Results change over time. No provider app was installed on the host. |
| Android | Installed API 37 Google Play x86_64 system image, isolated test AVD. Enumerated Settings, pinned it, stopped the AVD, then launched the pin. The Android activity manager confirmed com.android.settings resumed and only the intended emulator started. The am start wait flag had timed out once even though the activity resumed, so the app now checks the activity state. |
| Android APK | Built a small test-only APK locally, checked its identity and certificate using the SDK, and installed it in the isolated AVD. The first cold boot timed out and the first relaunch did not resolve its activity. After adding offline AVD detection, a longer startup window, an explicit package selector and readiness retries, the inventory showed org.hazerun.smoke. Its activity started, the emulator stopped, and the saved pin started only that device. Android confirmed org.hazerun.smoke/android.app.Activity resumed after cold start. No APK was installed on a phone or personal AVD. |
| Helper | Local HTTP protocol test passed with an isolated fixture and mocked desktop activation. Verified invalid keys, replay rejection, response authentication and known-ID-only launch. |
| Hyper-V | Management module detected. Get-VMHost denied access under the current account. No VM was created and no permissions were changed. |

After confirming the emulator was stopped, the three approved disposable Android test directories under out were removed. The portable QEMU tools and Alpine test files remain in out/lab.

## Catalog snapshot

The importer returned 2,207 entries. These are source records including different architectures, release history and overlapping vendor and osinfo-db entries. They are not counts of individually tested guests. Nineteen entries had both published digests and usable image sizes. The app checks the actual bytes after download.

| Source | Records |
| --- | ---: |
| osinfo-db | 1,890 |
| Apple releases | 182 |
| Reviewed profiles and links | 47 |
| AOSP | 38 |
| Parrot release archive | 28 |
| Ubuntu | 16 |
| Kali | 4 |
| Alpine | 2 |

## Remaining validation and limits

- Verify automatic status refresh, the resume-and-create dialog, fresh-copy recovery for a damaged cache and the final packaged layout after installation. The desktop app handles one foreground operation at a time.
- Search coverage depends on the selected source. Home searches the OS catalog, managed machines, pinned apps and the loaded installation inventory. Use Applications for online provider searches. WSL desktop inventory uses system entries and Flatpak. Android listings use package identifiers. APK certificate identity is displayed but is not an independent publisher verification.
- Ubuntu installer and licensed Windows media require hands-on testing. No Ubuntu or Windows installation is claimed. The Windows 11 path needs an authorized Hyper-V account on a suitable host. The generic custom ISO profile cannot identify every Windows edition and does not configure a TPM. Use the Windows 11 route.
- VM resource limits account for local HazeRun QEMU workers. External hypervisors and Android are not reserved against the combined CPU cap. Guest readiness is proven by ADB or by a paired helper, never inferred solely from a process ID. If the worker dies while the display survives, close the guest gracefully before restarting. A lost monitor cannot be reattached directly.
- Test Windows activation, desktop shortcuts and installation under an installed MSIX. Test the WSLg and Flatpak flows in a disposable distribution. The developer's existing WSL distribution was not started. Test both guest helpers in interactive guest sessions. The Python helper is not an encrypted transport and requires a trusted isolated guest network.
- The local Android SDK lacks Command-line Tools. SDK downloads, license prompts and avdmanager creation remain unverified. The smoke script generates an isolated AVD definition from an already installed SDK image. The F-Droid verifier rejected a modified entry manifest. The signed archive's signer fingerprint matched the certificate in the provider documentation.
- No authorized Mac was supplied. Verify SSH and VNC interoperability, Keychain or viewer credential handling, installed bundle launch, signing and Xcode Simulator operations on real Apple hardware. Xcode installation and provisioning remain manual.
- Perform high contrast, light and dark, screen reader, keyboard-only and multi-monitor DPI acceptance checks. ARM64 runtime behavior, installation, signing on CI and the GitHub-hosted runners have not been tested. Inspect the [manual checklist](TESTING.md) before publishing.
- Runtime discovery, desktop files and provider schemas vary. Some entries are documentation or manual media only. A successful catalog refresh does not validate availability of every URL. No public release or push was performed.
