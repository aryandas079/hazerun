using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace HazeRun.Core;

public record Machine(string Id, string Name, string Folder, string? Iso, Limits Resources, bool Nat, bool Tcg,
    string Profile = "Linux", int Pid = 0, long Started = 0, string State = "Stopped", string? Error = null, Media? Verified = null,
    int DisplayPid = 0, long DisplayStarted = 0, string? ApprovedRoot = null, string? FileId = null, string? SessionId = null, string? ExtractedSha256 = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Disk => Tools.Child(Folder, "disk.qcow2");
    [System.Text.Json.Serialization.JsonIgnore]
    public string Pipe => "HazeRun-" + Id + SessionId;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool WorkerAlive => Pid > 0 && Machines.Alive(Pid, Started);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Active => WorkerAlive || (DisplayPid > 0 && Machines.Alive(DisplayPid, DisplayStarted));
}

public sealed class Machines(Library db, string runtime, string storage, Limits limits)
{
    string ImageTool => Path.Combine(runtime, "qemu-img.exe");
    public string Engine => Path.Combine(runtime, "qemu-system-x86_64.exe");
    public List<Machine> List() => db.All<Machine>("vm").Select(m =>
    {
        if (m.WorkerAlive) return m;
        if (m.Pid == 0 && m.DisplayPid == 0 && m.State != "Starting") return m;
        if (m.Active) return m with { State = "Monitor unavailable", Error = "Shut down from the guest display before restarting." };
        return m with { Pid = 0, DisplayPid = 0, State = "Stopped", Error = m.Error ?? "Session ended. Check disk and runtime before restarting." };
    }).ToList();
    public Machine Get(string id) => List().SingleOrDefault(m => m.Id == id)
        ?? throw new IOException("Machine no longer available. Refresh the library.");
    public static bool Alive(int pid, long started)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == started; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
    public static void ValidateIso(string path)
    {
        if (!path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Select a local ISO image.");
        CheckSignature(path);
    }
    internal static void CheckSignature(string path)
    {
        using var s = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[5];
        for (int n = 16; n < 32; n++)
        {
            s.Position = n * 2048 + 1;
            if (s.Read(magic) == 5 && (magic.SequenceEqual("CD001"u8) || magic.SequenceEqual("BEA01"u8))) return;
        }
        throw new InvalidDataException("No ISO 9660 or UDF signature. Check the selected image.");
    }
    static FileStream Lock(string root) => File.Open(Tools.Child(root, ".operation"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    void Check(Limits r, bool allocate = false, string? folder = null) => Host.Probe(runtime, folder ?? storage).Check(r, List().Where(x => x.Active).Select(x => x.Resources), limits, allocate);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, [Out] uint[] info);

    static string Identity(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        return Identity(file.SafeFileHandle);
    }

    static string Identity(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Disk management requires Windows.");
        var info = new uint[13];
        if (!GetFileInformationByHandle(handle, info) || info[10] != 1 || (info[0] & (uint)FileAttributes.ReparsePoint) != 0)
            throw new IOException("Cannot establish exclusive disk identity.");
        return $"{info[7]:X8}-{info[11]:X8}{info[12]:X8}";
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int kind, ref int data, uint size);

    static void DeleteOwned(Machine m)
    {
        // DELETE | FILE_READ_ATTRIBUTES, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT.
        // Verify and dispose the same object, even if its directory is renamed.
        using var handle = CreateFileW(m.Disk, 0x10080, 0, 0, 3, 0x00200000, 0);
        int delete = 1;
        if (handle.IsInvalid || Identity(handle) != m.FileId || !SetFileInformationByHandle(handle, 4, ref delete, sizeof(int)))
            throw new IOException("Could not remove the recognized disk. Files retained for review.");
    }

    static void Owned(Machine m)
    {
        if (m.ApprovedRoot == null || !Guid.TryParseExact(m.Id, "N", out _) ||
            Tools.Child(m.ApprovedRoot, m.Id) != m.Folder || m.FileId == null || Identity(m.Disk) != m.FileId)
            throw new IOException("Disk identity changed or unknown. Review the original disk before making changes.");
    }
    Machine Locked(Machine before)
    {
        var m = db.Get<Machine>("vm", before.Id);
        if (m == null || m.Folder != before.Folder || m.Id != before.Id) throw new IOException("Machine changed. Refresh the library.");
        if (m.Active) throw new IOException("Stop the VM first.");
        return m;
    }
    void Forget(Machine m, bool retain)
    {
        db.Transaction(() =>
        {
            if (retain) db.Save("detached", m.Id, m);
            foreach (var pin in db.All<AppEntry>("pin").Where(a => a.Target == "VM:" + m.Id))
                db.Remove("pin", Session.PinId(pin));
            db.Remove("pair", m.Id);
            db.Remove("vm", m.Id);
            db.Remove("deleting", m.Id);
        });
    }
    public void Recover()
    {
        foreach (var m in db.All<Machine>("deleting"))
        {
            try
            {
                using var held = Lock(m.Folder);
                if (db.Get<Machine>("deleting", m.Id) == null) continue;
                if (!File.Exists(m.Disk) && Directory.Exists(m.Folder) && db.Get<Machine>("vm", m.Id) is { Active: false } current && current == m) Forget(m, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Record(db.Root, ex); }
        }
    }
    public async Task RecoverCreation(string id, CancellationToken ct)
    {
        var pending = db.Get<Machine>("creating", id) ?? throw new IOException("Refresh the machine list.");
        using var held = Lock(pending.Folder);
        if (pending.ApprovedRoot == null || Tools.Child(pending.ApprovedRoot, id) != pending.Folder ||
            db.Get<Machine>("creating", id) != pending || db.Get<Machine>("vm", id) != null)
            throw new IOException("Machine registration changed. Refresh and try again.");
        await Inspect(pending.Disk, ct);
        await Tools.Run(ImageTool, ["check", "-f", "qcow2", pending.Disk], ct, 180);
        var recovered = pending with { FileId = Identity(pending.Disk) };
        db.Transaction(() =>
        {
            db.Save("detached", id, recovered);
            db.Remove("creating", id);
        });
    }
    public async Task Attach(string id, CancellationToken ct)
    {
        var m = db.Get<Machine>("detached", id) ?? throw new IOException("Refresh the library.");
        using var held = Lock(m.Folder);
        Owned(m);
        await Inspect(m.Disk, ct);
        db.Transaction(() =>
        {
            if (db.Get<Machine>("vm", id) != null || db.Get<Machine>("detached", id) != m ||
                List().Any(x => x.FileId == m.FileId)) throw new IOException("Disk already attached or changed.");
            db.Save("vm", id, m with { Pid = 0, DisplayPid = 0, State = "Stopped" });
            db.Remove("detached", id);
        });
    }

    public async Task<Machine> Create(string name, string? iso, Limits resources, bool live, bool nat, bool tcg, CancellationToken ct, string profile = "Linux", Machine? clone = null, Media? verified = null, string? alpinePassword = null)
    {
        string? extractedSha256 = null;
        if (iso != null && verified is { Archived: true })
            (iso, extractedSha256) = await IsoArchive.Prepare(iso, verified, ct);
        if (iso != null) ValidateIso(iso);
        if (name.Trim().Length is 0 or > 80) throw new ArgumentException("Choose a machine name up to 80 characters.");
        if (live && iso == null) throw new ArgumentException("Live boot needs an ISO.");
        if (clone == null && iso == null) throw new ArgumentException("Choose installation media.");
        if (!File.Exists(Engine)) throw new IOException("Choose the QEMU folder in Settings.");
        Check(resources, !live);
        string id = Guid.NewGuid().ToString("N");
        var dir = Tools.Child(storage, id);
        if (Directory.Exists(dir)) throw new IOException("Machine folder already exists.");
        var m = new Machine(id, name.Trim(), dir, iso, resources, nat, tcg, live ? "Live" : profile, Verified: verified, ExtractedSha256: extractedSha256, ApprovedRoot: Path.GetFullPath(storage));
        if (!live) db.Save("creating", id, m);
        Directory.CreateDirectory(dir);
        using var destination = Lock(dir);
        if (File.Exists(m.Disk)) throw new IOException("Destination already exists.");
        Check(resources, !live);
        if (clone != null)
        {
            using var held = Lock(clone.Folder);
            clone = Locked(clone);
            await Offline(clone, ct);
            await Tools.Run(ImageTool, ["convert", "-f", "qcow2", "-O", "qcow2", clone.Disk, m.Disk], ct, 3600);
        }
        else if (!live) await Tools.Run(ImageTool, ["create", "-f", "qcow2", m.Disk, $"{resources.Disk}G"], ct);
        if (alpinePassword != null)
        {
            if (clone != null || live || !nat) throw new InvalidOperationException("Alpine setup requires a new networked VM.");
            await AlpineInstaller.Install(Engine, m, alpinePassword, ct);
            m = m with { Iso = null, Verified = null };
        }
        if (!live)
        {
            await Inspect(m.Disk, ct);
            m = m with { FileId = Identity(m.Disk) };
            db.Save("detached", id, m);
        }
        db.Transaction(() =>
        {
            db.Save("vm", m.Id, m);
            db.Remove("creating", id);
            db.Remove("detached", id);
        });
        return m;
    }

    public async Task Inspect(string disk, CancellationToken ct)
    {
        // Reject external files before even asking qemu-img to parse the image.
        using (var file = File.OpenRead(disk))
        {
            byte[] header = new byte[104];
            file.ReadExactly(header);
            if (!header.AsSpan(0, 4).SequenceEqual(new byte[] { 81, 70, 73, 251 }) ||
               header[7] is not (2 or 3) || header[4] != 0 || header[5] != 0 || header[6] != 0 ||
               header.AsSpan(8, 12).IndexOfAnyExcept((byte)0) >= 0 ||
               (header[7] == 3 && (header[79] & 4) != 0))
                throw new InvalidDataException("Expected a standalone QCOW2 disk without backing or external data.");
        }
        var raw = await Tools.Run(ImageTool, ["info", "--output=json", "-f", "qcow2", disk], ct);
        using var json = JsonDocument.Parse(raw);
        if (json.RootElement.TryGetProperty("backing-filename", out _) || raw.Contains("\"data-file\""))
            throw new InvalidDataException("External disk dependencies are not supported.");
    }
    async Task Offline(Machine m, CancellationToken ct)
    {
        if (Get(m.Id).Active) throw new InvalidOperationException("Shut down this machine first.");
        if (!File.Exists(m.Disk)) throw new IOException("This machine has no persistent disk.");
        if (m.FileId != null) Owned(m);
        await Inspect(m.Disk, ct);
    }
    public async Task Snap(string id, bool restore, CancellationToken ct)
    {
        var m = Get(id);
        using var held = Lock(m.Folder);
        m = Locked(m);
        await Offline(m, ct);
        var listing = await Tools.Run(ImageTool, ["snapshot", "-l", m.Disk], ct);
        if (!restore && listing.Contains("HazeRun")) throw new IOException("A snapshot already exists. Restore it or clone this disk to make a separate checkpoint.");
        if (restore && !listing.Contains("HazeRun")) throw new IOException("No HazeRun snapshot exists.");
        db.Save("checkpoint", id, restore ? "Restoring" : "Creating");
        await Tools.Run(ImageTool, ["snapshot", restore ? "-a" : "-c", "HazeRun", m.Disk], ct, 300);
        await Inspect(m.Disk, ct);
        db.Remove("checkpoint", id);
    }
    public void Rename(string id, string newName)
    {
        var trimmed = newName.Trim();
        if (trimmed.Length is 0 or > 80) throw new ArgumentException("Choose a machine name up to 80 characters.");
        var m = Get(id);
        using var held = Lock(m.Folder);
        m = Locked(m);
        db.Save("vm", id, m with { Name = trimmed });
    }
    public async Task<string> Export(string id, string targetFolder, CancellationToken ct)
    {
        var m = Get(id);
        using var held = Lock(m.Folder);
        m = Locked(m);
        await Offline(m, ct);
        Directory.CreateDirectory(targetFolder);
        var safeName = string.Concat(m.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
        if (safeName.Length == 0) safeName = m.Id;
        var dest = Tools.Child(targetFolder, $"{safeName}-{m.Id[..8]}.qcow2");
        if (File.Exists(dest)) throw new IOException("Export file already exists. Choose another folder.");
        await Tools.Run(ImageTool, ["convert", "-f", "qcow2", "-O", "qcow2", m.Disk, dest], ct, 3600);
        return dest;
    }
    public void Change(string id, Limits r, bool eject, bool? tcg = null)
    {
        var m = Get(id);
        using var held = Lock(m.Folder);
        m = Locked(m);
        if (m.Active || eject && !File.Exists(m.Disk)) throw new IOException("Stop the VM first. Live machines need their ISO.");
        Check(r, folder: m.Folder);
        db.Save("vm", id, m with { Resources = r with { Disk = m.Resources.Disk }, Iso = eject ? null : m.Iso, Tcg = tcg ?? m.Tcg });
    }
    public async Task Remove(string id, bool disk, CancellationToken ct)
    {
        var m = Get(id);
        using var held = Lock(m.Folder);
        m = Locked(m);
        if (disk)
        {
            await Offline(m, ct);
            if (List().Any(x => x.Id != id && (x.FileId == m.FileId || x.Disk.Equals(m.Disk, StringComparison.OrdinalIgnoreCase))))
                throw new IOException("Disk is referenced by another machine.");
            ct.ThrowIfCancellationRequested();
            Owned(m);
            db.Save("deleting", id, m);
            DeleteOwned(m);
        }
        Forget(m, !disk && m.FileId != null);
    }
    public static string[] Arguments(Machine m, bool whpx, int? pairPort = null, string diskCache = "writeback")
    {
        var cache = diskCache is "writeback" or "writethrough" or "none" ? diskCache : "writeback";
        List<string> args = ["-name",m.Name + " - HazeRun","-machine","pc","-accel",whpx?"whpx":"tcg",
            "-cpu",whpx?"qemu64":"max","-m",m.Resources.Ram.ToString(),"-smp",m.Resources.Cores.ToString(),
            "-qmp","stdio","-monitor","none","-serial","none","-nic",m.Nat?"user,model=e1000"+(pairPort.HasValue?$",hostfwd=tcp:127.0.0.1:{pairPort}-:19967":""):"none",
            "-usb","-device","usb-tablet","-device","usb-kbd","-vga","std","-boot",m.Iso==null?"order=c":"order=cd"];
        if (File.Exists(m.Disk)) args.AddRange(["-drive", "file=" + m.Disk.Replace(",", ",,") + $",format=qcow2,if=ide,cache={cache},aio=threads"]);
        if (m.Iso != null) args.AddRange(["-drive", "file=" + m.Iso.Replace(",", ",,") + ",media=cdrom,readonly=on,format=raw,if=ide,index=2"]);
        return args.ToArray();
    }
    public async Task Start(string id, CancellationToken ct)
    {
        using (var gate = Lock(db.Root))
        {
            var m = Get(id);
            using var held = Lock(m.Folder);
            m = Locked(m);
            Check(m.Resources, folder: m.Folder);
            if (m.FileId != null) Owned(m);
            if (m.Iso != null) ValidateIso(m.Iso);
            if (m.Iso != null && m.Verified != null) await IsoArchive.VerifyAttached(m.Iso, m.Verified, m.ExtractedSha256, ct);
            if (File.Exists(m.Disk)) await Inspect(m.Disk, ct);
            else if (m.Iso == null || m.Profile != "Live") throw new IOException("Machine disk missing. Restore the original disk first.");
            if (!File.Exists(Engine)) throw new IOException("Choose the QEMU folder in Settings.");
            ct.ThrowIfCancellationRequested();
            m = m with { SessionId = Guid.NewGuid().ToString("N"), State = "Starting", Pid = 0, DisplayPid = 0 };
            db.Save("vm", id, m);
            var launch = Tools.Start(Environment.ProcessPath!, ["--vm-worker", id]);
            launch.Environment["HAZERUN_HOME"] = db.Root;
            launch.Environment["HAZERUN_SESSION"] = m.SessionId;
            using var child = Process.Start(launch)!;
            db.Save("vm", id, m with { Pid = child.Id, Started = child.StartTime.ToUniversalTime().Ticks, State = "Starting", Error = null });
        }
        for (int i = 0; i < 200; i++)
        {
            await Task.Delay(150, ct);
            var current = Get(id);
            if (current.State == "Running") return;
            if (!current.Active) throw new IOException(current.Error ?? "QEMU stopped.");
        }
        throw new TimeoutException("VM startup still pending. Check My Machines.");
    }
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetWindowText(IntPtr hwnd, string text);
    public static void SetTitle(Process process, string title)
    {
        try
        {
            process.Refresh();
            var hwnd = process.MainWindowHandle;
            if (hwnd != IntPtr.Zero) SetWindowText(hwnd, title);
        }
        catch { }
    }
    public static void Focus(Process process)
    {
        process.Refresh();
        var hwnd = process.MainWindowHandle;
        if (hwnd == IntPtr.Zero) throw new IOException("Waiting for display. Try Show display again.");
        ShowWindowAsync(hwnd, 9);
        SetForegroundWindow(hwnd);
    }
    public async Task<string> Command(string id, string command, CancellationToken ct)
    {
        var m = Get(id);
        if (!m.Active) throw new IOException("Machine is stopped.");
        if (m.State == "Monitor unavailable")
        {
            if (command != "show" || !Alive(m.DisplayPid, m.DisplayStarted))
                throw new IOException("Monitor unavailable. Shut down from the guest display.");
            using var display = Process.GetProcessById(m.DisplayPid);
            Focus(display);
            return "OK";
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(7000);
        using var pipe = new NamedPipeClientStream(".", m.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        using var writer = new StreamWriter(pipe) { AutoFlush = true };
        using var reader = new StreamReader(pipe, leaveOpen: true);
        await writer.WriteLineAsync(command);
        var result = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("Session closed.");
        if (result.StartsWith("!")) throw new IOException(result[1..]);
        return result;
    }

    // Own QMP for the life of the machine, independently of the foreground WinUI window.
    public async Task Worker(string id)
    {
        for (int i = 0; i < 100 && Get(id).Pid != Environment.ProcessId; i++) await Task.Delay(100);
        var m = Get(id);
        if (m.Pid != Environment.ProcessId || m.SessionId != Environment.GetEnvironmentVariable("HAZERUN_SESSION")) return;
        string? error = null;
        Process? p = null;
        Task<string>? stderr = null;
        try
        {
            var accel = await Tools.Run(Engine, ["-accel", "help"], default);
            bool whpx = !m.Tcg && Host.Hypervisor() && RuntimeInformation.OSArchitecture == Architecture.X64 && accel.Contains("whpx");
            if (!whpx && !m.Tcg) throw new IOException("WHPX unavailable. Select slower TCG in Edit resources.");
            using var media = m.Iso == null ? null : File.OpenRead(m.Iso);
            if (m.Verified != null && m.Iso != null) await IsoArchive.VerifyAttached(m.Iso, m.Verified, m.ExtractedSha256, default);
            if (m.FileId != null) Owned(m);
            var hwCache = db.Get<HardwareProfile>("settings", "hardware")?.DiskCache ?? "writeback";
            var info = Tools.Start(Engine, Arguments(m, whpx, db.Get<Pairing>("pair", id) is { Certificate: not null } pair ? pair.Port : null, hwCache));
            info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
            info.WorkingDirectory = runtime;
            p = Process.Start(info)!;
            stderr = Tools.ReadBounded(p.StandardError);
            m = m with { DisplayPid = p.Id, DisplayStarted = p.StartTime.ToUniversalTime().Ticks };
            db.Save("vm", id, m);
            using var life = new CancellationTokenSource();
            var exit = p.WaitForExitAsync();
            _ = exit.ContinueWith(_ => life.Cancel(), TaskContinuationOptions.ExecuteSynchronously);
            var qmp = new MonitorChannel(p.StandardOutput, p.StandardInput);
            qmp.Event += name =>
            {
                if (name is "SHUTDOWN" or "RESET" or "GUEST_PANICKED" or "BLOCK_IO_ERROR")
                {
                    db.Save("event", id + "-" + Guid.NewGuid().ToString("N"), name);
                    db.Save("last-event", id, name);
                    if (name is "GUEST_PANICKED" or "BLOCK_IO_ERROR")
                    {
                        m = m with { Error = name };
                        db.Save("vm", id, m);
                    }
                }
            };
            await qmp.Connect(life.Token);
            while (!p.HasExited)
            {
                var status = await qmp.Call("query-status", life.Token);
                string state = status.GetProperty("status").GetString() switch { "running" => "Running", "paused" => "Paused", var s => s ?? "Unknown" };
                if (state != m.State) { m = m with { State = state }; db.Save("vm", id, m); }
                using var pipe = new NamedPipeServerStream(m.Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                tick.CancelAfter(1800);
                try
                {
                    await pipe.WaitForConnectionAsync(tick.Token);
                    using var reader = new StreamReader(pipe);
                    using var writer = new StreamWriter(pipe) { AutoFlush = true };
                    var cmd = await reader.ReadLineAsync(tick.Token);
                    try
                    {
                        if (cmd == "show") Focus(p);
                        else if (cmd is "stop" or "cont" or "system_reset" or "system_powerdown" or "quit")
                            await qmp.Call(cmd, life.Token);
                        else throw new IOException("Unknown machine action.");
                        await writer.WriteLineAsync("OK");
                    }
                    catch (IOException ex) { await writer.WriteLineAsync("!" + ex.Message); }
                }
                catch (OperationCanceledException) when (!life.IsCancellationRequested) { }
                catch (IOException) when (!p.HasExited) { }
            }
            if (p.ExitCode != 0) error = await stderr;
        }
        catch (Exception ex)
        {
            if (p != null && !p.HasExited)
            {
                // Losing the monitor must never force power off a live user's disk.
                db.Save("vm", id, m with { State = "Monitor unavailable", Error = "Use the QEMU window to shut down the guest." });
                await p.WaitForExitAsync();
            }
            if (p == null || p.ExitCode != 0) error = ex.Message;
        }
        finally
        {
            var finalError = error != null
                ? "QEMU exited unexpectedly. Check firmware, acceleration, disk and port availability."
                : m.Error is "GUEST_PANICKED" or "BLOCK_IO_ERROR" ? m.Error : null;
            p?.Dispose();
            db.Save("vm", id, m with { Pid = 0, Started = 0, DisplayPid = 0, DisplayStarted = 0, State = "Stopped", Error = finalError });
        }
    }
}

public sealed class MonitorChannel(StreamReader input, StreamWriter output)
{
    public event Action<string>? Event;
    public async Task Connect(CancellationToken ct)
    {
        if (!(await input.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(15)) ?? "").Contains("\"QMP\""))
            throw new IOException("No QMP greeting. Check firmware and acceleration.");
        await Call("qmp_capabilities", ct);
    }
    public async Task<JsonElement> Call(string command, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(10000);
        await output.WriteLineAsync(JsonSerializer.Serialize(new { execute = command }));
        await output.FlushAsync();
        while (await input.ReadLineAsync(timeout.Token) is string line)
        {
            using var msg = JsonDocument.Parse(line);
            if (msg.RootElement.TryGetProperty("event", out var e)) { Event?.Invoke(e.GetString()!); continue; }
            if (msg.RootElement.TryGetProperty("error", out var err)) throw new IOException(err.GetProperty("desc").GetString());
            return msg.RootElement.GetProperty("return").Clone();
        }
        throw new EndOfStreamException("QMP disconnected.");
    }
}
