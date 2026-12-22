<div align="center">
  <img src="src/HazeRun/Assets/Square44x44Logo.targetsize-256_altform-unplated.png" width="112" height="112" alt="HazeRun logo">
  <h1>HazeRun</h1>
  <p>Download operating systems, create virtual machines and launch Android devices from one Windows desktop app.</p>

[![Build and tests](https://github.com/aryandas079/hazerun/actions/workflows/build.yml/badge.svg)](https://github.com/aryandas079/hazerun/actions/workflows/build.yml)
[![OS catalogue](https://github.com/aryandas079/hazerun/actions/workflows/catalog.yml/badge.svg)](https://github.com/aryandas079/hazerun/actions/workflows/catalog.yml)
[![License](https://img.shields.io/badge/license-Apache_2.0-93c9b0)](LICENSE)
![Windows](https://img.shields.io/badge/Windows-x64%20%7C%20ARM64-0078D4)
![WinUI 3](https://img.shields.io/badge/WinUI-3-005A9E)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet)

**[Downloads](#downloads)** · **[Quick start](#quick-start)** · **[Guest support](#guest-support)** · **[Architecture](#architecture)** · **[Build](#build-from-source)** · **[Troubleshooting](#troubleshooting)**

</div>

HazeRun keeps virtual disks, installation media and Android virtual devices in a local library. Browse the bundled catalogue offline, queue downloads when connected and return to **My Virtual Machines** to start a guest. No HazeRun account is required.

## Downloads

| Link | What you get |
| --- | --- |
| [GitHub Releases](https://github.com/aryandas079/hazerun/releases) | Published versions and release notes. Look for a signed MSIX matching your Windows architecture. |
| [Download source ZIP](https://github.com/aryandas079/hazerun/archive/refs/heads/main.zip) | The latest source on `main`. Follow the [build instructions](#build-from-source). |
| [Windows build artifacts](https://github.com/aryandas079/hazerun/actions/workflows/build.yml) | Open a successful run and select `HazeRun-x64` or `HazeRun-ARM64` under **Artifacts**. These are unsigned development packages. |

> [!IMPORTANT]
> For a packaged installation, open a signed MSIX in Windows App Installer, verify the publisher and choose **Install**. If no signed package is available, use the source build for development. Keep Windows signature checks enabled.

## Quick start

Choose the runtime for the guest you want to run. The architecture on the HazeRun package identifies the **host** build. Guest compatibility also depends on the runtime, CPU and firmware.

| Guest | Prepare on the Windows host |
| --- | --- |
| Linux, BSD, alternative systems and custom ISOs | In **Settings**, select a trusted QEMU folder containing `qemu-system-x86_64.exe`, `qemu-img.exe` and the matching firmware. Some archives also require 7-Zip. |
| Android | Use Java 17 or later and Android SDK command-line tools. The device workflow uses SDK Manager, the Android Emulator and ADB. Allow space for both the SDK and system image. |
| Windows Home | Use WebView2 for Microsoft media selection. Prepare QEMU or, for the Windows 11 Hyper-V path, enable Hyper-V on a compatible host. Have a valid Windows licence ready. |

### Create your first machine

1. Open **Linux** and search for **Alpine**. Choose the virtual machine image for the automated installation path.
2. Select **Download & Install**. Follow the password prompt for the new guest and track progress in **Download Manager**.
3. When setup finishes, open **My Virtual Machines** and select **Play**.
4. For your own bootable ISO, choose **Install Custom OS**, select the file and configure the new machine.

### Create an Android 11 device

Open **Android**, search for **Android 11** and choose **Download & Install**. Review any SDK prompts. HazeRun uses the API 30 emulator image to create an Android Virtual Device (AVD). Once the device appears in **My Virtual Machines**, select **Play**. The first boot can take longer while Android initializes its data partition.

## Guest support

| Catalogue | Examples | What happens after download |
| --- | --- | --- |
| Windows | Windows 10 Home and Windows 11 Home, x64 | Select Microsoft media in the app. Start the VM, choose Home if prompted and complete Windows Setup. |
| Linux | Alpine, Debian, Fedora, Ubuntu | Supported Alpine virtual media can install automatically to a new disk. Most other images boot a live environment or installer. |
| Android | Android 11 and other available SDK images | SDK Manager installs the image and HazeRun creates an emulator device. |
| BSD & Unix | FreeBSD, NetBSD, OpenBSD | Boot the installation media and follow the guest installer. |
| Alternative systems | Haiku, FreeDOS, ReactOS | Open **BSD & Unix** and use **Filters** to find alternative systems. Boot and installation steps vary by image. |

**Download & Install** prepares the machine. For interactive media, the first **Play** opens the guest installer. After installation, eject the ISO if the machine keeps returning to setup. For QEMU guests, the library also offers disk management features such as snapshots, cloning and QCOW2 export.

**Catalogue availability** depends on the upstream publisher and the available image format. Clear **Show only available downloads** under **Filters** to see additional records. **Refresh Catalogue** checks for updated media. An entry in the catalogue alone does not guarantee a working download or a tested guest boot.

## Architecture

```mermaid
flowchart TD
    UI["WinUI 3 desktop app"] --> Catalog["Catalogue and host checks"]
    Bundled["Bundled catalog.json"] --> Catalog
    Catalog --> Transfer["Download Manager"]
    Transfer --> Media["ISO and archive handling"]
    Transfer --> SDK["Android SDK Manager"]
    Media --> Setup["Machine setup"]
    Local["Custom ISO"] --> Setup
    Setup --> Library["Local machine library"]
    SDK --> AVD["Android virtual device"]
    AVD --> Library
    Library <--> DB[("SQLite")]
    UI --> Play["Play"]
    Library --> Play
    Play --> QEMU["QEMU"]
    Play --> HyperV["Hyper-V"]
    Play --> Emulator["Android Emulator"]
```

The [desktop project](src/HazeRun) owns navigation, settings and packaging. [HazeRun.Core](src/HazeRun.Core) handles catalogue parsing, transfers, persistence and runtime selection. QEMU can use Windows Hypervisor Platform acceleration or software emulation. The Windows 11 Hyper-V path uses a Generation 2 machine with Secure Boot and a virtual TPM when host checks pass.

### Repository layout

```text
HazeRun/
├── .github/workflows/
│   ├── build.yml                 # Checks and Windows packages
│   └── catalog.yml               # Scheduled catalogue refresh
├── HazeRun.sln
├── src/
│   ├── Directory.Build.props     # Shared build settings
│   ├── HazeRun/
│   │   ├── Assets/               # App icon and platform artwork
│   │   ├── Data/catalog.json     # Offline catalogue
│   │   ├── Scripts/HyperV.ps1    # Hyper-V operations
│   │   ├── MainWindow.xaml       # Desktop navigation and views
│   │   └── Package.appxmanifest  # MSIX identity and capabilities
│   └── HazeRun.Core/
│       ├── Catalog.cs            # Catalogue model and selection
│       ├── Transfers.cs          # Download handling
│       ├── AndroidDownload.cs    # SDK image workflow
│       ├── Library.cs            # SQLite persistence
│       └── Virtualization.cs     # VM runtime integration
├── guest/hazerun.py              # Optional guest helper
├── tests/
│   ├── HazeRun.Checks/           # .NET checks and catalogue tooling
│   ├── guest.py                  # Guest helper checks
│   └── package.py                # MSIX inspection
├── tools/                        # Maintenance scripts
├── docs/                         # Testing and validation notes
└── LICENSE
```

## Data and backups

The default data root is `%USERPROFILE%\HazeRun`. Set `HAZERUN_HOME` before launching the app to use a different root. Keep track of any custom machine folder selected in Settings.

- `library.db` stores library records. Keep a copy with the corresponding machine files.
- `Machines` holds machine data by default. Downloaded installation media uses the configured machine folder’s `Images` directory.
- `AndroidSdk` is the default managed SDK location. Check your configured SDK and AVD paths before moving devices.

Shut down guests, finish transfers and close HazeRun before copying the data root and any external machine folders. Include virtual disks and snapshot chains. A database backup alone cannot restore a guest disk. Protect backups as sensitive data.

## Build from source

Use a Windows development machine with Visual Studio, MSBuild, the Windows App SDK / WinUI development tools, MSIX packaging support and the .NET 8 SDK. Install Python 3 for the helper and package checks.

In Developer PowerShell, clone the repository or open the extracted source directory.

```powershell
git clone https://github.com/aryandas079/hazerun.git
Set-Location hazerun
dotnet restore HazeRun.sln --locked-mode -p:Platform=x64
dotnet build HazeRun.sln -c Release -p:Platform=x64 --no-restore
```

For local debugging, open `HazeRun.sln` in Visual Studio, select the HazeRun desktop project and choose the matching target platform. For ARM64 builds, replace `x64` with `ARM64` throughout the build and package commands.

<details>
<summary><strong>Build and inspect an unsigned MSIX</strong></summary>

```powershell
msbuild src/HazeRun/HazeRun.csproj /restore /p:RestoreLockedMode=true /p:Platform=x64 /p:Configuration=Release /p:GenerateAppxPackageOnBuild=true /p:AppxBundle=Never /p:AppxPackageSigningEnabled=false /p:UapAppxPackageBuildMode=SideloadOnly
python -B tests/package.py x64
```

Look under `src/HazeRun/AppPackages` for the package output. Distribution requires a separate signing step with a certificate matching the manifest publisher.

</details>

### Tests and catalogue maintenance

Run the following checks from the repository root on Windows.

```powershell
dotnet run --project tests/HazeRun.Checks -c Release
python -B tests/guest.py
python -B tests/recovery.py
python -B tests/tls.py
```

The [catalogue workflow](.github/workflows/catalog.yml) produces a metadata artifact for review. To generate a separate candidate locally, run the following command.

```powershell
dotnet run --project tests/HazeRun.Checks -c Release -- refresh-catalog out/catalog.json
```

Review the changes before updating the bundled catalogue. Use the [testing guide](docs/TESTING.md) for manual checks and consult the [validation notes](docs/FIX-VALIDATION.md) for historical test coverage.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Android 11 stalls or reports an unavailable image | Check the configured SDK folder, Java version, SDK Manager prompts, free space and access to Google’s image repository. Verify API 30 is installed in the same SDK HazeRun uses. |
| A download is missing or fails | Refresh the catalogue, inspect the transfer error and check the destination drive. Resume a paused ISO transfer in Download Manager. If the publisher has moved the image, use a verified local ISO. |
| A guest starts slowly | Check CPU virtualization in firmware and Windows Hypervisor Platform availability. Software emulation can be considerably slower. |
| Windows 11 reports unsupported hardware | Check the guest’s CPU, memory, disk, Secure Boot and TPM configuration. Review Hyper-V availability on the host. |
| A machine disappears after changing folders | Recheck `HAZERUN_HOME` and the machine folder before creating another disk. The previous library may still be in its original location. |

## Contributing

[Report a problem](https://github.com/aryandas079/hazerun/issues) with the HazeRun version, Windows build, host architecture, guest image, runtime and steps to reproduce. Remove personal paths, tokens, pairing secrets and signed download URLs from logs.

For a pull request, describe the user-visible change, list the checks you ran and include screenshots for interface changes. For catalogue changes, include the publisher’s source and distinguish a verified download from a tested boot.

## License

HazeRun is distributed under the [Apache License 2.0](LICENSE). Guest operating systems, SDKs, firmware and third-party runtimes retain their own licences. Windows installation media requires a valid Windows licence.
