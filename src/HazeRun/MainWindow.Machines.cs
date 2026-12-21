using HazeRun.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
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
        foreach (var t in S.Db.All<Transfer>("download"))
        {
            var dir = Path.GetDirectoryName(t.Path)!;
            var state = t.State is "Connecting" or "Downloading" or "Verifying" && !t.Busy ? "Interrupted" : t.State;
            var release = S.Catalog.Items.FirstOrDefault(r => r.Image?.Sha256 == t.Image.Sha256 && r.Image?.Bytes == t.Image.Bytes && (t.Setup == null || r.Id == t.Setup.ReleaseId));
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
                using var held = File.Open(Tools.Child(dir, t.Image.Sha256 + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                if (discard && File.Exists(part) && !S.Db.All<Transfer>("download").Any(other => other.Key != t.Key && other.Path == t.Path))
                    File.Delete(part);
                S.Db.Remove("download", t.Key); Draw();
            }));
            var remaining = Math.Max(0, t.Image.Bytes - t.Received);
            Row("\uE896", Path.GetFileName(new Uri(t.Image.Url).AbsolutePath),
                $"{state} · {Size(t.Received)} / {Size(t.Image.Bytes)} ({Size(remaining)} left) · {new Uri(t.Image.Url).Host}  {t.Error}",
                state == "Verified" ? "Install" : "Manage",
                () => Menu("Download Manager", $"{t.Image.Url}\n{t.Path}\nSHA-256: {t.Image.Sha256}", actions.ToArray()));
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

        if (os.State == "manual" && os.Family == "Windows")
        {
            var winLogo = ResolveLogo(os);
            var winHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            if (winLogo is not (null or "Other"))
                winHeader.Children.Add(new Image { Source = new SvgImageSource(new Uri($"ms-appx:///Assets/Platforms/{winLogo}.svg")), Width = 40, Height = 40 });
            winHeader.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = $"Install {os.Name}", FontSize = 20, FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = $"Windows · {os.Arch ?? "x86_64"} · {os.LicenseLabel}", FontSize = 12.5, Opacity = 0.72, TextWrapping = TextWrapping.Wrap }
                }
            });
            var body = Stack(
                winHeader,
                Label(os.InstallNotes ?? "Windows requires your own licensed ISO from Microsoft. HazeRun never bypasses activation or hardware checks."));
            var pickBtn = new Button
            {
                Content = "Select downloaded ISO & Install",
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 10, 0, 10),
                CornerRadius = new CornerRadius(6)
            };
            var msBtn = new Button
            {
                Content = "Open official Microsoft download page",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(6)
            };
            var cancelWin = new Button
            {
                Content = "Cancel",
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Center
            };
            string winAction = "";
            var winModal = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Content = body };
            pickBtn.Click += (_, _) => { winAction = "pick"; winModal.Hide(); };
            msBtn.Click += (_, _) => { winAction = "ms"; winModal.Hide(); };
            cancelWin.Click += (_, _) => winModal.Hide();
            body.Children.Add(pickBtn);
            body.Children.Add(msBtn);
            body.Children.Add(cancelWin);
            await winModal.ShowAsync();
            if (winAction == "ms") Shell.Browser(os.Url);
            else if (winAction == "pick") await InstallCustomOs();
            return;
        }

        if (decision.Target == "SDK")
        {
            var sdkFolderBox = new TextBox { Text = S.Config.Sdk, HorizontalAlignment = HorizontalAlignment.Stretch };
            var sdkBrowse = new Button { Content = new FontIcon { Glyph = "\uE8B7", FontSize = 15 }, VerticalAlignment = VerticalAlignment.Center };
            sdkBrowse.Click += async (_, _) => { if (await Pick() is { } f) sdkFolderBox.Text = f; };
            var sdkFolderRow = new Grid { ColumnSpacing = 8 };
            sdkFolderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sdkFolderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(sdkFolderBox, 0); Grid.SetColumn(sdkBrowse, 1);
            sdkFolderRow.Children.Add(sdkFolderBox); sdkFolderRow.Children.Add(sdkBrowse);

            var aHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            aHeader.Children.Add(new Image { Source = new SvgImageSource(new Uri("ms-appx:///Assets/Platforms/Android.svg")), Width = 40, Height = 40 });
            aHeader.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = $"Install {os.Name}", FontSize = 20, FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = $"Android · {(S.HostInfo.Arch == "X64" ? "x86_64" : "arm64-v8a")} · Official SDK Image", FontSize = 12.5, Opacity = 0.72 }
                }
            });
            var aBody = Stack(
                aHeader,
                Label("Downloads the matching official Android Emulator system image via SDK Manager, creates a virtual device, and boots it inside HazeRun."),
                new StackPanel { Spacing = 6, Children = { new TextBlock { Text = "Installation folder (Android SDK)", FontWeight = FontWeights.SemiBold, FontSize = 13 }, sdkFolderRow } });
            var aConfirm = new Button
            {
                Content = "Download & Install",
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 10, 0, 10),
                CornerRadius = new CornerRadius(6)
            };
            var aCancel = new Button
            {
                Content = "Cancel",
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Center
            };
            bool aProceed = false;
            var aModal = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Content = aBody };
            aConfirm.Click += (_, _) => { aProceed = true; aModal.Hide(); };
            aCancel.Click += (_, _) => aModal.Hide();
            aBody.Children.Add(aConfirm);
            aBody.Children.Add(aCancel);
            await aModal.ShowAsync();
            if (!aProceed) return;
            var chosenSdk = sdkFolderBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(chosenSdk) && chosenSdk != S.Config.Sdk)
                Save(S.Config with { Sdk = chosenSdk });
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

        // Minimal one-click "Download & Install" dialog matching the user's design.
        var media = os.Image!;
        var defaultFolder = resume != null
            ? Path.GetDirectoryName(resume.Path)!
            : Path.Combine(S.Config.Storage, string.Concat(os.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim());
        var folderBox = new TextBox { Text = defaultFolder, HorizontalAlignment = HorizontalAlignment.Stretch };
        var browseBtn = new Button { Content = new FontIcon { Glyph = "\uE8B7", FontSize = 15 }, VerticalAlignment = VerticalAlignment.Center };
        browseBtn.Click += async (_, _) => { if (await Pick() is { } picked) folderBox.Text = picked; };

        var logoName = ResolveLogo(os);
        UIElement headerIcon = logoName is not (null or "Other")
            ? new Image { Source = new SvgImageSource(new Uri($"ms-appx:///Assets/Platforms/{logoName}.svg")), Width = 40, Height = 40 }
            : new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LibraryAccentSoft"], Child = new TextBlock { Text = "OS", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold } };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(headerIcon);
        header.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = $"Install {os.Name}", FontSize = 20, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = $"{os.Family} · {os.Arch ?? "x86_64"} · {os.Channel}", FontSize = 12.5, Opacity = 0.72 }
            }
        });

        Grid StatRow(string label, string value)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var l = new TextBlock { Text = label, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
            var v = new TextBlock { Text = value, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(l, 0); Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
            return g;
        }

        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(folderBox, 0); Grid.SetColumn(browseBtn, 1);
        folderRow.Children.Add(folderBox); folderRow.Children.Add(browseBtn);

        var etaText = Transfers.EstimateTime(S.Db, media.Bytes) ?? "Measured on download";
        var content = Stack(
            header,
            StatRow("Download size", Size(media.Bytes)),
            StatRow("Estimated download time", etaText),
            new StackPanel { Spacing = 6, Children = { new TextBlock { Text = "Installation folder", FontWeight = FontWeights.SemiBold, FontSize = 13 }, folderRow } });

        var confirmBtn = new Button
        {
            Content = "Download & Install",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 10, 0, 10),
            CornerRadius = new CornerRadius(6)
        };
        var cancelBtn = new Button
        {
            Content = "Cancel",
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Center
        };
        bool proceed = false;
        var modal = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Content = content };
        confirmBtn.Click += (_, _) => { proceed = true; modal.Hide(); };
        cancelBtn.Click += (_, _) => modal.Hide();
        content.Children.Add(confirmBtn);
        content.Children.Add(cancelBtn);
        await modal.ShowAsync();
        if (!proceed) return;

        var host = S.HostInfo;
        if (host.Runtime == "" || host.Firmware == "")
        {
            await EnsureQemuReady();
            host = S.HostInfo;
            if (host.Runtime == "" || host.Firmware == "") return;
        }

        var targetDir = folderBox.Text.Trim();
        Directory.CreateDirectory(targetDir);
        var minSpec = os.Recommended ?? os.Minimum ?? new Limits(2048, 2, 24);
        var autoSpec = host.Suggest(minSpec);
        bool useTcg = !host.Whpx || host.Arch != "X64";
        var setup = new MachineSetup(os.Id, os.Name, autoSpec, false, true, useTcg,
            resume?.Setup?.DraftId is { Length: > 0 } existingDraft ? existingDraft : Guid.NewGuid().ToString("N"), targetDir);

        var destIso = Transfers.Destination(media, targetDir);
        Capacity.Check(targetDir, (long)autoSpec.Disk << 30, destIso, media.Bytes);
        host.Check(autoSpec, S.Machines.List().Where(m => m.Active).Select(m => m.Resources), S.Config.Cap, true);

        var isoPath = await Download(media, targetDir, setup, os.Mirrors);
        Cancel.Content = "Cancel";
        Progress.IsIndeterminate = true;

        var manager = new Machines(S.Db, host.Runtime, targetDir, S.Config.Cap);
        var machine = await manager.Create(os.Name, isoPath, autoSpec, false, true, useTcg, Token, os.Family, verified: media);
        var key = Transfers.Id(media, Path.GetDirectoryName(isoPath)!, setup);
        if (S.Db.Get<Transfer>("download", key) is { } completed)
            S.Db.Save("download", key, completed with { Setup = null });

        Go(MachinesItem);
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
            if (File.Exists(m.Disk)) Add("Uninstall (delete disk)", async () => { if (await Confirm("Permanently delete disk and snapshots?", m.Disk + "\nOriginal ISO will be kept.", "Delete disk")) await svc.Remove(id, true, Token); });
        }
        var pending = S.Db.Get<string>("checkpoint", id) == null ? "" : "\nCheckpoint interrupted. Inspect the disk offline before continuing.";
        try { await Menu(m.Name, $"{m.State} · {m.Profile}\n{m.Folder}\n{m.Iso ?? "Disk boot"}\n{m.Error}{pending}", cmds.ToArray()); }
        finally { Draw(); }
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
        var images = os.Edition != null ? Android.Matching(os.Edition, installed, abi).ToArray() : installed;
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
        var choice = Choice("System image · API, variant and ABI", images);
        if (await Dialog(os.Name, Stack(Label(meta), choice), "Download & Install").ShowAsync() != ContentDialogResult.Primary) return;
        var image = (string)choice.SelectedItem;
        if (!installed.Contains(image))
        {
            if (!await Confirm("Install Android system image",
                $"Package · {image}\nDestination · {S.Config.Sdk}\n\nContinuing confirms acceptance of the Android Software Development Kit License Agreement.",
                "Accept & install")) return;
            Notice.Text = $"Installing {image}…";
            await sdk.InstallPackages([image], licensesApproved: true, Token);
            if (!sdk.Images().Contains(image))
                throw new IOException("Image unavailable after install. Check free space and network access.");
        }
        var safeName = "HazeRun_" + image.Split(';')[1].Replace('-', '_') + "_" + Guid.NewGuid().ToString("N")[..10];
        await sdk.Create(safeName, image, Token);
        Go(MachinesItem);
        Notice.Text = $"Launching {safeName}…";
        await sdk.Ready(safeName, Token);
    }
}
