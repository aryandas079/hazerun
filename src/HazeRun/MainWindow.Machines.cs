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
    async Task<string> Download(Media image, string directory, MachineSetup? setup)
    {
        Cancel.Content = "Pause";
        var token = Token;
        var progress = new Progress<Transfer>(t =>
        {
            if (operation == null || Token != token) return;
            Progress.IsIndeterminate = false; Progress.Value = 100d * t.Received / t.Image.Bytes;
            Notice.Text = $"{t.State} · {Size(t.Received)} of {Size(t.Image.Bytes)} · {Size((long)t.Speed)}/s · {Size(t.Image.Bytes - t.Received)} left";
        });
        var transfers = new Transfers(S.Db, Web.Client);
        string cached = Transfers.Destination(image, directory);
        try { return await transfers.Fetch(image, directory, progress, token, setup); }
        catch (InvalidDataException) when (File.Exists(cached))
        {
            string recovery = Tools.Child(S.Downloads, Guid.NewGuid().ToString("N"));
            if (!await Confirm("Cached image failed verification",
                $"Keep the original at {cached}\nDownload a new copy ({Size(image.Bytes)}) to {recovery}?", "Download again")) throw;
            return await transfers.Fetch(image, recovery, progress, token, setup);
        }
    }
    void Downloads()
    {
        CTA("Refresh", () => Now(Draw));
        foreach (var t in S.Db.All<Transfer>("download"))
        {
            var dir = Path.GetDirectoryName(t.Path)!;
            var state = t.State is "Connecting" or "Downloading" or "Verifying" && operation == null ? "Interrupted" : t.State;
            var release = S.Catalog.Items.FirstOrDefault(r => r.Image == t.Image && (t.Setup == null || r.Id == t.Setup.ReleaseId));
            var actions = new List<(string, Func<Task>)>();
            if (release != null)
                actions.Add((state == "Verified" ? "Create machine" : "Resume and create machine", () => Create(release, resume: t)));
            actions.Add((state == "Verified" ? "Verify again" : "Resume download only", async () => { await Download(t.Image, dir, t.Setup); }));
            actions.Add(("Open verification source", () => Now(() => Shell.Browser(t.Image.Evidence))));
            actions.Add((state == "Verified" ? "Remove from list" : "Cancel transfer", async () =>
            {
                var part = Tools.Child(dir, Path.GetFileName(Transfers.Destination(t.Image, dir)) + ".partial");
                bool discard = File.Exists(part);
                if (discard && !await Confirm("Discard partial download?", part, "Discard")) return;
                if (!Directory.Exists(dir)) { S.Db.Remove("download", t.Image.Sha256); Draw(); return; }
                using var held = File.Open(Tools.Child(dir, t.Image.Sha256 + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                if (discard && File.Exists(part)) File.Delete(part);
                else if (File.Exists(part)) throw new IOException("Download changed. Refresh and try again.");
                S.Db.Remove("download", t.Image.Sha256); Draw();
            }));
            Row("\uE896", Path.GetFileName(new Uri(t.Image.Url).AbsolutePath), $"{state} · {Size(t.Received)} / {Size(t.Image.Bytes)} · {new Uri(t.Image.Url).Host}  {t.Error}", "Details",
                () => Menu("Download", t.Image.Url + "\n" + t.Path + "\nSHA-256\n" + t.Image.Sha256, actions.ToArray()));
        }
        Section.Text = rows.Count == 0 ? "Downloads appear here when you choose an official image." : "Paused downloads keep their partial files for resume.";
    }
    async Task Create(Release? os, string? local = null, Transfer? resume = null)
    {
        var host = S.HostInfo;
        var header = os == null ? "Custom ISO" : os.Name;
        string meta = os == null ? "Choose an x86 or x64 installer. Custom media is not verified." : Summary(os) +
            $"\n{os.Source} · {os.Date ?? "Release date unknown"} · {(os.Checked == null ? "Reviewed link" : "Checked " + os.Checked)}";
        Task Source() => Now(() => Shell.Browser(os!.Url));
        if (os?.Route == "Mac")
        {
            await Menu(header, meta + "\nUse a Mac you control. iOS needs Xcode and a simulator-compatible app.",
                ("Connect Mac", () => Now(() => Go(RemoteItem))), ("Source", Source)); return;
        }
        if (os?.Route == "SDK")
        {
            if (os.Source == "Reviewed") { await Menu(header, meta + "\nDevice-specific firmware is not an emulator image.", ("Official site", Source)); return; }
            await Menu(header, meta + "\nAvailability depends on installed SDK images, ABI and device type.",
                ("Android devices and images", AndroidDevices), ("Source", Source)); return;
        }
        if (os?.Route == "Details") { await Menu(header, meta + "\nThis architecture is not supported by the current x86 profile.", ("Source", Source)); return; }
        bool hyper = os?.Route == "Hyper-V";
        if (hyper)
        {
            try { await Shell.ScriptRun("HyperV", ["-Action", "Check"], Token); }
            catch (IOException)
            {
                await Menu(header, meta + "\nWindows 11 needs a supported CPU, Hyper-V with VM management permission, Generation 2 firmware, Secure Boot, virtual TPM 2.0 and licensed media. Ask your administrator for access to Hyper-V. No features have been changed.",
                    ("Windows 11 requirements", () => Now(() => Shell.Browser("https://learn.microsoft.com/en-us/windows/whats-new/windows-11-requirements"))),
                    ("Official source", Source));
                return;
            }
        }
        if (!hyper && !File.Exists(S.Machines.Engine))
        {
            var setup = new List<(string, Func<Task>)>{("Choose QEMU folder",async()=>{if(await Runtime())await Create(os,local,resume);}),
                ("QEMU for Windows",()=>Now(()=>Shell.Browser("https://www.qemu.org/download/#windows")))};
            if (os != null) setup.Add(("Official source", Source));
            await Menu(header, meta + "\nSet up the Windows QEMU distribution with qemu-img, firmware and GTK or SDL.", setup.ToArray()); return;
        }
        if (hyper) meta += "\nRequires a compatible processor, Windows Hyper-V permissions, Generation 2, UEFI Secure Boot, virtual TPM 2.0 and licensed Windows media.";
        var media = os?.Image;
        if (media == null && local == null)
        {
            await Menu(header, meta + "\nBring a trusted x86 or x64 ISO. HazeRun checks the format but cannot verify its publisher.",
                ("Choose ISO", async () => { if (await Pick(".iso") is { } iso) await Create(os, iso); }
            ),
                ("View source", os == null ? () => Now(() => Go(OsItem)) : Source)); return;
        }
        var spec = hyper ? new Limits(4096, 2, 64) : os?.Minimum ?? (os?.Source == "Alpine" ? new(768, 1, 4) :
            os?.Family == "Windows" ? new(4096, 2, 64) : new Limits(3072, 2, 32));
        var saved = resume?.Setup;
        var suggestion = saved?.Resources ?? host.Suggest(spec);
        var name = new TextBox { Header = "Machine name", Text = saved?.Name ?? (os == null ? Path.GetFileNameWithoutExtension(local!) : header + " " + os.Version), MaxLength = 80 };
        var cpu = Number("Processors", suggestion.Cores, 1, host.Cpu);
        var ram = Number("Memory (MB)", suggestion.Ram, 256, 131072);
        var disk = Number("Disk (GB)", suggestion.Disk, 1, 2048);
        var tcg = new CheckBox { Content = "Use slower TCG emulation", IsChecked = saved?.Tcg ?? (!host.Whpx || host.Arch != "X64") };
        var nat = new CheckBox { Content = "Internet access through NAT", IsChecked = saved?.Nat ?? (os != null && !os.Legacy && os.Family != "Other" && os.Source != "osinfo-db") };
        var options = Stack(cpu, ram, disk);
        if (!hyper) { options.Children.Add(tcg); options.Children.Add(nat); }
        var mode = Choice("Boot mode", ["Install to persistent disk", "Quick live boot · no disk"]);
        mode.SelectionChanged += (_, _) => disk.IsEnabled = mode.SelectedIndex == 0;
        if (saved?.Live == true) mode.SelectedIndex = 1;
        var directory = resume == null ? S.Downloads : Path.GetDirectoryName(resume.Path)!;
        var path = media != null ? Transfers.Destination(media, directory) : local!;
        var info = Stack(Label(meta), Label(media == null ? path + " · Local, unverified" : new Uri(media.Url).Host + " · SHA-256 verification\nSave to " + Path.GetDirectoryName(path)),
            Label($"{suggestion.Cores} CPUs  ·  {suggestion.Ram} MB RAM  ·  {suggestion.Disk} GB disk\n" +
            (hyper ? "Hyper-V" : tcg.IsChecked == true ? "TCG · slower emulation" : "WHPX preferred") + " · Compatibility inferred"), name);
        if (!hyper) info.Children.Add(mode);
        info.Children.Add(new Expander { Header = "Advanced resources", Content = options, HorizontalAlignment = HorizontalAlignment.Stretch });
        var dialog = Dialog(header, info, "Create machine", "Cancel");
        if (os != null) dialog.SecondaryButtonText = "View source";
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.Secondary) { await Source(); return; }
        if (choice != ContentDialogResult.Primary) return;
        var requested = new Limits((int)ram.Value, (int)cpu.Value, (int)disk.Value);
        bool live = mode.SelectedIndex == 1;
        host.Check(requested, S.Machines.List().Where(m => m.Active).Select(m => m.Resources), S.Config.Cap, !live);
        if (media != null)
        {
            path = await Download(media, directory, new MachineSetup(os!.Id, name.Text, requested, live, nat.IsChecked == true, tcg.IsChecked == true));
            Cancel.Content = "Cancel";
            Progress.IsIndeterminate = true;
        }
        if (hyper) await S.Windows11(name.Text, path, requested, Token);
        else
        {
            var machine = await S.Machines.Create(name.Text, path, requested, live, nat.IsChecked == true, tcg.IsChecked == true, Token, os?.Family ?? "Linux", verified: media);
            if (media != null && S.Db.Get<Transfer>("download", media.Sha256) is { } completed && completed.Path == path)
                S.Db.Save("download", media.Sha256, completed with { Setup = null });
            Go(MachinesItem);
            try { await S.Machines.Start(machine.Id, Token); }
            finally { Draw(); }
        }
        Go(MachinesItem);
        Notice.Text = "Machine started. Wait for the guest display. After installation, shut down and eject the ISO.";
    }
    async Task HyperActions(HyperMachine h)
    {
        var status = await h.Run("Status", Token);
        var commands = new List<(string, Func<Task>)> { ("Show display", () => Now(h.Display)) };
        foreach (string action in status.Trim() switch { "Off" => new[] { "Start", "Eject", "Snapshot" }, "Paused" => ["Resume"], _ => ["Pause", "Stop", "Restart", "Snapshot"] })
            commands.Add((action, async () => { if (action == "Restart" && !await Confirm("Restart machine?", h.Name, "Restart")) return; await h.Run(action, Token); if (action == "Start") h.Display(); }));
        await Menu(h.Name, status + h.Folder, commands.ToArray());
    }
    async Task MachineActions(Machine selected)
    {
        var svc = S.Machines;
        var m = svc.Get(selected.Id);
        string id = m.Id;
        var cmds = new List<(string, Func<Task>)>();
        void Add(string title, Func<Task> action) => cmds.Add((title, action));
        async Task Qmp(string command) { await svc.Command(id, command, Token); await Task.Delay(350); }
        if (m.Active)
        {
            Add("Show display", () => Qmp("show"));
            if (m.State == "Monitor unavailable") { await Menu(m.Name, m.Error ?? m.State, cmds.ToArray()); return; }
            if (m.State == "Paused") Add("Resume", () => Qmp("cont")); else Add("Pause", () => Qmp("stop"));
            Add("Restart", async () => { if (await Confirm("Reset machine?", "Unsaved guest work may be lost.", "Restart")) await Qmp("system_reset"); });
            Add("Shut down", async () => { await Qmp("system_powerdown"); Notice.Text = "Shutdown requested. The guest must support ACPI."; });
            Add("Force off", async () => { if (await Confirm("Force off " + m.Name + "?", "Use only if normal shutdown fails. Unsaved guest work may be lost.", "Force off")) await Qmp("quit"); });
        }
        else
        {
            Add("Start", () => svc.Start(id, Token));
            Add("Edit resources", async () =>
            {
                var ram = Number("Memory (MB)", m.Resources.Ram, 256, 131072);
                var cpu = Number("Processors", m.Resources.Cores, 1, 128);
                var tcg = new CheckBox { Content = "Use slower TCG emulation", IsChecked = m.Tcg };
                if (await Dialog("Resources", Stack(cpu, ram, tcg), "Save").ShowAsync() == ContentDialogResult.Primary)
                    svc.Change(id, new((int)ram.Value, (int)cpu.Value, m.Resources.Disk), false, tcg.IsChecked);
            });
            if (File.Exists(m.Disk))
            {
                if (m.Iso != null) Add("Eject ISO", () => Now(() => svc.Change(id, m.Resources, true)));
                Add("Clone", () => svc.Create(m.Name + " copy", m.Iso, m.Resources, false, m.Nat, m.Tcg, Token, m.Profile, m, m.Verified));
                Add("Take snapshot", () => svc.Snap(id, false, Token));
                Add("Restore snapshot", async () => { if (await Confirm("Discard changes since the snapshot?", m.Disk, "Restore")) await svc.Snap(id, true, Token); });
            }
            if (m.Nat) Add("Guest app pairing", async () =>
            {
                if (S.Db.Get<Pairing>("pair", id) is { } existing)
                {
                    if (await Confirm("Guest helper", $"Port {existing.Port}\nKey {existing.Key}\nKeep this private. Unpairing removes forwarding at next boot.", "Unpair")) S.Db.Remove("pair", id);
                    return;
                }
                var port = Number("Local port", 19967 + S.Db.All<Pairing>("pair").Count, 1024, 65535);
                if (await Dialog("Pair guest helper", Stack(Label("Forward a localhost port to this guest only. Run guest/hazerun.py in the signed-in guest and enter the pairing key."), port), "Enable").ShowAsync() != ContentDialogResult.Primary) return;
                var pair = new Pairing((int)port.Value, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
                S.Db.Save("pair", id, pair); await Tell("Pairing key", pair.Key);
            });
            Add("Remove from library", async () => { if (await Confirm("Remove entry only?", "Keep files at " + m.Folder, "Remove")) await svc.Remove(id, false, Token); });
            if (File.Exists(m.Disk)) Add("Delete machine disk", async () => { if (await Confirm("Permanently delete disk and snapshots?", m.Disk + "\nOriginal ISO will be kept.", "Delete disk")) await svc.Remove(id, true, Token); });
        }
        try { await Menu(m.Name, $"{m.State} · {m.Profile}\n{m.Folder}\n{m.Iso ?? "Disk boot"}\n{m.Error}", cmds.ToArray()); }
        finally { Draw(); }
    }
}
