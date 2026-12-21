using HazeRun.Core;
using System.Net;
using System.Security.Cryptography;

if (args is ["--vm-worker", var workerId])
{
    using var worker = new Library(Environment.GetEnvironmentVariable("HAZERUN_TEST_ROOT")!);
    await new Session(worker).Machines.Worker(workerId);
    return;
}
var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hazerun-" + Guid.NewGuid().ToString("N"))).FullName;
using var db = new Library(root);
static void Test(bool pass, string name)
{
    if (!pass) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
static async Task Reject(Func<Task> action, string name)
{
    try { await action(); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or HttpRequestException)
    { Test(true, name); return; }
    throw new Exception("Accepted " + name);
}
db.Save("test", "'", "hello");
using (var other = new Library(root)) Test(other.Get<string>("test", "'") == "hello", "SQLite migrations, parameter binding and reopen");
var host = new Host("X64", 5000, 4, 100L << 30, false, "", "");
var r = new Limits(2048, 2, 8);
await Reject(() => Task.Run(() => host.Check(r, [r], new(3072, 4, 10), true)), "active reservations");
await Reject(() => Task.Run(() => Tools.Child(root, "../outside")), "path traversal");
var stale = new Machine("a", "stale", root, null, r, false, true, Pid: Environment.ProcessId, Started: 1, State: "Running");
db.Save("vm", "a", stale);
Test(!new Machines(db, "", root, r).Get("a").Active, "stale VM PID");
using (var live = System.Diagnostics.Process.GetCurrentProcess())
{
    db.Save("vm", "a", stale with { DisplayPid = live.Id, DisplayStarted = live.StartTime.ToUniversalTime().Ticks });
    var lost = new Machines(db, "", root, r);
    Test(lost.Get("a") is { Active: true, State: "Monitor unavailable" }, "surviving display remains reserved after worker loss");
    await Reject(() => lost.Start("a", default), "refuse duplicate after monitor loss");
    db.Remove("vm", "a");
}
var bytes = new byte[40000];
"CD001"u8.CopyTo(bytes.AsSpan(32769));
var media = new Media("https://dl-cdn.alpinelinux.org/a.iso", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)), "https://dl-cdn.alpinelinux.org/checksum");
var dest = Transfers.Destination(media, root);
File.WriteAllBytes(dest + ".partial", bytes[..500]);
var handler = new Fixture(bytes);
var transfers = new Transfers(db, new HttpClient(handler));
await transfers.Fetch(media, root, null, default);
Test(handler.Offset == 500 && File.Exists(dest), "interrupted download resumes and verifies");
var draft = new MachineSetup("release", "Linux lab", r, false, true, false);
var recovery = Path.Combine(root, "recover");
Directory.CreateDirectory(recovery);
File.WriteAllBytes(Transfers.Destination(media, recovery) + ".partial", bytes);
try { await transfers.Fetch(media, recovery, null, new CancellationToken(true), draft); }
catch (OperationCanceledException) { }
using (var reopened = new Library(root))
{
    var paused = reopened.Get<Transfer>("download", media.Sha256);
    Test(paused?.State == "Paused" && paused.Setup == draft, "paused setup survives reopening");
    handler.Offset = -1;
    await transfers.Fetch(media, recovery, null, default, paused!.Setup);
    Test(handler.Offset == -1 && reopened.Get<Transfer>("download", media.Sha256)?.State == "Verified", "resume verification without downloading twice");
}
bytes[0] = 1; File.WriteAllBytes(dest, bytes);
await Reject(() => transfers.Fetch(media, root, null, default), "corrupt cached ISO");
await Reject(() => Task.Run(() => Transfers.Validate(media with { Url = "https://untrusted.invalid/b.iso" })), "untrusted mirror");
var largeBytes = new byte[(26 << 20) + 100];
new Random(42).NextBytes(largeBytes);
"CD001"u8.CopyTo(largeBytes.AsSpan(32769));
var large = media with { Bytes = largeBytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(largeBytes)) };
var prefix = Transfers.Destination(large, root) + ".partial";
File.WriteAllBytes(prefix, largeBytes[..500]);
using (var invalid = new HttpClient(new RangeFixture(largeBytes, true)))
    await Reject(() => new Transfers(db, invalid).Fetch(large, root, null, default), "reject incorrect range offset");
