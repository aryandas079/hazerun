using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

public static class Shell
{
    public static string PS => Tools.SystemExe(@"WindowsPowerShell\v1.0\powershell.exe");
    public static string Script(string name) => Path.Combine(AppContext.BaseDirectory, "Scripts", name + ".ps1");
    public static Task<string> ScriptRun(string name, string[] args, CancellationToken ct, int seconds = 60) =>
        Tools.Run(PS, ["-NoProfile", "-NonInteractive", "-File", Script(name), .. args], ct, seconds);
    public static void Browser(string url) => Process.Start(new ProcessStartInfo(Web.Secure(url).AbsoluteUri) { UseShellExecute = true });
}

public sealed class Applications(Android android, Machines machines, Library db) : IInventory, ILaunch, IDiscover, IInstall
{
    static string Winget => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
    static string Wsl => Tools.SystemExe("wsl.exe");
    public static string Package(string value) => Regex.IsMatch(value, @"\A[A-Za-z0-9][\w.-]{0,200}\z") ? value : throw new InvalidDataException("Invalid package ID.");
    static Task<string> Linux(string distro, string[] args, CancellationToken ct, int seconds = 45) =>
        Tools.Run(Wsl, ["--distribution", Package(distro), "--exec", .. args], ct, seconds);
    public static async Task<string[]> Distros(CancellationToken ct)
    {
        var text = (await Tools.Run(Wsl, ["--list", "--verbose"], ct)).Replace("\0", "");
        return Regex.Matches(text, @"(?m)^[* ]*\s*([\w.-]+)\s+.+\s+2\s*$").Select(m => m.Groups[1].Value).ToArray();
    }
    public async Task<List<AppEntry>> Inventory(string target, CancellationToken ct)
    {
        if (target == "Windows")
        {
            var json = await Tools.Run(Shell.PS, ["-NoProfile","-NonInteractive","-Command",
                "[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress -InputObject @(Get-StartApps | Select-Object Name,AppID)"], ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray().Select(x => new AppEntry("Start", x.GetProperty("AppID").GetString()!,
                x.GetProperty("Name").GetString()!, target)).ToList();
        }
        if (target.StartsWith("WSL:"))
        {
            string distro = target[4..];
            await Linux(distro, ["test", "-d", "/mnt/wslg"], ct);
            var list = await Linux(distro, ["find", "/usr/share/applications", "-maxdepth", "1", "-name", "*.desktop", "-printf", "%f\n"], ct);
            var apps = list.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(s => Regex.IsMatch(s, @"^[\w.-]+\.desktop$")).Select(s => new AppEntry("WSLg", s, s[..^8], target)).ToList();
            try
            {
                var flat = await Linux(distro, ["flatpak", "list", "--app", "--columns=application,name"], ct);
                apps.AddRange(flat.Split('\n').Select(l => l.Trim().Split('\t')).Where(a => a.Length == 2 && Regex.IsMatch(a[0], @"^[\w.-]+$"))
                    .Select(a => new AppEntry("Flatpak", a[0], a[1], target)));
            }
            catch (IOException) { /* Flatpak is optional. */ }
            return apps;
        }
        if (target.StartsWith("VM:")) return await Guest(target[3..], "list", "", ct);
        if (target.StartsWith("AVD:")) return await android.Inventory(Android.Name(target[4..]), ct);
        throw new InvalidOperationException("Select a Windows, Linux, Android or paired guest target.");
    }
    async Task<List<AppEntry>> Guest(string id, string action, string package, CancellationToken ct)
    {
        var pair = db.Get<Pairing>("pair", id) ?? throw new IOException("Pair a guest helper first, or open the machine to use apps manually.");
        var machine = machines.Get(id);
        if (!machine.Active) await machines.Start(id, ct);
        else if (machine.State == "Paused") await machines.Command(id, "cont", ct);
        for (int i = 0; i < 60; i++)
        {
            try
            {
                await pair.Request("ready", "", ct);
                var list = await pair.Request(action, package, ct);
                if (action == "open") await machines.Command(id, "show", ct);
                return list.Select(k => new AppEntry("Guest", k.Key, k.Value, "VM:" + id)).ToList();
            }
            catch (Exception e) when ((e is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
            { await Task.Delay(2000, ct); }
        }
        throw new IOException("Sign in to the guest and start the paired helper, or open the machine manually.");
    }
    public async Task Open(AppEntry app, CancellationToken ct)
    {
        switch (app.Source)
        {
            case "Start" when app.Target == "Windows":
                if (!(await Inventory("Windows", ct)).Any(x => x.Id == app.Id)) throw new IOException("App missing from Start. Refresh installed apps.");
                Process.Start(Tools.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), [@"shell:AppsFolder\" + app.Id]));
                break;
            case "Android": await android.Open(app, ct); break;
            case "Guest" when app.Target.StartsWith("VM:"): await Guest(app.Target[3..], "open", app.Id, ct); break;
            case "WSLg" or "Flatpak" when app.Target.StartsWith("WSL:"):
                if (!(await Inventory(app.Target, ct)).Any(x => x.Key == app.Key)) throw new IOException("App no longer installed on the selected distribution.");
                string[] command = app.Source == "Flatpak" ? ["flatpak", "run", Package(app.Id)] : ["gtk-launch", Package(app.Id)];
                var start = Tools.Start(Wsl, ["--distribution", Package(app.Target[4..]), "--exec", .. command]);
                using (var launched = Process.Start(start)!)
                {
                    await Task.Delay(750, ct);
                    if (launched.HasExited && launched.ExitCode != 0) throw new IOException("Launch failed. Check WSLg and gtk-launch or Flatpak on this distribution.");
                }
                break;
            default: throw new InvalidOperationException("Choose an installed app on a compatible target.");
        }
    }
    public async Task<List<AppEntry>> Search(string source, string query, CancellationToken ct)
    {
        if (query.Trim().Length < 2) throw new InvalidOperationException("Enter at least two characters.");
        var term = Uri.EscapeDataString(query);
        if (source == "WinGet")
        {
            var result = await Tools.Run(Winget, ["search", "--query", query, "--source", "winget", "--disable-interactivity", "--count", "40"], ct);
            var lines = result.Split('\n');
            int row = Array.FindIndex(lines, l => l.Trim().StartsWith("-----"));
            if (row < 1) throw new IOException("Open WinGet and review the winget source agreements, then retry.");
            var header = lines[row - 1];
            int id = header.IndexOf("Id", StringComparison.OrdinalIgnoreCase);
            if (id < 1) throw new IOException("Unrecognized WinGet table format. Use winget search manually.");
            return lines.Skip(row + 1).Where(l => l.Length > id).Select(l => new AppEntry("WinGet", l[id..].Split(' ', StringSplitOptions.RemoveEmptyEntries).First(), l[..id].Trim(), "Windows"))
                .Where(x => Regex.IsMatch(x.Id, @"^[\w.-]+\.[\w.-]+$")).ToList();
        }
        if (source == "Flathub")
        {
            string data = await Web.Text("https://flathub.org/api/v2/appstream", ct);
            return JsonSerializer.Deserialize<string[]>(data)!.Where(x => x.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(60)
                .Select(id => new AppEntry(source, Package(id), id.Split('.').Last(), "WSL", Link: "https://flathub.org/apps/" + id)).ToList();
        }
        if (source == "F-Droid")
        {
            using var archive = await Web.Client.GetAsync("https://f-droid.org/repo/entry.jar", HttpCompletionOption.ResponseHeadersRead, ct);
            archive.EnsureSuccessStatusCode();
            await archive.Content.LoadIntoBufferAsync(1048576).WaitAsync(ct);
            var signed = await archive.Content.ReadAsByteArrayAsync(ct);
            var script = Path.Combine(AppContext.BaseDirectory, "Scripts", "VerifyIndex.java");
            var verified = await Tools.Run(Android.Java, ["--source", "17", script], ct, input: Convert.ToBase64String(signed));
            using var manifest = JsonDocument.Parse(Convert.FromBase64String(verified.Trim()));
            var expected = manifest.RootElement.GetProperty("index");
            var timestamp = manifest.RootElement.GetProperty("timestamp").GetInt64();
            if (expected.GetProperty("name").GetString() != "/index-v2.json" ||
                timestamp < db.Get<long>("settings", "fdroid-timestamp") ||
                timestamp > DateTimeOffset.UtcNow.AddHours(24).ToUnixTimeMilliseconds())
                throw new InvalidDataException("Unexpected F-Droid manifest. Check the system clock and refresh.");
            long length = expected.GetProperty("size").GetInt64();
            if (length is <= 0 or > 150000000) throw new InvalidDataException("Unexpected F-Droid index size.");
            using var response = await Web.Client.GetAsync("https://f-droid.org/repo/index-v2.json", HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(length).WaitAsync(ct);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length != length || !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
                .Equals(expected.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("F-Droid index changed or failed verification. Refresh and retry.");
            using var index = JsonDocument.Parse(bytes);
            db.Save("settings", "fdroid-timestamp", timestamp);
            List<AppEntry> found = [];
            foreach (var pkg in index.RootElement.GetProperty("packages").EnumerateObject())
            {
                var meta = pkg.Value.GetProperty("metadata");
                var label = meta.TryGetProperty("name", out var names) && names.TryGetProperty("en-US", out var en) ? en.GetString()! : pkg.Name;
                if ((label + " " + pkg.Name).Contains(query, StringComparison.OrdinalIgnoreCase))
                    found.Add(new(source, Package(pkg.Name), label, "Android", Link: "https://f-droid.org/packages/" + pkg.Name + "/"));
                if (found.Count >= 60) break;
            }
            return found;
        }
        var region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
        string entity = source == "macOS" ? "macSoftware" : "software";
        using var doc = JsonDocument.Parse(await Web.Text($"https://itunes.apple.com/search?term={term}&country={region}&entity={entity}&limit=30", ct));
        return doc.RootElement.GetProperty("results").EnumerateArray()
            .Where(x => x.TryGetProperty("trackViewUrl", out var link) && Uri.TryCreate(link.GetString(), UriKind.Absolute, out var u) && u.Host == "apps.apple.com")
            .Select(x => new AppEntry(source, x.GetProperty("bundleId").GetString()!, x.GetProperty("trackName").GetString()!, source,
                x.GetProperty("artistName").GetString()!, x.GetProperty("trackViewUrl").GetString())).ToList();
    }
    public Task<string> Describe(AppEntry app, CancellationToken ct) => app.Source switch
    {
        "WinGet" => Tools.Run(Winget, ["show", "--id", Package(app.Id), "--exact", "--source", "winget", "--disable-interactivity"], ct),
        "Flathub" => Linux(app.Target[4..], ["flatpak", "remote-info", "--user", "flathub", Package(app.Id)], ct),
        _ => Task.FromResult(app.Publisher)
    };
    public async Task Install(AppEntry app, CancellationToken ct)
    {
        switch (app.Source)
        {
            case "WinGet" when app.Target == "Windows":
                await Tools.Run(Winget, ["install", "--id", Package(app.Id), "--exact", "--source", "winget", "--disable-interactivity"], ct, 1200);
                break;
            case "Flathub" when app.Target.StartsWith("WSL:"):
                await Linux(app.Target[4..], ["flatpak", "install", "--user", "--noninteractive", "flathub", Package(app.Id)], ct, 1200);
                break;
            case "Local APK": await android.InstallApk(app, ct); break;
            default: throw new InvalidOperationException("Open the official listing on a compatible device.");
        }
    }
}
