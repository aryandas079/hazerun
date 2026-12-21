using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace HazeRun.Core;

public record Machine(string Id, string Name, string Folder, string? Iso, Limits Resources, bool Nat, bool Tcg,
    string Profile = "Linux", int Pid = 0, long Started = 0, string State = "Stopped", string? Error = null, Media? Verified = null,
    int DisplayPid = 0, long DisplayStarted = 0)
{
    public string Disk => Tools.Child(Folder, "disk.qcow2");
    public string Pipe => "HazeRun-" + Id;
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
        if (m.WorkerAlive || (m.Pid == 0 && m.DisplayPid == 0)) return m;
        if (m.Active) return m with { State = "Monitor unavailable", Error = "Shut down from the guest display before restarting." };
        return m with { Pid = 0, DisplayPid = 0, State = "Stopped", Error = m.Error ?? "Session ended. Check disk and runtime before restarting." };
    }).ToList();
    public Machine Get(string id) => List().Single(m => m.Id == id);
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
    void Check(Limits r, bool allocate = false) => Host.Probe(runtime, storage).Check(r, List().Where(x => x.Active).Select(x => x.Resources), limits, allocate);
    public async Task<Machine> Create(string name, string? iso, Limits resources, bool live, bool nat, bool tcg, CancellationToken ct, string profile = "Linux", Machine? clone = null, Media? verified = null)
    {
        if (iso != null) ValidateIso(iso);
        if (name.Trim().Length is 0 or > 80) throw new ArgumentException("Choose a machine name up to 80 characters.");
        if (live && iso == null) throw new ArgumentException("Live boot needs an ISO.");
        if (clone == null && iso == null) throw new ArgumentException("Choose installation media.");
        if (!File.Exists(Engine)) throw new IOException("Choose the QEMU folder in Settings.");
        Check(resources, !live);
        string id = Guid.NewGuid().ToString("N");
        var dir = Directory.CreateDirectory(Tools.Child(storage, id)).FullName;
        var m = new Machine(id, name.Trim(), dir, iso, resources, nat, tcg, live ? "Live" : profile, Verified: verified);
        if (clone != null)
        {
            using var held = Lock(clone.Folder);
            await Offline(clone, ct);
            await Tools.Run(ImageTool, ["convert", "-f", "qcow2", "-O", "qcow2", clone.Disk, m.Disk], ct, 3600);
        }
        else if (!live) await Tools.Run(ImageTool, ["create", "-f", "qcow2", m.Disk, $"{resources.Disk}G"], ct);
        db.Save("vm", m.Id, m);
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
        await Inspect(m.Disk, ct);
    }
    public async Task Snap(string id, bool restore, CancellationToken ct)
    {
        var m = Get(id);
        using var held = Lock(m.Folder);
        await Offline(m, ct);
        var listing = await Tools.Run(ImageTool, ["snapshot", "-l", m.Disk], ct);
        if (!restore && listing.Contains("HazeRun")) throw new IOException("A snapshot already exists. Restore it or clone this disk to make a separate checkpoint.");
        await Tools.Run(ImageTool, ["snapshot", restore ? "-a" : "-c", "HazeRun", m.Disk], ct, 300);
    }
    public void Change(string id, Limits r, bool eject, bool? tcg = null)
    {
        var m = Get(id);
        using var held = Lock(m.Folder);
        if (Get(id).Active || eject && !File.Exists(m.Disk)) throw new IOException("Stop the VM first. Live machines need their ISO.");
        Check(r);
        db.Save("vm", id, m with { Resources = r with { Disk = m.Resources.Disk }, Iso = eject ? null : m.Iso, Tcg = tcg ?? m.Tcg });
    }
    public async Task Remove(string id, bool disk, CancellationToken ct)
    {
        var m = Get(id);
        if (m.Active) throw new IOException("Stop the VM first.");
        if (Directory.Exists(m.Folder))
        {
            using var held = Lock(m.Folder);
            if (Get(id).Active) throw new IOException("Stop the VM first.");
            if (disk)
            {
                if (Path.GetFileName(m.Folder) != id || !Guid.TryParseExact(id, "N", out _) ||
                    File.GetAttributes(m.Folder).HasFlag(FileAttributes.ReparsePoint) ||
                    List().Any(x => x.Id != id && x.Disk.Equals(m.Disk, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Disk ownership is unclear. Remove only the entry.");
                await Offline(m, ct);
                File.Delete(m.Disk);
            }
        }
        db.Remove("pair", id);
        db.Remove("vm", id);
    }
    public static string[] Arguments(Machine m, bool whpx, int? pairPort = null)
    {
        List<string> args = ["-name","HazeRun-"+m.Id,"-machine","pc","-accel",whpx?"whpx":"tcg",
            "-cpu",whpx?"qemu64":"max","-m",m.Resources.Ram.ToString(),"-smp",m.Resources.Cores.ToString(),
            "-qmp","stdio","-monitor","none","-serial","none","-nic",m.Nat?"user,model=e1000"+(pairPort.HasValue?$",hostfwd=tcp:127.0.0.1:{pairPort}-:19967":""):"none",
            "-usb","-device","usb-tablet","-vga","std","-boot",m.Iso==null?"order=c":"order=c,once=d"];
        if (File.Exists(m.Disk)) args.AddRange(["-drive", "file=" + m.Disk.Replace(",", ",,") + ",format=qcow2,if=ide"]);
        if (m.Iso != null) args.AddRange(["-drive", "file=" + m.Iso.Replace(",", ",,") + ",media=cdrom,readonly=on,format=raw,if=ide,index=2"]);
        return args.ToArray();
    }
    public async Task Start(string id, CancellationToken ct)
    {
        using (var gate = Lock(db.Root))
        {
            var m = Get(id);
            using var held = Lock(m.Folder);
            if (m.Active) throw new IOException("Already running.");
            Check(m.Resources);
            if (m.Iso != null) ValidateIso(m.Iso);
            if (m.Iso != null && m.Verified != null) await Transfers.Verify(m.Iso, m.Verified, ct);
            if (File.Exists(m.Disk)) await Inspect(m.Disk, ct);
            else if (m.Iso == null || m.Profile != "Live") throw new IOException("Machine disk missing. Restore the original disk first.");
            if (!File.Exists(Engine)) throw new IOException("Choose the QEMU folder in Settings.");
            using var child = Process.Start(Tools.Start(Environment.ProcessPath!, ["--vm-worker", id]))!;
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
        if (m.Pid != Environment.ProcessId) return;
        string? error = null;
        Process? p = null;
        Task<string>? stderr = null;
        try
        {
            var accel = await Tools.Run(Engine, ["-accel", "help"], default);
            bool whpx = !m.Tcg && Host.Hypervisor() && RuntimeInformation.OSArchitecture == Architecture.X64 && accel.Contains("whpx");
            if (!whpx && !m.Tcg) throw new IOException("WHPX unavailable. Select slower TCG in Edit resources.");
            var info = Tools.Start(Engine, Arguments(m, whpx, db.Get<Pairing>("pair", id)?.Port));
            info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
            info.WorkingDirectory = runtime;
            p = Process.Start(info)!;
            stderr = p.StandardError.ReadToEndAsync();
            m = m with { DisplayPid = p.Id, DisplayStarted = p.StartTime.ToUniversalTime().Ticks };
            db.Save("vm", id, m);
            using var life = new CancellationTokenSource();
            var exit = p.WaitForExitAsync();
            _ = exit.ContinueWith(_ => life.Cancel(), TaskContinuationOptions.ExecuteSynchronously);
            var qmp = new MonitorChannel(p.StandardOutput, p.StandardInput);
            qmp.Event += name =>
            {
                if (name is "SHUTDOWN" or "RESET" or "GUEST_PANICKED" or "BLOCK_IO_ERROR")
                    db.Save("event", id, name);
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
            if (error != null && stderr != null && (await stderr).Trim() is { Length: > 0 } reason)
                error = reason[..Math.Min(reason.Length, 420)];
            p?.Dispose();
            db.Save("vm", id, m with { Pid = 0, Started = 0, DisplayPid = 0, DisplayStarted = 0, State = "Stopped", Error = error });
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
