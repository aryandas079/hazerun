using System.Diagnostics;

namespace HazeRun.Core;

public sealed record HardwareProfile(
    string Preset,
    int Cores,
    int RamMb,
    int DiskGb,
    string DiskCache,
    string AndroidGpu,
    int AndroidWidth,
    int AndroidHeight,
    int AndroidDensity)
{
    public static readonly string[] Presets =
    [
        "Recommended",
        "Maximum Performance",
        "Lower Specification",
        "Eco Mode",
        "Custom"
    ];

    public static HardwareProfile ForPreset(string preset, int hostCpu, int hostFreeRamMb)
    {
        var safeCpu = Math.Max(1, hostCpu);
        var safeFree = Math.Max(2048, hostFreeRamMb);
        return preset switch
        {
            "Maximum Performance" => new(
                preset,
                Math.Clamp(safeCpu * 3 / 4, 2, Math.Max(2, Math.Min(8, safeCpu - 1))),
                Math.Clamp((safeFree - 1536) / 512 * 512, 3072, 8192),
                128,
                "writeback",
                "auto",
                1080, 1920, 420),
            "Lower Specification" => new(
                preset,
                Math.Min(2, safeCpu),
                2048,
                32,
                "writeback",
                "auto",
                720, 1280, 320),
            "Eco Mode" => new(
                preset,
                Math.Clamp(safeCpu / 4, 1, 2),
                2048,
                32,
                "writeback",
                "auto",
                720, 1280, 320),
            _ => new(
                "Recommended",
                Math.Clamp(safeCpu / 2, 2, 6),
                Math.Clamp(safeFree * 45 / 100 / 512 * 512, 2048, 6144),
                64,
                "writeback",
                "auto",
                1080, 1920, 420)
        };
    }

    public string Summary =>
        $"{Cores} CPUs · {RamMb:N0} MB RAM · {DiskGb} GB disk · {AndroidGpu} GPU · {DiskCache} cache · {AndroidWidth}×{AndroidHeight}";
}

public record Preferences(string Runtime, string Storage, string Sdk, Limits Cap, string Viewer = "")
{
    public static Preferences Defaults(string root)
    {
        var sdk = Path.Combine(root, "AndroidSdk");
        return new("", Path.Combine(root, "Machines"), sdk, new(8192, Math.Max(1, Environment.ProcessorCount - 1), 64));
    }
}

