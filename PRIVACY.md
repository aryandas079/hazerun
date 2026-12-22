# Privacy Policy

**Effective Date:** December 22, 2026  
**Application:** HazeRun (`aryandas.HazeRun`)  
**Publisher:** aryandas  

## Summary

HazeRun is a local-first Windows desktop application. **HazeRun does not collect, sell, rent, or transmit your personal data, telemetry, or usage analytics.** No HazeRun account is required.

## Data Stored Locally on Your Device

All application data stays on your PC unless you explicitly download an operating system image or SDK package from its official upstream publisher:

- **Library database & settings:** `%USERPROFILE%\HazeRun\library.db`
- **Virtual machines, disks, and downloaded images:** `%USERPROFILE%\HazeRun\Machines` (or a folder you choose)
- **Android SDK & AVDs:** `%USERPROFILE%\HazeRun\AndroidSdk` (or a folder you choose) and `%USERPROFILE%\.android\avd`
- **Diagnostic event log:** `%USERPROFILE%\HazeRun\events.log` (stores timestamps and exception type names only; raw paths, URLs, and credentials are redacted)
- **Optional guest helper pairing secrets:** Encrypted locally using Windows DPAPI.

## Network Requests

HazeRun only makes outbound HTTPS requests when you browse/refresh the OS catalogue, check tool metadata, or download an image/runtime you selected:

- **OS Catalogue & Linux/BSD images:** Official publisher repositories and allowlisted HTTPS mirrors.
- **Windows 10 / 11 Home:** Microsoft's official software download pages inside an in-app WebView2 view. Your interaction with Microsoft's services is governed by the [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement).
- **Android SDK & System Images:** Google's official Android SDK repository (`dl.google.com`). Use of Android SDK packages is governed by Google's Android SDK License Agreement and [Google Privacy Policy](https://policies.google.com/privacy).
- **GitHub:** Optional catalogue refresh workflow / release links hosted on GitHub.

HazeRun does not receive, proxy, or log credentials you enter into guest operating systems or third-party websites.

## Uninstallation & Data Removal

- Use **My Virtual Machines → ⋯ → Uninstall OS** to delete an individual virtual machine, its disk/AVD data, and any unused downloaded image.
- Uninstall **HazeRun** via **Windows Settings → Apps → Installed apps**, and optionally delete `%USERPROFILE%\HazeRun` to remove all local library files.

## Changes to This Policy

Updates to this policy will be published at this URL in the repository with an updated effective date.

## Contact

For privacy questions or requests, open an issue at:  
https://github.com/aryandas079/hazerun/issues
