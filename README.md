# HazeRun

HazeRun 1.0.0 is a WinUI 3 library for operating systems, local virtual machines, installed apps and remote Macs. Home and the bundled catalog work offline. Use **Ctrl+K** to search and **Alt+Left** to return. No HazeRun account is required.

## Get started

1. Use Windows 11 x64, .NET 8 Desktop Runtime and the Windows App SDK runtime matching the project. Build from source or use a package from a publisher you trust. HazeRun runs as a normal desktop application.
2. Set up [QEMU for Windows](https://www.qemu.org/download/#windows). In Settings choose the directory containing qemu-system-x86_64.exe, qemu-img.exe, firmware and a GTK or SDL display. The app also checks Program Files and PATH. Use only trusted local runtime folders.
3. [Windows Hypervisor Platform](https://www.qemu.org/docs/master/system/whpx.html) accelerates x64 guests where supported. Enable it yourself if needed. HazeRun never changes Windows features. TCG is slower and can be selected in Advanced resources. Full Hyper-V is only used for the Windows 11 profile.
4. Choose durable local storage with enough room for both the image and the virtual disk. Changing this location affects new machines. Select **Alpine Linux** to try a small boot or search for **Ubuntu**, pick a version and review its image, destination and resources.
5. **Quick live boot** attaches an ISO without creating a persistent disk. **Install to persistent disk** creates an independent QCOW2. Complete the installation in QEMU, shut down the guest, choose **Eject ISO** in My Machines, then start it from Home. Use the display's View menu for scaling and full screen. A running VM can still be starting its OS. If ACPI shutdown is ignored, use the guest's own power menu before considering force off.

To continue an interrupted setup, select the image in Downloads and choose **Resume and create machine**. Review the restored settings before confirming. **Resume download only** verifies the image without starting a VM. If the cached ISO fails verification, HazeRun offers a separate download and keeps the original file.

## Provider support

| Provider | What HazeRun does | Requirements and limits |
| --- | --- | --- |
| QEMU | Boot x86 ISO 9660 or UDF installers, display, pause, resume, reset, power, edit CPU and RAM, clone, one internal disk checkpoint | Generic BIOS PC profile. Compatibility inferred unless tested. Legacy and custom media default to isolated networking. No external backing files, imported disks, USB, shared folders or clipboard. |
| Windows 11 | Create a Hyper-V Generation 2 machine, set Microsoft Secure Boot, local key protector and virtual TPM, open VMConnect | [Supported Windows host and CPU](https://learn.microsoft.com/en-us/windows/whats-new/windows-11-requirements), Hyper-V management permission and genuine licensed media. No bypasses. Manage advanced checkpoints and deletion in Hyper-V Manager. |
| Windows host | Start menu and packaged app inventory, activation, [WinGet search](https://learn.microsoft.com/en-us/windows/package-manager/winget/search) and explicit installs | WinGet needs App Installer and a configured winget source. Its table parser depends on the CLI format. Use the official client to review agreements if prompted. |
| WSL 2 | Discover distributions, list desktop entries and Flatpak apps, open them through [WSLg](https://learn.microsoft.com/en-us/windows/wsl/tutorials/gui-apps), discover Flathub IDs | Requires WSLg, gtk-launch for desktop entries, and a configured user Flathub remote for Flatpak installation. |
| Android | AVD discovery, SDK image listing and setup, emulator readiness, signed APK inspection, installation, activity launch, F-Droid listings | Install [Android Studio](https://developer.android.com/studio), Emulator, Platform Tools, SDK Command-line Tools (latest), JBR or JAVA_HOME, Build Tools and a compatible system image. Review licenses in Android Studio. Android release history is independent of image availability. |
| Full guests | Open the machine, or pair an interactive helper to list and launch known apps | Requires NAT, an opted-in loopback forward and a signed-in guest session. No general command API. |
| macOS and iOS | Region-aware Apple listings, SSH connection test, Screen Sharing through a tunnel, Mac bundles, Xcode Simulator | Requires an authorized Mac. Store results are links. No local Apple virtualization or arbitrary IPA installation. |

Check [actual test results](docs/VALIDATION.md) before relying on a provider.

### App first

Choose Applications → Installed → Target. Choose a Windows, WSL, AVD, paired guest or remote target, review the destination and open or pin the app. A desktop shortcut relies on the installed MSIX protocol handler and a saved pin. It asks for confirmation and checks the current installation. Removing a pin invalidates its shortcut. Discover uses online provider searches. WinGet targets this PC. Flathub offers a distribution picker. F-Droid and Apple entries lead to official listings.

F-Droid search requires Android Studio's JBR or a JDK 17 or newer in JAVA_HOME. HazeRun checks the signed entry against [F-Droid's published certificate](https://f-droid.org/en/docs/Release_Channels_and_Signing_Keys/) before verifying the index size and SHA-256. Local APK signing certificates identify signers and do not establish publisher trust.

For Android, select a specific AVD. HazeRun resolves its current emulator serial with ADB and waits for Android startup. It verifies the foreground activity after launching. It never installs on a connected physical phone. Choose an ABI and Google services variant compatible with the app. Vendor firmware and Play certification are separate matters.

### Pair a guest

Use only a trusted, isolated guest network. With the NAT machine stopped, choose Guest app pairing and reserve a unique localhost port. Run **python guest/hazerun.py** inside the signed-in guest with Python 3 and enter the displayed key. On Linux install gtk-launch. On Windows the helper uses Start apps. Forwarding takes effect on the next start. The guest listener binds its network interfaces on TCP 19967. Do not expose this port to untrusted networks. The helper authenticates requests and replies with HMAC, timestamps and nonces. It does not encrypt the inventory. The private library contains the pairing key. Keep guest and host clocks synchronized. Restart the helper to rescan apps. Unpair while stopped to revoke the forward. Closing the helper stops app launches.

### Remote Apple devices

Use a Mac you control with Remote Login and [Screen Sharing](https://support.apple.com/guide/mac-help/turn-screen-sharing-on-or-off-mh11848/mac). Verify its SSH host key independently, configure Windows OpenSSH public-key authentication and check that noninteractive SSH works. Select a trusted TigerVNC viewer executable in Settings. Save the host and short user name in Remote Devices. Test verifies macOS and port 5900 from the Mac. Connect forwards a loopback port over SSH. Keep credentials in the SSH agent or viewer. Closing the viewer ends the tunnel. Do not expose VNC directly to the internet.

For iOS, use a [compatible Xcode and installed simulator runtime](https://developer.apple.com/xcode/system-requirements). Choose one device in Simulator and run a simulator-compatible build in Xcode. HazeRun uses the booted simulator for inventory and launch. Observe the applicable [Apple license terms](https://www.apple.com/legal/sla/).

## Data and refresh

The default library is **%USERPROFILE%\\HazeRun**. The SQLite database library.db stores profiles, machine state, pins, recent searches, pairings and transfers. The default Machines folder holds per-ID disks and Images holds checksummed ISO downloads and resumable partial files. User-supplied ISOs remain in their original locations. Back up the library and disks with guests stopped. HAZERUN_HOME can point to a separate absolute library path for testing.

Use Settings → Refresh sources or run **dotnet run --project tools/Catalog -c Release** from the repository root to regenerate the bundled snapshot. The importer reads the [osinfo-db archive](https://gitlab.com/libosinfo/osinfo-db), [Alpine](https://alpinelinux.org/downloads/), [Ubuntu](https://releases.ubuntu.com/), [Kali](https://www.kali.org/get-kali/), [Parrot](https://parrotsec.org/download/), [AOSP](https://source.android.com/docs/setup/reference/build-numbers) and [Apple](https://support.apple.com/en-us/100100). Reviewed additions live in src/HazeRun/Data/reviewed.txt. Archives are read without extraction. A failed feed retains previous records. In-app refresh atomically replaces a local snapshot. Unverified or unavailable builds use manual media or official links. Recent archive listings can change. See [third-party notices](src/HazeRun/Data/NOTICES.md).

## Build and test

Install Visual Studio with C# desktop, WinUI and MSIX tooling, the Windows SDK and .NET 8 SDK. In a Developer PowerShell at the checkout root use the following commands.

~~~powershell
dotnet build HazeRun.sln -c Release -p:Platform=x64
dotnet build HazeRun.sln -c Release -p:Platform=ARM64
dotnet run --project tests/HazeRun.Checks -c Release
msbuild src\HazeRun\HazeRun.csproj /restore /p:Configuration=Release /p:Platform=x64 /p:GenerateAppxPackageOnBuild=true /p:AppxBundle=Never /p:UapAppxPackageBuildMode=SideloadOnly /p:AppxPackageSigningEnabled=false
~~~

For local signing, supply AppxPackageSigningEnabled=true and PackageCertificateThumbprint for your existing authorized publisher certificate. Never commit private signing keys. For unpackaged UI checks use **dotnet build HazeRun.sln -c Release -p:Platform=x64 -p:WindowsPackageType=None** and start HazeRun.exe from the x64 output. Use --compact for the minimum size. The [test guide](docs/TESTING.md) covers QEMU, downloads, the Android pin journey, manual checks and remaining hardware requirements.