public record HyperMachine(string Id, string Name, string Folder, string? VmId = null, string Status = "Identity required")
{
    public string IdentityFile => Tools.Child(Folder, "hyper-id.txt");
    public string Identity()
    {
        var raw = VmId ?? (File.Exists(IdentityFile) ? File.ReadAllText(IdentityFile).Trim() : "");
        return Guid.TryParse(raw, out var id) ? id.ToString() : throw new IOException("Verify the VM identity and disk in Hyper-V Manager.");
    }
    public Task<string> Run(string action, CancellationToken ct, params string[] args) =>
        Shell.ScriptRun("HyperV", ["-Action", action, "-Name", "HazeRun-" + Id, "-Folder", Folder,
            .. action is "Check" or "Create" ? Array.Empty<string>() : new[] { "-VmId", Identity() }, .. args], ct, 240);
    public void Display() => Process.Start(Tools.Start(Tools.SystemExe("vmconnect.exe"), ["localhost", "-G", Identity()]));
}
public sealed class Session(Library db)
{
    public Library Db => db;
    public Preferences Config => db.Get<Preferences>("settings", "host") ?? Preferences.Defaults(db.Root);
    public HardwareProfile Hardware => db.Get<HardwareProfile>("settings", "hardware")
        ?? HardwareProfile.ForPreset("Recommended", Environment.ProcessorCount, HostInfo.FreeRam);
    public void SaveHardware(HardwareProfile profile)
    {
        db.Save("settings", "hardware", profile);
        var current = Config;
        db.Save("settings", "host", current with
        {
            Cap = new(Math.Max(profile.RamMb, current.Cap.Ram > profile.RamMb ? current.Cap.Ram : profile.RamMb),
                Math.Max(profile.Cores, 1),
                Math.Max(profile.DiskGb, 8))
        });
    }
    public Machines Machines { get { var p = Config; return new(db, p.Runtime, p.Storage, p.Cap); } }
    public Android Android => new(Config.Sdk, library: db);
    public Applications Apps => new(Android, Machines, db);
    public Host HostInfo { get { var p = Config; return Host.Probe(p.Runtime, p.Storage); } }
    public string Downloads => Path.Combine(Config.Storage, "Images");
    public string Cache => Path.Combine(db.Root, "catalog-home-v3.json");
    public Catalog Catalog { get; } = new();
    public void Load()
    {
        // Never report last session's readiness as evidence for this session.
        foreach (string provider in new[] { "SDK", "QEMU", "Hyper-V" })
        {
            if (db.Get<SetupResult>("provider", provider) is not { State: SetupState.Ready or SetupState.Configuring }) continue;
            var local = Capabilities.Local(provider, HostInfo, Android.HasTools);
            db.Save("provider", provider, local.State == SetupState.Ready
                ? new SetupResult(SetupState.Missing, "Run the local tool check again.") : local);
        }
        LoadFrom(Path.Combine(AppContext.BaseDirectory, "Data"));
    }
    public void LoadFrom(string data)
    {
        Catalog.Errors.Clear();
        var bundled = Path.Combine(data, "catalog.json");
        if (!File.Exists(Cache) && !File.Exists(bundled)) Catalog.Errors.Add("Bundled catalog missing. Refresh sources or use Install Custom OS.");
        var useBundled = !File.Exists(Cache) || (File.Exists(bundled) && File.GetLastWriteTimeUtc(bundled) > File.GetLastWriteTimeUtc(Cache));
        try { Catalog.Load(useBundled ? bundled : Cache); }
        catch (Exception ex) when (!useBundled && ex is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            Catalog.Load(bundled);
            Catalog.Errors.Add("Cached catalog unreadable. Using bundled data. Refresh catalogue in Settings.");
        }
    }
    public AppEntry ResolvePin(string id)
    {
        var app = db.Get<AppEntry>("pin", id);
        if (app == null || !app.IsVirtualApp || PinId(app) != id)
            throw new IOException("Shortcut unavailable. Remove old host pins in Applications or pin a virtual app again.");
        if (app.Source == "Guest" && (!app.Target.StartsWith("VM:") || db.Get<Machine>("vm", app.Target[3..]) == null ||
            db.Get<Pairing>("pair", app.Target[3..]) == null)) throw new IOException("Restore and pair this machine first.");
        return app;
    }

    public static string PinId(AppEntry app) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(app.Key)));
    public string Pin(AppEntry app)
    {
        if (!app.IsVirtualApp) throw new InvalidOperationException("Only virtual apps can be pinned.");
        string id = PinId(app);
        db.Save("pin", id, app);
        return id;
    }
    public async Task<HyperMachine> Windows11(string name, string iso, Limits spec, CancellationToken ct)
    {
        Machines.ValidateIso(iso);
        var id = Guid.NewGuid().ToString("N");
        HostInfo.Check(spec, Machines.List().Where(m => m.Active).Select(m => m.Resources), Config.Cap, true);
        var vm = new HyperMachine(id, name, Tools.Child(Config.Storage, id));
        await vm.Run("Check", ct);
        db.Save("hyper", id, vm with { Status = "Creation incomplete · check Hyper-V Manager" });
        Directory.CreateDirectory(vm.Folder);
        await vm.Run("Create", ct, "-Iso", iso, "-Ram", spec.Ram.ToString(), "-Cpu", spec.Cores.ToString(), "-Disk", spec.Disk.ToString());
        vm = vm with { VmId = vm.Identity(), Status = "Configured" };
        db.Save("hyper", id, vm);
        await vm.Run("Start", ct);
        vm.Display();
        return vm;
    }
}
