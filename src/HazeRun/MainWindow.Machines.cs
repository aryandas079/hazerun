using HazeRun.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.IO;
using static HazeRun.LibraryViewModel;

namespace HazeRun;

public sealed partial class MainWindow
{
    async Task<string> Download(Media image, string directory, MachineSetup? setup, string[]? mirrors = null)
    {
        Cancel.Content = "Pause";
        var token = Token;
        var progress = new Progress<Transfer>(t =>
        {
            if (operation == null || Token != token) return;
            Progress.IsIndeterminate = false;
            Progress.Value = 100d * t.Received / t.Image.Bytes;
            var eta = t.Speed >= 10000 ? $" · ~{Math.Max(1, (long)Math.Ceiling((t.Image.Bytes - t.Received) / t.Speed))}s left" : "";
            Notice.Text = $"{t.State} · {Size(t.Received)} of {Size(t.Image.Bytes)} · {Size((long)t.Speed)}/s{eta}";
        });
        var transfers = new Transfers(S.Db, Web.Client);
        string cached = Transfers.Destination(image, directory);
        try { return await transfers.Fetch(image, directory, progress, token, setup, mirrors); }
        catch (InvalidDataException) when (File.Exists(cached))
        {
            string recovery = Tools.Child(S.Downloads, Guid.NewGuid().ToString("N"));
            if (!await Confirm("Cached image failed verification",
                $"Keep the original at {cached}\nDownload a new copy ({Size(image.Bytes)}) to {recovery}?", "Download again")) throw;
            return await transfers.Fetch(image, recovery, progress, token, setup, mirrors);
        }
    }

