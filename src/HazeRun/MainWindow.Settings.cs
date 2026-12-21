using HazeRun.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Diagnostics;
using System.IO;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;
using static HazeRun.LibraryViewModel;

namespace HazeRun;

public sealed partial class MainWindow
{
    void Save(Preferences settings) { S.Db.Save("settings", "host", settings); Draw(); }
    async Task<bool> Runtime()
    {
        if (await Pick() is not { } folder) return false;
        if (!File.Exists(Path.Combine(folder, "qemu-img.exe")) || !File.Exists(Path.Combine(folder, "qemu-system-x86_64.exe")))
            throw new IOException("Select the folder containing qemu-img.exe and qemu-system-x86_64.exe.");
        Save(S.Config with { Runtime = folder }); return true;
    }
    void SettingsPage()
    {
        var cfg = S.Config; var host = S.HostInfo;
        CTA("Refresh sources", async () =>
        {
            Notice.Text = "Refreshing release metadata…";
            await Task.Run(() => S.Catalog.Refresh(S.Cache, Token));
            Draw();
            Notice.Text = S.Catalog.Errors.Count == 0 ? "Catalog refreshed." : string.Join("\n", S.Catalog.Errors);
        });
        Section.Text = $"{host.Arch} · {host.FreeRam} MB free · {host.Cpu} processors · {Size(host.FreeDisk)} free · " + (host.Whpx ? "WHPX available" : "WHPX unavailable · use slower TCG");
        Row("\uE7F4", "QEMU runtime", cfg.Runtime == "" ? "Choose QEMU for Windows" : cfg.Runtime, "Configure", () => Menu("QEMU runtime",
            "Use a trusted x64 QEMU installation with GTK or SDL. Windows Hypervisor Platform is optional. Enable it in Windows Features for acceleration. TCG works without it.\nFirmware · " + (host.Firmware == "" ? "BIOS not detected" : host.Firmware),
            ("Choose folder", () => Runtime()), ("Download information", () => Now(() => Shell.Browser("https://www.qemu.org/download/#windows")))));
        Row("\uE8B7", "Machine and image storage", cfg.Storage, "Change", async () =>
        {
            if (await Pick() is not { } folder) return;
            string path = Path.GetFullPath(folder);
            if (new[] { Path.GetTempPath(), AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Packages\" }
                .Any(baseDir => path.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))) throw new IOException("Select a durable storage folder outside app and cache directories.");
            Save(cfg with { Storage = path });
        });
        Row("\uE945", "Resource limits", $"{cfg.Cap.Ram} MB · {cfg.Cap.Cores} processors for QEMU sessions", "Edit", async () =>
        {
            var ram = Number("Combined memory (MB)", cfg.Cap.Ram, 256, 524288);
            var cpu = Number("Combined processors", cfg.Cap.Cores, 1, host.Cpu);
            if (await Dialog("Resource limits", Stack(ram, cpu), "Save").ShowAsync() == ContentDialogResult.Primary)
                Save(cfg with { Cap = new((int)ram.Value, (int)cpu.Value, 64) });
        });
        Row("\uE8EA", "Android SDK", cfg.Sdk, "Choose", async () => { if (await Pick() is { } folder) Save(cfg with { Sdk = folder }); });
        Row("\uE8AF", "TigerVNC viewer", cfg.Viewer == "" ? "Select a trusted vncviewer.exe for SSH tunnels" : cfg.Viewer, "Choose", async () => { if (await Pick(".exe") is { } exe) Save(cfg with { Viewer = exe }); });
        Row("\uE8A7", "Guest helper", "Copy hazerun.py to a trusted guest for optional app launching.", "Show file", () => Now(() =>
            Process.Start(Tools.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                ["/select,", Path.Combine(AppContext.BaseDirectory, "Scripts", "hazerun.py")]))));
        Row("\uE774", "Offline catalog", S.Catalog.Summary, "Details", () => Tell("Source coverage", S.Catalog.Summary + "\n" + string.Join("\n", S.Catalog.Items.GroupBy(x => x.Source).Select(g => g.Key + " · " + (g.Max(x => x.Checked) ?? "Reviewed"))) + "\n" + string.Join("\n", S.Catalog.Errors)));
        Row("\uE9D9", "Diagnostics", "Last local error type · no arguments or credentials", "Inspect", () => Tell("Diagnostics", S.Db.Get<string>("settings", "diagnostic") ?? "No recorded errors."));
        Row("\uE8A5", "Third-party notices", "Catalog sources and software licenses", "Read", () => Tell("Third-party notices", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "NOTICES.md"))));
        Row("\uE81C", "Recent searches", "Stored on this PC", "Clear", async () => { if (await Confirm("Clear search history?", "Remove saved queries from this PC.", "Clear")) S.Db.Remove("settings", "recent"); });
    }
    void RemotePage()
    {
        Section.Text = "Requires a Mac you control, Remote Login with a trusted SSH key, Screen Sharing and a local TigerVNC viewer. iOS requires Xcode on the Mac.";
        CTA("Add Mac", async () =>
        {
            var host = new TextBox { Header = "Mac hostname", PlaceholderText = "studio.local" };
            var user = new TextBox { Header = "Mac username" };
            if (await Dialog("Add remote Mac", Stack(host, user, Label("Verify the Mac host key in Windows OpenSSH first. Credentials stay in your SSH agent and viewer.")), "Save").ShowAsync() == ContentDialogResult.Primary)
            {
                var mac = new RemoteMac(Guid.NewGuid().ToString("N"), host.Text.Trim(), user.Text.Trim());
                S.Db.Save("mac", mac.Id, mac); Draw();
            }
        });
        ActionButton("Screen Sharing guide", () => Now(() => Shell.Browser("https://support.apple.com/guide/mac-help/turn-screen-sharing-on-or-off-mh11848/mac")));
        ActionButton("Xcode requirements", () => Now(() => Shell.Browser("https://developer.apple.com/xcode/system-requirements")));
        foreach (var mac in S.Db.All<RemoteMac>("mac"))
            Row("\uE8AF", mac.Host, mac.User + " · SSH + Screen Sharing", "Connect", () => Menu(mac.Host,
                "Test SSH and Screen Sharing before connecting. In Xcode install a Simulator runtime, choose a device and run a compatible build. App Store IPAs cannot be used as simulator builds.",
                ("Test connection", async () => await Tell("Connection", await mac.Test(Token))),
                ("Connect desktop", () => mac.Connect(S.Config.Viewer, Token)),
                ("List simulator devices", async () => await Tell("Xcode Simulator", await mac.Simulators(Token))),
                ("Open Simulator", () => mac.Simulator(Token)),
                ("Remove profile", async () => { if (await Confirm("Remove local profile?", mac.Host, "Remove")) { S.Db.Remove("mac", mac.Id); Draw(); } }
            )));
    }
}
