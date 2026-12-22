using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

public record AppEntry(string Source, string Id, string Name, string Target, string Publisher = "", string? Link = null, string? Image = null, string? Digest = null, string? Version = null)
{
    public string Key => $"{Source}:{Target}:{Id}";
    public bool IsVirtualApp => Source is "Guest" or "Android" or "WSLg" or "Flatpak";
}
public interface IInventory { Task<List<AppEntry>> Inventory(string target, CancellationToken ct); }
public interface ILaunch { Task Open(AppEntry app, CancellationToken ct); }
public interface IDiscover { Task<List<AppEntry>> Search(string source, string query, CancellationToken ct); }
public interface IInstall { Task Install(AppEntry app, CancellationToken ct); }

public sealed record PendingAndroid(string ReleaseId, string Package, string Device, string Sdk);

public sealed class Android(string sdk, bool isolated = false, Library? library = null) : IInventory, ILaunch
{
    public string Emulator => Path.Combine(sdk, "emulator", "emulator.exe");
    public string Adb => Path.Combine(sdk, "platform-tools", "adb.exe");
    public bool HasCommandLineTools =>
        new[] { "avdmanager.bat", "sdkmanager.bat" }.All(x => File.Exists(Path.Combine(sdk, "cmdline-tools", "latest", "bin", x)));
    public bool HasBuildTools
    {
        get
        {
            var bt = Path.Combine(sdk, "build-tools");
            return Directory.Exists(bt) && Directory.EnumerateFiles(bt, "aapt.exe", SearchOption.AllDirectories).Any();
        }
    }
    public bool HasTools => File.Exists(Adb) && File.Exists(Emulator) && HasCommandLineTools;
    public static bool HasJava
    {
        get
        {
            try { return File.Exists(Java); }
            catch (IOException) { return false; }
        }
    }
    public static string Java
    {
        get
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string jbr = Path.Combine(pf, "Android", "Android Studio", "jbr", "bin", "java.exe");
            if (File.Exists(jbr)) return jbr;
            var home = Environment.GetEnvironmentVariable("JAVA_HOME");
            if (!string.IsNullOrEmpty(home) && Path.IsPathFullyQualified(home))
            {
                var fromEnv = Path.Combine(home, "bin", "java.exe");
                if (File.Exists(fromEnv)) return fromEnv;
            }
            foreach (var vendor in new[] { "Microsoft", "Eclipse Adoptium", "Java" })
            {
                var root = Path.Combine(pf, vendor);
                if (!Directory.Exists(root)) continue;
                var found = Directory.EnumerateDirectories(root, "jdk*")
                    .OrderDescending()
                    .Select(d => Path.Combine(d, "bin", "java.exe"))
                    .FirstOrDefault(File.Exists);
                if (found != null) return found;
            }
            throw new IOException("Java 17+ is required for Android SDK tools.");
        }
    }
    public static string Name(string value) => Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]{1,100}\z") && !value.StartsWith('.') && !value.StartsWith('-')
        ? value : throw new InvalidDataException("Invalid emulator or package name.");
    public async Task<string[]> Devices(CancellationToken ct) =>
        (await Tools.Run(Emulator, ["-list-avds"], ct)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Where(x => Regex.IsMatch(x, @"^[\w.-]+$")).ToArray();
    public IEnumerable<string> Images()
    {
        var root = Path.Combine(sdk, "system-images");
        if (!Directory.Exists(root)) yield break;
        foreach (var img in Directory.EnumerateFiles(root, "system.img", SearchOption.AllDirectories))
            yield return "system-images;" + Path.GetRelativePath(root, Path.GetDirectoryName(img)!).Replace(Path.DirectorySeparatorChar, ';');
    }
    public async Task<string> Manager(bool avd, string[] args, CancellationToken ct, string? stdin = null)
    {
        var folder = Path.Combine(sdk, "cmdline-tools");
        if (!Directory.Exists(folder)) throw new IOException("Android SDK command-line tools are missing.");
        var script = Path.Combine(folder, "latest", "bin", avd ? "avdmanager.bat" : "sdkmanager.bat");
        if (!File.Exists(script) || !Regex.IsMatch(script, @"\A[\w .:()\\-]+\z") || args.Any(a => !Regex.IsMatch(a, @"\A[\w.;=-]+\z")))
            throw new IOException("Check SDK location, tool version and system image identifier.");
        var env = new Dictionary<string, string> { { "ANDROID_HOME", sdk }, { "ANDROID_SDK_ROOT", sdk } };
        if (HasJava)
        {
            var javaBin = Path.GetDirectoryName(Java);
            if (javaBin != null) env["JAVA_HOME"] = Path.GetDirectoryName(javaBin)!;
        }
        // cmd splits unquoted batch arguments at ';' and '='. Expand quoted values
        // after CreateProcess argument escaping, including for the new SDK CLI shim.
        var values = avd ? args : new[] { "--sdk_root=" + sdk }.Concat(args).ToArray();
        var references = new List<string>();
        for (int i = 0; i < values.Length; i++)
        {
            var key = "HAZERUN_SDK_ARG_" + i;
            env[key] = "\"" + values[i] + "\"";
            references.Add("%" + key + "%");
        }
        return await Tools.Run(Tools.SystemExe("cmd.exe"), ["/d", "/v:off", "/c", Path.GetFileName(script), .. references], ct, 3600, stdin ?? (avd ? "no" : null), Path.GetDirectoryName(script), env);
    }
    public async Task InstallPackages(string[] packages, bool licensesApproved, CancellationToken ct)
    {
        if (!HasCommandLineTools) throw new IOException("Set up Android SDK command-line tools first.");
        if (!licensesApproved) throw new InvalidOperationException("Review and approve the Android SDK licenses first.");
        var clean = packages.Where(p => Regex.IsMatch(p, @"\A[\w.;-]+\z")).Distinct().ToArray();
        if (clean.Length == 0) return;
        // Send explicit user-approved license acknowledgements only after confirmation in HazeRun.
        var approvals = string.Join("\n", Enumerable.Repeat("y", clean.Length));
        await Manager(false, clean, ct, approvals);
        foreach (var package in clean.Where(p => p.StartsWith("system-images;")))
            if (!Images().Contains(package))
                throw new IOException($"SDK Manager finished without installing {package}. Verify the SDK folder in Settings, available disk space and licence approval.");
    }
    public async Task<string?> LatestBuildTools(CancellationToken ct)
    {
        var listing = await Manager(false, ["--list"], ct);
        return Regex.Matches(listing, @"(?m)^\s*(build-tools[;/]\d+(?:\.\d+)*)(?:\s+\||\s+[\d.]+\s)")
            .Select(m => m.Groups[1].Value.Replace('/', ';'))
            .Distinct()
            .OrderByDescending(p => Version.TryParse(p.Split(';')[1], out var v) ? v : new Version(0, 0))
            .FirstOrDefault();
    }
    public async Task<string[]> Available(CancellationToken ct)
    {
        var listing = await Manager(false, ["--list"], ct);
        return Regex.Matches(listing, @"(?m)^\s*(system-images[;/]android-[\w.-]+[;/][\w.-]+[;/][\w.-]+)(?:\s+\||\s+[\d.]+\s)")
            .Select(m => m.Groups[1].Value.Replace('/', ';')).Distinct().OrderDescending().ToArray();
    }
    public static IEnumerable<string> Matching(string? edition, IEnumerable<string> packages, string abi)
    {
        var api = Regex.Match(edition ?? "", @"\AAPI level (\d+(?:\.\d+)?(?:-ext\d+)?)(?:,|\z)");
        if (!api.Success) return [];
        var version = api.Groups[1].Value;
        return packages.Select(p => p.Replace('/', ';')).Where(package => package.Split(';') is ["system-images", var target,
            "default" or "google_apis" or "google_apis_playstore", var arch] &&
            (target == "android-" + version || !version.Contains('.') && target == "android-" + version + ".0") &&
            (arch == abi && arch is "x86_64" or "arm64-v8a" || abi == "x86_64" && arch == "x86" && int.TryParse(version, out var level) && level < 21))
            .Distinct().OrderBy(p => p.Split(';')[2] switch { "google_apis_playstore" => 0, "google_apis" => 1, _ => 2 });
    }

    public static (int Width, int Height, int Density, string Label)[] Resolutions { get; } =
    [
        (720, 1280, 320, "720 × 1280 (HD)"),
        (1080, 1920, 420, "1080 × 1920 (Full HD)"),
        (1080, 2400, 420, "1080 × 2400 (FHD+)"),
        (1440, 3040, 560, "1440 × 3040 (2K QHD+)"),
        (1920, 1080, 240, "1920 × 1080 (Tablet Full HD)"),
        (2560, 1600, 320, "2560 × 1600 (Tablet 2K)")
    ];
    public static void SetResolution(string target, int width, int height, int density)
    {
        Name(target);
        var avdDir = Path.Combine(AvdHome, target + ".avd");
        var cfgPath = Path.Combine(avdDir, "config.ini");
        if (!File.Exists(cfgPath)) throw new IOException("AVD configuration file not found.");
        var lines = File.ReadAllLines(cfgPath).ToList();
        static void Set(List<string> list, string key, string value)
        {
            var idx = list.FindIndex(l => l.TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)
                || l.TrimStart().StartsWith(key + " ", StringComparison.OrdinalIgnoreCase));
            var entry = $"{key}={value}";
            if (idx >= 0) list[idx] = entry;
            else list.Add(entry);
        }
        Set(lines, "hw.lcd.width", width.ToString());
        Set(lines, "hw.lcd.height", height.ToString());
        Set(lines, "hw.lcd.density", density.ToString());
        Set(lines, "skin.dynamic", "yes");
        Set(lines, "skin.name", $"{width}x{height}");
        Set(lines, "showDeviceFrame", "no");
        Set(lines, "hw.gpu.enabled", "yes");
        Set(lines, "hw.gpu.mode", "auto");
        Set(lines, "vm.heapSize", width * height > 2_500_000 ? "384M" : "256M");
        Set(lines, "hw.keyboard", "yes");
        File.WriteAllLines(cfgPath, lines);
        // Reset saved window geometry/scale so the new resolution fits cleanly on screen.
        var userIni = Path.Combine(avdDir, "emulator-user.ini");
        try
        {
            if (File.Exists(userIni))
            {
                var uLines = File.ReadAllLines(userIni).ToList();
                Set(uLines, "window.x", "60");
                Set(uLines, "window.y", "60");
                Set(uLines, "window.scale", "-1.000000");
                File.WriteAllLines(userIni, uLines);
            }
        }
        catch { }
        // Remove stale quickboot snapshot and force a clean cold boot with the new resolution.
        var snapDir = Path.Combine(avdDir, "snapshots", "default_boot");
        try { if (Directory.Exists(snapDir)) Directory.Delete(snapDir, true); } catch { }
        File.WriteAllText(Path.Combine(avdDir, ".hazerun-coldboot"), "");
    }
    public static void ApplyHardware(string target, HardwareProfile hw)
    {
        SetResolution(target, hw.AndroidWidth, hw.AndroidHeight, hw.AndroidDensity);
        var cfgPath = Path.Combine(AvdHome, target + ".avd", "config.ini");
        if (!File.Exists(cfgPath)) return;
        var lines = File.ReadAllLines(cfgPath).ToList();
        static void Set(List<string> list, string key, string value)
        {
            var idx = list.FindIndex(l => l.TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)
                || l.TrimStart().StartsWith(key + " ", StringComparison.OrdinalIgnoreCase));
            var entry = $"{key}={value}";
            if (idx >= 0) list[idx] = entry;
            else list.Add(entry);
        }
        Set(lines, "hw.ramSize", $"{hw.RamMb}M");
        Set(lines, "hw.cpu.ncore", hw.Cores.ToString());
        Set(lines, "hw.gpu.enabled", hw.AndroidGpu == "swiftshader_indirect" ? "no" : "yes");
        Set(lines, "hw.gpu.mode", hw.AndroidGpu);
        File.WriteAllLines(cfgPath, lines);
    }
    public static string AvdHome => Environment.GetEnvironmentVariable("ANDROID_AVD_HOME") ??
        Path.Combine(Environment.GetEnvironmentVariable("ANDROID_USER_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android"), "avd");
    public string ImageOf(string target)
    {
        var ini = Tools.Child(AvdHome, Name(target) + ".ini");
        static string Field(string file, string key) => File.ReadLines(file).Select(l => l.Split('=', 2))
            .Where(p => p.Length == 2 && p[0].Trim() == key).Select(p => p[1].Trim()).SingleOrDefault()
            ?? throw new IOException("AVD configuration incomplete. Check Device Manager.");
        var dir = Field(ini, "path");
        if (!Path.IsPathFullyQualified(dir)) throw new IOException("Unknown AVD location.");
        var config = Tools.Child(dir, "config.ini");
        var image = Field(config, "image.sysdir.1").TrimEnd('/', '\\').Replace('\\', ';').Replace('/', ';');
        if (!Images().Contains(image) || !image.EndsWith(";" + Field(config, "abi.type"), StringComparison.Ordinal))
            throw new IOException("Missing image or incompatible ABI. Check the selected SDK.");
        if (library?.Get<string>("avd", target) is string expected && expected != image)
            throw new IOException("AVD image changed. Re-select the intended device.");
        return image;
    }
    public static bool Foreground(string state, string component)
    {
        static string Full(string s) => s.Split('/') is [var pkg, var activity] && activity.StartsWith('.') ? pkg + "/" + pkg + activity : s;
        return state.Split('\n').Where(l => l.Contains("ResumedActivity", StringComparison.OrdinalIgnoreCase))
            .SelectMany(l => Regex.Matches(l, @"(?<=\s)[\w.]+/[\w.$]+(?=\s|})")).Any(m => Full(m.Value) == Full(component));
    }
    public async Task Create(string name, string image, CancellationToken ct)
    {
        if (!Images().Contains(image)) throw new IOException("Install the selected SDK image first.");
        if ((await Devices(ct)).Contains(name, StringComparer.OrdinalIgnoreCase) || File.Exists(Tools.Child(AvdHome, Name(name) + ".ini")))
            throw new IOException("AVD name already in use. Choose a new name.");
        await Manager(true, ["create", "avd", "-n", Name(name), "-k", image], ct);
        if (ImageOf(name) != image) throw new IOException("Created AVD does not match the selected package.");
        SetResolution(name, 1080, 1920, 420);
        library?.Save("avd", name, image);
    }

    public async Task<Dictionary<string, string>> Running(CancellationToken ct, bool includeBooting = false)
    {
        var result = new Dictionary<string, string>();
        var list = await Tools.Run(Adb, ["devices"], ct);
        foreach (Match m in Regex.Matches(list, @"(?m)^(emulator-\d+)\s+(device|offline)\b"))
        {
            var serial = m.Groups[1].Value;
            var offline = m.Groups[2].Value == "offline";
            if (offline && !includeBooting) continue;
            string answer;
            try { answer = await Tools.Run(Adb, ["-s", serial, "emu", "avd", "name"], ct, 10); }
            catch (IOException) when (offline) { continue; }
            var name = answer.Split('\n')[0].Trim();
            if (!result.TryAdd(name, serial)) throw new IOException($"Multiple instances of {name}. Close duplicates first.");
        }
        return result;
    }
    public async Task<string> Ready(string target, CancellationToken ct)
    {
        ImageOf(target);
        var displayName = library?.Get<string>("avd-name", target);
        var windowTitle = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim() + " - HazeRun";
        var running = await Running(ct, true);
        Process? process = null;
        if (!running.ContainsKey(target))
        {
            if (!(await Devices(ct)).Contains(target)) throw new IOException("AVD missing. Choose or create an Android virtual device.");
            var avdDir = Path.Combine(AvdHome, target + ".avd");
            CleanStaleLocks(avdDir);
            var hw = library?.Get<HardwareProfile>("settings", "hardware");
            var cfgPath = Path.Combine(avdDir, "config.ini");
            if (File.Exists(cfgPath))
            {
                var lines = File.ReadAllLines(cfgPath).ToList();
                var idx = lines.FindIndex(l => l.TrimStart().StartsWith("hw.keyboard", StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) lines[idx] = "hw.keyboard = yes";
                else lines.Add("hw.keyboard = yes");
                var gpuMode = hw?.AndroidGpu ?? "auto";
                var gpuEnabled = gpuMode == "swiftshader_indirect" ? "no" : "yes";
                var gpuIdx = lines.FindIndex(l => l.TrimStart().StartsWith("hw.gpu.enabled", StringComparison.OrdinalIgnoreCase));
                if (gpuIdx >= 0) lines[gpuIdx] = "hw.gpu.enabled=" + gpuEnabled;
                else lines.Add("hw.gpu.enabled=" + gpuEnabled);
                var modeIdx = lines.FindIndex(l => l.TrimStart().StartsWith("hw.gpu.mode", StringComparison.OrdinalIgnoreCase));
                if (modeIdx >= 0) lines[modeIdx] = "hw.gpu.mode=" + gpuMode;
                else lines.Add("hw.gpu.mode=" + gpuMode);
                var frameIdx = lines.FindIndex(l => l.TrimStart().StartsWith("showDeviceFrame", StringComparison.OrdinalIgnoreCase));
                if (frameIdx >= 0) lines[frameIdx] = "showDeviceFrame=no";
                else lines.Add("showDeviceFrame=no");
                if (hw != null)
                {
                    var ramIdx = lines.FindIndex(l => l.TrimStart().StartsWith("hw.ramSize", StringComparison.OrdinalIgnoreCase));
                    if (ramIdx >= 0) lines[ramIdx] = $"hw.ramSize={hw.RamMb}M";
                    else lines.Add($"hw.ramSize={hw.RamMb}M");
                    var coreIdx = lines.FindIndex(l => l.TrimStart().StartsWith("hw.cpu.ncore", StringComparison.OrdinalIgnoreCase));
                    if (coreIdx >= 0) lines[coreIdx] = $"hw.cpu.ncore={hw.Cores}";
                    else lines.Add($"hw.cpu.ncore={hw.Cores}");
                }
                if (windowTitle != null)
                {
                    var dIdx = lines.FindIndex(l => l.TrimStart().StartsWith("avd.ini.displayname", StringComparison.OrdinalIgnoreCase));
                    if (dIdx >= 0) lines[dIdx] = "avd.ini.displayname = " + windowTitle;
                    else lines.Add("avd.ini.displayname = " + windowTitle);
                }
                File.WriteAllLines(cfgPath, lines);
            }
            var args = new List<string> { "-avd", target, "-no-boot-anim", "-no-metrics" };
            var coldFlag = Path.Combine(avdDir, ".hazerun-coldboot");
            var forceCold = File.Exists(coldFlag);
            if (isolated) args.AddRange(["-no-window", "-no-audio", "-no-snapshot", "-gpu", "swiftshader", "-cores", "4", "-memory", "3072", "-feature", "-Vulkan"]);
            else
            {
                var cores = hw?.Cores ?? Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
                var ram = hw?.RamMb ?? 3072;
                var gpu = hw?.AndroidGpu ?? "auto";
                args.AddRange(["-gpu", gpu, "-cores", cores.ToString(), "-memory", ram.ToString()]);
                if (forceCold) args.Add("-no-snapshot-load");
            }
            if (forceCold) { try { File.Delete(coldFlag); } catch { } }
            var start = Tools.Start(Emulator, args);
            start.Environment["ANDROID_HOME"] = sdk;
            if (isolated) { start.RedirectStandardError = start.RedirectStandardOutput = true; }
            process = Process.Start(start)!;
            if (isolated)
            {
                process.OutputDataReceived += (_, e) => { if (e.Data?.Contains("ERROR") == true) Console.WriteLine(e.Data); };
                process.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
                process.BeginOutputReadLine(); process.BeginErrorReadLine();
            }
        }
        for (int i = 0; i < 240; i++)
        {
            var found = (await Running(ct)).TryGetValue(target, out var serial);
            if (found && serial != null)
            {
                if (!isolated && windowTitle != null) RenameWindow(target, serial, windowTitle);
                if ((await Tools.Run(Adb, ["-s", serial, "shell", "getprop", "sys.boot_completed"], ct)).Trim() == "1") return serial;
            }
            else if (!isolated && windowTitle != null && process != null)
            {
                Machines.SetTitle(process, windowTitle);
            }
            if (!found && process?.HasExited == true)
                throw new IOException("Emulator exited before starting. Try launching again or check acceleration and disk space.");
            await Task.Delay(2000, ct);
        }
        throw new TimeoutException("Android is still starting. Check the AVD display and try again.");
    }
    public async Task Uninstall(string target, bool deleteSystemImage, CancellationToken ct)
    {
        Name(target);
        string? image = null;
        var avdIni = Path.Combine(AvdHome, target + ".ini");
        var avdDir = Path.Combine(AvdHome, target + ".avd");
        try { if (File.Exists(avdIni)) image = ImageOf(target); } catch { }

        // Stop the emulator cleanly if it is currently running.
        try
        {
            var running = await Running(ct, true);
            if (running.TryGetValue(target, out var serial))
            {
                try { await Tools.Run(Adb, ["-s", serial, "emu", "kill"], ct, 15); } catch { }
                for (int i = 0; i < 15; i++)
                {
                    await Task.Delay(500, ct);
                    if (!(await Running(ct, true)).ContainsKey(target)) break;
                }
            }
        }
        catch { /* Proceed to file deletion check below. */ }

        CleanStaleLocks(avdDir);
        if (Directory.Exists(avdDir)) Directory.Delete(avdDir, true);
        if (File.Exists(avdIni)) File.Delete(avdIni);

        if (deleteSystemImage && image != null && image.Split(';') is ["system-images", var api, var variant, var abi])
        {
            // Never delete a system image still referenced by another AVD (including Android Studio AVDs).
            var stillUsed = false;
            if (Directory.Exists(AvdHome))
            {
                foreach (var ini in Directory.EnumerateFiles(AvdHome, "*.ini"))
                {
                    var other = Path.GetFileNameWithoutExtension(ini);
                    if (other.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                    try { if (ImageOf(other).Equals(image, StringComparison.OrdinalIgnoreCase)) { stillUsed = true; break; } }
                    catch { }
                }
            }
            if (!stillUsed)
            {
                var abiDir = Path.Combine(sdk, "system-images", api, variant, abi);
                if (Directory.Exists(abiDir))
                {
                    Directory.Delete(abiDir, true);
                    var varDir = Path.Combine(sdk, "system-images", api, variant);
                    if (Directory.Exists(varDir) && !Directory.EnumerateFileSystemEntries(varDir).Any()) Directory.Delete(varDir);
                    var apiDir = Path.Combine(sdk, "system-images", api);
                    if (Directory.Exists(apiDir) && !Directory.EnumerateFileSystemEntries(apiDir).Any()) Directory.Delete(apiDir);
                }
            }
        }
    }
    static void CleanStaleLocks(string avdDir)
    {
        if (!Directory.Exists(avdDir)) return;
        try
        {
            var pidFile = Path.Combine(avdDir, "hardware-qemu.ini.lock", "pid");
            if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid))
            {
                try
                {
                    var existing = Process.GetProcessById(pid);
                    if (!existing.HasExited && existing.ProcessName.Contains("qemu", StringComparison.OrdinalIgnoreCase))
                        return; // Another live emulator owns this AVD.
                }
                catch (ArgumentException) { }
            }
            var hwLock = Path.Combine(avdDir, "hardware-qemu.ini.lock");
            if (Directory.Exists(hwLock)) Directory.Delete(hwLock, true);
            else if (File.Exists(hwLock)) File.Delete(hwLock);
            var miLock = Path.Combine(avdDir, "multiinstance.lock");
            if (File.Exists(miLock)) File.Delete(miLock);
        }
        catch { /* Best effort cleanup; emulator will report if locked. */ }
    }
    void RenameWindow(string target, string serial, string title)
    {
        try
        {
            var port = serial["emulator-".Length..];
            var pattern = @"\AAndroid Emulator\s*[-:]\s*(?:" + Regex.Escape(target) + "|" + Regex.Escape(title) + @")\s*[:(]\s*" + Regex.Escape(port) + @"\)?\z";
            var match = Process.GetProcessesByName("qemu-system-x86_64")
                .FirstOrDefault(p => Regex.IsMatch(p.MainWindowTitle, pattern));
            if (match != null) Machines.SetTitle(match, title);
        }
        catch { }
    }
    public async Task<string> On(string target, string serial, string[] args, CancellationToken ct)
    {
        ImageOf(target);
        if (!(await Running(ct, args is ["emu", "kill"])).TryGetValue(target, out var found) || found != serial) throw new IOException("Selected emulator disconnected.");
        return await Tools.Run(Adb, ["-s", serial, .. args], ct, 120);
    }
    public async Task<List<AppEntry>> Inventory(string target, CancellationToken ct)
    {
        var serial = await Ready(target, ct);
        var image = ImageOf(target);
        var raw = await On(target, serial, ["shell", "cmd", "package", "query-activities", "--brief", "--components", "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER"], ct);
        return Regex.Matches(raw, @"(?m)^([A-Za-z0-9_.]+)/[\w.$]+").Select(m => m.Groups[1].Value).Distinct()
            .Select(id => new AppEntry("Android", id, id, target, Image: image)).ToList();
    }
    public async Task Open(AppEntry app, CancellationToken ct)
    {
        if (app.Image == null || ImageOf(app.Target) != app.Image) throw new IOException("Re-select this emulator and pin the app again to confirm the image.");
        var serial = await Ready(app.Target, ct);
        string? activity = null;
        for (int i = 0; i < 15; i++)
        {
            var raw = await On(app.Target, serial, ["shell", "cmd", "package", "resolve-activity", "--brief", "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER", "-p", Name(app.Id)], ct);
            activity = raw.Split('\n', StringSplitOptions.TrimEntries).LastOrDefault(l => l.StartsWith(app.Id + "/", StringComparison.Ordinal));
            if (activity != null) break;
            if (isolated && i == 0) Console.WriteLine("Waiting for package manager: " + raw);
            await Task.Delay(1500, ct);
        }
        if (activity == null || !Regex.IsMatch(activity, @"^[\w.]+/[\w.]+$")) throw new IOException("No supported launcher activity. Check package, profile and device policy.");
        var output = await On(app.Target, serial, ["shell", "am", "start", "-W", "-n", activity], ct);
        if (isolated) Console.WriteLine(output);
        for (int attempt = 0; attempt < 15; attempt++)
        {
            var state = await On(app.Target, serial, ["shell", "dumpsys", "activity", "activities"], ct);
            if (Foreground(state, activity)) break;
            if (attempt == 14) throw new IOException("Android did not resume the selected activity. Check the display, profile and required services.");
            await Task.Delay(1000, ct);
        }
        if (!isolated)
        {
            var port = serial["emulator-".Length..];
            var displayTitle = library?.Get<string>("avd-name", app.Target)?.Trim() is { Length: > 0 } dn ? dn + " - HazeRun" : null;
            var pattern = @"\AAndroid Emulator\s*[-:]\s*" + Regex.Escape(app.Target) + @"\s*[:(]\s*" + Regex.Escape(port) + @"\)?\z";
            var windows = Process.GetProcessesByName("qemu-system-x86_64")
                .Where(p => Regex.IsMatch(p.MainWindowTitle, pattern) || (displayTitle != null && p.MainWindowTitle == displayTitle)).ToList();
            if (windows.Count == 1) Machines.Focus(windows[0]);
            else throw new IOException("App resumed. Select the emulator display manually.");
        }
    }
    public async Task<AppEntry> Inspect(string path, string target, CancellationToken ct)
    {
        if (!path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path)) throw new IOException("Select a local APK.");
        using var reviewed = File.OpenRead(path);
        var digest = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(reviewed, ct));
        var image = ImageOf(target);
        var btDir = Path.Combine(sdk, "build-tools");
        var aapt = Directory.Exists(btDir)
            ? Directory.GetFiles(btDir, "aapt.exe", SearchOption.AllDirectories).OrderDescending().FirstOrDefault()
            : null;
        if (aapt == null)
            throw new IOException("Android Build Tools are missing. Open Android devices and set up SDK tools, or choose your SDK folder in Settings.");
        string raw = await Tools.Run(aapt, ["dump", "badging", path], ct);
        string pkg = Regex.Match(raw, @"package: name='([\w.]+)'").Groups[1].Value;
        var abi = Regex.Match(raw, @"native-code: (.*)").Groups[1].Value.Trim();
        if (abi != "")
        {
            string serial = await Ready(target, ct);
            var supported = (await On(target, serial, ["shell", "getprop", "ro.product.cpu.abilist"], ct)).Trim().Split(',');
            if (!supported.Any(x => abi.Contains("'" + x + "'")))
                throw new IOException($"APK requires {abi.Replace("'", "")}, but this emulator only supports {string.Join(", ", supported)}. Use an x86 or x86_64 APK, or an Android 11+ Play Store image.");
        }
        var java = Java;
        var signer = Path.Combine(Path.GetDirectoryName(aapt)!, "lib", "apksigner.jar");
        if (!File.Exists(java) || !File.Exists(signer)) throw new IOException("APK verification requires Android Build Tools and Android Studio's Java runtime or JAVA_HOME.");
        var evidence = await Tools.Run(java, ["-jar", signer, "verify", "--print-certs", path], ct);
        var cert = string.Join("\n", evidence.Split('\n').Where(line => line.Contains("certificate DN:") || line.Contains("certificate SHA-256 digest:")));
        if (cert == "") throw new InvalidDataException("Unable to verify APK signer.");
        var version = Regex.Match(raw, @"versionCode='(\d+)'").Groups[1].Value;
        if (version == "") throw new InvalidDataException("APK version missing.");
        return new("Local APK", Name(pkg), Path.GetFileName(path), target,
            $"Version code {version}\nSHA-256 {digest}\nImage {image}\nPublisher not independently verified\n" + cert, path, image, digest, version);
    }
    public async Task InstallApk(AppEntry app, CancellationToken ct)
    {
        if (app.Image == null || ImageOf(app.Target) != app.Image) throw new IOException("Re-select this emulator and pin the app again to confirm the image.");
        var serial = await Ready(app.Target, ct);
        if (await Inspect(app.Link!, app.Target, ct) != app) throw new InvalidDataException("APK package or signer changed. Select the file again.");
        if (!(await Running(ct)).TryGetValue(app.Target, out var found) || found != serial) throw new IOException("Selected emulator disconnected.");
        var result = await Tools.Run(Adb, ["-s", serial, "install", "-r", app.Link!], ct, 120, throwOnExit: false);
        if (!result.Contains("Success", StringComparison.OrdinalIgnoreCase))
        {
            var code = Regex.Match(result, @"INSTALL_FAILED_[A-Z0-9_]+|INSTALL_PARSE_FAILED_[A-Z0-9_]+").Value;
            var detail = code != "" ? code : result.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => Regex.Replace(l.Trim(), @"[\\/@]|https?:\S+|[0-9a-fA-F]{32}", ""))
                .FirstOrDefault(l => l.Contains("Failure", StringComparison.OrdinalIgnoreCase) || l.Contains("Error", StringComparison.OrdinalIgnoreCase));
            throw new IOException(string.IsNullOrWhiteSpace(detail)
                ? "Android rejected the APK. Check ABI, Android version, services and device policy."
                : "Android rejected the APK: " + detail);
        }
        await On(app.Target, serial, ["shell", "sync"], ct);
    }
}
