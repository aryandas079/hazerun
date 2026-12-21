"""Generate HazeRun's authoritative catalog.json strictly from HAZERUN_EXPANDED_OS_CATALOG_README.md."""
from pathlib import Path
import json
import re

readme = Path(r"C:\users\aryan\downloads\HAZERUN_EXPANDED_OS_CATALOG_README.md").read_text(encoding="utf-8")

def slug(name: str) -> str:
    return re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")

LIGHTWEIGHT = {
    "alpine linux", "tiny core linux", "puppy linux", "slax", "porteus", "slitaz",
    "damn small linux", "4mlinux", "antix", "lubuntu", "linux lite", "bodhi linux",
    "bunsenlabs", "archbang", "kolibrios", "freedos", "minix", "9front", "openwrt x86",
}
SERVER = {
    "ubuntu server", "fedora server", "rocky linux", "almalinux", "centos stream",
    "oracle linux", "fedora coreos", "fedora iot", "opensuse microos", "talos linux",
    "proxmox ve", "proxmox backup server", "openmediavault", "ipfire", "flatcar",
    "openwrt x86", "home assistant os",
}
EXPERIMENTAL = {
    "debian testing", "cachyos", "rhino linux", "nobara", "ultramarine",
    "serenityos", "redox os", "9front", "reactos", "minix", "kolibrios",
}
BSD_NAMES = {"freebsd", "openbsd", "netbsd", "dragonfly bsd", "ghostbsd", "openindiana", "omnios"}

ANDROID_API_MAP = {
    "Android 1.0": "API level 1", "Android 1.1": "API level 2", "Android 1.5 Cupcake": "API level 3",
    "Android 1.6 Donut": "API level 4", "Android 2.0 Eclair": "API level 5", "Android 2.0.1 Eclair": "API level 6",
    "Android 2.1 Eclair": "API level 7", "Android 2.2 Froyo": "API level 8", "Android 2.3 Gingerbread": "API level 9",
    "Android 2.3.3 Gingerbread": "API level 10", "Android 3.0 Honeycomb": "API level 11",
    "Android 3.1 Honeycomb": "API level 12", "Android 3.2 Honeycomb": "API level 13",
    "Android 4.0 Ice Cream Sandwich": "API level 14", "Android 4.0.3 Ice Cream Sandwich": "API level 15",
    "Android 4.1 Jelly Bean": "API level 16", "Android 4.2 Jelly Bean": "API level 17",
    "Android 4.3 Jelly Bean": "API level 18", "Android 4.4 KitKat": "API level 19",
    "Android 4.4W": "API level 20", "Android 5.0 Lollipop": "API level 21", "Android 5.1 Lollipop": "API level 22",
    "Android 6 Marshmallow": "API level 23", "Android 7.0 Nougat": "API level 24", "Android 7.1 Nougat": "API level 25",
    "Android 8.0 Oreo": "API level 26", "Android 8.1 Oreo": "API level 27", "Android 9 Pie": "API level 28",
    "Android 10": "API level 29", "Android 11": "API level 30", "Android 12": "API level 31",
    "Android 12L": "API level 32", "Android 13": "API level 33", "Android 14": "API level 34",
    "Android 15": "API level 35", "Android 16": "API level 36",
}

section = ""
entries = []
seen = set()

