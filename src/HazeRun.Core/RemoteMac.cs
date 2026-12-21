using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

public record SimulatorDevice(string Id, string Runtime, string Name);
public record RemoteMac(string Id, string Host, string User, string? Udid = null, string? Runtime = null)
{
    public void Validate() => _ = Address;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Process> Tunnels = new();
    static void CloseTunnel(int id)
    {
        if (!Tunnels.TryRemove(id, out var process)) return;
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
    public static void DisconnectAll()
    {
        foreach (var id in Tunnels.Keys) CloseTunnel(id);
    }
    public async Task<List<SimulatorDevice>> Devices(CancellationToken ct)
    {
        using var json = JsonDocument.Parse(await Ask("/usr/bin/xcrun simctl list devices available --json", ct));
        return json.RootElement.GetProperty("devices").EnumerateObject().SelectMany(runtime =>
            runtime.Value.EnumerateArray().Where(device => device.GetProperty("isAvailable").GetBoolean())
                .Select(device => new SimulatorDevice(device.GetProperty("udid").GetString()!, runtime.Name,
                    device.GetProperty("name").GetString()!))).Where(d => Guid.TryParseExact(d.Id, "D", out _)).ToList();
    }
    async Task Ready(CancellationToken ct)
    {
        if (Udid == null || !(await Devices(ct)).Any(d => d.Id == Udid && d.Runtime == Runtime))
            throw new IOException("Select an available simulator and runtime in Remote Devices.");
        await Ask("/usr/bin/xcrun simctl bootstatus " + Udid + " -b", ct);
    }
    static string Ssh => Tools.SystemExe(@"OpenSSH\ssh.exe");
    string Address => Regex.IsMatch(Host, @"\A[A-Za-z0-9][A-Za-z0-9.-]{0,252}\z") &&
        Regex.IsMatch(User, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}\z") ? User + "@" + Host :
        throw new ArgumentException("Use an SSH hostname and short Mac account name.");
    static readonly string[] Options = ["-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ConnectTimeout=8", "-o", "ForwardAgent=no"];
    Task<string> Ask(string command, CancellationToken ct) => Tools.Run(Ssh, [.. Options, Address, command], ct, 45);
    public async Task<string> Test(CancellationToken ct)
    {
        var version = await Ask("/usr/bin/sw_vers -productVersion && /usr/bin/nc -z -w 3 127.0.0.1 5900", ct);
        if (!Version.TryParse(version.Trim(), out _)) throw new IOException("Cannot verify macOS and Screen Sharing.");
        return "macOS " + version.Trim() + " · SSH and Screen Sharing available";
    }
    public async Task Connect(string viewer, CancellationToken ct)
    {
        await Test(ct);
        if (!File.Exists(viewer)) throw new IOException("Select the TigerVNC viewer in Settings first.");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var tunnel = Process.Start(Tools.Start(Ssh, [.. Options, "-N", "-o", "ExitOnForwardFailure=yes", "-L", $"127.0.0.1:{port}:127.0.0.1:5900", Address]))!;
        var tunnelId = tunnel.Id;
        Tunnels[tunnelId] = tunnel;
        try
        {
            for (int i = 0; i < 40; i++)
            {
                using var check = new TcpClient();
                if (tunnel.HasExited) throw new IOException("SSH forwarding denied. Check Remote Login and SSH permissions.");
                try { await check.ConnectAsync(IPAddress.Loopback, port, ct); break; }
                catch (SocketException) when (i < 39) { await Task.Delay(250, ct); }
            }
            var client = Process.Start(Tools.Start(viewer, [$"127.0.0.1::{port}"]))!;
            _ = client.WaitForExitAsync().ContinueWith(_ => { CloseTunnel(tunnelId); client.Dispose(); });
        }
        catch { CloseTunnel(tunnelId); throw; }
    }
    public async Task<List<AppEntry>> Apps(bool simulator, CancellationToken ct)
    {
        if (simulator)
        {
            await Ready(ct);
            var raw = await Ask($"/usr/bin/xcrun simctl listapps {Udid} | /usr/bin/plutil -convert json -o - -- -", ct);
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.EnumerateObject().Select(p => new AppEntry("Simulator", p.Name, p.Name, Id, Image: Udid, Version: Runtime)).ToList();
        }
        var listing = await Ask("for a in /Applications/*.app /System/Applications/*.app; do b=$(/usr/bin/defaults read \"$a/Contents/Info\" CFBundleIdentifier 2>/dev/null) && printf '%s\\t%s\\n' \"$b\" \"$a\"; done; true", ct);
        return listing.Split('\n').Select(l => l.Trim().Split('\t')).Where(a => a.Length == 2)
            .Select(a => new AppEntry("Mac", a[0], Path.GetFileNameWithoutExtension(a[1]), Id)).ToList();
    }
    public async Task Launch(AppEntry app, CancellationToken ct)
    {
        bool sim = app.Source == "Simulator";
        if (sim && (app.Image != Udid || app.Version != Runtime || Udid == null)) throw new IOException("Restore the pinned simulator selection or pin again.");
        if (app.Target != Id || !(await Apps(sim, ct)).Any(x => x.Id == app.Id)) throw new IOException("App no longer available on the selected Mac or booted simulator.");
        string bundle = Applications.Package(app.Id);
        await Ask(sim ? $"/usr/bin/xcrun simctl launch {Udid} " + bundle : "/usr/bin/open -b " + bundle, ct);
    }
    public Task<string> Simulators(CancellationToken ct) => Ask("/usr/bin/xcrun simctl list devices available", ct);
    public async Task Simulator(CancellationToken ct) { await Ready(ct); await Ask("/usr/bin/open -a Simulator --args -CurrentDeviceUDID " + Udid, ct); }
}
