# Third-party notices

See `assets.csv` for the bundled artwork inventory and SHA-256 digests.

## Runtime & Build Dependencies
HazeRun uses the .NET 8 runtime, Windows App SDK (`Microsoft.WindowsAppSDK`), and `Microsoft.Windows.SDK.BuildTools` under their respective Microsoft licenses. Windows supplies WinSQLite. SQLite is in the public domain (https://www.sqlite.org/copyright.html).

## Operating System Catalogue & Guest Media
HazeRun does not host, bundle, or redistribute operating system binaries. The catalogue (`Data/catalog.json`) contains metadata derived from the authoritative allowlist (`HAZERUN_EXPANDED_OS_CATALOG_README.md`) and official publisher feeds:

- **Linux distributions** — Ubuntu & Ubuntu Flavours, Debian, Linux Mint, Fedora, Arch Linux, Alpine Linux, Rocky Linux, AlmaLinux, CentOS Stream, Void Linux, Kali Linux, Parrot OS, and additional allowlisted open-source Linux projects. Linux distributions contain mixed component licenses (GPL, LGPL, MIT, BSD, Apache, and occasionally firmware); review each image's publisher terms.
- **Android & AOSP** — Apache-2.0 with GPL and other components. HazeRun excludes unauthorized Google Mobile Services, Play Services, Widevine, and proprietary ARM translation layers. Official SDK images require user acceptance of the Android SDK License Agreement.
- **BSD & Unix-like / Alternative OS** — FreeBSD, OpenBSD, NetBSD, DragonFly BSD, GhostBSD, Haiku, ReactOS, FreeDOS, OpenIndiana, OmniOS, 9front, SerenityOS, Redox OS, KolibriOS, and MINIX under their respective licenses.
- **Windows** — Proprietary Microsoft software. User license required. HazeRun does not redistribute Windows images or bypass activation.

All product names, trademarks, and logos belong to their respective owners. HazeRun is independent of and not endorsed by any operating system publisher. macOS and iOS are excluded from HazeRun.

## Optional Engines & Guest Helper
No QEMU binary, operating system image, Android SDK component, OpenJDK binary, or third-party installer is bundled inside the HazeRun MSIX. The optional guest helper (`Scripts/hazerun.py`) requires Python and OpenSSL inside the guest.