var chunks = new RangeFixture(largeBytes, false);
using (var valid = new HttpClient(chunks))
{
    await new Transfers(db, valid).Fetch(large, root, null, default);
    Test(chunks.Completed.Count == 4 && chunks.Completed[0] == 500 && chunks.Completed[1] > chunks.Completed[^1],
        "out-of-order range responses produce the exact original ISO");
}
if (args is ["qemu", var folder])
{
    var manager = new Machines(db, Path.GetFullPath(folder), root, new(4096, 4, 10));
    var machine = await manager.Create("isolated", dest, new(512, 1, 1), false, false, true, default);
    await manager.Snap(machine.Id, false, default);
    await Reject(() => manager.Snap(machine.Id, false, default), "protect existing snapshot");
    await manager.Snap(machine.Id, true, default);
    var copy = await manager.Create("clone", null, machine.Resources, false, false, true, default, clone: machine);
    await manager.Remove(machine.Id, true, default);
    Test(File.Exists(dest) && File.Exists(copy.Disk), "snapshot, restore, clone and user ISO preservation");
    var linked = Path.Combine(root, "linked.qcow2");
    await Tools.Run(Path.Combine(Path.GetFullPath(folder), "qemu-img.exe"), ["create", "-f", "qcow2", "-F", "qcow2", "-b", copy.Disk, linked], default);
    await Reject(() => manager.Inspect(linked, default), "reject QCOW2 backing chain");
}
var catalog = new Catalog();
catalog.Load("src/HazeRun/Data/catalog.json", "src/HazeRun/Data/reviewed.txt");
Test(catalog.Items.Count > 1000 && catalog.Items.Any(x => x.Image != null && x.Name == "Ubuntu"), "offline catalog and Ubuntu");
Test(Catalog.Merge(catalog.Items.Concat(catalog.Items)).Count == catalog.Items.Count, "duplicate records");
Test(catalog.Items.Where(x => x.Family is "macOS" or "iOS").All(x => x.Route == "Mac"), "Apple requires remote setup");
Test(catalog.Items.Any(x => x.Arch == "arm64" && x.Route == "Details"), "incompatible guest");
Test(catalog.Items.Where(x => x.Name.Contains("Windows 11")).All(x => x.Route is "Hyper-V" or "Details"), "Windows 11 protected route");
Test(!Machines.Arguments(stale, false).Any(arg => arg.Contains("hostfwd") || arg.Contains("virtfs")), "no implicit sharing");
await Reject(() => Task.Run(() => Android.Name("bad;name")), "invalid package identifier");
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    int count = catalog.Items.Count;
    try { await catalog.Refresh(Path.Combine(root, "test.json"), cancelled.Token); } catch (OperationCanceledException) { }
    Test(catalog.Items.Count == count, "offline refresh keeps prior records");
}
if (args is ["android", var sdk, var device] && Environment.GetEnvironmentVariable("HAZERUN_SMOKE") == "1" && device == "HazeRunTest")
{
    var android = new Android(sdk, true);
    var before = await android.Running(default, true);
    if (before.ContainsKey(device)) throw new IOException("Test AVD already active.");
    async Task Stop()
    {
        if ((await android.Running(default, true)).TryGetValue(device, out var serial))
            await android.On(device, serial, ["emu", "kill"], default);
    }
    try
    {
        Console.WriteLine("Starting isolated " + device);
        var package = "com.android.settings";
        if (Environment.GetEnvironmentVariable("HAZERUN_TEST_APK") is { Length: > 0 } apk)
        {
            var local = await android.Inspect(apk, device, default);
            Test(local.Id == "org.hazerun.smoke" && local.Publisher.Contains("HazeRun Smoke"), "APK identity and signing certificate");
            if (!(await android.Inventory(device, default)).Any(x => x.Id == local.Id)) await android.InstallApk(local, default);
            package = local.Id;
        }
        var app = (await android.Inventory(device, default)).First(x => x.Id == package);
        Console.WriteLine("PASS launchable inventory includes " + package);
        await android.Open(app, default);
        db.Save("pin", app.Key, app);
        await Task.Delay(5000);
        await Stop();
        await Task.Delay(10000);
        Test(!(await android.Running(default)).ContainsKey(device), "test AVD stopped");
        await android.Open(db.Get<AppEntry>("pin", app.Key)!, default);
        var after = await android.Running(default);
        Test(after.Count == before.Count + 1 && before.All(x => after.Contains(x)), "only selected emulator started");
        var top = await android.On(device, after[device], ["shell", "dumpsys", "activity", "activities"], default);
        Test(top.Split('\n').Any(x => x.Contains("ResumedActivity", StringComparison.OrdinalIgnoreCase) && x.Contains(app.Id + "/")), "pinned " + app.Id + " activity resumed");
    }
    finally { await Stop(); }
}
var pinned = new AppEntry("Android", "com.example", "Same", "TestA");
Test(pinned.IsVirtualApp && (pinned with {Source="Guest", Target="VM:test"}).IsVirtualApp &&
    !(pinned with {Source="Start", Target="Windows"}).IsVirtualApp, "guest inventory hides Windows host apps");
