using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

public record Release(
    string Id,
    string Family,
    string Name,
    string Source,
    string Url,
    string? Version = null,
    string? Arch = null,
    string? Edition = null,
    string? Aliases = null,
    string? Date = null,
    string? End = null,
    Limits? Minimum = null,
    Media? Image = null,
    string? Checked = null,
    bool Retired = false,
    string? SubFamily = null,
    string? Description = null,
    string[]? SupportedArches = null,
    string Channel = "Stable",
    bool Lightweight = false,
    string LicenseLabel = "Open Source",
    string? LicenseInfo = null,
    string? Format = null,
    string Backend = "QEMU",
    string State = "candidate",
    string Status = "Unavailable",
    Limits? Recommended = null,
    string[]? Mirrors = null,
    string? SecurityWarning = null,
    string? InstallNotes = null,
    bool Unattended = false)
{
    public bool Matches(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(q => $"{Name} {Family} {SubFamily} {Description} {Aliases} {Version} {Arch} {Edition} {LicenseLabel} {Status}".Contains(q, StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public bool Legacy => Channel is "Legacy" or "Historical" || (DateOnly.TryParse(End, out var date) && date < DateOnly.FromDateTime(DateTime.UtcNow));

    [JsonIgnore]
    public bool IsOneClick => !Retired && State == "verified_download" && Image != null;

    [JsonIgnore]
    public bool IsOpenSource => LicenseLabel.StartsWith("Open Source", StringComparison.OrdinalIgnoreCase) ||
                                LicenseLabel.StartsWith("Apache-2.0", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string Route => Family switch
    {
        "Android" when Backend == "Android Emulator" => "SDK",
        "Windows" when Name.Contains("Windows 11", StringComparison.OrdinalIgnoreCase) ||
                       Name.Contains("Server 2025", StringComparison.OrdinalIgnoreCase) => "Hyper-V",
        _ when Arch is not (null or "x86_64" or "amd64" or "i686" or "i386" or "x86" or "i486" or "i586") => "Details",
        _ => "QEMU"
    };
}

public sealed class Catalog
{
    static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static readonly HashSet<string> AllowedFamilies = new(StringComparer.Ordinal)
    {
        "Windows", "Linux", "Android", "BSD & Unix"
    };

    public List<Release> Items { get; private set; } = [];
    public List<string> Errors { get; } = [];
    public DateTimeOffset? LastRefreshed { get; private set; }

    public string Summary => string.Join(" · ",
        Items.GroupBy(r => r.Family).Select(g => $"{g.Key} {g.Count()}"));

    public static List<Release> Merge(IEnumerable<Release> rows)
    {
        var map = new Dictionary<string, Release>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            if (r == null || string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name) ||
                r.Name.Length > 240 || r.Id.Length > 400 ||
                string.IsNullOrWhiteSpace(r.Source) || !AllowedFamilies.Contains(r.Family))
                throw new InvalidDataException("Invalid release record.");
            if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http"))
                throw new InvalidDataException("Invalid release source URL.");
            if (r.Image != null) Transfers.Validate(r.Image);
            if (!map.TryAdd(r.Id, r) && (map[r.Id].Source != r.Source))
                throw new InvalidDataException("Conflicting release ID.");
        }
        return map.Values.ToList();
    }

    public static bool VerifySignature(byte[] payload, byte[] signature, string publicKeyPem)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(publicKeyPem);
        return ecdsa.VerifyData(payload, signature, HashAlgorithmName.SHA256);
    }

    public void Load(string catalogPath)
    {
        if (!File.Exists(catalogPath))
            throw new FileNotFoundException("Catalogue file missing.", catalogPath);
        var items = JsonSerializer.Deserialize<List<Release>>(File.ReadAllText(catalogPath))
            ?? throw new InvalidDataException("Empty catalog.");
        if (items.Count == 0 || items.Any(r => r == null))
            throw new InvalidDataException("Incomplete catalog.");
        Items = Merge(items);
    }

    public static string VersionKey(string? version) =>
        Regex.Replace(version ?? "", @"\d+", m => m.Value.PadLeft(12, '0'));

    public static List<Release> Reconcile(IEnumerable<Release> allowlist, IEnumerable<Release> discovered)
    {
        var byId = discovered.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<Release>();
        foreach (var entry in allowlist)
        {
            if (byId.TryGetValue(entry.Id, out var fresh) && fresh.Image != null)
            {
                result.Add(entry with
                {
                    Version = fresh.Version ?? entry.Version,
                    Date = fresh.Date ?? entry.Date,
                    Arch = fresh.Arch ?? entry.Arch,
                    Edition = fresh.Edition ?? entry.Edition,
                    Format = fresh.Format ?? "ISO",
                    Image = fresh.Image,
                    Mirrors = fresh.Mirrors ?? entry.Mirrors,
                    State = "verified_download",
                    Status = entry.Channel == "Experimental" ? "Experimental" : "Supported",
                    Checked = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                    Retired = false
                });
            }
            else
            {
                result.Add(entry);
            }
        }
        return Merge(result);
    }

    public async Task Refresh(string path, CancellationToken ct)
    {
        Errors.Clear();
        var allowlist = Items;
        var adapters = new Dictionary<string, Func<Task<List<Release>>>>
        {
            ["KolibriOS"] = () => GetKolibri(ct),
            ["Artix Linux"] = () => GetDesktopIso(false, ct),
            ["openSUSE Tumbleweed"] = () => GetDesktopIso(true, ct),
            ["NetBSD"] = () => GetNetBsd(ct),
            ["GhostBSD"] = () => GetGhostBsd(ct),
            ["Ubuntu"] = () => GetUbuntu(ct),
            ["Ubuntu Flavours"] = () => GetUbuntuFlavours(ct),
            ["Debian"] = () => GetDebian(ct),
            ["Linux Mint"] = () => GetMint(ct),
            ["Fedora"] = () => GetFedora(ct),
            ["Arch Linux"] = () => GetArch(ct),
            ["Alpine"] = () => GetAlpine(ct),
            ["Rocky Linux"] = () => GetRhelClone("rocky-linux", "Rocky Linux", "https://dl.rockylinux.org/pub/rocky/", "Rocky", ct),
            ["AlmaLinux"] = () => GetRhelClone("almalinux", "AlmaLinux", "https://repo.almalinux.org/almalinux/", "AlmaLinux", ct),
            ["CentOS Stream"] = () => GetCentOsStream(ct),
            ["Gentoo"] = () => GetGentoo(ct),
            ["Void Linux"] = () => GetVoid(ct),
            ["Kali Linux"] = () => GetKali(ct),
            ["FreeBSD"] = () => GetFreeBsd(ct),
            ["OpenBSD"] = () => GetOpenBsd(ct)
        };

        var discovered = new ConcurrentBag<Release>();
        await Task.WhenAll(adapters.Select(async pair =>
        {
            try
            {
                var found = await pair.Value();
                if (found.Count == 0) throw new InvalidDataException("No matching artifacts.");
                foreach (var r in found)
                {
                    if (r.Image != null) Transfers.Validate(r.Image);
                    discovered.Add(r);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lock (Errors) Errors.Add($"{pair.Key} refresh skipped ({ex.GetType().Name})");
            }
        }));

        ct.ThrowIfCancellationRequested();
        var next = Reconcile(allowlist, discovered);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(next, Options), ct);
        File.Move(temp, path, true);
        Items = next;
        LastRefreshed = DateTimeOffset.UtcNow;
    }

    static async Task<Media?> HeadMedia(string url, string sha256, string evidence, CancellationToken ct)
    {
        try
        {
            using var response = await Web.MediaResponse(Web.Client, HttpMethod.Head, url, null, ct);
            var length = response.IsSuccessStatusCode ? response.Content.Headers.ContentLength : null;
            if (length is null or <= 0)
            {
                using var probe = await Web.MediaResponse(Web.Client, HttpMethod.Get, url, new(0, 0), ct);
                if (!probe.IsSuccessStatusCode) return null;
                length = probe.Content.Headers.ContentRange?.Length ?? probe.Content.Headers.ContentLength;
            }
            return length is > 0 ? new Media(url, length.Value, sha256.ToLowerInvariant(), evidence) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    static Release Candidate(string id, string family, string name, string version, string arch, string edition, Media media, string? date = null) =>
        new(id, family, name, name, media.Url, Version: version, Arch: arch, Edition: edition, Date: date,
            Format: "ISO", Image: media, State: "verified_download", Status: "Supported",
            Checked: DateTime.UtcNow.ToString("yyyy-MM-dd"));

    static async Task<List<Release>> GetKolibri(CancellationToken ct)
    {
        const string dir = "https://builds.kolibrios.org/en_US/";
        const string evidence = dir + "sha256sums.txt";
        var file = Regex.Match(await Web.Text(evidence, ct),
            @"(?im)^([a-f0-9]{64})\s+[*]?(kolibrios-([\d.]+\+\d+)-[a-f0-9]+-iso\.7z)\r?$");
        if (!file.Success) return [];
        var media = await HeadMedia(dir + file.Groups[2].Value, file.Groups[1].Value, evidence, ct);
        return media == null ? [] : [Candidate("kolibrios", "BSD & Unix", "KolibriOS", file.Groups[3].Value, "x86", "Live CD", media)];
    }

    static async Task<List<Release>> GetDesktopIso(bool suse, CancellationToken ct)
    {
        var dir = suse ? "https://download.opensuse.org/tumbleweed/iso/" : "https://iso.artixlinux.org/iso/";
        var evidence = dir + (suse ? "openSUSE-Tumbleweed-DVD-x86_64-Current.iso.sha256" : "sha256sums");
        if (suse)
        {
            using var head = await Web.Client.SendAsync(new(HttpMethod.Head, evidence), ct);
            if (head.Headers.Location is { } next && Regex.IsMatch(next.ToString(), @"^https://download\.opensuse\.org/tumbleweed/iso/openSUSE-Tumbleweed-DVD-x86_64-Snapshot\d{8}-Media\.iso\.sha256$"))
                evidence = next.ToString();
        }
        var file = suse ? @"openSUSE-Tumbleweed-DVD-x86_64-Snapshot(\d{8})-Media\.iso" : @"artix-xfce-openrc-(\d{8})-x86_64\.iso";
        var match = Regex.Match(await Web.Text(evidence, ct), @"(?im)^([a-f0-9]{64})\s+[*]?(" + file + @")\r?$");
        if (!match.Success) return [];
        var media = await HeadMedia(dir + match.Groups[2].Value, match.Groups[1].Value, evidence, ct);
        return media == null ? [] : [Candidate(suse ? "opensuse-tumbleweed" : "artix-linux", "Linux",
            suse ? "openSUSE Tumbleweed" : "Artix Linux", match.Groups[3].Value, "x86_64", suse ? "DVD" : "XFCE", media)];
    }

    static async Task<List<Release>> GetNetBsd(CancellationToken ct)
    {
        const string root = "https://cdn.netbsd.org/pub/NetBSD/";
        var version = Regex.Matches(await Web.Text(root, ct), "href=\"NetBSD-([0-9]+[.][0-9]+)/\"")
            .Select(m => m.Groups[1].Value).OrderByDescending(VersionKey).First();
        var dir = root + "images/" + version + "/";
        var file = $"NetBSD-{version}-amd64.iso";
        var evidence = dir + "SHA512";
        var match = Regex.Match(await Web.Text(evidence, ct), @"SHA512 \(" + Regex.Escape(file) + @"\) = ([a-fA-F0-9]{128})");
        if (!match.Success) return [];
        using var head = await Web.MediaResponse(Web.Client, HttpMethod.Head, dir + file, null, ct);
        if (!head.IsSuccessStatusCode || head.Content.Headers.ContentLength is not long length) return [];
        var media = new Media(dir + file, length, "", evidence, match.Groups[1].Value);
        return [Candidate("netbsd", "BSD & Unix", "NetBSD", version, "amd64", "Installer", media)];
    }

    static async Task<List<Release>> GetGhostBsd(CancellationToken ct)
    {
        const string dir = "https://download.ghostbsd.org/releases/amd64/";
        var ver = Regex.Matches(await Web.Text(dir, ct), "href=\"([0-9]+[.][0-9]+[.][0-9]+)/\"")
            .Select(m => m.Groups[1].Value).OrderByDescending(VersionKey).FirstOrDefault();
        if (ver == null) return [];
        var file = $"GhostBSD-{ver}.iso";
        var url = dir + ver + "/" + file;
        var evidence = url + ".sha256";
        var match = Regex.Match(await Web.Text(evidence, ct), @"SHA256 \(" + Regex.Escape(file) + @"\) = ([a-fA-F0-9]{64})");
        if (!match.Success) return [];
        var media = await HeadMedia(url, match.Groups[1].Value, evidence, ct);
        return media == null ? [] : [Candidate("ghostbsd", "BSD & Unix", "GhostBSD", ver, "amd64", "Desktop", media)];
    }

    static async Task<List<Release>> GetUbuntu(CancellationToken ct)
    {
        const string root = "https://releases.ubuntu.com/";
        var dirs = Regex.Matches(await Web.Text(root, ct), "href=\"([0-9]{2}\\.[0-9]{2})/\"")
            .Select(x => x.Groups[1].Value).Distinct().OrderDescending().Take(4).ToArray();
        var rows = new List<Release>();
        foreach (var ed in new[] { ("ubuntu-desktop", "Ubuntu Desktop", "desktop"), ("ubuntu-server", "Ubuntu Server", "live-server") })
        {
            foreach (var ver in dirs)
            {
                var evidence = $"{root}{ver}/SHA256SUMS";
                string data;
                try { data = await Web.Text(evidence, ct); }
                catch (HttpRequestException) { continue; }
                var match = Regex.Matches(data, @"(?m)^([a-f0-9]{64}) [* ](ubuntu-([\d.]+)-" + Regex.Escape(ed.Item3) + @"-amd64\.iso)\r?$")
                    .Cast<Match>().OrderByDescending(m => VersionKey(m.Groups[3].Value)).FirstOrDefault();
                if (match == null) continue;
                var media = await HeadMedia($"{root}{ver}/{match.Groups[2].Value}", match.Groups[1].Value, evidence, ct);
                if (media != null)
                {
                    rows.Add(Candidate(ed.Item1, "Linux", ed.Item2, match.Groups[3].Value, "amd64", ed.Item3, media));
                    break;
                }
            }
        }
        return rows;
    }

    static async Task<List<Release>> GetUbuntuFlavours(CancellationToken ct)
    {
        var flavours = new (string Id, string Slug, string Name)[]
        {
            ("kubuntu", "kubuntu", "Kubuntu"),
            ("xubuntu", "xubuntu", "Xubuntu"),
            ("lubuntu", "lubuntu", "Lubuntu"),
            ("ubuntu-mate", "ubuntu-mate", "Ubuntu MATE"),
            ("ubuntu-budgie", "ubuntu-budgie", "Ubuntu Budgie"),
            ("ubuntu-studio", "ubuntustudio", "Ubuntu Studio"),
            ("ubuntu-cinnamon", "ubuntucinnamon", "Ubuntu Cinnamon"),
            ("ubuntu-unity", "ubuntu-unity", "Ubuntu Unity"),
            ("edubuntu", "edubuntu", "Edubuntu"),
            ("ubuntu-kylin", "ubuntukylin", "Ubuntu Kylin")
        };
        var results = await Task.WhenAll(flavours.Select(async f =>
        {
            var root = $"https://cdimage.ubuntu.com/{f.Slug}/releases/";
            var dirs = Regex.Matches(await Web.Text(root, ct), "href=\"([0-9]{2}\\.[0-9]{2})/\"")
                .Select(x => x.Groups[1].Value).Distinct().OrderDescending().Take(3).ToArray();
            foreach (var ver in dirs)
            {
                var evidence = $"{root}{ver}/release/SHA256SUMS";
                string data;
                try { data = await Web.Text(evidence, ct); }
                catch (HttpRequestException) { continue; }
                var match = Regex.Matches(data, @"(?m)^([a-f0-9]{64}) [* ](" + Regex.Escape(f.Slug) + @"-([\d.]+)-desktop-amd64\.iso)\r?$")
                    .Cast<Match>().OrderByDescending(m => VersionKey(m.Groups[3].Value)).FirstOrDefault();
                if (match == null) continue;
                var media = await HeadMedia($"{root}{ver}/release/{match.Groups[2].Value}", match.Groups[1].Value, evidence, ct);
                if (media != null)
                    return Candidate(f.Id, "Linux", f.Name, match.Groups[3].Value, "amd64", "desktop", media);
            }
            return null;
        }));
        return results.Where(r => r != null).Select(r => r!).ToList();
    }

    static async Task<List<Release>> GetDebian(CancellationToken ct)
    {
        const string dir = "https://laotzu.ftp.acc.umu.se/debian-cd/current/amd64/iso-cd/";
        const string evidence = dir + "SHA256SUMS";
        var data = await Web.Text(evidence, ct);
        var match = Regex.Match(data, @"(?m)^([a-f0-9]{64}) [* ](debian-([\d.]+)-amd64-netinst\.iso)\r?$");
        if (!match.Success) return [];
        var media = await HeadMedia(dir + match.Groups[2].Value, match.Groups[1].Value, evidence, ct);
        return media == null ? [] : [Candidate("debian-stable", "Linux", "Debian Stable", match.Groups[3].Value, "amd64", "netinst", media)];
    }

    static async Task<List<Release>> GetMint(CancellationToken ct)
    {
        const string root = "https://mirrors.edge.kernel.org/linuxmint/stable/";
        var ver = Regex.Matches(await Web.Text(root, ct), "href=\"(\\d+\\.\\d+(?:\\.\\d+)?)/\"")
            .Select(x => x.Groups[1].Value).Distinct().OrderByDescending(VersionKey).FirstOrDefault();
        if (ver == null) return [];
        var dir = $"{root}{ver}/";
        var evidence = dir + "sha256sum.txt";
        var data = await Web.Text(evidence, ct);
        var rows = new List<Release>();
        foreach (var ed in new[] { ("linux-mint-cinnamon", "Linux Mint Cinnamon", "cinnamon"), ("linux-mint-mate", "Linux Mint MATE", "mate"), ("linux-mint-xfce", "Linux Mint XFCE", "xfce") })
        {
            var match = Regex.Match(data, @"(?m)^([a-f0-9]{64}) [* ](linuxmint-([\d.]+)-" + ed.Item3 + @"-64bit\.iso)\r?$");
            if (!match.Success) continue;
            var media = await HeadMedia(dir + match.Groups[2].Value, match.Groups[1].Value, evidence, ct);
            if (media != null) rows.Add(Candidate(ed.Item1, "Linux", ed.Item2, match.Groups[3].Value, "amd64", ed.Item3, media));
        }
        return rows;
    }

    static async Task<List<Release>> GetFedora(CancellationToken ct)
    {
        const string feed = "https://fedoraproject.org/releases.json";
        using var doc = JsonDocument.Parse(await Web.Text(feed, ct, 16_000_000));
        var variants = new Dictionary<string, (string Id, string Name)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Workstation"] = ("fedora-workstation", "Fedora Workstation"),
            ["KDE"] = ("fedora-kde-plasma", "Fedora KDE Plasma"),
            ["Server"] = ("fedora-server", "Fedora Server"),
            ["Silverblue"] = ("fedora-silverblue", "Fedora Silverblue"),
            ["Kinoite"] = ("fedora-kinoite", "Fedora Kinoite")
        };
        var rows = new Dictionary<string, Release>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var ver = item.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            if (ver.Contains("Beta", StringComparison.OrdinalIgnoreCase) || ver.Contains("Alpha", StringComparison.OrdinalIgnoreCase)) continue;
            var arch = item.TryGetProperty("arch", out var a) ? a.GetString() ?? "" : "";
            if (arch != "x86_64") continue;
            var variant = item.TryGetProperty("variant", out var vr) ? vr.GetString() ?? "" : "";
            var subvariant = item.TryGetProperty("subvariant", out var sv) ? sv.GetString() ?? "" : "";
            var key = variants.ContainsKey(variant) ? variant : variants.ContainsKey(subvariant) ? subvariant : "";
            if (key == "") continue;
            var link = item.TryGetProperty("link", out var l) ? l.GetString() ?? "" : "";
            var sha = item.TryGetProperty("sha256", out var sh) ? sh.GetString() ?? "" : "";
            var sizeStr = item.TryGetProperty("size", out var sz) ? sz.ToString() : "";
            if (!link.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || !long.TryParse(sizeStr, out var bytes) || bytes <= 0 || !Regex.IsMatch(sha, @"\A[a-fA-F0-9]{64}\z")) continue;
            var (id, name) = variants[key];
            if (rows.TryGetValue(id, out var existing) && string.Compare(VersionKey(ver), VersionKey(existing.Version), StringComparison.Ordinal) <= 0) continue;
            var media = new Media(link, bytes, sha.ToLowerInvariant(), feed);
            rows[id] = Candidate(id, "Linux", name, ver, arch, key, media);
        }
        return rows.Values.ToList();
    }

    static async Task<List<Release>> GetArch(CancellationToken ct)
    {
        const string api = "https://archlinux.org/releng/releases/json/";
        using var doc = JsonDocument.Parse(await Web.Text(api, ct));
        var rel = doc.RootElement.GetProperty("releases").EnumerateArray().FirstOrDefault();
        if (rel.ValueKind != JsonValueKind.Object) return [];
        var ver = rel.GetProperty("version").GetString()!;
        var sha = rel.GetProperty("sha256_sum").GetString() ?? "";
        var date = rel.TryGetProperty("release_date", out var d) ? d.GetString() : null;
        if (!Regex.IsMatch(sha, @"\A[a-fA-F0-9]{64}\z")) return [];
        var url = $"https://geo.mirror.pkgbuild.com/iso/latest/archlinux-{ver}-x86_64.iso";
        const string sums = "https://geo.mirror.pkgbuild.com/iso/latest/sha256sums.txt";
        var media = await HeadMedia(url, sha, sums, ct);
        return media == null ? [] : [Candidate("arch-linux", "Linux", "Arch Linux", ver, "x86_64", "live", media, date)];
    }

    static async Task<List<Release>> GetAlpine(CancellationToken ct)
    {
        const string root = "https://dl-cdn.alpinelinux.org/alpine/";
        const string manifest = root + "latest-stable/releases/x86_64/latest-releases.yaml";
        var data = await Web.Text(manifest, ct);
        foreach (var section in data.Split("\n-\n"))
        {
            string Field(string name) => Regex.Match(section, @"(?m)^  " + name + @": ([^\r\n]+)").Groups[1].Value;
            if (Field("flavor") != "alpine-virt") continue;
            string file = Field("file");
            if (!Regex.IsMatch(file, @"^alpine-virt-[\d.]+-x86_64\.iso$")) continue;
            var url = root + Field("branch") + "/releases/x86_64/" + file;
            return [Candidate("alpine-linux", "Linux", "Alpine Linux", Field("version"), "x86_64", "virt",
                new Media(url, long.Parse(Field("size")), Field("sha256"), manifest), Field("date"))];
        }
        return [];
    }

    static async Task<List<Release>> GetRhelClone(string id, string name, string root, string prefix, CancellationToken ct)
    {
        foreach (var major in new[] { "10", "9" })
        {
            var dir = $"{root}{major}/isos/x86_64/";
            var evidence = dir + "CHECKSUM";
            string data;
            try { data = await Web.Text(evidence, ct); }
            catch (HttpRequestException) { continue; }
            var match = Regex.Matches(data, @"(?m)^SHA256 \((" + Regex.Escape(prefix) + @"-(\d+(?:\.\d+)?)-x86_64-minimal\.iso)\) = ([a-f0-9]{64})\r?$")
                .Cast<Match>().FirstOrDefault();
            if (match == null) continue;
            var media = await HeadMedia(dir + match.Groups[1].Value, match.Groups[3].Value, evidence, ct);
            if (media != null) return [Candidate(id, "Linux", name, match.Groups[2].Value, "x86_64", "minimal", media)];
        }
        return [];
    }

    static async Task<List<Release>> GetCentOsStream(CancellationToken ct)
    {
        foreach (var ver in new[] { "10-stream", "9-stream" })
        {
            var dir = $"https://mirror.stream.centos.org/{ver}/BaseOS/x86_64/iso/";
            var evidence = dir + "SHA256SUM";
            string data;
            try { data = await Web.Text(evidence, ct); }
            catch (HttpRequestException) { continue; }
            var match = Regex.Match(data, @"(?m)^SHA256 \((CentOS-Stream-(\d+)-[\d.]+-x86_64-boot\.iso)\) = ([a-f0-9]{64})\r?$");
            if (!match.Success) continue;
            var file = match.Groups[1].Value;
            var publishedSize = Regex.Match(data, @"(?m)^# " + Regex.Escape(file) + @": (\d+) bytes\r?$");
            var media = long.TryParse(publishedSize.Groups[1].Value, out var size)
                ? new Media(dir + file, size, match.Groups[3].Value, evidence)
                : await HeadMedia(dir + file, match.Groups[3].Value, evidence, ct);
            if (media != null) return [Candidate("centos-stream", "Linux", "CentOS Stream", match.Groups[2].Value, "x86_64", "boot", media)];
        }
        return [];
    }

    static async Task<List<Release>> GetGentoo(CancellationToken ct)
    {
        const string root = "https://distfiles.gentoo.org/releases/amd64/autobuilds/";
        const string manifest = root + "latest-install-amd64-minimal.txt";
        var text = await Web.Text(manifest, ct);
        var match = Regex.Match(text, @"(?m)^(\d{8}T\d{6}Z)/(install-amd64-minimal-\1\.iso)\s+(\d+)\r?$");
        if (!match.Success) return [];
        var digestsUrl = $"{root}{match.Groups[1].Value}/{match.Groups[2].Value}.sha256";
        var digests = await Web.Text(digestsUrl, ct);
        var sha = Regex.Match(digests, @"(?m)^([a-f0-9]{64})\s+\*?" + Regex.Escape(match.Groups[2].Value));
        if (!sha.Success) return [];
        var media = await HeadMedia($"{root}{match.Groups[1].Value}/{match.Groups[2].Value}", sha.Groups[1].Value, digestsUrl, ct);
        return media == null ? [] : [Candidate("gentoo", "Linux", "Gentoo", match.Groups[1].Value, "amd64", "minimal", media)];
    }

    static async Task<List<Release>> GetVoid(CancellationToken ct)
    {
        const string dir = "https://repo-default.voidlinux.org/live/current/";
        const string evidence = dir + "sha256sum.txt";
        var data = await Web.Text(evidence, ct);
        var match = Regex.Match(data, @"(?m)^SHA256 \((void-live-x86_64-(\d+)-xfce\.iso)\) = ([a-f0-9]{64})\r?$");
        if (!match.Success) return [];
        var media = await HeadMedia(dir + match.Groups[1].Value, match.Groups[3].Value, evidence, ct);
        return media == null ? [] : [Candidate("void-linux", "Linux", "Void Linux", match.Groups[2].Value, "x86_64", "xfce", media)];
    }

    static async Task<List<Release>> GetKali(CancellationToken ct)
    {
        var evidence = "https://cdimage.kali.org/current/SHA256SUMS";
        using var head = await Web.Client.SendAsync(new(HttpMethod.Head, evidence), ct);
        if (head.Headers.Location is { IsAbsoluteUri: true } location &&
            Regex.Match(location.AbsolutePath, @"/kali-([0-9.]+)/SHA256SUMS$") is { Success: true } release)
            evidence = $"https://kali.download/base-images/kali-{release.Groups[1].Value}/SHA256SUMS";
        var data = await Web.Text(evidence, ct);
        var match = Regex.Match(data, @"(?m)^([a-f0-9]{64}) [* ](kali-linux-([\d.]+)-installer-amd64\.iso)\r?$");
        if (!match.Success) return [];
        var url = new Uri(new Uri(evidence), match.Groups[2].Value).AbsoluteUri;
        var media = await HeadMedia(url, match.Groups[1].Value, evidence, ct);
        return media == null ? [] : [Candidate("kali-linux", "Linux", "Kali Linux", match.Groups[3].Value, "amd64", "installer", media)];
    }

    static async Task<List<Release>> GetFreeBsd(CancellationToken ct)
    {
        const string root = "https://download.freebsd.org/releases/amd64/amd64/ISO-IMAGES/";
        var versions = Regex.Matches(await Web.Text(root, ct), "href=\"(\\d+\\.\\d+)/\"")
            .Select(x => x.Groups[1].Value).Distinct().OrderByDescending(VersionKey).Take(2).ToArray();
        foreach (var ver in versions)
        {
            var dir = $"{root}{ver}/";
            var evidence = $"{dir}CHECKSUM.SHA256-FreeBSD-{ver}-RELEASE-amd64";
            string data;
            try { data = await Web.Text(evidence, ct); }
            catch (HttpRequestException) { continue; }
            var match = Regex.Match(data, @"(?m)^SHA256 \((FreeBSD-([\d.]+)-RELEASE-amd64-disc1\.iso)\) = ([a-f0-9]{64})\r?$");
            if (!match.Success) continue;
            var media = await HeadMedia(dir + match.Groups[1].Value, match.Groups[3].Value, evidence, ct);
            if (media != null) return [Candidate("freebsd", "BSD & Unix", "FreeBSD", match.Groups[2].Value, "amd64", "disc1", media)];
        }
        return [];
    }

    static async Task<List<Release>> GetOpenBsd(CancellationToken ct)
    {
        const string root = "https://ftp.openbsd.org/pub/OpenBSD/";
        var ver = Regex.Matches(await Web.Text(root, ct), "href=\"(\\d+\\.\\d+)/\"")
            .Select(x => x.Groups[1].Value).Distinct().OrderByDescending(VersionKey).FirstOrDefault();
        if (ver == null) return [];
        var dir = $"{root}{ver}/amd64/";
        var evidence = dir + "SHA256";
        var data = await Web.Text(evidence, ct);
        var match = Regex.Match(data, @"(?m)^SHA256 \((install(\d+)\.iso)\) = ([a-f0-9]{64})\r?$");
        if (!match.Success) return [];
        var media = await HeadMedia(dir + match.Groups[1].Value, match.Groups[3].Value, evidence, ct);
        return media == null ? [] : [Candidate("openbsd", "BSD & Unix", "OpenBSD", ver, "amd64", "install", media)];
    }
}
