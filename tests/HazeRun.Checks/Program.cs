using HazeRun.Core;
using System.Net;
using System.Security.Cryptography;

if (args is ["--vm-worker", var workerId])
{
    using var worker = new Library(Environment.GetEnvironmentVariable("HAZERUN_TEST_ROOT")!);
    await new Session(worker).Machines.Worker(workerId);
    return;
}
if (args is ["tls", var endpoint, var fingerprint])
{
    var port = int.Parse(endpoint);
    using var testDb = new Library(Directory.CreateTempSubdirectory("hazerun-tls-").FullName);
    testDb.Save("vm", "test", new Machine("test", "TLS", testDb.Root, null, new(512, 1, 1), true, true));
    Console.WriteLine(Pairing.Enable(testDb, "test", port, fingerprint));
    if (Console.ReadLine() != "ready") throw new Exception("TLS test not started");
    var pairing = testDb.Get<Pairing>("pair", "test")!;
    try
    {
        await (pairing with { Certificate = new string('0', 64) }).Request("ready", "", default);
        throw new Exception("Accepted untrusted helper");
    }
    catch (System.Security.Authentication.AuthenticationException) { }
    if ((await pairing.Request("list", "", default)).Single().Key != "test.desktop") throw new Exception("Wrong inventory");
    var op = Guid.NewGuid().ToString("N");
    await pairing.Request("open", "test.desktop", default, op);
    var duplicate = await pairing.Request("open", "test.desktop", default, op);
    if (duplicate["status"] != "already requested") throw new Exception("Replay accepted");
    Console.WriteLine("PASS certificate pin, DPAPI, inventory and idempotent launch over TLS");
    return;
}
if (args is ["recovery", var folderPath])
{
    try
    {
        using var migrated = new Library(folderPath);
        if (migrated.Get<string>("settings", "theme") != "Dark" || migrated.All<Machine>("vm").Single().Id != "test-vm" ||
            migrated.Get<AppEntry>("pin", "pin")?.Target != "VM:test-vm" || !migrated.HasInvalidRows ||
            migrated.All<Pairing>("pair").Count != 0) throw new Exception("Unexpected migration result");
        Console.WriteLine("Migrated");
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("newer HazeRun")) { Console.WriteLine("Newer"); }
    catch (IOException ex) when (ex.Message.Contains("locked")) { Console.WriteLine("Locked"); }
    return;
}
if (args is ["refresh-catalog", var catalogOut])
{
    var live = new Catalog();
    live.Load(catalogOut);
    await live.Refresh(catalogOut, default);
    Console.WriteLine($"Total: {live.Items.Count}, Verified downloads: {live.Items.Count(x => x.IsOneClick)}");
    Console.WriteLine(live.Summary);
    foreach (var err in live.Errors) Console.WriteLine("ERR: " + err);
    return;
}
var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hazerun-" + Guid.NewGuid().ToString("N"))).FullName;
using var db = new Library(root);
static void Test(bool pass, string name)
{
    if (!pass) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
static async Task Reject<T>(Func<Task> action, string name) where T : Exception
{
    try { await action(); }
    catch (T) { Test(true, name); return; }
    throw new Exception($"Accepted or wrong exception for {name} (expected {typeof(T).Name})");
}
db.Save("test", "'", "hello");
using (var other = new Library(root)) Test(other.Get<string>("test", "'") == "hello", "SQLite migrations, parameter binding and reopen");
using (var broken = new Library(Path.Combine(root, "broken")))
{
    broken.Save("settings", "host", new { Cap = "invalid" });
    broken.Save("vm", "bad", new { Name = "incomplete" });
    Test(broken.Get<Preferences>("settings", "host") == null && broken.All<Machine>("vm").Count == 0 && broken.HasInvalidRows, "isolate invalid settings and machines");
    Test(broken.Get<System.Text.Json.JsonElement>("vm", "bad").GetProperty("Name").GetString() == "incomplete", "retain unreadable rows");
    Diagnostics.Record(broken.Root, new IOException("test-secret /users/private"));
    Test(!Diagnostics.Report(broken.Root).Contains("test-secret"), "diagnostics exclude raw messages");
}
var host = new Host("X64", 5000, 4, 100L << 30, false, "", "");
var r = new Limits(2048, 2, 8);
await Reject<InvalidOperationException>(() => Task.Run(() => host.Check(r, [r], new(3072, 4, 10), true)), "active reservations");
await Reject<InvalidDataException>(() => Task.Run(() => Tools.Child(root, "../outside")), "path traversal");
var stale = new Machine("a", "stale", root, null, r, false, true, Pid: Environment.ProcessId, Started: 1, State: "Running");
db.Save("vm", "a", stale);
Test(!new Machines(db, "", root, r).Get("a").Active, "stale VM PID");
using (var live = System.Diagnostics.Process.GetCurrentProcess())
{
    db.Save("vm", "a", stale with { DisplayPid = live.Id, DisplayStarted = live.StartTime.ToUniversalTime().Ticks });
    var lost = new Machines(db, "", root, r);
    Test(lost.Get("a") is { Active: true, State: "Monitor unavailable" }, "surviving display remains reserved after worker loss");
    await Reject<IOException>(() => lost.Start("a", default), "refuse duplicate after monitor loss");
    db.Remove("vm", "a");
}
if (OperatingSystem.IsWindows())
{
    var sdkRoot = Path.Combine(root, "SDK with spaces");
    var bin = Directory.CreateDirectory(Path.Combine(sdkRoot, "cmdline-tools", "latest", "bin")).FullName;
    const string packageId = "system-images;android-35;google_apis;x86_64";
    File.WriteAllText(Path.Combine(bin, "sdkmanager.bat"), "@echo off\r\necho %~1\r\necho %~2\r\necho %~3\r\n");
    File.WriteAllText(Path.Combine(bin, "avdmanager.bat"), "@echo off\r\necho %~2\r\n");
    var stub = new Android(sdkRoot);
    var actual = await stub.Manager(false, [packageId], default);
    Test(actual.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries).Take(2).SequenceEqual(["--sdk_root=" + sdkRoot, packageId]), "SDK root and semicolon package survive cmd parsing");
    Test((await stub.Manager(true, ["-k", packageId], default)).Trim() == packageId, "AVD package survives cmd parsing");
    Test(Machines.Arguments(stale with { Iso = "installer.iso" }, false).Contains("order=cd"), "Play prefers installed disk over ISO");
    db.Save("vm", "p", stale with { Id = "p", Nat = true, Pid = 0 });
    using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    var secret = Pairing.Enable(db, "p", port, new string('a', 64));
    Test(db.Get<Pairing>("pair", "p")!.Key.StartsWith("dpapi:") && !db.Get<Pairing>("pair", "p")!.Key.Contains(secret), "DPAPI stored pairing");
    db.Remove("pair", "p"); db.Remove("vm", "p");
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
await Transfers.Verify(dest, media with { Sha256 = "", Sha512 = Convert.ToHexString(SHA512.HashData(bytes)) }, default);
await Reject<InvalidDataException>(() => Transfers.Verify(dest, media with { Sha512 = new string('0',128) }, default), "bad SHA-512 image rejected");
var draft = new MachineSetup("release", "Linux lab", r, false, true, false);
var recovery = Path.Combine(root, "recover");
Directory.CreateDirectory(recovery);
File.WriteAllBytes(Transfers.Destination(media, recovery) + ".partial", bytes);
try { await transfers.Fetch(media, recovery, null, new CancellationToken(true), draft); }
catch (OperationCanceledException) { }
using (var reopened = new Library(root))
{
    var paused = reopened.Get<Transfer>("download", Transfers.Id(media, recovery, draft));
    Test(paused?.State == "Paused" && paused.Setup == draft, "paused setup survives reopening");
    handler.Offset = -1;
    await transfers.Fetch(media, recovery, null, default, paused!.Setup);
    Test(handler.Offset == -1 && reopened.Get<Transfer>("download", Transfers.Id(media, recovery, draft))?.State == "Verified", "resume verification without downloading twice");
}
bytes[0] = 1; File.WriteAllBytes(dest, bytes);
await Reject<InvalidDataException>(() => transfers.Fetch(media, root, null, default), "corrupt cached ISO");
await Reject<InvalidDataException>(() => Task.Run(() => Transfers.Validate(media with { Url = "https://untrusted.invalid/b.iso" })), "untrusted mirror");
var largeBytes = new byte[(26 << 20) + 100];
new Random(42).NextBytes(largeBytes);
"CD001"u8.CopyTo(largeBytes.AsSpan(32769));
var large = media with { Bytes = largeBytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(largeBytes)) };
var prefix = Transfers.Destination(large, root) + ".partial";
File.WriteAllBytes(prefix, largeBytes[..500]);
using (var invalid = new HttpClient(new RangeFixture(largeBytes, true)))
    await Reject<InvalidDataException>(() => new Transfers(db, invalid).Fetch(large, root, null, default), "reject incorrect range offset");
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
    await Reject<IOException>(() => manager.Snap(machine.Id, false, default), "protect existing snapshot");
    await manager.Snap(machine.Id, true, default);
    var copy = await manager.Create("clone", null, machine.Resources, false, false, true, default, clone: machine);
    using (File.Open(Path.Combine(machine.Folder, ".operation"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        try { await manager.Remove(machine.Id, true, default); throw new Exception("Removed a locked machine"); }
        catch (IOException) { Test(File.Exists(machine.Disk) && manager.Get(machine.Id) == machine, "busy removal preserves records and disk"); }
    }
    var unrelated = Path.Combine(machine.Folder, "notes.txt");
    File.WriteAllText(unrelated, "unrelated");
    await manager.Remove(machine.Id, false, default);
    await manager.Attach(machine.Id, default);
    Test(manager.Get(machine.Id).FileId == machine.FileId, "reattach retained disk by identity");
    await manager.Remove(machine.Id, true, default);
    Test(!File.Exists(machine.Disk) && File.ReadAllText(unrelated) == "unrelated" && File.Exists(dest) && File.Exists(copy.Disk), "snapshot, restore, clone, deletion and user ISO preservation");
    var linked = Path.Combine(root, "linked.qcow2");
    await Tools.Run(Path.Combine(Path.GetFullPath(folder), "qemu-img.exe"), ["create", "-f", "qcow2", "-F", "qcow2", "-b", copy.Disk, linked], default);
    await Reject<InvalidDataException>(() => manager.Inspect(linked, default), "reject QCOW2 backing chain");
    var live = await manager.Create("live-only", dest, new(512, 1, 1), true, false, true, default);
    Test(db.All<Machine>("creating").All(x => x.Id != live.Id), "live VM creates no recovery row");
    await manager.Remove(live.Id, false, default);
}
var catalog = new Catalog();
catalog.Load("src/HazeRun/Data/catalog.json");
Test(catalog.Items.Count == 189 && catalog.Items.All(x => Catalog.AllowedFamilies.Contains(x.Family)), "README allowlist catalog loaded with zero obsolete families");
Test(Catalog.Merge(catalog.Items.Concat(catalog.Items)).Count == catalog.Items.Count, "duplicate records");
Test(catalog.Items.Count(x => x.Family == "BSD & Unix" && x.SubFamily == "Alternative") == 8 &&
    !catalog.Items.Any(x => x.Family == "Alternative OS"), "alternative systems appear under BSD and Unix");
Test(catalog.Items.Count(x => x.SubFamily == "Alternative" && x.IsOneClick) >= 5, "direct alternative OS downloads");
var decisions = catalog.Items.Select(Capabilities.Resolve).ToList();
Test(decisions.Count(x => x.Action == "Download & Install") == catalog.Items.Count(x => x.IsOneClick || x.Family == "Windows" || (x.Backend == "Android Emulator" && x.Family == "Android" && x.State != "source_only" && (x.Id == "aosp-emulator-images" || x.Edition != null))), "Download & Install for verified ISO, Microsoft and Android SDK targets");
var windows = catalog.Items.Where(x => x.Family == "Windows").ToArray();
Test(windows.Select(w => w.Name).Order().SequenceEqual(["Windows 10 Home", "Windows 11 Home"]) &&
    windows.All(w => w.State == "microsoft" && Capabilities.Resolve(w).Action == "Download & Install"), "Home only, Microsoft in-app flow");
Test(Android.Matching("API level 19", ["system-images/android-19/default/x86"], "x86_64").Single().EndsWith(";x86"), "legacy SDK x86 image");
Test(Catalog.VersionKey("10").CompareTo(Catalog.VersionKey("9")) > 0, "release-aware sorting");
var sampleOneClick = new Release("ubuntu-desktop", "Linux", "Ubuntu Desktop", "Ubuntu", "https://releases.ubuntu.com/", Version: "24.04", Arch: "amd64", Image: media, State: "verified_download", Status: "Supported");
Test(Catalog.Reconcile([sampleOneClick], []).Single() == sampleOneClick, "failed feed preserves prior allowlist record");
Test(Catalog.Reconcile([sampleOneClick], [sampleOneClick with { Id = "unreviewed-distro", Name = "EvilOS" }]).Count == 1, "unreviewed OS families never auto-added");
Test(ImageInspector.Inspect(dest, "Linux") is { Format: "ISO", Bootable: true, Family: "Linux" }, "ImageInspector detects bootable Linux ISO");
var badOta = Path.Combine(root, "pixel-ota.zip"); File.WriteAllBytes(badOta, new byte[1024]);
await Reject<InvalidDataException>(() => Task.Run(() => ImageInspector.Inspect(badOta, "Android")), "ImageInspector rejects unsupported OTA format");
using (var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256))
{
    var sampleData = "hazerun-catalog"u8.ToArray();
    var sig = ecdsa.SignData(sampleData, HashAlgorithmName.SHA256);
    var pubPem = ecdsa.ExportSubjectPublicKeyInfoPem();
    Test(Catalog.VerifySignature(sampleData, sig, pubPem) && !Catalog.VerifySignature("tampered"u8.ToArray(), sig, pubPem), "ECDSA catalog signature verification");
}
Test(Transfers.EstimateTime(db, 1024 * 1024 * 1024) == null, "ETA null when throughput unmeasured");
db.Save("settings", "throughput-bps", 10_000_000d);
Test(Transfers.EstimateTime(db, 100_000_000) == "~10 seconds", "ETA uses measured throughput");
Test(Capabilities.Local("QEMU", host, false).State == SetupState.Missing, "missing engine cannot be ready");
Test(!Capacity.Fits(1024L << 20, 400L << 20, 200L << 20), "combined storage margin");
using (var restoredDb = new Library(db.Backup()))
    Test(restoredDb.Get<string>("test", "'") == "hello", "consistent online backup reopens");
