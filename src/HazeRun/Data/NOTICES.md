# Third-party notices

HazeRun uses the .NET runtime, Windows App SDK, Microsoft.Windows.SDK.BuildTools and their build dependencies under their respective Microsoft licenses. See [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) and the license files in each resolved NuGet package. Windows supplies WinSQLite. SQLite is [public domain](https://www.sqlite.org/copyright.html).

The offline index includes facts extracted from [osinfo-db](https://gitlab.com/libosinfo/osinfo-db) under GPL-2.0-or-later. See osinfo-COPYING.txt in this folder. The importer in tools/Catalog and src/HazeRun.Core/Catalog.cs extracts metadata from the upstream XML without executing or bundling its scripts. Each derived record carries a source URL. The index is separate from the application code.

Release information comes from the [Alpine Linux releases](https://dl-cdn.alpinelinux.org/alpine/), [Ubuntu releases](https://releases.ubuntu.com/), [Kali images](https://cdimage.kali.org/), [Parrot archive](https://deb.parrot.sh/parrot/iso/), [AOSP build numbers](https://source.android.com/docs/setup/reference/build-numbers) and [Apple security releases](https://support.apple.com/en-us/100100). Android documentation is published under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) where indicated by Google. Version and API identifiers are normalized in this index. Product names and existing social icons identify their respective owners. HazeRun is independent of these providers.

No QEMU binary, operating system image, Android SDK component, Apple software, VNC viewer or third-party application installer is distributed in the HazeRun MSIX. Review each provider's license before downloading or running its software.