for raw_line in readme.splitlines():
    line = raw_line.strip()
    if line.startswith("## "):
        section = line[3:].strip()
        continue
    if not line.startswith("|") or line.startswith("|---"):
        continue
    cols = [c.strip() for c in line.strip("|").split("|")]
    if len(cols) < 2 or cols[0].lower() in ("operating system", "os"):
        continue
    name, source_url = cols[0], cols[1]
    if name in seen:
        continue
    seen.add(name)
    low = name.lower()
    entry_id = slug(name)
    if not source_url.startswith("http"):
        source_url = "https://www.microsoft.com/software-download/"

    if section.startswith("Linux"):
        sub = "Server" if low in SERVER else "Lightweight" if low in LIGHTWEIGHT else "Desktop"
        channel = "Experimental" if low in EXPERIMENTAL or "testing" in low else "Stable"
        entries.append({
            "Id": entry_id, "Family": "Linux", "SubFamily": sub, "Name": name,
            "Source": name, "Url": source_url, "Channel": channel,
            "Lightweight": low in LIGHTWEIGHT,
            "Description": f"{name} — official Linux {sub.lower()} release from allowlist.",
            "LicenseLabel": "Open Source (Mixed)",
            "LicenseInfo": "Linux distributions include GPL, LGPL, MIT, BSD, Apache and sometimes firmware components.",
            "Backend": "QEMU", "State": "candidate", "Status": "Experimental" if channel == "Experimental" else "Unavailable",
            "Minimum": {"Ram": 512 if low in LIGHTWEIGHT else 2048, "Cores": 1 if low in LIGHTWEIGHT else 2, "Disk": 8 if low in LIGHTWEIGHT else 24},
            "Recommended": {"Ram": 1024 if low in LIGHTWEIGHT else 4096, "Cores": 2, "Disk": 16 if low in LIGHTWEIGHT else 32},
            "SecurityWarning": "HTTP-only source requires signature verification or an authorized HTTPS mirror." if source_url.startswith("http://") else None,
        })
    elif section.startswith("Android — conditional"):
        is_sdk = "aosp emulator" in low
        entries.append({
            "Id": entry_id, "Family": "Android", "SubFamily": "AOSP" if is_sdk else "Open-Source Android",
            "Name": name, "Source": name, "Url": source_url, "Channel": "Stable",
            "Description": cols[2] if len(cols) > 2 else "Conditional Android candidate.",
            "LicenseLabel": "Apache-2.0 / Mixed",
            "LicenseInfo": "Exclude unauthorized GMS, Play Services, Widevine and proprietary ARM translation layers.",
            "Format": "SDK Image" if is_sdk else "ISO",
            "Backend": "Android Emulator" if is_sdk else "QEMU",
            "State": "sdk" if is_sdk else "candidate",
            "Status": "SDK Manager" if is_sdk else "Unavailable",
            "Minimum": {"Ram": 2048, "Cores": 2, "Disk": 16},
            "Recommended": {"Ram": 4096, "Cores": 4, "Disk": 24},
        })
    elif section.startswith("Android historical"):
        api = ANDROID_API_MAP.get(name)
        m = re.search(r"\d+(?:\.\d+)?", name)
        api_match = re.search(r"\d+", api or "")
        api_num = int(api_match.group(0)) if api_match else 0
        legacy = api_num <= 11
        sdk_supported = api_num >= 21 or 15 <= api_num <= 19 or api_num == 10
        entries.append({
            "Id": entry_id, "Family": "Android", "SubFamily": "AOSP",
            "Name": name, "Source": "AOSP", "Url": source_url,
            "Edition": api, "Version": m.group(0) if m else None,
            "Channel": "Legacy" if legacy else "Stable",
            "Description": f"{name} AOSP target ({api or 'historical'}). " + ("Downloadable via official Android SDK Manager." if sdk_supported else "Historical source target; no official x86_64 SDK image available."),
            "LicenseLabel": "Apache-2.0 / Mixed",
            "LicenseInfo": "AOSP is predominantly Apache-2.0 with GPL/other components. No unauthorized GMS.",
            "Format": "SDK Image", "Backend": "Android Emulator",
            "State": "candidate" if sdk_supported else "source_only",
            "Status": "Supported" if sdk_supported else "Unavailable",
            "Minimum": {"Ram": 2048, "Cores": 2, "Disk": 16},
            "SecurityWarning": "Discontinued Android version — no longer receives security updates." if legacy else None,
        })
    elif section.startswith("Additional Android"):
        legacy = "historical" in low
        entries.append({
            "Id": entry_id, "Family": "Android", "SubFamily": "Open-Source Mobile",
            "Name": name, "Source": name, "Url": source_url,
            "Channel": "Legacy" if legacy else "Experimental",
            "Description": f"{name} — open-source Android/mobile project. Source/port candidate; no generic VM binary approved.",
            "LicenseLabel": "Open Source (Source Review)",
            "LicenseInfo": "Published device binaries may contain proprietary blobs. Use audited generic VM builds only.",
            "Format": "Source", "Backend": "None",
            "State": "source_only", "Status": "Unavailable",
            "SecurityWarning": "Historical/discontinued project." if legacy else "Device-specific phone OTAs cannot run directly as VMs.",
        })
    elif section.startswith("Additional open-source non-Linux"):
        is_bsd = low in BSD_NAMES
        fam = "BSD & Unix"
        sub = "BSD / Unix-like" if is_bsd else "Alternative"
        channel = "Experimental" if low in EXPERIMENTAL else "Legacy" if low == "freedos" else "Stable"
        entries.append({
            "Id": entry_id, "Family": fam, "SubFamily": sub,
            "Name": name, "Source": name, "Url": source_url,
            "Channel": channel, "Lightweight": low in LIGHTWEIGHT,
            "Description": f"{name} — official open-source {sub.lower()} operating system.",
            "LicenseLabel": "Open Source",
            "LicenseInfo": "Refer to the official project license terms for individual component licenses.",
            "Backend": "QEMU", "State": "candidate",
            "Status": "Experimental" if channel == "Experimental" else "Unavailable",
            "Minimum": {"Ram": 256 if low in LIGHTWEIGHT else 1024, "Cores": 1, "Disk": 2 if low in LIGHTWEIGHT else 16},
            "Recommended": {"Ram": 512 if low in LIGHTWEIGHT else 2048, "Cores": 2, "Disk": 8 if low in LIGHTWEIGHT else 24},
        })
    elif section.startswith("Windows"):
        if entry_id not in ("windows-11-x64-home-pro", "windows-10-home-pro"):
            continue
        version = "11" if "11" in entry_id else "10"
        entries.append({
            "Id": f"windows-{version}-home", "Family": "Windows", "SubFamily": "Desktop",
            "Name": f"Windows {version} Home", "Source": "Microsoft",
            "Url": "https://www.microsoft.com/en-us/software-download/windows" + ("11" if version == "11" else "10ISO"),
            "Arch": "x86_64", "SupportedArches": ["x86_64"], "Edition": "Home",
            "Channel": "Legacy" if version == "10" else "Stable",
            "Description": "Download Microsoft multi-edition media in HazeRun and select Home during setup.",
            "LicenseLabel": "Proprietary — User Licence Required", "Format": "ISO",
            "Backend": "Hyper-V" if version == "11" else "QEMU",
            "State": "microsoft", "Status": "Microsoft download",
            "Minimum": {"Ram": 4096, "Cores": 2, "Disk": 64},
            "Recommended": {"Ram": 8192, "Cores": 4, "Disk": 80},
        })

