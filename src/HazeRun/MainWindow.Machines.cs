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
            var state = t.State is "Connecting" or "Downloading" or "Verifying" && !t.Busy ? "Interrupted" : t.State;
            var release = S.Catalog.Items.FirstOrDefault(r => r.Image?.Sha256 == t.Image.Sha256 && r.Image?.Bytes == t.Image.Bytes && Capabilities.Resolve(r).Bytes != null && (t.Setup == null || r.Id == t.Setup.ReleaseId));
            var actions = new List<(string, Func<Task>)>();
            if (release != null)
                actions.Add((state == "Verified" ? "Create machine" : "Resume and create machine", () => Create(release, resume: t)));
            if (release?.Image is { } current)
                actions.Add((state == "Verified" ? "Verify again" : "Resume download only", async () => { await Download(current, dir, t.Setup); }));
            else if (File.Exists(t.Path))
                actions.Add(("Verify saved bytes only", () => Transfers.Verify(t.Path, t.Image, Token)));
            else actions.Add(("Review changed release", () => Now(() => Go(OsItem))));
            actions.Add(("Open verification source", () => Now(() => Shell.Browser(t.Image.Evidence))));
            actions.Add((state == "Verified" ? "Remove from list" : "Cancel transfer", async () =>
            {
                var part = Tools.Child(dir, Path.GetFileName(Transfers.Destination(t.Image, dir)) + ".partial");
                bool discard = File.Exists(part) && !S.Db.All<Transfer>("download").Any(other => other.Key != t.Key && other.Path == t.Path);
                if (discard && !await Confirm("Discard partial download?", part, "Discard")) return;
                if (!Directory.Exists(dir)) { S.Db.Remove("download", t.Key); Draw(); return; }
                using var held = File.Open(Tools.Child(dir, t.Image.Sha256 + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                if (discard && File.Exists(part) && !S.Db.All<Transfer>("download").Any(other => other.Key != t.Key && other.Path == t.Path))
                    File.Delete(part);
                S.Db.Remove("download", t.Key); Draw();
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
        var decision = os == null ? null : Capabilities.Resolve(os);
        if (decision != null) meta += "\n" + decision.Reason;
        if (decision?.Target == "Mac")
        {
            await ConnectAppleInApp(header, meta);
            return;
        }
        if (os != null && decision?.Target is "SDK" or "Guide")
        {
            if (decision.Target == "Guide")
            {
                await Menu(header, meta + "\nThis entry is a device-specific build rather than a standard emulator image. Choose a matching Android Emulator release in Operating Systems or manage your SDK devices here.",
                    ("Manage Android devices", AndroidDevices));
                return;
            }
            await InstallAndroidRelease(os, meta);
            return;
        }
        if (os?.Route == "Details") { await Tell(header, meta + "\nThis architecture is not supported by the current x86 profile."); return; }
        bool hyper = os?.Route == "Hyper-V";
        if (hyper)
        {
            try { await Shell.ScriptRun("HyperV", ["-Action", "Check"], Token); }
            catch (IOException)
            {
                await Tell(header, meta + "\nWindows 11 needs a supported CPU, Hyper-V with VM management permission, Generation 2 firmware, Secure Boot, virtual TPM 2.0 and licensed media.\n\nEnable Hyper-V in Windows Optional Features or ask your administrator for VM management access. HazeRun never bypasses Windows requirements or activation.");
                return;
            }
        }
        if (!hyper && (host.Runtime == "" || host.Firmware == ""))
        {
            var detectedQemu = DetectQemuFolder();
            var hasDetected = !string.IsNullOrEmpty(detectedQemu) && Host.Probe(detectedQemu, S.Config.Storage).Firmware != "";
            var qemuOptions = new List<(string, Func<Task>)>();
            if (hasDetected)
                qemuOptions.Add(($"Use detected QEMU ({detectedQemu})", async () =>
                {
                    Save(S.Config with { Runtime = detectedQemu });
                    await Create(os, local, resume);
                }));
            qemuOptions.Add(("Install QEMU in HazeRun", async () =>
            {
                var installed = await InstallViaWinget("SoftwareFreedomConservancy.QEMU", "QEMU", () =>
                {
                    var found = DetectQemuFolder();
                    if (!string.IsNullOrEmpty(found) && Host.Probe(found, S.Config.Storage).Firmware != "")
                        Save(S.Config with { Runtime = found });
                    return Task.CompletedTask;
                });
                if (installed && S.HostInfo.Runtime != "" && S.HostInfo.Firmware != "")
                    await Create(os, local, resume);
            }));
            qemuOptions.Add(("Choose QEMU folder", async () => { if (await Runtime()) await Create(os, local, resume); }));
            await Menu(header, meta + "\nQEMU with qemu-img and BIOS firmware is required. Set it up directly inside HazeRun or choose an existing folder.", qemuOptions.ToArray());
            return;
        }
        if (hyper) meta += "\nRequires a compatible processor, Windows Hyper-V permissions, Generation 2, UEFI Secure Boot, virtual TPM 2.0, the Default Switch for networking and licensed Windows media.";
        var media = decision?.Bytes == null ? null : os?.Image;
        if (media == null && local == null)
        {
            await Menu(header, meta + "\nBring a trusted x86 or x64 ISO. HazeRun checks the format but cannot verify its publisher.",
                ("Choose downloaded ISO", async () => { if (await Pick(".iso") is { } iso) await Create(os, iso); }));
            return;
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
        var info = Stack(Label(meta + "\nMachine storage · " + S.Config.Storage), Label(media == null ? path + " · Local, unverified" : new Uri(media.Url).Host + " · SHA-256 verification\nSave to " + Path.GetDirectoryName(path)),
            Label($"{suggestion.Cores} CPUs  ·  {suggestion.Ram} MB RAM  ·  {suggestion.Disk} GB disk\n" +
            (hyper ? "Hyper-V" : tcg.IsChecked == true ? "TCG · slower emulation" : "WHPX preferred") + " · Compatibility inferred"), name);
        if (!hyper) info.Children.Add(mode);
        info.Children.Add(new Expander { Header = "Advanced resources", Content = options, HorizontalAlignment = HorizontalAlignment.Stretch });
        var dialog = Dialog(header, info, "Create machine", "Cancel");
        var choice = await dialog.ShowAsync();
        if (choice != ContentDialogResult.Primary) return;
        var requested = new Limits(Capacity.Whole(ram.Value), Capacity.Whole(cpu.Value), Capacity.Whole(disk.Value));
        if (string.IsNullOrWhiteSpace(name.Text)) throw new IOException("Choose a machine name before continuing.");
        if (!hyper)
        {
            await Tools.Run(S.Machines.Engine, ["--version"], Token);
            await Tools.Run(Path.Combine(S.Config.Runtime, "qemu-img.exe"), ["--version"], Token);
        }
        bool live = mode.SelectedIndex == 1;
        if (requested.Ram < spec.Ram || requested.Cores < spec.Cores || !live && requested.Disk < spec.Disk)
            throw new IOException($"Minimum resources · {spec.Ram} MB RAM, {spec.Cores} CPUs, {spec.Disk} GB disk.");
        var setup = new MachineSetup(os?.Id ?? "", name.Text, requested, live, nat.IsChecked == true, tcg.IsChecked == true,
            string.IsNullOrEmpty(saved?.DraftId) ? Guid.NewGuid().ToString("N") : saved.DraftId, S.Config.Storage);
        if (media != null) Capacity.Check(S.Config.Storage, live ? 0 : (long)requested.Disk << 30, path, media.Bytes);
        S.HostInfo.Check(requested, S.Machines.List().Where(m => m.Active).Select(m => m.Resources), S.Config.Cap, !live);
        if (media != null)
        {
            path = await Download(media, directory, setup);
            Cancel.Content = "Cancel";
            Progress.IsIndeterminate = true;
        }
        if (hyper) await S.Windows11(name.Text, path, requested, Token);
        else
        {
            var machine = await S.Machines.Create(name.Text, path, requested, live, nat.IsChecked == true, tcg.IsChecked == true, Token, os?.Family ?? "Linux", verified: media);
            if (media != null)
            {
                var key = Transfers.Id(media, Path.GetDirectoryName(path)!, setup);
                if (S.Db.Get<Transfer>("download", key) is { } completed)
                    S.Db.Save("download", key, completed with { Setup = null });
            }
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
        foreach (string action in status.Trim() switch { "Off" => new[] { "Start", "Eject", "Snapshot" }, "Paused" => ["Resume"], "Running" => ["Pause", "Stop", "Restart", "Snapshot"], _ => [] })
            commands.Add((action, async () => { if (action == "Restart" && !await Confirm("Restart machine?", h.Name, "Restart")) return; await h.Run(action, Token); if (action == "Start") h.Display(); }));
        S.Db.Save("hyper", h.Id, h with { Status = status.Trim(), VmId = h.Identity() });
        await Menu(h.Name, status + h.Folder + "\nUse Hyper-V Manager for external configuration or recovery.", commands.ToArray());
    }
    async Task MachineActions(Machine selected)
    {
        var svc = S.Machines;
        var m = svc.Get(selected.Id);
        string id = m.Id;
        var cmds = new List<(string, Func<Task>)>();
        void Add(string title, Func<Task> action) => cmds.Add((title, action));
        async Task Qmp(string command)
        {
            if (command == "system_reset") S.Db.Remove("last-event", id);
            await svc.Command(id, command, Token);
            if (command == "show") return;
            Notice.Text = "Request acknowledged. Waiting for the guest…";
            for (int i = 0; i < 120; i++)
            {
                var current = svc.Get(id);
                if (command switch
                {
                    "stop" => current.State == "Paused",
                    "cont" => current.State == "Running",
                    "system_reset" => S.Db.Get<string>("last-event", id) == "RESET",
                    _ => !current.Active
                }) { Notice.Text = "Completed · " + current.State; return; }
                await Task.Delay(250, Token);
            }
            Notice.Text = "Still pending. Check the guest display. No automatic force-off.";
        }
        if (m.Active)
        {
            Add("Show display", () => Qmp("show"));
            if (m.State == "Monitor unavailable") { await Menu(m.Name, m.Error ?? m.State, cmds.ToArray()); return; }
            if (m.State == "Paused") Add("Resume", () => Qmp("cont")); else Add("Pause", () => Qmp("stop"));
            Add("Restart", async () => { if (await Confirm("Reset machine?", "Unsaved guest work may be lost.", "Restart")) await Qmp("system_reset"); });
            if (m.State != "Paused") Add("Shut down", () => Qmp("system_powerdown"));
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
                    svc.Change(id, new(Capacity.Whole(ram.Value), Capacity.Whole(cpu.Value), m.Resources.Disk), false, tcg.IsChecked);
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
                    if (await Confirm("Revoke pairing?", $"Local port {existing.Port}. Stop the helper inside the guest. Pair again to rotate the key or replace a legacy pairing.", "Unpair")) S.Db.Remove("pair", id);
                    return;
                }
                var used = S.Db.All<Pairing>("pair").Select(p => p.Port).ToHashSet();
                var defaultPort = Enumerable.Range(19967, 1000).FirstOrDefault(p => !used.Contains(p), 19967);
                var port = Number("Local port", defaultPort, 1024, 65535);
                var cert = new TextBox { Header = "Guest certificate SHA-256", MaxLength = 64 };
                if (await Dialog("Pair guest helper", Stack(Label("Run the updated helper in this guest first to record its fingerprint. Verify it here. Forward localhost to this guest on the next boot."), cert, port), "Enable").ShowAsync() != ContentDialogResult.Primary) return;
                var secret = Pairing.Enable(S.Db, id, Capacity.Whole(port.Value), cert.Text.Trim());
                await Tell("Save this key privately now", "Shown once. Enter in the guest helper after each sign-in.\n" + secret);
            });
            Add("Remove from library", async () => { if (await Confirm("Remove entry only?", "Keep files at " + m.Folder, "Remove")) await svc.Remove(id, false, Token); });
            if (File.Exists(m.Disk)) Add("Delete machine disk", async () => { if (await Confirm("Permanently delete disk and snapshots?", m.Disk + "\nOriginal ISO will be kept.", "Delete disk")) await svc.Remove(id, true, Token); });
        }
        var pending = S.Db.Get<string>("checkpoint", id) == null ? "" : "\nCheckpoint interrupted. Inspect the disk offline before continuing.";
        try { await Menu(m.Name, $"{m.State} · {m.Profile}\n{m.Folder}\n{m.Iso ?? "Disk boot"}\n{m.Error}{pending}", cmds.ToArray()); }
        finally { Draw(); }
    }

    async Task ConnectAppleInApp(string header, string meta)
    {
        var actions = new List<(string, Func<Task>)>();
        foreach (var mac in S.Db.All<RemoteMac>("mac"))
            actions.Add(($"Use {mac.Host} ({mac.User})", () => Now(() => Go(RemoteItem))));
        actions.Add(("Add remote Mac", async () =>
        {
            var host = new TextBox { Header = "Mac hostname", PlaceholderText = "studio.local" };
            var user = new TextBox { Header = "Mac username" };
            if (await Dialog("Add remote Mac", Stack(host, user, Label("Verify the Mac host key in Windows OpenSSH first. Credentials stay in your SSH agent and viewer.")), "Save").ShowAsync() != ContentDialogResult.Primary) return;
            var mac = new RemoteMac(Guid.NewGuid().ToString("N"), host.Text.Trim(), user.Text.Trim());
            mac.Validate();
            S.Db.Save("mac", mac.Id, mac);
            Go(RemoteItem);
        }));
        if (DetectTigerVncExe() == "")
            actions.Add(("Install TigerVNC in HazeRun", async () =>
            {
                await InstallViaWinget("TigerVNC.TigerVNC", "TigerVNC viewer", () =>
                {
                    var found = DetectTigerVncExe();
                    if (!string.IsNullOrEmpty(found)) Save(S.Config with { Viewer = found });
                    return Task.CompletedTask;
                });
            }));
        actions.Add(("Open Remote Devices", () => Now(() => Go(RemoteItem))));
        await Menu(header, meta + "\nApple licensing and Xcode require a Mac you control. Set up and connect directly inside HazeRun using SSH and Screen Sharing.", actions.ToArray());
    }

    async Task InstallAndroidRelease(Release os, string meta)
    {
        var sdk = S.Android;
        if (!sdk.HasTools)
        {
            await Menu(os.Name, meta + $"\nAndroid SDK folder · {S.Config.Sdk}\nHazeRun can download and set up Google's official SDK command-line tools, Emulator and Platform Tools directly inside this app.",
                ("Set up Android SDK here", async () =>
                {
                    if (await InstallAndroidSdkTools(installRuntimePackages: true))
                        await InstallAndroidRelease(os, meta);
                }),
                ("Choose SDK folder", async () =>
                {
                    if (await Pick() is { } folder) { Save(S.Config with { Sdk = folder }); await InstallAndroidRelease(os, meta); }
                }),
                ("Manage Android devices", AndroidDevices));
            return;
        }

        var abi = S.HostInfo.Arch == "X64" ? "x86_64" : "arm64-v8a";
        var installed = sdk.Images().ToArray();
        var images = Android.Matching(os.Edition, installed, abi).ToArray();
        if (images.Length == 0 && sdk.HasCommandLineTools)
        {
            Notice.Text = $"Checking official Android system images for {os.Edition}…";
            images = Android.Matching(os.Edition, await sdk.Available(Token), abi).ToArray();
        }
        if (images.Length == 0)
        {
            await Menu(os.Name, meta + "\nNo matching phone image for " + os.Edition + " · " + abi +
                ". Choose a different Android release or manage existing devices.",
                ("Manage devices", AndroidDevices));
            return;
        }
        var choice = Choice("Phone image · API, variant and ABI", images);
        if (await Dialog(os.Name, Stack(Label(meta), choice), "Continue").ShowAsync() != ContentDialogResult.Primary) return;
        var image = (string)choice.SelectedItem;
        if (!installed.Contains(image))
        {
            if (!await Confirm("Install Android system image",
                $"Package · {image}\nDestination · {S.Config.Sdk}\n\nDownload and install directly inside HazeRun. Continuing confirms acceptance of the Android Software Development Kit License Agreement.",
                "Accept & install")) return;
            Notice.Text = $"Installing {image}…";
            await sdk.InstallPackages([image], licensesApproved: true, Token);
            if (!sdk.Images().Contains(image))
                throw new IOException("Image unavailable after install. Check free space and network access.");
        }
        var safeName = "HazeRun_" + image.Split(';')[1].Replace('-', '_') + "_" + Guid.NewGuid().ToString("N")[..10];
        var size = new FileInfo(Path.Combine(S.Config.Sdk, image.Replace(';', Path.DirectorySeparatorChar), "system.img")).Length;
        if (!await Confirm("Create and launch Android device?", $"{image}\nInstalled system image · {Size(size)}\nAVD · {Path.Combine(Android.AvdHome, safeName)}", "Create & start")) return;
        await sdk.Create(safeName, image, Token);
        vm.Discover = false;
        vm.Source = "AVD:" + safeName;
        vm.Installed.Clear();
        vm.Platform = "All";
        Go(AppsItem);
        Notice.Text = $"Launching {safeName}…";
        await FindApps();
    }

}
