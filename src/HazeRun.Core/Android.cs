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
            .Distinct().OrderBy(p => p.Split(';')[2] switch { "google_apis" => 0, "default" => 1, _ => 2 });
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
        var running = await Running(ct, true);
        Process? process = null;
        if (!running.ContainsKey(target))
        {
            if (!(await Devices(ct)).Contains(target)) throw new IOException("AVD missing. Choose or create an Android virtual device.");
            var args = new List<string> { "-avd", target, "-no-boot-anim" };
            if (isolated) args.AddRange(["-no-window", "-no-audio", "-no-snapshot", "-gpu", "swiftshader", "-no-metrics", "-cores", "4", "-memory", "3072", "-feature", "-Vulkan"]);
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
            if ((await Running(ct)).TryGetValue(target, out var serial))
            {
                if ((await Tools.Run(Adb, ["-s", serial, "shell", "getprop", "sys.boot_completed"], ct)).Trim() == "1") return serial;
            }
            else if (process?.HasExited == true && process.ExitCode != 0) throw new IOException("Emulator exited. Check acceleration, space and image ABI in Android Studio.");
            await Task.Delay(2000, ct);
        }
        throw new TimeoutException("Android is still starting. Check the AVD display and try again.");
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
            var pattern = @"\AAndroid Emulator\s*[-:]\s*" + Regex.Escape(app.Target) + @"\s*[:(]\s*" + Regex.Escape(port) + @"\)?\z";
            var windows = Process.GetProcessesByName("qemu-system-x86_64").Where(p => Regex.IsMatch(p.MainWindowTitle, pattern)).ToList();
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
        var aapt = Directory.GetFiles(Path.Combine(sdk, "build-tools"), "aapt.exe", SearchOption.AllDirectories).OrderDescending().First();
        string raw = await Tools.Run(aapt, ["dump", "badging", path], ct);
        string pkg = Regex.Match(raw, @"package: name='([\w.]+)'").Groups[1].Value;
        var abi = Regex.Match(raw, @"native-code: (.*)").Groups[1].Value;
        if (abi != "")
        {
            string serial = await Ready(target, ct);
            var supported = (await On(target, serial, ["shell", "getprop", "ro.product.cpu.abilist"], ct)).Trim().Split(',');
            if (!supported.Any(x => abi.Contains("'" + x + "'"))) throw new IOException("APK needs " + abi + ". Select a compatible system image.");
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
        using var file = File.OpenRead(app.Link!);
        if (await Inspect(app.Link!, app.Target, ct) != app) throw new InvalidDataException("APK package or signer changed. Select the file again.");
        var result = await On(app.Target, serial, ["install", app.Link!], ct);
        if (!result.Contains("Success")) throw new IOException("Android rejected the APK. Check ABI, Android version, services and device policy.");
        await On(app.Target, serial, ["shell", "sync"], ct);
    }
}
