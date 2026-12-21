using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace HazeRun.Core;

public record WingetPackageInfo(string Id, string Name, string Version, string Publisher, string License, string LicenseUrl, string Sha256);
public record SdkToolsPackage(string Revision, string Url, long Size, string Sha1);

public static class WingetSetup
{
    public static string Executable
    {
        get
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(local)) return local;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Path.IsPathFullyQualified(dir)) continue;
                var candidate = Path.Combine(dir, "winget.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return local;
        }
    }

    public static bool Available => File.Exists(Executable);

    public static WingetPackageInfo ParseShow(string id, string text)
    {
        static string Field(string raw, string key) =>
            Regex.Match(raw, @"(?m)^" + Regex.Escape(key) + @":\s*(.+?)\r?$").Groups[1].Value.Trim();

        var foundLine = Regex.Match(text, @"(?m)^Found\s+(.+?)\s+\[([^\]]+)\]\r?$");
        var name = foundLine.Success ? foundLine.Groups[1].Value.Trim() : id;
        var parsedId = foundLine.Success ? foundLine.Groups[2].Value.Trim() : id;
        if (!parsedId.Equals(id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("WinGet returned an unexpected package identifier.");

        var version = Field(text, "Version");
        if (string.IsNullOrWhiteSpace(version) || !Regex.IsMatch(version, @"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,63}\z"))
            throw new InvalidDataException("WinGet did not report a valid package version.");

        var publisher = Field(text, "Publisher");
        var license = Field(text, "License");
        var licenseUrl = Field(text, "License Url");
        var sha256 = Regex.Match(text, @"(?m)^\s*Installer SHA256:\s*([a-fA-F0-9]{64})\r?$").Groups[1].Value.ToLowerInvariant();
        return new(parsedId, name, version, publisher, license, licenseUrl, sha256);
    }

    public static async Task<WingetPackageInfo> Show(string id, CancellationToken ct)
    {
        if (!Available) throw new IOException("WinGet is not available on this Windows PC.");
        var pkg = Applications.Package(id);
        var raw = await Tools.Run(Executable, ["show", "--source", "winget", "--exact", "--id", pkg, "--disable-interactivity"], ct, 60);
        return ParseShow(pkg, raw);
    }

    public static Task<string> Install(WingetPackageInfo info, CancellationToken ct)
    {
        if (!Available) throw new IOException("WinGet is not available on this Windows PC.");
        var pkg = Applications.Package(info.Id);
        if (!Regex.IsMatch(info.Version, @"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,63}\z"))
            throw new InvalidDataException("Invalid package version.");
        // Keep the installer interactive so the user sees UAC and installer terms directly.
        return Tools.Run(Executable,
            ["install", "--source", "winget", "--exact", "--id", pkg, "--version", info.Version, "--interactive"],
            ct, 900);
    }
}

public static class SdkRepository
{
    public const string ManifestUrl = "https://dl.google.com/android/repository/repository2-3.xml";
    public const string BaseUrl = "https://dl.google.com/android/repository/";

    public static SdkToolsPackage ParseCommandLineTools(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 32_000_000
        });
        var doc = XDocument.Load(reader);
        var pkg = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "remotePackage" && (string?)e.Attribute("path") == "cmdline-tools;latest")
            ?? throw new InvalidDataException("Android command-line tools package not found in repository manifest.");
        var rev = pkg.Elements().FirstOrDefault(e => e.Name.LocalName == "revision");
        var revision = rev == null ? "latest" : string.Join(".", new[] { "major", "minor", "micro" }
            .Select(k => rev.Elements().FirstOrDefault(e => e.Name.LocalName == k)?.Value)
            .Where(v => !string.IsNullOrEmpty(v)));

        var archive = pkg.Descendants().Where(e => e.Name.LocalName == "archive")
            .FirstOrDefault(a => a.Elements().FirstOrDefault(e => e.Name.LocalName == "host-os")?.Value == "windows")
            ?? throw new InvalidDataException("Windows command-line tools archive not found.");
        var complete = archive.Elements().FirstOrDefault(e => e.Name.LocalName == "complete")
            ?? throw new InvalidDataException("Missing archive metadata.");
        var file = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "url")?.Value?.Trim() ?? "";
        if (!Regex.IsMatch(file, @"\Acommandlinetools-win-[0-9]+_latest\.zip\z"))
            throw new InvalidDataException("Unexpected command-line tools archive name.");
        if (!long.TryParse(complete.Elements().FirstOrDefault(e => e.Name.LocalName == "size")?.Value, out var size) || size is <= 0 or > 1_073_741_824)
            throw new InvalidDataException("Unexpected command-line tools archive size.");
        var checksumEl = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "checksum");
        var checksumType = (string?)checksumEl?.Attribute("type") ?? "sha1";
        var sha1 = checksumEl?.Value.Trim().ToLowerInvariant() ?? "";
        if (checksumType != "sha1" || !Regex.IsMatch(sha1, @"\A[a-f0-9]{40}\z"))
            throw new InvalidDataException("Missing or unsupported command-line tools checksum.");

        return new(revision, BaseUrl + file, size, sha1);
    }

    public static async Task<SdkToolsPackage> FetchLatest(CancellationToken ct)
    {
        var xml = await Web.Text(ManifestUrl, ct, 32_000_000);
        return ParseCommandLineTools(xml);
    }

    public static void ExtractSafe(string zipPath, string destination)
    {
        Directory.CreateDirectory(destination);
        var fullRoot = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.Contains('\\') || entry.FullName.StartsWith('/') || entry.FullName.Split('/').Contains(".."))
                throw new InvalidDataException("Unsafe archive entry path.");
            // Strip top-level "cmdline-tools/" wrapper so files land directly inside cmdline-tools/latest/.
            var relative = entry.FullName.StartsWith("cmdline-tools/", StringComparison.Ordinal)
                ? entry.FullName["cmdline-tools/".Length..]
                : entry.FullName;
            if (relative.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive entry escapes destination.");
            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.Length is < 0 or > 536_870_912 || (total += entry.Length) > 2_147_483_648)
                throw new InvalidDataException("Archive exceeds expected extraction size.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
        }
    }

    public static async Task InstallCommandLineTools(string sdk, SdkToolsPackage package, IProgress<(long Done, long Total, string Stage)>? progress, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(sdk)) throw new IOException("Choose a valid Android SDK folder.");
        Web.Secure(package.Url);
        var tmpRoot = Path.Combine(sdk, ".hazerun-tmp");
        Directory.CreateDirectory(tmpRoot);
        var zipPath = Path.Combine(tmpRoot, Path.GetFileName(new Uri(package.Url).AbsolutePath));
        var stageDir = Path.Combine(tmpRoot, "extract-" + Guid.NewGuid().ToString("N"));
        var targetDir = Path.Combine(sdk, "cmdline-tools", "latest");
        try
        {
            if (!Capacity.Fits(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(sdk))!).AvailableFreeSpace, package.Size * 3))
                throw new IOException("Insufficient free space for Android command-line tools.");

            progress?.Report((0, package.Size, "Downloading Android SDK command-line tools"));
            using (var response = await Web.Client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var output = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[131072];
                long received = 0;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    received += read;
                    if (received > package.Size) throw new InvalidDataException("Downloaded archive exceeds published size.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    if (timer.ElapsedMilliseconds >= 250)
                    {
                        progress?.Report((received, package.Size, "Downloading Android SDK command-line tools"));
                        timer.Restart();
                    }
                }
                if (received != package.Size) throw new IOException("Download incomplete. Try again.");
            }

            progress?.Report((package.Size, package.Size, "Verifying checksum"));
            await using (var verify = File.OpenRead(zipPath))
            {
                var hash = Convert.ToHexString(await SHA1.HashDataAsync(verify, ct)).ToLowerInvariant();
                if (hash != package.Sha1) throw new InvalidDataException("Android command-line tools checksum mismatch.");
            }

            progress?.Report((package.Size, package.Size, "Extracting tools"));
            ExtractSafe(zipPath, stageDir);
            if (!File.Exists(Path.Combine(stageDir, "bin", "sdkmanager.bat")) || !File.Exists(Path.Combine(stageDir, "bin", "avdmanager.bat")))
                throw new InvalidDataException("Extracted archive is missing sdkmanager.bat or avdmanager.bat.");

            Directory.CreateDirectory(Path.GetDirectoryName(targetDir)!);
            if (Directory.Exists(targetDir))
            {
                var backup = targetDir + ".bak-" + Guid.NewGuid().ToString("N")[..8];
                Directory.Move(targetDir, backup);
                try { Directory.Move(stageDir, targetDir); }
                catch { Directory.Move(backup, targetDir); throw; }
                try { Directory.Delete(backup, true); } catch { }
            }
            else
            {
                Directory.Move(stageDir, targetDir);
            }
            progress?.Report((package.Size, package.Size, "Android SDK command-line tools ready"));
        }
        finally
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
        }
    }
}