Test(catalog.Items.Where(x => x.Name.Contains("Windows 11")).All(x => x.Route is "Hyper-V" or "Details"), "Windows 11 protected route");
Test(!Machines.Arguments(stale, false).Any(arg => arg.Contains("hostfwd") || arg.Contains("virtfs")), "no implicit sharing");
await Reject<InvalidDataException>(() => Task.Run(() => Android.Name("bad;name")), "invalid package identifier");
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    int count = catalog.Items.Count;
    try { await catalog.Refresh(Path.Combine(root, "test.json"), cancelled.Token); } catch (OperationCanceledException) { }
    Test(catalog.Items.Count == count, "offline refresh keeps prior records");
}
if (args is ["android", var sdk, var device] && Environment.GetEnvironmentVariable("HAZERUN_SMOKE") == "1" && System.Text.RegularExpressions.Regex.IsMatch(device, "^HazeRunTest_[a-f0-9]{32}$"))
{
    var android = new Android(sdk, true, db);
    if (Environment.GetEnvironmentVariable("HAZERUN_TEST_IMAGE") is { Length: > 0 } packageToCreate)
    {
        await android.Create(device, packageToCreate, default);
        Test(db.Ids("avd").Contains(device), "Android device registered in My Machines");
    }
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
string[] packages = ["system-images;android-31;default;x86_64", "system-images;android-32;default;x86_64",
    "system-images;android-37.0;google_apis;x86_64", "system-images;android-37.2;google_apis;x86_64", "system-images;android-37.2;default;arm64-v8a"];
Test(Android.Matching("API level 31", packages, "x86_64").Single() == packages[0] && Android.Matching("API level 32", packages, "x86_64").Single() == packages[1], "exact Android 12 API");
Test(Android.Matching("API level 37.2", packages, "x86_64").Single() == packages[3] && !Android.Matching("API level 36", packages, "x86_64").Any(), "minor API and ABI, no substitution");
Test(Android.Matching("API level 15, NDK 8", ["system-images/android-15/google_apis/x86_64"], "x86_64").Single() == "system-images;android-15;google_apis;x86_64", "slash-format Android package and NDK suffix");
foreach (var hostName in new[] { "cdimage.debian.org", "geo.mirror.pkgbuild.com", "mirrors.edge.kernel.org", "dl.rockylinux.org", "repo.almalinux.org", "download.freebsd.org" })
    Transfers.Validate(new($"https://{hostName}/test.iso", 1024, new string('a', 64), $"https://{hostName}/sums"));
Test(true, "official Linux and BSD mirror allowlist");
Test(!Android.Foreground("mResumedActivity: ActivityRecord{123 u0 other.com.app/.Main t20}", "com.app/.Main") &&
    Android.Foreground("mResumedActivity: ActivityRecord{123 u0 com.app/.Main t20}", "com.app/com.app.Main"), "exact resumed Android component");
var pinned = new AppEntry("Android", "com.example", "Same", "TestA");
Test(pinned.IsVirtualApp && (pinned with {Source="Guest", Target="VM:test"}).IsVirtualApp &&
    !(pinned with {Source="Start", Target="Windows"}).IsVirtualApp, "guest inventory hides Windows host apps");
var session = new Session(db);
var legacy = new AppEntry("Start", "legacy", "legacy", "Windows");
db.Save("pin", Session.PinId(legacy), legacy);
try { session.ResolvePin(Session.PinId(legacy)); throw new Exception("Host pin resolved"); }
catch (IOException ex) when (ex.Message.StartsWith("Shortcut unavailable")) { Test(true, "legacy shortcut blocked"); }
Test(Transfers.Id(media, root, draft with {DraftId="A"}) != Transfers.Id(media, root, draft with {DraftId="B"}) &&
    Transfers.Id(media, root, draft) != Transfers.Id(media, recovery, draft), "transfer IDs separate destination and draft");
var sampleShow = "Found QEMU [SoftwareFreedomConservancy.QEMU]\r\nVersion: 11.2.0\r\nPublisher: QEMU Community\r\nLicense: GPL-2.0\r\nLicense Url: https://wiki.qemu.org/License\r\n  Installer SHA256: 43314f79211c787b33cbee2647fd7dadeb95d805643c34613279663177a1e64a\r\n";
var parsedPkg = WingetSetup.ParseShow("SoftwareFreedomConservancy.QEMU", sampleShow);
Test(parsedPkg is { Version: "11.2.0", Publisher: "QEMU Community", License: "GPL-2.0" } && parsedPkg.Sha256.Length == 64, "parse WinGet metadata");
await Reject<InvalidDataException>(() => Task.Run(() => WingetSetup.ParseShow("Other.Package", sampleShow)), "reject mismatched WinGet ID");
var sampleSdkXml = "<sdk-repository><remotePackage path=\"cmdline-tools;latest\"><revision><major>24</major><minor>0</minor></revision><archives><archive><host-os>windows</host-os><complete><size>148405829</size><checksum type=\"sha1\">967ec3b35648fec8bb5720e2745b04073767a1ce</checksum><url>commandlinetools-win-17093898_latest.zip</url></complete></archive></archives></remotePackage></sdk-repository>";
var parsedSdk = SdkRepository.ParseCommandLineTools(sampleSdkXml);
Test(parsedSdk is { Revision: "24.0", Size: 148405829, Sha1: "967ec3b35648fec8bb5720e2745b04073767a1ce" } && parsedSdk.Url.StartsWith(SdkRepository.BaseUrl), "parse Android SDK manifest");
await Reject<InvalidDataException>(() => Task.Run(() => SdkRepository.ParseCommandLineTools(sampleSdkXml.Replace("commandlinetools-win-17093898_latest.zip", "evil.zip"))), "reject unexpected SDK archive name");
var zipOk = Path.Combine(root, "sdk-ok.zip");
using (var z = System.IO.Compression.ZipFile.Open(zipOk, System.IO.Compression.ZipArchiveMode.Create))
{
    using var w = new StreamWriter(z.CreateEntry("cmdline-tools/bin/sdkmanager.bat").Open());
    w.Write("@echo ok");
}
var extractDir = Path.Combine(root, "sdk-extract");
SdkRepository.ExtractSafe(zipOk, extractDir);
Test(File.Exists(Path.Combine(extractDir, "bin", "sdkmanager.bat")), "safe SDK zip extraction strips top folder");
var zipBad = Path.Combine(root, "sdk-bad.zip");
using (var z = System.IO.Compression.ZipFile.Open(zipBad, System.IO.Compression.ZipArchiveMode.Create))
{
    using var w = new StreamWriter(z.CreateEntry("cmdline-tools/../escape.txt").Open());
    w.Write("bad");
}
await Reject<InvalidDataException>(() => Task.Run(() => SdkRepository.ExtractSafe(zipBad, Path.Combine(root, "sdk-bad"))), "reject zip traversal");
try { Capacity.Whole(double.NaN); throw new Exception("Accepted NaN"); }
catch (ArgumentException ex) when (ex.Message == "Enter a positive whole number.") { Test(true, "reject nonfinite resources"); }
Test(session.Pin(pinned) != session.Pin(pinned with { Target = "TestB" }), "app pin by target");
File.WriteAllText(session.Cache, "[malformed");
session.LoadFrom("src/HazeRun/Data");
Test(session.Catalog.Errors.Count == 1 && session.Catalog.Items.Count == catalog.Items.Count, "corrupt cache fallback");
File.WriteAllText(session.Cache, "[null]");
session.LoadFrom("src/HazeRun/Data");
Test(session.Catalog.Errors.Count == 1 && session.Catalog.Items.Count == catalog.Items.Count, "invalid catalog schema fallback");
await Reject<InvalidOperationException>(() => new Pairing(19967, "").Request("execute", "unknown", default), "deny unsupported guest command");
await Reject<InvalidOperationException>(() => session.Apps.Open(pinned with { Source = "Start" }, default), "block cross-target host launch");
await Reject<InvalidOperationException>(() => session.Apps.Inventory("Unknown", default), "unknown target cannot start an emulator");
if (args is ["providers"])
{
    var providers = new[] { "Flathub", "WinGet", "F-Droid" };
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
if (args is ["create-avd", var sdkHome])
{
    var isolatedHome = Directory.CreateDirectory(Path.Combine(root, "android")).FullName;
    Environment.SetEnvironmentVariable("ANDROID_USER_HOME", isolatedHome);
    Environment.SetEnvironmentVariable("ANDROID_AVD_HOME", Directory.CreateDirectory(Path.Combine(isolatedHome, "avd")).FullName);
    Environment.SetEnvironmentVariable("ANDROID_EMULATOR_HOME", isolatedHome);
    var runtime = new Android(sdkHome, true, db);
    var package = runtime.Images().First(p => p.EndsWith(";x86_64"));
    var target = "HazeRunTest_" + Guid.NewGuid().ToString("N");
    await runtime.Create(target, package, default);
    Test(db.Ids("avd").Contains(target) && runtime.ImageOf(target) == package && (await runtime.Devices(default)).Contains(target), "SDK creates and registers isolated playable AVD");
}
if (args is ["sdk-list", var sdkFolder])
{
    var packagesLive = await new Android(sdkFolder).Available(default);
    foreach (var release in catalog.Items.Where(r => r.Family == "Android" && r.Edition != null && Capabilities.Resolve(r).Target == "SDK"))
        Test(Android.Matching(release.Edition, packagesLive, "x86_64").Any(), release.Name + " official SDK image");
}
if (args is ["install-alpine", var engineDir, var alpineIso])
{
    var image = catalog.Items.Single(r => r.Id == "alpine-linux").Image!;
    var manager = new Machines(db, engineDir, root, new(4096, 2, 8));
    var vm = await manager.Create("Alpine", alpineIso, new(1024, 2, 4), false, true, !Host.Hypervisor(), default,
        verified: image, alpinePassword: Guid.NewGuid().ToString("N"));
    Test(vm.Iso == null && File.Exists(vm.Disk) && manager.Get(vm.Id).FileId != null, "Alpine installed and detached " + vm.Disk);
}
var sdkManifest = """
    <repository><remotePackage path="system-images;android-30;google_apis;x86_64"><channelRef ref="channel-0"/>
    <archives><archive><complete><size>1438186618</size><checksum type="sha1">6ae21030eaadc041078444d3798e4b399f3e787d</checksum></complete></archive></archives>
    </remotePackage></repository>
    """;
var api30 = AndroidDownload.Parse(sdkManifest).Single();
var sdkStage = Directory.CreateDirectory(Path.Combine(root, ".sdk", "arch")).FullName;
using (var writing = File.Create(Path.Combine(sdkStage, api30.Checksum + ".part"), 4096, FileOptions.None))
{
    writing.SetLength(100);
    Test(api30.Received(root) == 0, "locked SDK staging file handled");
}
Test(api30.Received(root) == 100, "Android byte count from matching archive");
Test(!AndroidDownload.Parse(sdkManifest.Replace("channel-0", "channel-1")).Any(), "preview package excluded");
var sampleZip = Path.Combine(root, "guest.zip");
using (var zip = System.IO.Compression.ZipFile.Open(sampleZip, System.IO.Compression.ZipArchiveMode.Create))
{
    using var stream = zip.CreateEntry("folder/test.iso").Open();
    stream.Write(bytes);
}
var zipMedia = new Media("https://www.ibiblio.org/guest.zip", new FileInfo(sampleZip).Length,
    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sampleZip))), "https://www.ibiblio.org/test");
