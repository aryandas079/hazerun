# HazeRun validation

Run the commands from the repository root in PowerShell. Use a scratch directory for runtime data and only test machines you created. No test requires changing Windows features or installing a host package. Allow enough disk space for the emulator and sparse VM images. Keep other emulators stopped when testing the first time.

## Local checks

```powershell
dotnet run --project tests/HazeRun.Checks -c Release
dotnet run --project tests/HazeRun.Checks -c Release -- qemu out/lab/qemu
dotnet run --project tests/HazeRun.Checks -c Release -- download
dotnet run --project tests/HazeRun.Checks -c Release -- providers
python -B tests/guest.py
```

The first run uses the platform SQLite library and synthetic data in a new temporary directory. Linux CI requires libsqlite3.so.0. The QEMU argument adds real qemu-img snapshot, clone, restore and backing chain checks. The optional download check verifies an actual Alpine image. Provider checks search for VLC or NewPipe. Network tests need HTTPS access. Run these commands serially because dotnet run builds a shared output.

## Alpine on Windows

Use 64-bit QEMU and qemu-img in out/lab/qemu or pass a different folder to the Python test. Python 3 and 7-Zip are required. The script checks Alpine virt 3.25.1 x86_64 against its pinned SHA-256 from the official release manifest. Each run creates an independent test directory beneath out/lab and never attaches an existing VM disk. The only physical I/O is to test files. QMP uses standard I/O and the guest console uses an ephemeral loopback listener.

```powershell
$env:HAZERUN_ACCEL = 'tcg'
python tests/alpine.py out/lab/qemu
$env:HAZERUN_ACCEL = 'whpx'
python tests/alpine.py out/lab/qemu
dotnet run --project tests/HazeRun.Checks -c Release -- worker out/lab/qemu out/lab/alpine.iso
$env:HAZERUN_INSTALL_TEST = '1'
python tests/alpine.py out/lab/qemu
Remove-Item Env:HAZERUN_INSTALL_TEST
```

Default mode proves login, QMP stop/continue, a raw disk marker, guest poweroff and restart. It then copies the hybrid boot image onto the newly created test disk and checks disk-only BIOS startup. Install mode uses NAT on the first boot to fetch signed Alpine packages. It runs setup-disk on the fresh guest disk, powers down, then boots twice with no ISO or direct kernel and checks /root/test-marker. Guest logs remain under out/lab. This is an isolated test system, with no production credentials. Do not reuse the test disk as a personal machine.

The worker test uses the same supervisor as the WinUI app. It launches a real QEMU window, checks duplicate launch prevention and reconnects via a second SQLite library before stopping the test guest.

## Android on Windows

Use a separate PowerShell process so the SDK variables stay isolated. Requires an existing x86_64 system image, Emulator, Platform Tools, and a supported accelerator. For the APK variant also supply Android Studio with bundled JBR, a platform android.jar and Build Tools. The fixture has no app code or permissions and launches the standard Android activity. Its two-day signing key is for this test only.

```powershell
pwsh -NoProfile -File tests/android.ps1
pwsh -NoProfile -File tests/android.ps1 -WithApk
```

Each run generates an independent AVD home under out. The test requires the name HazeRunTest to be unused among running emulators. It records active emulator identities, pins Settings or the installed fixture, stops that AVD, opens the saved selection and checks both the emulator set and the actual resumed activity. The test shuts down only its own emulator. Cold starts can take several minutes.

## Manual release checks

For a smaller installer test, run **dotnet run --project tests/HazeRun.Checks -c Release -- ubuntu out/lab/qemu**. It downloads Ubuntu Server 22.04.5 (1.99 GiB) into out/lab/ubuntu, verifies its checksum and boots with a new isolated 32 GiB sparse QCOW2. Inspect the boot screenshots in the printed directory. The test requests shutdown after two minutes and ends only its own disposable process. Screenshots require visual review. This test does not install Ubuntu.

1. **Ubuntu** — Select a supported Ubuntu desktop amd64 image under Operating Systems. Verify image size, destination and available space. Choose persistent disk, 2 or more CPUs, at least 4 GB RAM and at least 32 GB disk. Pause halfway and reopen HazeRun. In Downloads choose **Resume and create machine**. Check the saved name, resources and network choice before confirming. Complete the installer only on the empty virtual disk. Shut down, eject the ISO, close the app, reopen it and start from Home. Check a guest file and the keyboard, pointer, resize and full screen controls. Inspect the display through Show display.
2. **Windows** — Supply licensed Microsoft media. Windows 11 needs a supported host, Hyper-V, local VM management rights and vmconnect. Inspect the resulting Gen 2 VM for Secure Boot and TPM 2.0. Confirm the unsupported path explains missing permissions. Never use activation workarounds. Check older x86 media separately in the generic BIOS profile with network isolation.
3. **Android** — With multiple emulators and a phone connected, choose a specific disposable AVD. Inspect a signed APK in Android devices. Confirm the identity and destination, install it, pin the launcher, shut down and open the pin. Check other devices remain untouched. Try an incompatible native ABI, disabled launcher and missing Play services. Verify sdkmanager discovery and avdmanager creation with a licensed SDK.
4. **Guest apps** — Use an isolated graphical Linux or Windows guest. Pair the helper, verify an invalid key and unknown app ID are rejected, then launch a known desktop app. Check a missing helper offers manual launch. Unpair and restart before checking forwarding is gone.
5. **Apple** — Without a profile, select an Apple release and confirm the setup path. With an authorized Mac, verify the SSH host key out of band. Test the profile, connect through the loopback tunnel and open an installed bundle. With Xcode open one simulator and run a compatible app. Verify an absent runtime does not report success.
6. **Desktop** — Check 1140 × 720 and --compact at 640 × 480, alternate DPI, light/dark, high contrast, Narrator, tab order, Ctrl+K and Alt+Left. Validate desktop shortcuts in an installed MSIX, including an unpinned ID. Use an independent test account to check Windows and WSLg installation flows and user cancellation.
7. **Durability** — Try a corrupt ISO, locked QCOW2, unavailable runtime and full test volume. Check that cloned machines are independent, snapshot restore asks for confirmation and library removal preserves the disk. Check power loss during download, engine exit and HazeRun restart.

See the [validation record](VALIDATION.md) for actual observations. Passing an automated check does not validate the manual steps above.
