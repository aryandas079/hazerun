# Changelog

All notable changes to HazeRun are documented in this file.

## [1.0.39.0] - 2026-12-22

### Added
- Microsoft Partner Center package identity (`aryandas.HazeRun`, `CN=9FA4E46E-AD2E-4E91-9066-830E5AA934BC`).
- Self-contained portable `x64` release (`HazeRun_1.0.39.0_x64_Portable.zip`) alongside signed MSIX, `.cer`, and `install.bat`.
- Compliance and community documentation: `PRIVACY.md`, `SECURITY.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `TERMS.md`, and `CHANGELOG.md`.

### Changed
- Narrowed `Package.appxmanifest` `TargetDeviceFamily` to `Windows.Desktop` and updated package description.

## [1.0.38.0] - 2026-12-22

### Added
- **Settings → Hardware and performance** with **Recommended**, **Maximum Performance**, **Lower Specification**, **Eco Mode**, and **Custom** presets, plus **Apply to VMs**.
- **Display resolution** switcher for Android VMs (720p HD up to 2K QHD+ / Tablet 2K) with automatic GPU enablement, bezel removal, and window position/scale reset.
- **⋯** More options button on VM rows with **Launch**, **Display resolution**, **Install APK**, and **Uninstall OS**.
- USB HID keyboard (`usb-kbd`) and mouse (`usb-tablet`) devices for QEMU VMs.
- Disk I/O acceleration (`cache=writeback,aio=threads`) and Android boot optimizations (`-no-boot-anim`, `-no-metrics`, `-gpu auto`, multi-core scaling).

### Fixed
- Dark-mode contrast bug in `SettingsView`.
- Monochrome outline sidebar logos for **Windows 11**, **Linux (Tux)**, **Android**, and **BSD & Unix**.
- Windows 11 Home download flow fallback to QEMU when Hyper-V is unavailable, plus live ETA, MB/s speed, **Hide**, and **Cancel** cleanup.
- Default Android SDK download location moved to `%USERPROFILE%\HazeRun\AndroidSdk`.
- Physical keyboard input (`hw.keyboard = yes`) enabled automatically in Android AVDs.
- Android APK installation now passes `-r`, checks/installs `build-tools`, prefers official `google_apis_playstore` images, and surfaces exact `INSTALL_FAILED_*` / ABI error messages.
- Clean window titles (`<OS Name> - HazeRun`) and automatic stale AVD lock cleanup.
- **Uninstall OS** now deletes virtual disks/AVD files and unused downloaded system images/ISOs from disk.
- Removed progress bar / Cancel clutter from the Settings page and VM menu dialogs.
- Replaced README and captured fresh verified screenshots across all main views.
