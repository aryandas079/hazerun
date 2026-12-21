using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

// Runs only during creation, with the newly allocated, empty QCOW2 as the sole
// writable drive. All installation commands go to the guest's serial console.
internal static class AlpineInstaller
{
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    public static async Task Install(string engine, Machine vm, string password, CancellationToken ct)
    {
        if (vm.Iso == null || vm.Verified == null || !Regex.IsMatch(password, @"\A[ -~]{8,100}\z"))
            throw new ArgumentException("Use 8–100 printable ASCII characters for the Alpine root password.");
        var branch = Regex.Match(vm.Verified.Url, @"\Ahttps://dl-cdn\.alpinelinux\.org/alpine/(v\d+\.\d+)/releases/x86_64/alpine-virt-[\d.]+-x86_64\.iso\z");
        if (!branch.Success) throw new InvalidDataException("Expected official Alpine virt media.");
        using var locked = File.OpenRead(vm.Iso);
        await Transfers.Verify(vm.Iso, vm.Verified, ct);
        await Tools.Run(Tools.SystemExe("tar.exe"), ["-xf", vm.Iso, "boot/vmlinuz-virt", "boot/initramfs-virt"], ct, 120, cwd: vm.Folder);
        var name = "HazeRun-Setup-" + Guid.NewGuid().ToString("N");
        var start = Tools.Start(engine, ["-machine", "pc", "-accel", vm.Tcg ? "tcg" : "whpx",
            "-cpu", vm.Tcg ? "max" : "qemu64", "-m", vm.Resources.Ram.ToString(), "-smp", vm.Resources.Cores.ToString(),
            "-display", "none", "-monitor", "none", "-serial", "pipe:" + name, "-no-reboot",
            "-kernel", "boot/vmlinuz-virt", "-initrd", "boot/initramfs-virt",
            "-append", "console=ttyS0 modules=loop,squashfs,sd-mod,sr-mod",
            "-nic", "user,model=e1000", "-drive", "file=disk.qcow2,format=qcow2,if=ide",
            "-drive", "file=" + vm.Iso.Replace(",", ",,") + ",media=cdrom,readonly=on,format=raw,if=ide,index=2"]);
        start.WorkingDirectory = vm.Folder;
        start.RedirectStandardError = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var proc = Process.Start(start)!;
        var errors = Tools.ReadBounded(proc.StandardError);
        using var serial = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var buffer = new byte[2048];
        async Task WaitFor(string prompt, string step)
        {
            if (Environment.GetEnvironmentVariable("HAZERUN_SMOKE") == "1") Console.WriteLine("Alpine: " + step);
            string tail = "";
            while (!tail.Contains(prompt, StringComparison.Ordinal))
            {
                var n = await serial.ReadAsync(buffer.AsMemory(), timeout.Token);
                if (n == 0) throw new IOException("Alpine installation failed during " + step + ".");
                tail = tail[Math.Max(0, tail.Length - 256)..] + Encoding.ASCII.GetString(buffer, 0, n);
                if (tail.Contains("failed-Linux")) throw new IOException("Alpine installation failed during " + step + ".");
            }
        }
        async Task Send(string value)
        {
            await serial.WriteAsync(Encoding.ASCII.GetBytes(value + "\r"), timeout.Token);
        }
        try
        {
            await serial.ConnectAsync(15000, timeout.Token);
            if (!GetNamedPipeServerProcessId(serial.SafePipeHandle, out var pid) || pid != proc.Id)
                throw new IOException("Unexpected guest console.");
            await WaitFor("login:", "boot");
            await Send("root");
            await WaitFor("# ", "login");
            await Send("passwd");
            await WaitFor("assword:", "password setup");
            await Send(password);
            await WaitFor("assword:", "password confirmation");
            await Send(password);
            await WaitFor("# ", "password update");
            await Send("test $? = 0 && ip link set eth0 up && udhcpc -n -q -i eth0 && echo ready-$(uname -s) || echo failed-$(uname -s)");
            await WaitFor("ready-Linux", "network setup");
            await Send($"echo https://dl-cdn.alpinelinux.org/alpine/{branch.Groups[1].Value}/main >> /etc/apk/repositories");
            await WaitFor("# ", "repository setup");
            await Send("printf 'auto lo\\niface lo inet loopback\\n\\nauto eth0\\niface eth0 inet dhcp\\n' > /etc/network/interfaces; rc-update add networking boot");
            await WaitFor("# ", "network configuration");
            await Send("ERASE_DISKS=/dev/sda KERNELOPTS='console=ttyS0 console=tty0' setup-disk -m sys -s 0 /dev/sda && sync && echo installed-$(uname -s) || echo failed-$(uname -s)");
            await WaitFor("installed-Linux", "disk installation");
            await Send("poweroff");
            var drain = serial.CopyToAsync(Stream.Null, timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(drain, errors);
            if (proc.ExitCode != 0) throw new IOException("Alpine setup did not shut down cleanly.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Alpine setup timed out.");
        }
        finally
        {
            if (!proc.HasExited) { proc.Kill(); await proc.WaitForExitAsync(); }
        }
    }
}
