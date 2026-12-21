using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace HazeRun.Core;

public record Release(string Id, string Family, string Name, string Source, string Url, string? Version = null, string? Arch = null,
    string? Edition = null, string? Aliases = null, string? Date = null, string? End = null, Limits? Minimum = null, Media? Image = null,
    string? Checked = null, bool Retired = false)
{
    public bool Matches(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(q => $"{Name} {Family} {Aliases} {Version} {Arch} {Edition}".Contains(q, StringComparison.OrdinalIgnoreCase));
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Legacy => DateOnly.TryParse(End, out var date) && date < DateOnly.FromDateTime(DateTime.UtcNow);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Route => Family switch
    {
        "macOS" or "iOS" => "Mac",
        "Android" => "SDK",
        _ when Arch is not (null or "x86_64" or "amd64" or "i686" or "i386" or "x86" or "i486" or "i586") => "Details",
        "Windows" when Name.Contains("Windows 11", StringComparison.OrdinalIgnoreCase) => "Hyper-V",
        _ => "QEMU"
    };
}

public sealed class Catalog
{
    public const string Db = "https://gitlab.com/libosinfo/osinfo-db/-/archive/main/osinfo-db-main.tar.gz";
    const string Alpine = "https://dl-cdn.alpinelinux.org/alpine/";
    const string Ubuntu = "https://releases.ubuntu.com/";
    const string Kali = "https://cdimage.kali.org/current/";
    const string Parrot = "https://deb.parrot.sh/parrot/iso/";
    const string Android = "https://source.android.com/docs/setup/reference/build-numbers";
    const string Apple = "https://support.apple.com/en-us/100100";
    static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public List<Release> Items { get; private set; } = [];
    public List<string> Errors { get; } = [];
    public string Summary => string.Join(" · ", Items.GroupBy(r => r.Source).Select(g => $"{g.Key} {g.Count()}"));
    public static List<Release> Merge(IEnumerable<Release> rows)
    {
        var map = new Dictionary<string, Release>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            if (r == null || string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 240 || r.Id.Length > 400 ||
                string.IsNullOrWhiteSpace(r.Source) || r.Family is not ("Windows" or "Linux" or "Android" or "Other" or "macOS" or "iOS"))
                throw new InvalidDataException("Invalid release record.");
            Web.Secure(r.Url);
            if (r.Image != null) Transfers.Validate(r.Image);
            if (!map.TryAdd(r.Id, r) && (map[r.Id].Source != r.Source || map[r.Id].Image != r.Image))
                throw new InvalidDataException("Conflicting release ID.");
        }
        return map.Values.ToList();
    }
    public void Load(string snapshot, string reviewed)
    {
        List<Release> items = File.Exists(snapshot) ? JsonSerializer.Deserialize<List<Release>>(File.ReadAllText(snapshot))
            ?? throw new InvalidDataException("Empty catalog.") : [];
        if (File.Exists(snapshot) && (items.Count == 0 || items.Any(r => r == null))) throw new InvalidDataException("Incomplete catalog.");
        Items = Merge(File.ReadAllLines(reviewed).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l =>
        {
            var a = l.Split('|');
            return new Release("local:" + a[0], a[1], a[2], "Reviewed", a[3], a.ElementAtOrDefault(4), Edition: a.ElementAtOrDefault(5));
        }).Concat(items.Where(r => r.Source != "Reviewed")));
    }

    public static string VersionKey(string? version) => Regex.Replace(version ?? "", @"\d+", m => m.Value.PadLeft(12, '0'));

    public static List<Release> Reconcile(IEnumerable<Release> previous, IEnumerable<Release> current, IEnumerable<string> successful)
    {
        var fresh = Merge(current);
        var ids = fresh.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ok = successful.ToHashSet(StringComparer.Ordinal);
        return Merge(fresh.Concat(previous.Where(r => !ids.Contains(r.Id)).Select(r => ok.Contains(r.Source)
            ? r with { Retired = true, Image = null } : r)));
    }

    public async Task Refresh(string path, CancellationToken ct)
    {
        Errors.Clear();
        var previous = Items;
        var feeds = new Dictionary<string, Func<Task<List<Release>>>>
        {
            ["Alpine"] = () => GetAlpine(ct),
            ["Ubuntu"] = () => GetImages(false, ct),
            ["Ubuntu Flavours"] = () => GetUbuntuFlavours(ct),
            ["Debian"] = () => GetDebian(ct),
            ["Arch Linux"] = () => GetArch(ct),
            ["Linux Mint"] = () => GetMint(ct),
            ["Rocky Linux"] = () => GetRhelClone("Rocky Linux", "https://dl.rockylinux.org/pub/rocky/", "Rocky", ct),
            ["AlmaLinux"] = () => GetRhelClone("AlmaLinux", "https://repo.almalinux.org/almalinux/", "AlmaLinux", ct),
            ["FreeBSD"] = () => GetFreeBsd(ct),
            ["Kali"] = () => GetImages(true, ct),
            ["Parrot"] = () => GetParrot(ct),
            ["osinfo-db"] = () => ImportDb(ct),
            ["AOSP"] = () => History(false, ct),
            ["Apple"] = () => History(true, ct)
        };
        var successful = new System.Collections.Concurrent.ConcurrentBag<string>();
        var changes = await Task.WhenAll(feeds.Select(async pair =>
        {
            try
            {
                var rows = Merge(await pair.Value());
                if (rows.Count == 0) throw new InvalidDataException("No supported records.");
                if (rows.Any(r => r.Source != pair.Key || previous.Any(p => p.Id == r.Id && p.Source != pair.Key)))
                    throw new InvalidDataException("Conflicting feed identity.");
                successful.Add(pair.Key);
                return rows.Select(r => r with { Checked = DateTime.UtcNow.ToString("yyyy-MM-dd") }).ToList();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lock (Errors) Errors.Add(pair.Key + " unavailable · last known records retained (" + ex.GetType().Name + ")");
                return new List<Release>();
            }
        }));
        ct.ThrowIfCancellationRequested();
        var next = Reconcile(previous, changes.SelectMany(r => r), successful);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(next, Options), ct);
        File.Move(temp, path, true);
        Items = next;
    }

    public static List<Release> ReadDb(Stream gzip, CancellationToken ct)
    {
        using var tar = new TarReader(new GZipStream(gzip, CompressionMode.Decompress));
        List<Release> rows = [];
        long total = 0;
        while (tar.GetNextEntry() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Name.Split('/').Contains("..") || entry.Name.StartsWith('/') || entry.Name.Contains('\\') ||
                entry.Length is < 0 or > 16000000 || (total += entry.Length) > 128000000) throw new InvalidDataException("Unsafe archive.");
            if (!entry.Name.StartsWith("osinfo-db-main/data/os/") || !entry.Name.EndsWith(".xml.in") || entry.DataStream == null) continue;
            using var reader = XmlReader.Create(entry.DataStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2000000 });
            var os = XDocument.Load(reader).Root?.Element("os");
            if (os == null || os.Element("name") == null) continue;
            string? Get(string k) => os.Element(k)?.Value;
            var family = Get("family") switch { "linux" => "Linux", "winnt" or "win9x" or "win16" => "Windows", "darwin" => "macOS", _ => "Other" };
            if (Get("distro")?.Contains("android") == true) family = "Android";
            var min = os.Descendants("minimum").FirstOrDefault();
            Limits? l = null;
            if (long.TryParse(min?.Element("ram")?.Value, out var mem) && long.TryParse(min.Element("storage")?.Value, out var size) &&
                int.TryParse(min.Element("n-cpus")?.Value, out var cpu)) l = new((int)(mem >> 20), cpu, (int)Math.Ceiling(size / 1073741824d));
            var aliases = string.Join(" ", os.Elements("short-id").Select(x => x.Value).Append(Get("codename")).Append(Get("distro")));
            var editions = string.Join(", ", os.Elements("variant").Select(x => x.Element("name")?.Value));
            foreach (var arch in os.Elements("media").Concat(os.Elements("image")).Select(x => x.Attribute("arch")?.Value).Distinct().DefaultIfEmpty())
                rows.Add(new($"db:{os.Attribute("id")?.Value}:{arch}", family, Get("name")!, "osinfo-db",
                    "https://gitlab.com/libosinfo/osinfo-db/-/blob/main/" + entry.Name.Split('/', 2)[1], Get("version"), arch, editions,
                    aliases, Get("release-date"), Get("eol-date"), l));
        }
        return rows;
    }
    static async Task<List<Release>> ImportDb(CancellationToken ct)
    {
        using var response = await Web.Client.GetAsync(Db, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(12000000).WaitAsync(ct);
        return ReadDb(await response.Content.ReadAsStreamAsync(ct), ct);
    }
    static async Task<List<Release>> GetAlpine(CancellationToken ct)
    {
        var manifest = Alpine + "latest-stable/releases/x86_64/latest-releases.yaml";
        var data = await Web.Text(manifest, ct);
        List<Release> rows = [];
        foreach (var section in data.Split("\n-\n"))
        {
            string Field(string name) => Regex.Match(section, @"(?m)^  " + name + @": ([^\r\n]+)").Groups[1].Value;
            if (Field("flavor") is not ("alpine-virt" or "alpine-standard")) continue;
            string file = Field("file");
            if (!Regex.IsMatch(file, @"^alpine-(virt|standard)-[\d.]+-x86_64.iso$")) continue;
            var url = Alpine + Field("branch") + "/releases/x86_64/" + file;
            rows.Add(new(file, "Linux", "Alpine Linux", "Alpine", "https://alpinelinux.org/downloads/", Field("version"), "x86_64", Field("flavor"), Date: Field("date"),
                Image: new(url, long.Parse(Field("size")), Field("sha256"), manifest)));
        }
        return rows;
    }
    static async Task<List<Release>> GetImages(bool kali, CancellationToken ct)
    {
        var dirs = kali ? [Kali] : Regex.Matches(await Web.Text(Ubuntu, ct), "href=\"([0-9]{2}\\.[0-9]{2})/\"")
            .Select(x => Ubuntu + x.Groups[1].Value + "/").Distinct().OrderDescending().Take(5).ToArray();
        var results = await Task.WhenAll(dirs.Select(async dir =>
        {
            var evidence = dir + "SHA256SUMS";
            if (kali)
            {
                using var head = await Web.Client.SendAsync(new(HttpMethod.Head, evidence), ct);
                if (head.Headers.Location is { } location)
                {
                    if (!Regex.IsMatch(location.ToString(), @"^https://kali\.download/base-images/kali-[0-9.]+/SHA256SUMS$"))
                        throw new InvalidDataException("Unrecognized Kali mirror.");
                    evidence = location.AbsoluteUri;
                }
            }
            var data = await Web.Text(evidence, ct);
            var matches = Regex.Matches(data, @"(?m)^([a-f0-9]{64}) [* ]((?:ubuntu|kali-linux)-([\d.]+)-(desktop|live-server|installer|live)-(amd64|arm64)\.iso)\r?$");
            return await Task.WhenAll(matches.Select(async m =>
            {
                var g = m.Groups;
                string url = new Uri(new Uri(evidence), g[2].Value).AbsoluteUri;
                using var response = await Web.Client.SendAsync(new(HttpMethod.Head, url), HttpCompletionOption.ResponseHeadersRead, ct);
                var length = response.Content.Headers.ContentLength;
                var media = response.IsSuccessStatusCode && length > 0 ? new Media(url, length.Value, g[1].Value, evidence) : null;
                return new Release(g[2].Value, "Linux", kali ? "Kali Linux" : "Ubuntu", kali ? "Kali" : "Ubuntu", kali ? "https://www.kali.org/get-kali/" : dir,
                    g[3].Value, g[5].Value, g[4].Value, Image: media);
            }));
        }));
        return results.SelectMany(r => r).ToList();
    }
    static async Task<Media?> HeadMedia(string url, string sha256, string evidence, CancellationToken ct)
    {
        try
        {
            using var response = await Web.Client.SendAsync(new(HttpMethod.Head, Web.Secure(url)), HttpCompletionOption.ResponseHeadersRead, ct);
            var length = response.Content.Headers.ContentLength;
            return response.IsSuccessStatusCode && length is > 0 ? new Media(url, length.Value, sha256.ToLowerInvariant(), evidence) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
    static async Task<List<Release>> GetUbuntuFlavours(CancellationToken ct)
    {
        var flavours = new (string Slug, string Name)[]
        {
            ("kubuntu", "Kubuntu"), ("lubuntu", "Lubuntu"), ("xubuntu", "Xubuntu"),
            ("ubuntu-mate", "Ubuntu MATE"), ("ubuntu-budgie", "Ubuntu Budgie"),
            ("ubuntustudio", "Ubuntu Studio"), ("ubuntukylin", "Ubuntu Kylin"),
            ("ubuntucinnamon", "Ubuntu Cinnamon"), ("ubuntu-unity", "Ubuntu Unity"),
            ("edubuntu", "Edubuntu")
        };
        var all = await Task.WhenAll(flavours.Select(async f =>
        {
            var root = $"https://cdimage.ubuntu.com/{f.Slug}/releases/";
            var dirs = Regex.Matches(await Web.Text(root, ct), "href=\"([0-9]{2}\\.[0-9]{2})/\"")
                .Select(x => x.Groups[1].Value).Distinct().OrderDescending().Take(2).ToArray();
            var rows = new List<Release>();
            foreach (var ver in dirs)
            {
                var evidence = $"{root}{ver}/release/SHA256SUMS";
                string data;
                try { data = await Web.Text(evidence, ct); }
                catch (HttpRequestException) { continue; }
                var matches = Regex.Matches(data, @"(?m)^([a-f0-9]{64}) [* ](" + Regex.Escape(f.Slug) + @"-([\d.]+)-(desktop)-(amd64)\.iso)\r?$");
                var latest = matches.Cast<Match>().OrderByDescending(m => VersionKey(m.Groups[3].Value)).FirstOrDefault();
                if (latest == null) continue;
                var url = $"{root}{ver}/release/{latest.Groups[2].Value}";
                var media = await HeadMedia(url, latest.Groups[1].Value, evidence, ct);
                if (media != null)
                    rows.Add(new(latest.Groups[2].Value, "Linux", f.Name, "Ubuntu Flavours", root + ver + "/release/",
                        latest.Groups[3].Value, "amd64", latest.Groups[4].Value, Image: media));
            }
            return rows;
        }));
        return all.SelectMany(r => r).ToList();
    }
    static async Task<List<Release>> GetDebian(CancellationToken ct)
    {
        const string dir = "https://laotzu.ftp.acc.umu.se/debian-cd/current/amd64/iso-cd/";
        const string evidence = dir + "SHA256SUMS";
        var data = await Web.Text(evidence, ct);
        var rows = new List<Release>();
        foreach (Match m in Regex.Matches(data, @"(?m)^([a-f0-9]{64}) [* ](debian-([\d.]+)-amd64-(netinst)\.iso)\r?$"))
        {
            var media = await HeadMedia(dir + m.Groups[2].Value, m.Groups[1].Value, evidence, ct);
            if (media != null)
                rows.Add(new(m.Groups[2].Value, "Linux", "Debian", "Debian", "https://www.debian.org/distrib/",
                    m.Groups[3].Value, "amd64", "netinst", Image: media));
        }
        return rows;
    }
    static async Task<List<Release>> GetArch(CancellationToken ct)
    {
        const string dir = "https://geo.mirror.pkgbuild.com/iso/latest/";
        const string evidence = dir + "sha256sums.txt";
        var data = await Web.Text(evidence, ct);
        var rows = new List<Release>();
        foreach (Match m in Regex.Matches(data, @"(?m)^([a-f0-9]{64}) [* ](archlinux-([\d.]+)-(x86_64)\.iso)\r?$"))
        {
            var media = await HeadMedia(dir + m.Groups[2].Value, m.Groups[1].Value, evidence, ct);
            if (media != null)
                rows.Add(new(m.Groups[2].Value, "Linux", "Arch Linux", "Arch Linux", "https://archlinux.org/download/",
                    m.Groups[3].Value, "x86_64", "live", Image: media));
        }
        return rows;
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
        foreach (Match m in Regex.Matches(data, @"(?m)^([a-f0-9]{64}) [* ](linuxmint-([\d.]+)-(cinnamon|mate|xfce)-64bit\.iso)\r?$"))
        {
            var media = await HeadMedia(dir + m.Groups[2].Value, m.Groups[1].Value, evidence, ct);
            if (media != null)
                rows.Add(new(m.Groups[2].Value, "Linux", "Linux Mint", "Linux Mint", "https://linuxmint.com/download.php",
                    m.Groups[3].Value, "amd64", m.Groups[4].Value, Image: media));
        }
        return rows;
    }
    static async Task<List<Release>> GetRhelClone(string source, string root, string prefix, CancellationToken ct)
    {
        var rows = new List<Release>();
        foreach (var major in new[] { "9", "10" })
        {
            var dir = $"{root}{major}/isos/x86_64/";
            var evidence = dir + "CHECKSUM";
            string data;
            try { data = await Web.Text(evidence, ct); }
            catch (HttpRequestException) { continue; }
            foreach (Match m in Regex.Matches(data, @"(?m)^SHA256 \((" + Regex.Escape(prefix) + @"-(\d+(?:\.\d+)?)-x86_64-(boot|minimal)\.iso)\) = ([a-f0-9]{64})\r?$"))
            {
                var media = await HeadMedia(dir + m.Groups[1].Value, m.Groups[4].Value, evidence, ct);
                if (media != null)
                    rows.Add(new(m.Groups[1].Value, "Linux", source, source, root,
                        m.Groups[2].Value, "x86_64", m.Groups[3].Value, Image: media));
            }
        }
        return rows;
    }
    static async Task<List<Release>> GetFreeBsd(CancellationToken ct)
    {
        const string root = "https://download.freebsd.org/releases/amd64/amd64/ISO-IMAGES/";
        var versions = Regex.Matches(await Web.Text(root, ct), "href=\"(\\d+\\.\\d+)/\"")
            .Select(x => x.Groups[1].Value).Distinct().OrderByDescending(VersionKey).Take(2).ToArray();
        var rows = new List<Release>();
        foreach (var ver in versions)
        {
            var dir = $"{root}{ver}/";
            var evidence = $"{dir}CHECKSUM.SHA256-FreeBSD-{ver}-RELEASE-amd64";
            string data;
            try { data = await Web.Text(evidence, ct); }
            catch (HttpRequestException) { continue; }
            foreach (Match m in Regex.Matches(data, @"(?m)^SHA256 \((FreeBSD-([\d.]+)-RELEASE-amd64-(disc1|bootonly)\.iso)\) = ([a-f0-9]{64})\r?$"))
            {
                var media = await HeadMedia(dir + m.Groups[1].Value, m.Groups[4].Value, evidence, ct);
                if (media != null)
                    rows.Add(new(m.Groups[1].Value, "Other", "FreeBSD", "FreeBSD", "https://www.freebsd.org/where/",
                        m.Groups[2].Value, "amd64", m.Groups[3].Value, Image: media));
            }
        }
        return rows;
    }
    static async Task<List<Release>> GetParrot(CancellationToken ct)
    {
        var data = await Web.Text(Parrot, ct);
        var versions = Regex.Matches(data, "href=\"(\\d+\\.\\d+(?:\\.\\d+)?)/\"").Select(x => x.Groups[1].Value)
            .Distinct().OrderByDescending(VersionKey).ToArray();
        var rows = new List<Release>();
        foreach (var v in versions.Take(1))
        {
            var dir = Parrot + v + "/";
            var evidence = dir + "signed-hashes.txt";
            try
            {
                var sums = await Web.Text(evidence, ct);
                var header = Regex.Match(sums, @"(?m)^sha256\r?$");
                if (header.Success)
                {
                    var section = sums[(header.Index + header.Length)..];
                    var next = Regex.Match(section, @"(?m)^sha\d+\r?$");
                    if (next.Success) section = section[..next.Index];
                    foreach (Match m in Regex.Matches(section, @"(?m)^([a-f0-9]{64}) [* ](Parrot-(home|security)-([\d.]+)_amd64\.iso)\r?$"))
                    {
                        var media = await HeadMedia(dir + m.Groups[2].Value, m.Groups[1].Value, evidence, ct);
                        if (media != null)
                            rows.Add(new(m.Groups[2].Value, "Linux", "Parrot OS", "Parrot", dir,
                                m.Groups[4].Value, "amd64", m.Groups[3].Value, Image: media));
                    }
                }
            }
            catch (HttpRequestException) { }
        }
        foreach (var v in versions)
            if (!rows.Any(r => r.Version == v))
                rows.Add(new("parrot:" + v, "Linux", "Parrot OS", "Parrot", Parrot + v + "/", v));
        return rows;
    }
    static async Task<List<Release>> History(bool apple, CancellationToken ct)
    {
        var data = await Web.Text(apple ? Apple : Android, ct);
        List<Release> rows = [];
        foreach (Match row in Regex.Matches(data, "<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline))
        {
            var cells = Regex.Matches(row.Value, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline).Select(x => WebUtility.HtmlDecode(Regex.Replace(x.Groups[1].Value, "<[^>]*>", "")).Trim()).ToArray();
            if (cells.Length < 3) continue;
            if (!apple && cells[2].StartsWith("API level "))
                rows.Add(new("android:" + cells[2] + ":" + cells[1], "Android", "Android " + cells[1], "AOSP", Android, cells[1], Edition: cells[2], Aliases: cells[0]));
            if (apple && Regex.Match(cells[0], @"^(iOS|macOS) ([\w ]*?[\d.]+(?: \([a-z]\))?)\b") is { Success: true } m)
                rows.Add(new("apple:" + m.Value, m.Groups[1].Value, m.Value, "Apple", Apple, m.Groups[2].Value, Date: cells[^1]));
        }
        return rows;
    }
}