# Release snapshots for PC-compatible alternatives. Hash the original publisher
# archive, then HazeRun verifies and stages the contained ISO for the VM.
alternatives = {
    "9front": ("11952", "amd64", 250764788,
        "https://build.9front.org/release/9front-11952.amd64.iso.gz",
        "a0241b84e2c45476da63d7a6f8b3765110ca8a410a4a466895f46c54fb26a1ba",
        "https://build.9front.org/release/9front-11952.amd64.iso.gz.torrent"),
    "haiku": ("R1 beta 6", "x86_64", 1477246976,
        "https://ftp.osuosl.org/pub/haiku/r1beta6/haiku-r1beta6-x86_64-anyboot.iso",
        "bb7743474fd175aea511be1799764ba054465285bbdf54c4722ca61d1fb4f5c9",
        "https://www.haiku-os.org/get-haiku/"),
    "freedos": ("1.4", "x86", 293950337,
        "https://www.ibiblio.org/pub/micro/pc-stuff/freedos/files/distributions/1.4/FD14-LiveCD.zip",
        "2020ff6bb681967fd6eff8f51ad2e5cd5ab4421165948cef4246e4f7fcaf6339",
        "https://www.ibiblio.org/pub/micro/pc-stuff/freedos/files/distributions/1.4/verify.txt"),
    "kolibrios": ("0.7.7.0+8930", "x86", 46645654,
        "https://builds.kolibrios.org/en_US/kolibrios-0.7.7.0+8930-d50642c-iso.7z",
        "cb3bb6194ef251e3a503ace397cfaead15c9a02cb7db51e4acbd58a0800751ef",
        "https://builds.kolibrios.org/en_US/sha256sums.txt"),
    "reactos": ("0.4.16", "x86", 198087895,
        "https://downloads.sourceforge.net/project/reactos/ReactOS/0.4.16/ReactOS-0.4.16-i386.zip",
        "e5851510cf5b79ef51a76b8155dd5ef7faca1155f44d0a1d41c35b77ece4ce2a",
        "https://sourceforge.net/projects/reactos/files/ReactOS/0.4.16/"),
    "redox-os": ("0.9.0", "x86_64", 120804843,
        "https://static.redox-os.org/releases/0.9.0/x86_64/redox_desktop_x86_64_2024-09-07_1225_livedisk.iso.zst",
        "0b63f7e138c7b0ad08e1d7f4c4779b20427673a01fe25603b93659605e029bc9",
        "https://static.redox-os.org/releases/0.9.0/x86_64/SHA256SUM"),
}
for row in entries:
    if row["Id"] not in alternatives:
        continue
    version, arch, size, url, digest, evidence = alternatives[row["Id"]]
    assert len(digest) == 64
    row.update(Version=version, Arch=arch, Format="ISO", State="verified_download",
               Status="Experimental" if row["Channel"] == "Experimental" else "Available",
               Image=dict(Url=url, Bytes=size, Sha256=digest, Evidence=evidence))
    if row["Id"] == "9front":
        # SHA-256 of the 957 piece hashes in the publisher's file manifest.
        row["Image"].update(Sha256="", PieceListSha256=digest)
    if row["Id"] in ("freedos", "kolibrios", "reactos"):
        row["Recommended"] = {"Ram": 512, "Cores": 1, "Disk": 8}
        row["Minimum"] = {"Ram": 256, "Cores": 1, "Disk": 2}

# Strip None values for clean compact JSON
clean = [{k: v for k, v in e.items() if v is not None} for e in entries]
out = Path("src/HazeRun/Data/catalog.json")
# Keep the last verified snapshot when rebuilding catalogue metadata offline.
if out.exists():
    previous = {r["Id"]: r for r in json.loads(out.read_text(encoding="utf-8")) if r.get("Image") and r.get("State") == "verified_download"}
    for row in clean:
        old = previous.get(row["Id"])
        if old and row["Family"] in ("Linux", "BSD & Unix") and old["Family"] == row["Family"]:
            row.update({k: old[k] for k in ("Version", "Arch", "Edition", "Format", "Image", "Checked", "Status", "State", "Mirrors", "Date") if k in old})
out.write_text(json.dumps(clean, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
from collections import Counter
print(f"Generated {len(clean)} allowlist entries -> {out}")
print("By Family:", Counter(e["Family"] for e in clean))
print("By State:", Counter(e["State"] for e in clean))
