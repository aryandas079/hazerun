<div align="center">
  <img src="src/HazeRun/Assets/Square44x44Logo.targetsize-256_altform-unplated.png" width="108" height="108" alt="HazeRun logo">
  <h1>HazeRun</h1>
  <p><strong>Download operating systems, run virtual machines, and launch Android devices from one modern Windows desktop app.</strong></p>

  [![Build and tests](https://github.com/aryandas079/hazerun/actions/workflows/build.yml/badge.svg)](https://github.com/aryandas079/hazerun/actions/workflows/build.yml)
  [![OS catalogue](https://github.com/aryandas079/hazerun/actions/workflows/catalog.yml/badge.svg)](https://github.com/aryandas079/hazerun/actions/workflows/catalog.yml)
  [![License](https://img.shields.io/badge/license-Apache_2.0-2d6a4f)](LICENSE)
  ![Platform](https://img.shields.io/badge/Windows-x64%20%7C%20ARM64-0078D4)
  ![WinUI 3](https://img.shields.io/badge/WinUI-3-005A9E)
  ![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet)

  <p>
    <a href="#screenshots">Screenshots</a> ·
    <a href="#features">Features</a> ·
    <a href="#os-catalogue">OS Catalogue</a> ·
    <a href="#quick-start">Quick Start</a> ·
    <a href="#hardware--performance">Performance</a> ·
    <a href="#architecture">Architecture</a> ·
    <a href="#build-from-source">Build</a> ·
    <a href="#security--licensing">Security</a>
  </p>

  <br>
  <img src="docs/screenshots/home.png" alt="HazeRun Home view showing search, quick filters, Install Custom OS, and one-click Linux downloads" width="900">
</div>

---

HazeRun is a native **WinUI 3 / .NET 8** desktop virtualization hub for Windows. Browse a curated offline catalogue of **189 operating system entries**, download verified images directly inside the app, tune CPU/RAM/GPU presets for your PC, and manage **QEMU**, **Hyper-V**, and **Android Emulator** guests from a single local library—with **no HazeRun account required**.

## Screenshots

| Linux Catalogue | Windows Home (In-App Download) |
| :---: | :---: |
| ![Linux catalogue with official distro logos and Download & Install buttons](docs/screenshots/linux.png) | ![Windows 11 Home and Windows 10 Home with official Microsoft in-app download](docs/screenshots/windows.png) |

| Android Catalogue | BSD & Unix / Alternative OS |
| :---: | :---: |
| ![Android catalogue with official logos and Android devices manager](docs/screenshots/android.png) | ![BSD & Unix and alternative operating systems including FreeBSD, GhostBSD, Haiku, 9front, and KolibriOS](docs/screenshots/bsd-unix.png) |

| Hardware & Performance Presets |
| :---: |
| ![Settings Hardware and performance page with Recommended, Maximum Performance, Lower Specification, Eco Mode, and Custom presets](docs/screenshots/settings-hardware.png) |

---

## Features

- **Unified One-Click Experience** — Search and filter across Windows, Linux, Android, BSD & Unix, and alternative systems, then click **Download & Install** with automatic resource defaults.
- **Built-In Hardware & Performance Presets** — Choose **Recommended**, **Maximum Performance**, **Lower Specification**, **Eco Mode**, or **Custom** in **Settings → Hardware** to automatically scale CPU cores, RAM, disk cache, Android GPU acceleration, and display resolution for your PC—and push changes to existing VMs with **Apply to VMs**.
- **In-App Windows 10 / 11 Home Flow** — Automatically drives Microsoft's official ISO download selector (English International, 64-bit) behind a clean native progress dialog with live MB/s speed, ETA, **Hide** (continue in background), and **Cancel** (stops and cleans up partial files). Falls back cleanly from Hyper-V to QEMU when Hyper-V is unavailable.
- **Complete Android Emulator Management** — Downloads official Google SDK tools and **Google Play Store (`google_apis_playstore`)** system images directly into your configured SDK folder (defaulting to `%USERPROFILE%\HazeRun\AndroidSdk`), enables physical PC keyboard input (`hw.keyboard = yes`), includes a **Display resolution** switcher (720p HD up to 2K QHD+ / Tablet 2K) with automatic GPU & window scaling, clears stale AVD lock files automatically, and provides **⋯ → Install APK** with full ABI, build-tools, and `adb` error reporting.
- **Fast QEMU Virtualization** — Uses Windows Hypervisor Platform (`WHPX`) acceleration when available (with `TCG` fallback), `cache=writeback,aio=threads` disk I/O, and explicit USB HID **keyboard (`usb-kbd`)** and **mouse (`usb-tablet`)** devices.
- **Custom OS Import** — Click **Install Custom OS** anywhere to bring your own bootable ISO or supported virtual disk image.
- **Clean Uninstall** — Every VM row has a **⋯** menu with **Uninstall OS** that removes the machine entry, virtual disk/AVD data, and any unused downloaded system image or ISO from disk (leaving images shared with other VMs or Android Studio untouched).
- **Clean Native UI** — Light and dark themes with dynamic contrast handling, custom accent colors, monochrome Fluent-style sidebar OS icons (`Windows 11`, `Linux Tux`, `Android`, `BSD & Unix`), and distraction-free modals.
- **Local-First & Offline-Ready** — SQLite-backed library (`%USERPROFILE%\HazeRun\library.db`), bundled offline `catalog.json`, resilient download manager with resume and checksum verification, and zero telemetry accounts.

---

## OS Catalogue

The bundled catalogue ([`src/HazeRun/Data/catalog.json`](src/HazeRun/Data/catalog.json)) contains **189 entries** refreshed on a scheduled workflow:

| Family | Entries | Backend | Notes |
| --- | ---: | --- | --- |
| **Linux** | 112 | QEMU (`WHPX` / `TCG`) | Official ISO downloads for AlmaLinux, Alpine, Arch, Artix, CentOS Stream, Debian, Fedora, Ubuntu flavors, and more. Automated disk install is supported for Alpine virtual images. |
| **Android** | 60 | Android Emulator | Official SDK Manager system images (prefers `google_apis_playstore` where available, falling back to `google_apis` then `default`). Android 11+ `x86_64` Play Store images include built-in ARM translation. |
| **BSD & Unix** | 15 | QEMU (`WHPX` / `TCG`) | FreeBSD, GhostBSD, NetBSD, OpenBSD, plus alternative systems such as Haiku, 9front, FreeDOS, KolibriOS, and ReactOS. |
| **Windows** | 2 | Hyper-V / QEMU | Windows 11 Home and Windows 10 Home (`x86_64`). Requires a valid user Windows licence; acquired directly from Microsoft's official download page. |

**Catalogue breakdown by state:** `41` verified downloads · `111` candidates · `34` source-only · `2` Microsoft in-app · `1` SDK meta-entry.

> [!NOTE]
> Use **Filters** on any catalogue page to toggle experimental or source-only entries, and **Refresh Catalogue** to check for upstream release updates. macOS and iOS are intentionally excluded.

---

## Quick Start

### Downloads

| Option | Details |
| --- | --- |
| [**GitHub Releases**](https://github.com/aryandas079/hazerun/releases) | Published versions and release notes. Open a signed MSIX matching your architecture (`x64` or `ARM64`). |
| [**GitHub Actions Artifacts**](https://github.com/aryandas079/hazerun/actions/workflows/build.yml) | Unsigned development packages (`HazeRun-x64` / `HazeRun-ARM64`) built on every push. |
| [**Source ZIP**](https://github.com/aryandas079/hazerun/archive/refs/heads/main.zip) | Latest `main` branch source code. See [Build from Source](#build-from-source). |

### Host Requirements

| Guest Type | Required Host Components |
| --- | --- |
| **Linux, BSD & Custom ISOs** | Windows 10/11 (`x64` or `ARM64`), trusted QEMU folder (`qemu-system-x86_64.exe`, `qemu-img.exe`, and matching `bios-256k.bin` firmware). WHPX recommended for full speed. |
| **Android** | Java 17+, Android SDK command-line tools, Platform Tools (`adb`), Emulator, and Build Tools (`aapt` / `apksigner`). Managed directly inside HazeRun under `%USERPROFILE%\HazeRun\AndroidSdk` by default. |
| **Windows 10 / 11 Home** | Microsoft Edge WebView2 runtime, valid Windows licence, and either Hyper-V (optional, Windows 11) or QEMU. |

### Typical Workflow

1. Open **Settings → App setup** and run **Complete setup** (or point HazeRun to your existing QEMU / Android SDK folders).
2. Open **Settings → Hardware**, select **Recommended** or **Maximum Performance**, and click **Apply to VMs**.
3. Pick an OS from **Home**, **Linux**, **Windows**, **Android**, or **BSD & Unix** and click **Download & Install**—or click **Install Custom OS** for your own ISO.
4. Track progress in **Download Manager**.
5. Launch from **My Virtual Machines** with **Play**, or click **⋯** to change display resolution, install APKs, manage disks/snapshots, or **Uninstall OS**.

---

## Hardware & Performance

HazeRun automatically computes safe defaults from your PC's CPU threads and available memory so guests stay responsive without starving Windows:

| Preset | CPU Allocation | RAM Allocation | Disk Limit | Disk Cache | Android GPU / Res |
| --- | --- | --- | ---: | --- | --- |
| **Recommended** | ~50% of cores (2–6) | ~45% free RAM (2–6 GB) | 64 GB | `writeback` | `auto` · 1080×1920 |
| **Maximum Performance** | ~75% of cores (2–8) | Free RAM minus 1.5 GB (3–8 GB) | 128 GB | `writeback` | `auto` · 1080×1920 |
| **Lower Specification** | Up to 2 cores | 2 GB | 32 GB | `writeback` | `auto` · 720×1280 |
| **Eco Mode** | ~25% of cores (1–2) | 2 GB | 32 GB | `writeback` | `auto` · 720×1280 |
| **Custom** | User-selected | User-selected | 16–512 GB | `writeback` / `writethrough` / `none` | `auto` / `host` / `angle_indirect` / `swiftshader_indirect` |

All Android AVDs also automatically receive `hw.keyboard = yes`, `showDeviceFrame = no`, and `-no-boot-anim -no-metrics` for faster boot and full physical keyboard support.

---

## Architecture

```mermaid
flowchart TD
    UI["WinUI 3 Desktop App (src/HazeRun)"] --> Core["HazeRun.Core"]
    Core --> Catalog["Catalog & Allowlist (catalog.json)"]
    Core --> Transfers["Download Manager (Resume + Integrity)"]
    Core --> WindowsFlow["In-App Microsoft ISO Flow (WebView2)"]
    Core --> AndroidMgr["Android SDK & AVD Manager"]
    Core --> VMs["VM Runtime & Lifecycle"]
    Core --> DB[("SQLite Library (library.db)")]
    VMs --> QEMU["QEMU (WHPX / TCG, usb-kbd + usb-tablet)"]
    VMs --> HyperV["Hyper-V (Optional Win11 Path)"]
    AndroidMgr --> Emulator["Android Emulator + ADB"]
```

### Repository Layout

```text
hazerun/
├── .github/workflows/
│   ├── build.yml                 # Automated checks and MSIX builds
│   └── catalog.yml               # Scheduled OS catalogue refresh
├── docs/
│   ├── screenshots/              # Verified README screenshots
│   ├── FIX-VALIDATION.md
│   ├── TESTING.md
│   └── VALIDATION.md
├── guest/
│   └── hazerun.py                # Optional paired guest helper (TLS + DPAPI)
├── src/
│   ├── Directory.Build.props     # Shared build & package version settings
│   ├── HazeRun/
│   │   ├── Assets/               # App icon and official OS logos
│   │   ├── Data/catalog.json     # Offline allowlisted OS catalogue
│   │   ├── Scripts/HyperV.ps1    # Optional Hyper-V management script
│   │   ├── MainWindow*.cs/.xaml  # Navigation, Library, Machines, Windows, Settings
│   │   ├── SettingsView.*        # Appearance, Setup, Hardware presets, Maintenance
│   │   └── Package.appxmanifest  # MSIX identity and capabilities
│   └── HazeRun.Core/
│       ├── Android.cs            # SDK/AVD lifecycle, resolution, APK install, cleanup
│       ├── AndroidDownload.cs    # Official Google repository size/feed lookup
│       ├── Catalog.cs            # Catalogue schema, reconciliation, filtering
│       ├── Diagnostics.cs        # Redacted error reporting and event log
│       ├── Library.cs            # Native winsqlite3 persistence
│       ├── Session.cs            # Preferences, HardwareProfile, session state
│       ├── Transfers.cs          # Resumable, checksum-verified downloads
│       └── Virtualization.cs     # QEMU process, disk, snapshot, and HID config
├── tests/
│   ├── HazeRun.Checks/           # 68 automated C# core checks
│   ├── activation.ps1            # Installed MSIX smoke/activation check
│   ├── catalog-ui.ps1            # End-to-end UI catalogue test
│   ├── guest.py                  # Guest helper tests
│   └── package.py                # MSIX manifest/content inspection
├── tools/
│   └── generate_catalog.py       # Catalogue generator from allowlist
├── HazeRun.sln
└── LICENSE
```

---

## Build from Source

### Prerequisites

- Windows 10/11 (x64 or ARM64)
- Visual Studio 2022/2026 with **.NET Desktop Development** and **Windows App SDK / WinUI 3** workloads
- .NET 8 SDK

### Run Core Checks

```powershell
dotnet run --project tests\HazeRun.Checks\HazeRun.Checks.csproj -c Release
```

### Build Unsigned MSIX (`x64`)

```powershell
msbuild src\HazeRun\HazeRun.csproj `
  /t:Build `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /p:AppxPackageSigningEnabled=false `
  /p:GenerateAppxPackageOnBuild=true `
  /p:UapAppxPackageBuildMode=SideloadOnly `
  /p:AppxBundle=Never
```

Replace `x64` with `ARM64` for ARM64 builds. See [docs/TESTING.md](docs/TESTING.md) and [docs/VALIDATION.md](docs/VALIDATION.md) for signing, installation verification, and test procedures.

---

## Security & Licensing

- **No unauthorized redistribution** — HazeRun never bundles proprietary OS images or unauthorized Google Mobile Services. Windows images are acquired directly from Microsoft's official servers with your own licence, and Android Play Store images are fetched directly from Google's official SDK repository after licence acceptance.
- **No activation or security bypasses** — Windows activation, publisher terms, and CAPTCHA/verification flows are never circumvented.
- **Integrity & isolation** — Downloads enforce HTTPS, publisher domain allowlists, SHA-256/SHA-512 verification, safe archive extraction (zip-slip protection), path-traversal guards, redacted diagnostic logs, and DPAPI-protected guest helper pairing secrets.
- **No silent host modifications** — HazeRun does not disable Windows security features, install kernel drivers, or modify boot configuration automatically.

### Third-Party Artwork & Notices

Operating system names and logos remain the trademarks of their respective owners. Third-party notices are maintained in [`src/HazeRun/Data/NOTICES.md`](src/HazeRun/Data/NOTICES.md).

---

## Troubleshooting

- **ARM-only APK fails on Android 9:** Older `x86_64` images lack ARM translation. Install **Android 11 or newer** from the **Android** tab—HazeRun selects official `google_apis_playstore` images with built-in ARM translation and Google Play Store.
- **Android window appears black or off-screen after changing resolution:** Update to `1.0.37.0+` or re-apply a resolution under **My Virtual Machines → ⋯ → Display resolution**. HazeRun enforces `hw.gpu.enabled=yes`, disables oversized device bezels, resets window position/scale, and performs a clean cold boot.
- **VM feels sluggish:** Open **Settings → Hardware**, pick **Maximum Performance** (or **Recommended**), and click **Apply to VMs**. Restart any running VM for changes to take effect.
- **Android won't start after a forced close:** HazeRun automatically cleans stale `hardware-qemu.ini.lock` and `multiinstance.lock` files before launch when no live `qemu` process owns them.
- **QEMU or Android Build Tools missing:** Use **Settings → App setup → Complete setup**, or point **Settings** to your existing QEMU / Android SDK folders.

---

## License

Licensed under the [Apache License 2.0](LICENSE).
