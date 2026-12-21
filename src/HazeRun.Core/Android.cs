using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

public record AppEntry(string Source, string Id, string Name, string Target, string Publisher = "", string? Link = null)
{
    public string Key => $"{Source}:{Target}:{Id}";
    public bool IsVirtualApp => Source is "Guest" or "Android" or "WSLg" or "Flatpak" or "Simulator";
}
public interface IInventory { Task<List<AppEntry>> Inventory(string target, CancellationToken ct); }
public interface ILaunch { Task Open(AppEntry app, CancellationToken ct); }
public interface IDiscover { Task<List<AppEntry>> Search(string source, string query, CancellationToken ct); }
public interface IInstall { Task Install(AppEntry app, CancellationToken ct); }

public sealed class Android(string sdk, bool isolated = false) : IInventory, ILaunch
{
    public string Emulator => Path.Combine(sdk, "emulator", "emulator.exe");
    public string Adb => Path.Combine(sdk, "platform-tools", "adb.exe");
    public static string Java
    {
        get
        {
            string jbr = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Android", "Android Studio", "jbr", "bin", "java.exe");
            if (File.Exists(jbr)) return jbr;
            var home = Environment.GetEnvironmentVariable("JAVA_HOME");
            if (!string.IsNullOrEmpty(home) && Path.IsPathFullyQualified(home)) return Path.Combine(home, "bin", "java.exe");
            throw new IOException("Install Android Studio or point JAVA_HOME to a trusted JDK 17 or newer.");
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
    public async Task<string> Manager(bool avd, string[] args, CancellationToken ct)
    {
        var folder = Path.Combine(sdk, "cmdline-tools");
        if (!Directory.Exists(folder)) throw new IOException("Install Android SDK Command-line Tools (latest) in Android Studio → SDK Manager → SDK Tools.");
        var script = Path.Combine(folder, "latest", "bin", avd ? "avdmanager.bat" : "sdkmanager.bat");
        if (!File.Exists(script) || !Regex.IsMatch(script, @"\A[\w .:()\\-]+\z") || args.Any(a => !Regex.IsMatch(a, @"\A[\w.;-]+\z")))
            throw new IOException("Check SDK location, tool version and system image identifier.");
        var env = new Dictionary<string, string> { { "ANDROID_HOME", sdk } };
        var jbr = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Android", "Android Studio", "jbr");
        if (Directory.Exists(jbr)) env["JAVA_HOME"] = jbr;
        return await Tools.Run(Tools.SystemExe("cmd.exe"), ["/d", "/c", Path.GetFileName(script), .. args], ct, 600, avd ? "no" : null, Path.GetDirectoryName(script), env);
    }
    public async Task<string[]> Available(CancellationToken ct)
    {
        var listing = await Manager(false, ["--list"], ct);
        return Regex.Matches(listing, @"(?m)^\s*(system-images;android-[\w.-]+;[\w.-]+;[\w.-]+)\s*\|")
            .Select(m => m.Groups[1].Value).Distinct().OrderDescending().ToArray();
    }
    public async Task Create(string name, string image, CancellationToken ct)
    {
        if (!Images().Contains(image)) throw new IOException("Install the selected SDK image first.");
        await Manager(true, ["create", "avd", "-n", Name(name), "-k", image], ct);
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
        Name(target);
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
        if (!(await Running(ct, args is ["emu", "kill"])).TryGetValue(target, out var found) || found != serial) throw new IOException("Selected emulator disconnected.");
        return await Tools.Run(Adb, ["-s", serial, .. args], ct, 120);
    }
    public async Task<List<AppEntry>> Inventory(string target, CancellationToken ct)
    {
        var serial = await Ready(target, ct);
        var raw = await On(target, serial, ["shell", "cmd", "package", "query-activities", "--brief", "--components", "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER"], ct);
        return Regex.Matches(raw, @"(?m)^([A-Za-z0-9_.]+)/[\w.$]+").Select(m => m.Groups[1].Value).Distinct()
            .Select(id => new AppEntry("Android", id, id, target)).ToList();
    }
    public async Task Open(AppEntry app, CancellationToken ct)
    {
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
            if (state.Split('\n').Any(l => l.Contains("ResumedActivity", StringComparison.OrdinalIgnoreCase) && l.Contains(app.Id + "/"))) break;
            if (attempt == 14) throw new IOException("Android did not resume the app. Unlock the emulator and check device restrictions. " + output[..Math.Min(180, output.Length)]);
            await Task.Delay(1000, ct);
        }
        if (!isolated)
        {
            var window = Process.GetProcesses().FirstOrDefault(p => p.MainWindowTitle.Contains(app.Target) && p.MainWindowTitle.Contains("Android Emulator"));
            if (window != null) Machines.Focus(window);
        }
    }
    public async Task<AppEntry> Inspect(string path, string target, CancellationToken ct)
    {
        if (!path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path)) throw new IOException("Select a local APK.");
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
        return new("Local APK", Name(pkg), Path.GetFileName(path), target, "Publisher not independently verified\n" + cert, path);
    }
    public async Task InstallApk(AppEntry app, CancellationToken ct)
    {
        var serial = await Ready(app.Target, ct);
        using var file = File.OpenRead(app.Link!);
        if (await Inspect(app.Link!, app.Target, ct) != app) throw new InvalidDataException("APK package or signer changed. Select the file again.");
        var result = await On(app.Target, serial, ["install", app.Link!], ct);
        if (!result.Contains("Success")) throw new IOException("Android rejected the APK. Check ABI, Android version, services and device policy.");
        await On(app.Target, serial, ["shell", "sync"], ct);
    }
}
