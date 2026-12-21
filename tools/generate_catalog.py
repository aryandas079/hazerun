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
            "State": "manual" if is_sdk else "candidate",
            "Status": "Manual Acquisition" if is_sdk else "Unavailable",
            "Minimum": {"Ram": 2048, "Cores": 2, "Disk": 16},
            "Recommended": {"Ram": 4096, "Cores": 4, "Disk": 24},
        })
    elif section.startswith("Android historical"):
        api = ANDROID_API_MAP.get(name)
        m = re.search(r"\d+(?:\.\d+)?", name)
        api_num = int(m.group(0).split(".")[0]) if m else 0
        legacy = api_num <= 11
        entries.append({
            "Id": entry_id, "Family": "Android", "SubFamily": "AOSP",
            "Name": name, "Source": "AOSP", "Url": source_url,
            "Edition": api, "Version": m.group(0) if m else None,
            "Channel": "Legacy" if legacy else "Stable",
            "Description": f"{name} AOSP target ({api or 'historical'}). Requires compatible SDK image or audited build.",
            "LicenseLabel": "Apache-2.0 / Mixed",
            "LicenseInfo": "AOSP is predominantly Apache-2.0 with GPL/other components. No unauthorized GMS.",
            "Format": "SDK Image", "Backend": "Android Emulator",
            "State": "source_only" if api_num < 21 else "candidate",
            "Status": "Unavailable",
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
        fam = "BSD & Unix" if is_bsd else "Alternative OS"
        sub = "BSD / Unix-like" if is_bsd else ("Legacy" if low == "freedos" else "Experimental" if low in EXPERIMENTAL else "Alternative")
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
        is_11 = "windows 11" in low or "server 2025" in low
        is_eval = "evaluation" in low
        is_legacy = "windows 10" in low or "8.1" in low or "2016" in low
        arch = "arm64" if "arm64" in low else "x86_64"
        entries.append({
            "Id": entry_id, "Family": "Windows",
            "SubFamily": "Server" if "server" in low else "Desktop",
            "Name": name, "Source": "Microsoft", "Url": source_url,
            "Arch": arch, "SupportedArches": [arch],
            "Channel": "Legacy" if is_legacy else "Stable",
            "Description": f"{name} — official Microsoft acquisition. Use your own licensed media via Install Custom OS.",
            "LicenseLabel": "Proprietary — User Licence Required",
            "LicenseInfo": "Evaluation images are subject to Microsoft evaluation terms. No activation bypasses.",
            "Format": "ISO",
            "Backend": "Hyper-V" if is_11 else "QEMU",
            "State": "manual", "Status": "Manual Acquisition",
            "Minimum": {"Ram": 4096, "Cores": 2, "Disk": 64},
            "Recommended": {"Ram": 8192, "Cores": 4, "Disk": 80},
            "SecurityWarning": "Older Windows release may be out of standard support." if is_legacy else None,
            "InstallNotes": "Microsoft requires interactive selection or licence acceptance. Download from Microsoft and import via Install Custom OS." if not is_eval else "Evaluation media requires accepting Microsoft evaluation terms.",
        })

# Strip None values for clean compact JSON
clean = [{k: v for k, v in e.items() if v is not None} for e in entries]
out = Path("src/HazeRun/Data/catalog.json")
out.write_text(json.dumps(clean, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
from collections import Counter
print(f"Generated {len(clean)} allowlist entries -> {out}")
print("By Family:", Counter(e["Family"] for e in clean))
print("By State:", Counter(e["State"] for e in clean))