var unpacked = await IsoArchive.Prepare(sampleZip, zipMedia, default);
await IsoArchive.VerifyAttached(unpacked.Path, zipMedia, unpacked.Hash, default);
await Reject<InvalidDataException>(() => IsoArchive.VerifyAttached(unpacked.Path, zipMedia, "wrong", default), "changed extracted image rejected");
if (args is ["sdk-progress", var installedSdk])
{
    var liveArchive = await AndroidDownload.Find("API level 30", "x86_64", default) ?? throw new Exception("Missing Android 11 download");
    Test(liveArchive.Package == api30.Package, "Google Android 11 image");
    Console.WriteLine($"SDK progress {liveArchive.Received(installedSdk)} / {liveArchive.Bytes}");
}
if (args is ["test-archive", var releaseId, var archivePath])
{
    var archived = catalog.Items.Single(c => c.Id == releaseId).Image!;
    var ready = await IsoArchive.Prepare(Path.GetFullPath(archivePath), archived, default);
    await IsoArchive.VerifyAttached(ready.Path, archived, ready.Hash, default);
    Console.WriteLine("PASS verified boot ISO " + ready.Path);
}
if (args is ["probe-media"])
{
    await Parallel.ForEachAsync(catalog.Items.Where(r => r.IsOneClick), new ParallelOptions { MaxDegreeOfParallelism = 5 }, async (release, token) =>
    {
        try
        {
            var image = release.Image!;
            using var response = await Web.MediaResponse(Web.Client, HttpMethod.Get, image.Url, new(0, 0), token);
            response.EnsureSuccessStatusCode();
            Test((response.Content.Headers.ContentRange?.Length ?? response.Content.Headers.ContentLength) == image.Bytes, release.Id + " published size");
        }
        catch (Exception e) { Console.WriteLine($"FAIL {release.Id} {e.Message}"); Environment.ExitCode = 1; }
    });
}
if (args is ["download"])
{
    var image = catalog.Items.First(x => x.Id == "alpine-linux").Image!;
    var downloader = new Transfers(db, Web.Client);
    var file = await downloader.Fetch(image, Path.Combine(root, "images"), null, default);
    Test(File.Exists(file) && db.All<Transfer>("download").Single(t => t.Image == image).State == "Verified", "official Alpine network transfer, signature bytes and SHA-256");
}
if (args is ["ubuntu"] or ["ubuntu", _])
{
    var image = catalog.Items.Single(x => x.Id == "ubuntu-server").Image!;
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
    Test(File.Exists(path) && db.All<Transfer>("download").Single(t => t.Image == image).State == "Verified", "Ubuntu ISO and vendor SHA-256");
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
        await Reject<IOException>(() => manager.Start(test.Id, default), "duplicate launch");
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
