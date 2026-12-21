using System.Diagnostics;

namespace HazeRun.Core;

public record Preferences(string Runtime, string Storage, string Sdk, Limits Cap, string Viewer = "")
{
    public static Preferences Defaults(string root)
    {
        var host = Host.Probe("", root);
        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local", "Android", "Sdk");
        return new(host.Runtime, Path.Combine(root, "Machines"), sdk, new(8192, Math.Max(1, host.Cpu - 1), 64));
    }
}

public record HyperMachine(string Id, string Name, string Folder)
{
    public Task<string> Run(string action, CancellationToken ct, params string[] args) =>
        Shell.ScriptRun("HyperV", ["-Action", action, "-Name", "HazeRun-" + Id, .. args], ct, 240);
    public void Display() => Process.Start(Tools.Start(Tools.SystemExe("vmconnect.exe"), ["localhost", "HazeRun-" + Id]));
}
public sealed class Session(Library db)
{
    public Library Db => db;
    public Preferences Config => db.Get<Preferences>("settings", "host") ?? Preferences.Defaults(db.Root);
    public Machines Machines => new(db, Config.Runtime, Config.Storage, Config.Cap);
    public Android Android => new(Config.Sdk);
    public Applications Apps => new(Android, Machines, db);
    public Host HostInfo => Host.Probe(Config.Runtime, Config.Storage);
    public string Downloads => Path.Combine(Config.Storage, "Images");
    public string Cache => Path.Combine(db.Root, "catalog.json");
    public Catalog Catalog { get; } = new();
    public void Load() => LoadFrom(Path.Combine(AppContext.BaseDirectory, "Data"));
    public void LoadFrom(string data)
    {
        Catalog.Errors.Clear();
        var bundled = Path.Combine(data, "catalog.json");
        var reviewed = Path.Combine(data, "reviewed.txt");
        try { Catalog.Load(File.Exists(Cache) ? Cache : bundled, reviewed); }
        catch (Exception ex) when (File.Exists(Cache) && ex is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            Catalog.Load(bundled, reviewed);
            Catalog.Errors.Add("Cached catalog unreadable. Using bundled data. Refresh sources in Settings.");
        }
    }
    public string Pin(AppEntry app)
    {
        string id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(app.Key)));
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
        Directory.CreateDirectory(vm.Folder);
        await vm.Run("Create", ct, "-Folder", vm.Folder, "-Iso", iso, "-Ram", spec.Ram.ToString(), "-Cpu", spec.Cores.ToString(), "-Disk", spec.Disk.ToString());
        db.Save("hyper", id, vm);
        await vm.Run("Start", ct);
        vm.Display();
        return vm;
    }
}