var session = new Session(db);
Test(session.Pin(pinned) != session.Pin(pinned with { Target = "TestB" }), "app pin by target");
File.WriteAllText(session.Cache, "[malformed");
session.LoadFrom("src/HazeRun/Data");
Test(session.Catalog.Errors.Count == 1 && session.Catalog.Items.Count == catalog.Items.Count, "corrupt cache fallback");
File.WriteAllText(session.Cache, "[null]");
session.LoadFrom("src/HazeRun/Data");
Test(session.Catalog.Errors.Count == 1 && session.Catalog.Items.Count == catalog.Items.Count, "invalid catalog schema fallback");
await Reject(() => new Pairing(19967, "").Request("execute", "unknown", default), "deny unsupported guest command");
await Reject(() => session.Apps.Open(pinned with { Source = "Start" }, default), "block cross-target host launch");
await Reject(() => session.Apps.Inventory("Unknown", default), "unknown target cannot start an emulator");
if (args is ["providers"])
{
    var providers = new[] { "Flathub", "macOS", "iOS", "WinGet", "F-Droid" };
    await Task.WhenAll(providers.Select(async source =>
    {
        try
        {
            var found = await session.Apps.Search(source, source == "F-Droid" ? "NewPipe" : "VLC", default);
            Console.WriteLine($"{source} · {found.Count} matches · {found.FirstOrDefault()?.Id}");
            if (found.Count == 0) Environment.ExitCode = 1;
        }
        catch (Exception ex) { Console.WriteLine(source + " · " + ex.Message); Environment.ExitCode = 1; }
    }));
}
if (args is ["download"])
{
    var image = catalog.Items.First(x => x.Edition == "alpine-virt").Image!;
    var downloader = new Transfers(db, Web.Client);
    var file = await downloader.Fetch(image, Path.Combine(root, "images"), null, default);
    Test(File.Exists(file) && db.Get<Transfer>("download", image.Sha256)?.State == "Verified", "official Alpine network transfer, signature bytes and SHA-256");
}
if (args is ["ubuntu"] or ["ubuntu", _])
{
    var image = catalog.Items.Single(x => x.Id == "ubuntu-22.04.5-live-server-amd64.iso").Image!;
    var dir = Path.GetFullPath("out/lab/ubuntu");
    Console.WriteLine($"Downloading {image.Bytes} bytes from {image.Url} into {dir}");
    long reported = 0;
    var progress = new Progress<Transfer>(t =>
    {
        if (t.Received - reported < 100L << 20) return;
        reported = t.Received;
        Console.WriteLine($"{t.State} {t.Received >> 20} MiB at {t.Speed / 1048576:F1} MiB/s");
    });
    var path = await new Transfers(db, Web.Client).Fetch(image, dir, progress, default);
    Test(File.Exists(path) && db.Get<Transfer>("download", image.Sha256)?.State == "Verified", "Ubuntu ISO and vendor SHA-256");
    if (args.Length == 2)
    {
        var manager = new Machines(db, Path.GetFullPath(args[1]), dir, new(4096, 2, 32));
        var vm = await manager.Create("Ubuntu installer", path, new(3072, 2, 32), false, false, !Host.Hypervisor(), default, verified: image);
        var start = Tools.Start(manager.Engine, [.. Machines.Arguments(vm, !vm.Tcg), "-display", "none"]);
        start.WorkingDirectory = vm.Folder;
        start.RedirectStandardInput = start.RedirectStandardOutput = true;
        using var proc = System.Diagnostics.Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var monitor = new MonitorChannel(proc.StandardOutput, proc.StandardInput);
        try
        {
            await monitor.Connect(limit.Token);
            Console.WriteLine("Review the actual installer captures in " + vm.Folder);
            for (int i = 1; i <= 12; i++)
            {
                await Task.Delay(10000, limit.Token);
                var name = $"boot-{i:D2}.png";
                await proc.StandardInput.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new
                {
                    execute = "screendump", arguments = new { filename = name, format = "png" }
                }));
                await proc.StandardInput.FlushAsync();
                while (await proc.StandardOutput.ReadLineAsync(limit.Token) is { } line)
                {
                    using var msg = System.Text.Json.JsonDocument.Parse(line);
                    if (msg.RootElement.TryGetProperty("event", out _)) continue;
                    if (!msg.RootElement.TryGetProperty("return", out _)) throw new IOException(line);
                    break;
                }
                Console.WriteLine(Path.Combine(vm.Folder, name));
            }
            await monitor.Call("system_powerdown", limit.Token);
            if (!proc.WaitForExit(15000)) await monitor.Call("quit", limit.Token);
        }
        finally { if (!proc.HasExited && !proc.WaitForExit(3000)) proc.Kill(); }
    }
}
if (args is ["worker", var enginePath, var isoFile])
{
    Environment.SetEnvironmentVariable("HAZERUN_TEST_ROOT", root);
    var prefs = new Preferences(Path.GetFullPath(enginePath), root, "", new(2048, 2, 8));
    db.Save("settings", "host", prefs);
    var manager = session.Machines;
    var test = await manager.Create("Alpine", Path.GetFullPath(isoFile), new(768, 1, 2), true, false, true, default);
    await manager.Start(test.Id, default);
    try
    {
        Test(manager.Get(test.Id).State == "Running", "QMP running");
        await Reject(() => manager.Start(test.Id, default), "duplicate launch");
        await manager.Command(test.Id, "stop", default);
        await Task.Delay(500);
        Test(manager.Get(test.Id).State == "Paused", "QMP paused");
        using var restored = new Library(root);
        await new Session(restored).Machines.Command(test.Id, "cont", default);
        await Task.Delay(500);
        Test(manager.Get(test.Id).State == "Running", "reopened library resumes VM");
        await manager.Command(test.Id, "show", default);
        await manager.Command(test.Id, "system_powerdown", default);
    }
    finally
    {
        if (manager.Get(test.Id).Active) await manager.Command(test.Id, "quit", default);
    }
}
sealed class Fixture(byte[] bytes) : HttpMessageHandler
{
    public int Offset;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        Offset = (int)req.Headers.Range!.Ranges.First().From!;
        var content = new ByteArrayContent(bytes[Offset..]);
        content.Headers.ContentRange = new(Offset, bytes.Length - 1, bytes.Length);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
    }
}
sealed class RangeFixture(byte[] bytes, bool invalid) : HttpMessageHandler
{
    public List<int> Completed { get; } = [];
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var range = req.Headers.Range!.Ranges.Single();
        int from = (int)range.From!.Value, to = (int)range.To!.Value;
        if (from == 500 + (8 << 20)) await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var content = new ByteArrayContent(bytes, from, to - from + 1);
        content.Headers.ContentRange = new(from + (invalid ? 1 : 0), to, bytes.Length);
        lock (Completed) Completed.Add(from);
        if (to == bytes.Length - 1) ready.SetResult();
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }
}