    void Downloads()
    {
        CTA("Refresh", () => Now(Draw));
        if (installing is { } currentInstall)
        {
            Row("\uE896", currentInstall.Name, "In progress · see progress above", "Status", () => Task.CompletedTask);
            rows[^1].Immediate = () => Notice.Text = $"{currentInstall.Name} is in progress. {installQueue.Count} queued.";
            foreach (var queued in installQueue)
            {
                Row("\uE896", queued.Name, "Queued for installation", "Remove", () => Task.CompletedTask);
                rows[^1].Immediate = () =>
                {
                    for (int i = installQueue.Count; i > 0; i--)
                    {
                        var item = installQueue.Dequeue();
                        if (item.Id != queued.Id) installQueue.Enqueue(item);
                    }
                    Draw();
                };
            }
        }
        foreach (var t in S.Db.All<Transfer>("download"))
        {
            var dir = Path.GetDirectoryName(t.Path)!;
            var state = t.State is "Connecting" or "Reconnecting" or "Downloading" or "Verifying" && !t.Busy ? "Interrupted" : t.State;
            var release = S.Catalog.Items.FirstOrDefault(r => r.Image?.Digest == t.Image.Digest && r.Image?.Bytes == t.Image.Bytes && (t.Setup == null || r.Id == t.Setup.ReleaseId));
            var actions = new List<(string, Func<Task>)>();
            if (release != null)
                actions.Add((state == "Verified" ? "Install & Launch" : "Resume & Install", () => Create(release, resume: t)));
            if (release?.Image is { } current)
                actions.Add((state == "Verified" ? "Verify again" : "Resume download", async () => { await Download(current, dir, t.Setup, release.Mirrors); }));
            else if (File.Exists(t.Path))
                actions.Add(("Verify saved bytes", () => Transfers.Verify(t.Path, t.Image, Token)));
            actions.Add((state == "Verified" ? "Remove from list" : "Cancel transfer", async () =>
            {
                var part = Tools.Child(dir, Path.GetFileName(Transfers.Destination(t.Image, dir)) + ".partial");
                bool discard = File.Exists(part) && !S.Db.All<Transfer>("download").Any(other => other.Key != t.Key && other.Path == t.Path);
                if (discard && !await Confirm("Discard partial download?", part, "Discard")) return;
                if (!Directory.Exists(dir)) { S.Db.Remove("download", t.Key); Draw(); return; }
                using var held = File.Open(Tools.Child(dir, t.Image.Digest + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                if (discard && File.Exists(part) && !S.Db.All<Transfer>("download").Any(other => other.Key != t.Key && other.Path == t.Path))
                    File.Delete(part);
                S.Db.Remove("download", t.Key); Draw();
            }));
            var remaining = Math.Max(0, t.Image.Bytes - t.Received);
            Row("\uE896", Path.GetFileName(new Uri(t.Image.Url).AbsolutePath),
                $"{state} · {Size(t.Received)} / {Size(t.Image.Bytes)} ({Size(remaining)} left) · {new Uri(t.Image.Url).Host}  {t.Error}",
                state == "Verified" ? "Install" : "Manage",
                () => Menu("Download Manager", $"{t.Image.Url}\n{t.Path}\n{t.Image.DigestType}: {t.Image.Digest}", actions.ToArray()));
        }
        Section.Text = rows.Count == 0
            ? "No downloads yet. Choose an OS with Download & Install to track resumable transfers here."
            : "Paused and interrupted downloads retain partial files for resume across restarts.";
    }

    async Task InstallCustomOs()
    {
        string? familyChoice = null;
        await Menu("Install Custom OS", "Select the operating system family for your legally obtained local image.",
            ("Linux (ISO, IMG, RAW, QCOW2, VHD/X, VMDK, OVA/F)", () => Now(() => familyChoice = "Linux")),
            ("Android (system.img or x86 ISO)", () => Now(() => familyChoice = "Android")),
            ("Windows (licensed ISO, VHD/X, QCOW2)", () => Now(() => familyChoice = "Windows")));
        if (familyChoice == null) return;

        var picked = await PickAny(ImageInspector.SupportedExtensions);
        if (picked == null) return;

        var info = ImageInspector.Inspect(picked, familyChoice);
        if (info.Family == "Android" && info.Format == "Android System Image")
        {
            await Tell("Android System Image detected",
                $"File · {Path.GetFileName(info.Path)}\nFormat · {info.Format}\nBackend · {info.Backend}\n\n" +
                "Import system images into your Android SDK folder and create an AVD via Android devices. Phone OTA dumps are not supported.");
            await AndroidDevices();
            return;
        }

        var safeName = string.Concat(Path.GetFileNameWithoutExtension(info.Path).Where(c => !Path.GetInvalidFileNameChars().Contains(c)).Take(48)).Trim();
        if (safeName.Length == 0) safeName = info.Family;
        var installFolderBox = new TextBox { Text = Path.Combine(S.Config.Storage, safeName), HorizontalAlignment = HorizontalAlignment.Stretch };
        var browseBtn = new Button { Content = new FontIcon { Glyph = "\uE8B7", FontSize = 15 }, VerticalAlignment = VerticalAlignment.Bottom };
        browseBtn.Click += async (_, _) => { if (await Pick() is { } f) installFolderBox.Text = f; };
        var folderGrid = new Grid { ColumnSpacing = 8 };
        folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(installFolderBox, 0); Grid.SetColumn(browseBtn, 1);
        folderGrid.Children.Add(installFolderBox); folderGrid.Children.Add(browseBtn);

        var nameBox = new TextBox { Header = "Virtual machine name", Text = safeName };
        var cpu = Number("Processors", info.Recommended.Cores, 1, S.HostInfo.Cpu);
        var ram = Number("Memory (MB)", info.Recommended.Ram, 256, 131072);
        var disk = Number("Disk (GB)", info.Recommended.Disk, 1, 2048);

        var summary = $"Format · {info.Format}  |  Family · {info.Family}  |  Arch · {info.Arch}\n" +
                      $"Firmware · {info.Firmware}  |  Backend · {info.Backend}\n" +
                      $"Recommended · {info.Recommended.Cores} CPUs · {info.Recommended.Ram} MB RAM · {info.Recommended.Disk} GB disk" +
                      (info.Warning != null ? $"\n\nNote: {info.Warning}" : "");

        var advanced = new Expander
        {
            Header = "Advanced settings",
            Content = Stack(nameBox, cpu, ram, disk),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (await Dialog($"Custom {info.Family} image", Stack(Label(summary), Label("Installation folder"), folderGrid, advanced), "Install", "Cancel").ShowAsync() != ContentDialogResult.Primary)
            return;

        var storageDir = installFolderBox.Text.Trim();
        var specs = new Limits(Capacity.Whole(ram.Value), Capacity.Whole(cpu.Value), Capacity.Whole(disk.Value));
        if (info.Backend == "Hyper-V")
        {
            await S.Windows11(nameBox.Text, info.Path, specs, Token);
            Go(MachinesItem);
            return;
        }
        var host = S.HostInfo;
        if (host.Runtime == "" || host.Firmware == "")
        {
            await EnsureQemuReady();
            host = S.HostInfo;
            if (host.Runtime == "" || host.Firmware == "") return;
        }
        var manager = new Machines(S.Db, host.Runtime, storageDir, S.Config.Cap);
        var vmCreated = await manager.Create(nameBox.Text, info.Format == "ISO" ? info.Path : null, specs, false, false, !host.Whpx || host.Arch != "X64", Token, info.Family);
        Go(MachinesItem);
        try { await manager.Start(vmCreated.Id, Token); }
        finally { Draw(); }
    }

    async Task EnsureQemuReady()
    {
        var detectedQemu = DetectQemuFolder();
        var hasDetected = !string.IsNullOrEmpty(detectedQemu) && Host.Probe(detectedQemu, S.Config.Storage).Firmware != "";
        if (hasDetected)
        {
            Save(S.Config with { Runtime = detectedQemu });
            return;
        }
        await Menu("QEMU runtime required", "Set up QEMU directly inside HazeRun or choose an existing installation.",
            ("Install QEMU in HazeRun", async () =>
            {
                await InstallViaWinget("SoftwareFreedomConservancy.QEMU", "QEMU", () =>
                {
                    var found = DetectQemuFolder();
                    if (!string.IsNullOrEmpty(found) && Host.Probe(found, S.Config.Storage).Firmware != "")
                        Save(S.Config with { Runtime = found });
                    return Task.CompletedTask;
                });
            }),
            ("Choose QEMU folder", async () => await Runtime()));
    }

    async Task Create(Release? os, string? local = null, Transfer? resume = null)
    {
        if (os == null) { await InstallCustomOs(); return; }
        var decision = Capabilities.Resolve(os);

        if (os.Family == "Windows" && os.State == "microsoft")
        {
            await InstallWindowsHome(os);
            return;
        }
        if (decision.Target == "SDK")
        {
            await InstallAndroidRelease(os, Summary(os));
            return;
        }

        if (!os.IsOneClick && local == null)
        {
            var msg = $"{os.Name}\nStatus · {os.Status}\nLicence · {os.LicenseLabel}\n\n{decision.Reason}" +
                      (os.SecurityWarning != null ? $"\n\nSecurity warning: {os.SecurityWarning}" : "") +
                      $"\n\nOfficial project: {os.Url}";
            await Menu(os.Name, msg,
                ("Install Custom OS (use your own image)", InstallCustomOs),
                ("Open official source", () => Now(() => Shell.Browser(os.Url))));
            return;
        }

        var media = os.Image!;
        var defaultFolder = resume != null
            ? Path.GetDirectoryName(resume.Path)!
            : Path.Combine(S.Config.Storage, string.Concat(os.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim());
        var host = S.HostInfo;
        if (host.Runtime == "" || host.Firmware == "")
        {
            await EnsureQemuReady();
            host = S.HostInfo;
            if (host.Runtime == "" || host.Firmware == "") return;
        }

        var targetDir = defaultFolder;
        Directory.CreateDirectory(targetDir);
        var minimum = os.Minimum ?? new Limits(1024, 1, 16);
        var preferred = host.Suggest(os.Recommended ?? minimum);
        var cap = S.Config.Cap;
        var active = S.Machines.List().Where(m => m.Active).Select(m => m.Resources).ToArray();
        var autoSpec = new Limits(
            Math.Max(minimum.Ram, Math.Min(preferred.Ram, Math.Min(host.FreeRam - 768, cap.Ram - active.Sum(m => m.Ram)))),
            Math.Max(minimum.Cores, Math.Min(preferred.Cores, Math.Min(cap.Cores, host.Cpu) - active.Sum(m => m.Cores))),
            Math.Max(minimum.Disk, Math.Min(preferred.Disk, cap.Disk)));
        bool useTcg = !host.Whpx || host.Arch != "X64";
        var setup = new MachineSetup(os.Id, os.Name, autoSpec, false, true, useTcg,
            resume?.Setup?.DraftId is { Length: > 0 } existingDraft ? existingDraft : Guid.NewGuid().ToString("N"), targetDir);

        if (IsoArchive.NeedsSevenZip(media) && !File.Exists(IsoArchive.SevenZip))
        {
            if (!await InstallViaWinget("7zip.7zip", "7-Zip for compressed installation media")) return;
            if (!File.Exists(IsoArchive.SevenZip)) throw new IOException("Install 7-Zip in Program Files to unpack this image.");
        }
        var destIso = Transfers.Destination(media, targetDir);
        Capacity.Check(targetDir, (long)autoSpec.Disk << 30, destIso, media.Bytes);
        host.Check(autoSpec, active, cap, true);

        string? alpinePassword = null;
        if (os.Id == "alpine-linux")
        {
            var password = new PasswordBox { Header = "Root password", MaxLength = 100 };
            var repeat = new PasswordBox { Header = "Confirm password", MaxLength = 100 };
            var modal = Dialog("Install Alpine Linux", Stack(Label("Choose 8–100 printable ASCII characters for the guest. Setup will install Alpine on a new virtual disk."), password, repeat), "Install", "Cancel");
            modal.IsPrimaryButtonEnabled = false;
            void CheckPassword(object sender, RoutedEventArgs args) => modal.IsPrimaryButtonEnabled =
                password.Password.Length >= 8 && password.Password.All(c => c is >= ' ' and <= '~') && password.Password == repeat.Password;
            password.PasswordChanged += CheckPassword;
            repeat.PasswordChanged += CheckPassword;
            if (await modal.ShowAsync() != ContentDialogResult.Primary) return;
            alpinePassword = password.Password;
        }
        var isoPath = await Download(media, targetDir, setup, os.Mirrors);
        Cancel.Content = "Cancel";
        Progress.IsIndeterminate = true;

        var manager = new Machines(S.Db, host.Runtime, targetDir, S.Config.Cap);
        Notice.Text = media.Archived ? $"Extracting {os.Name} installation media…" : $"Preparing {os.Name} on a new virtual disk…";
        var machine = await manager.Create(os.Name, isoPath, autoSpec, false, true, useTcg, Token, os.Family, verified: media, alpinePassword: alpinePassword);
        var key = Transfers.Id(media, Path.GetDirectoryName(isoPath)!, setup);
        if (S.Db.Get<Transfer>("download", key) is { } completed)
            S.Db.Save("download", key, completed with { Setup = null });

        Go(MachinesItem);
        if (machine.Iso == null)
        {
            Notice.Text = $"{os.Name} is installed. Select Play and sign in as root.";
            return;
        }
        try { await manager.Start(machine.Id, Token); }
        finally { Draw(); }
        Notice.Text = $"{os.Name} booted into official guest installer. Complete setup inside the VM display.";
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
            if (m.State == "Paused") Add("Resume", () => Qmp("cont"));
            else { Add("Pause", () => Qmp("stop")); Add("Save state", () => Qmp("stop")); }
            Add("Restart", async () => { if (await Confirm("Reset machine?", "Unsaved guest work may be lost.", "Restart")) await Qmp("system_reset"); });
            if (m.State != "Paused") Add("Shutdown", () => Qmp("system_powerdown"));
            Add("Force off", async () => { if (await Confirm("Force off " + m.Name + "?", "Use only if normal shutdown fails.", "Force off")) await Qmp("quit"); });
        }
        else
        {
            Add("Launch", () => svc.Start(id, Token));
            Add("Rename", async () =>
            {
                var box = new TextBox { Header = "New name", Text = m.Name, MaxLength = 80 };
                if (await Dialog("Rename machine", box, "Save").ShowAsync() == ContentDialogResult.Primary)
                    svc.Rename(id, box.Text);
            });
            Add("Edit hardware configuration", async () =>
            {
                var ram = Number("Memory (MB)", m.Resources.Ram, 256, 131072);
                var cpu = Number("Processors", m.Resources.Cores, 1, 128);
                var tcg = new CheckBox { Content = "Use slower TCG emulation", IsChecked = m.Tcg };
                if (await Dialog("Hardware configuration", Stack(cpu, ram, tcg), "Save").ShowAsync() == ContentDialogResult.Primary)
                    svc.Change(id, new(Capacity.Whole(ram.Value), Capacity.Whole(cpu.Value), m.Resources.Disk), false, tcg.IsChecked);
            });
            Add("Open installation folder", () => Now(() =>
            {
                if (Directory.Exists(m.Folder))
                    Process.Start(Tools.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), [m.Folder]));
            }));
            if (File.Exists(m.Disk))
            {
                if (m.Iso != null) Add("Eject ISO", () => Now(() => svc.Change(id, m.Resources, true)));
                Add("Clone", () => svc.Create(m.Name + " copy", m.Iso, m.Resources, false, m.Nat, m.Tcg, Token, m.Profile, m, m.Verified));
                Add("Take snapshot", () => svc.Snap(id, false, Token));
                Add("Restore snapshot", async () => { if (await Confirm("Discard changes since the snapshot?", m.Disk, "Restore")) await svc.Snap(id, true, Token); });
                Add("Export disk", async () =>
                {
                    if (await Pick() is { } folder)
                    {
                        var outFile = await svc.Export(id, folder, Token);
                        Notice.Text = "Exported to " + outFile;
                    }
                });
            }
            if (m.Nat) Add("Guest app pairing", async () =>
            {
                if (S.Db.Get<Pairing>("pair", id) is { } existing)
                {
                    if (await Confirm("Revoke pairing?", $"Local port {existing.Port}. Stop the helper inside the guest.", "Unpair")) S.Db.Remove("pair", id);
                    return;
                }
                var used = S.Db.All<Pairing>("pair").Select(p => p.Port).ToHashSet();
                var defaultPort = Enumerable.Range(19967, 1000).FirstOrDefault(p => !used.Contains(p), 19967);
                var port = Number("Local port", defaultPort, 1024, 65535);
                var cert = new TextBox { Header = "Guest certificate SHA-256", MaxLength = 64 };
                if (await Dialog("Pair guest helper", Stack(Label("Run the updated helper in this guest first to record its fingerprint."), cert, port), "Enable").ShowAsync() != ContentDialogResult.Primary) return;
                var secret = Pairing.Enable(S.Db, id, Capacity.Whole(port.Value), cert.Text.Trim());
                await Tell("Save this key privately now", "Shown once. Enter in the guest helper after each sign-in.\n" + secret);
            });
            Add("Remove from library", async () => { if (await Confirm("Remove entry only?", "Keep files at " + m.Folder, "Remove")) await svc.Remove(id, false, Token); });
            Add("Uninstall OS", async () =>
            {
                var hasDisk = File.Exists(m.Disk);
                var isoInDownloads = m.Iso != null && File.Exists(m.Iso) &&
                    Path.GetFullPath(m.Iso).StartsWith(Path.GetFullPath(S.Downloads) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !svc.List().Any(other => other.Id != id && string.Equals(other.Iso, m.Iso, StringComparison.OrdinalIgnoreCase));
                var msg = hasDisk
                    ? (isoInDownloads
                        ? $"Permanently delete disk, snapshots, and downloaded ISO image?\n{m.Disk}\n{m.Iso}"
                        : $"Permanently delete disk and snapshots at {m.Disk}?\nOriginal ISO will be kept.")
                    : $"Remove {m.Name} and its machine entry from HazeRun?";
                if (!await Confirm($"Uninstall {m.Name}?", msg, "Uninstall")) return;
                await svc.Remove(id, hasDisk, Token);
                if (isoInDownloads && m.Iso != null && File.Exists(m.Iso)) File.Delete(m.Iso);
            });
        }
        var pending = S.Db.Get<string>("checkpoint", id) == null ? "" : "\nCheckpoint interrupted. Inspect the disk offline before continuing.";
        try { await Menu(m.Name, $"{m.State} · {m.Profile}\n{m.Folder}\n{m.Iso ?? "Disk boot"}\n{m.Error}{pending}", cmds.ToArray()); }
        finally { Draw(); }
    }

    readonly HashSet<string> recoveryFailures = new();

    void CheckPendingAndroid()
    {
        if (closing || operation != null || S.Catalog.Items.Count == 0) return;
        var pending = S.Db.All<PendingAndroid>("android-install");
        if (pending.Count == 0) return;
        Run(async () =>
        {
            foreach (var job in pending)
            {
                if (job.Sdk != S.Config.Sdk || recoveryFailures.Contains(job.Device)) continue;
                var release = S.Catalog.Items.FirstOrDefault(r => r.Id == job.ReleaseId && Capabilities.Resolve(r).Target == "SDK");
                if (release == null || !S.Android.HasTools || !S.Android.Images().Contains(job.Package)) continue;
                try { await FinishAndroid(job, release); }
                catch { recoveryFailures.Add(job.Device); throw; }
            }
        });
    }

    async Task FinishAndroid(PendingAndroid job, Release release)
    {
        Token.ThrowIfCancellationRequested();
        var sdk = S.Android;
        if (job.Sdk != S.Config.Sdk || !job.Device.StartsWith("HazeRun_", StringComparison.Ordinal))
            throw new IOException("Check your SDK folder and retry this Android installation.");
        var device = Android.Name(job.Device);
        using var gate = File.Open(Tools.Child(S.Db.Root, device + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        Progress.IsIndeterminate = true;
        Notice.Text = $"Creating {release.Name} virtual device…";
        if (!File.Exists(Tools.Child(Android.AvdHome, device + ".ini")))
            await sdk.Create(device, job.Package, Token);
        if (sdk.ImageOf(device) != job.Package) throw new IOException("The device uses a different Android image.");
        S.Db.Transaction(() =>
        {
            S.Db.Save("avd", device, job.Package);
            S.Db.Save("avd-name", device, release.Name);
            S.Db.Remove("android-install", job.ReleaseId);
        });
        Go(MachinesItem);
        Notice.Text = $"{release.Name} is ready. Select Play to start it.";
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
        var images = os.Edition != null ? Android.Matching(os.Edition, installed, abi).ToArray()
            : installed.Where(p => p.EndsWith(";" + abi)).ToArray();
        AndroidDownload? archive = null;
        if (images.Length == 0 && os.Edition != null)
        {
            Notice.Text = $"Checking {os.Name} download size…";
            archive = await AndroidDownload.Find(os.Edition, abi, Token);
            if (archive != null) images = [archive.Package];
        }
        if (images.Length == 0 && sdk.HasCommandLineTools)
        {
            Notice.Text = "Checking official Android system images…";
            var remote = await sdk.Available(Token);
            images = os.Edition != null ? Android.Matching(os.Edition, remote, abi).ToArray() : remote.Where(p => p.EndsWith(";" + abi)).ToArray();
        }
        if (images.Length == 0)
        {
            await Menu(os.Name, meta + $"\nNo matching {abi} system image found in SDK Manager.",
                ("Manage devices", AndroidDevices));
            return;
        }
        var image = images[0];
        if (os.Edition == null)
        {
            var choice = Choice("System image · API, variant and ABI", images);
            if (await Dialog(os.Name, Stack(Label(meta), choice), "Continue").ShowAsync() != ContentDialogResult.Primary) return;
            image = (string)choice.SelectedItem;
        }
        var pending = S.Db.Get<PendingAndroid>("android-install", os.Id);
        var job = pending != null && pending.Sdk == S.Config.Sdk && pending.Package == image
            ? pending : new PendingAndroid(os.Id, image, "HazeRun_" + image.Split(';')[1].Replace('-', '_') + "_" + Guid.NewGuid().ToString("N")[..10], S.Config.Sdk);
        if (!installed.Contains(image))
        {
            var size = archive != null ? $" · {Size(archive.Bytes)}" : "";
            if (!await Confirm($"Install {os.Name}{size}",
                $"Package · {image}\nDestination · {S.Config.Sdk}\n\nContinuing confirms acceptance of the Android Software Development Kit License Agreement.",
                "Accept & install")) return;
            S.Db.Save("android-install", os.Id, job);
            Notice.Text = $"Starting {os.Name} download{size}…";
            var task = sdk.InstallPackages([image], licensesApproved: true, Token);
            var clock = Stopwatch.StartNew();
            long previous = 0;
            while (!task.IsCompleted)
            {
                if (await Task.WhenAny(task, Task.Delay(750)) == task) break;
                if (Token.IsCancellationRequested)
                {
                    Notice.Text = "Waiting for SDK Manager to finish safely. No further devices will be created.";
                    continue;
                }
                var bytes = Math.Max(previous, archive?.Received(S.Config.Sdk) ?? 0);
                if (archive == null || bytes == 0)
                    Notice.Text = $"Waiting for SDK Manager · {os.Name}{size} · {clock.Elapsed:mm\\:ss}";
                else if (bytes >= archive.Bytes)
                {
                    Progress.IsIndeterminate = true;
                    Notice.Text = $"Verifying and extracting {os.Name} · {Size(bytes)}";
                }
                else
                {
                    Progress.IsIndeterminate = false;
                    Progress.Value = 100d * bytes / archive.Bytes;
                    Notice.Text = $"Downloading {os.Name} · {Progress.Value:F1}% · {Size(bytes)} of {Size(archive.Bytes)}";
                }
                previous = bytes;
            }
            try { await task; }
            catch (OperationCanceledException) when (!closing)
            {
                S.Db.Remove("android-install", os.Id);
                throw;
            }
        }
        else S.Db.Save("android-install", os.Id, job);
        try { await FinishAndroid(job, os); }
        catch { recoveryFailures.Add(job.Device); throw; }
    }
}
