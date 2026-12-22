using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HazeRun.Core;

public record Limits(int Ram, int Cores, int Disk);
public record Host(string Arch, int FreeRam, int Cpu, long FreeDisk, bool Whpx, string Runtime, string Firmware)
{
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx([In, Out] ulong[] data);
    [DllImport("WinHvPlatform")] static extern int WHvGetCapability(int code, out int data, int length, out int written);
    public static bool Hypervisor()
    {
        try { return OperatingSystem.IsWindows() && WHvGetCapability(0, out int present, 4, out _) == 0 && present != 0; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }
    public static Host Probe(string folder, string storage)
    {
        var mem = new ulong[8]; mem[0] = 64;
        long free = OperatingSystem.IsWindows() && GlobalMemoryStatusEx(mem)
            ? (long)mem[2] : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var paths = new[] { folder };
        string runtime = paths.FirstOrDefault(p => Path.IsPathFullyQualified(p) && File.Exists(Path.Combine(p, "qemu-system-x86_64.exe")) &&
            File.Exists(Path.Combine(p, "qemu-img.exe"))) ?? "";
        string bios = runtime == "" ? "" : new[] { "share", "pc-bios", "share/qemu", "" }.Select(p => Path.Combine(runtime, p, "bios-256k.bin")).FirstOrDefault(File.Exists) ?? "";
        long space = 0;
        try { space = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(storage))!).AvailableFreeSpace; } catch (IOException) { }
        return new(RuntimeInformation.OSArchitecture.ToString(), (int)(free >> 20), Environment.ProcessorCount, space, Hypervisor(), runtime, bios);
    }
    public Limits Suggest(Limits min) => new(Math.Max(min.Ram, Math.Min(4096, FreeRam / 3 / 256 * 256)), Math.Max(min.Cores, Math.Min(2, Cpu / 2)), min.Disk);
    public void Check(Limits request, IEnumerable<Limits> active, Limits cap, bool allocate)
    {
        if (allocate && request.Disk > cap.Disk) throw new InvalidOperationException("Disk exceeds the per-machine limit in Settings.");
        if (request.Ram < 256 || request.Cores < 1 || request.Disk is < 1 or > 2048 ||
            request.Ram > FreeRam - 768 || request.Ram > cap.Ram - active.Sum(x => x.Ram) ||
            request.Cores > Math.Min(Cpu, cap.Cores) - active.Sum(x => x.Cores))
            throw new InvalidOperationException("Reduce memory or CPU, adjust limits, or stop another machine. Keep 768 MB free for Windows.");
        if (!Capacity.Fits(FreeDisk, allocate ? (long)request.Disk << 30 : 0))
            throw new IOException("Free space in your machine folder or choose another drive.");
    }
}

public static class Tools
{
    public static ProcessStartInfo Start(string exe, IEnumerable<string> args)
    {
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe)) throw new FileNotFoundException($"Locate {Path.GetFileName(exe)} in Settings.");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        return info;
    }
    public static async Task<string> Run(string exe, IEnumerable<string> args, CancellationToken ct, int seconds = 45, string? input = null,
        string? cwd = null, Dictionary<string, string>? env = null, bool throwOnExit = true)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var info = Start(exe, args);
        info.RedirectStandardOutput = info.RedirectStandardError = info.RedirectStandardInput = true;
        if (cwd != null) info.WorkingDirectory = cwd;
        if (env != null) foreach (var kv in env) info.Environment[kv.Key] = kv.Value;
        ct.ThrowIfCancellationRequested();
        var mutating = args.Any(a => a is "snapshot" or "convert" or "create" or "install" or "Create" or "Snapshot" or "Start" or "Restart" or "Eject" or "Stop") ||
            exe.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase);
        using var proc = Process.Start(info)!;
        using var reg = timeout.Token.Register(() => { try { if (!mutating && !proc.HasExited) proc.Kill(true); } catch (Exception) { } });
        var output = ReadBounded(proc.StandardOutput);
        var error = ReadBounded(proc.StandardError);
        if (input != null) await proc.StandardInput.WriteLineAsync(input);
        proc.StandardInput.Close();
        await proc.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested) throw new TimeoutException($"{Path.GetFileName(exe)} timed out.");
        var result = await output;
        var errText = await error;
        if (proc.ExitCode != 0)
        {
            if (!throwOnExit) return (result + "\n" + errText).Trim();
            throw new IOException($"{Path.GetFileName(exe)} failed (exit {proc.ExitCode}). Check permissions and provider setup.");
        }
        return result;
    }
    internal static async Task<string> ReadBounded(StreamReader reader)
    {
        const int limit = 4 * 1024 * 1024;
        var result = new System.Text.StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            result.Append(buffer, 0, Math.Min(count, limit - result.Length));
        return result.ToString();
    }

    public static string SystemExe(string name) => Path.Combine(Environment.SystemDirectory, name);
    public static string Child(string root, string leaf)
    {
        if (string.IsNullOrEmpty(leaf) || leaf is "." or ".." || leaf.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || leaf.TrimEnd(' ', '.') != leaf)
            throw new InvalidDataException("Unsafe filename.");
        var path = Path.Combine(Path.GetFullPath(root), leaf);
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Links are not supported here.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }
}
