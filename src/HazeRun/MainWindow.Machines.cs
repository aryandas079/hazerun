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
            await ShowAppleInstallDialog(os, Source);
            return;
        }
        if (os?.Route == "SDK")
        {
            if (os.Source == "Reviewed") { await Menu(header, meta + "\nDevice-specific firmware is not an emulator image.", ("Official site", Source)); return; }
            await InstallAndroidRelease(os, meta, Source);
            return;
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
            var detectedQemu = DetectQemuFolder();
            if (!string.IsNullOrEmpty(detectedQemu))
            {
                Save(S.Config with { Runtime = detectedQemu });
            }
            else
            {
                bool hasWinget = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe"));
                if (hasWinget && os?.Image != null)
                {
                    if (!await Confirm($"Download & install {header}?",
                        $"{meta}\n\nHazeRun will automatically:\n1. Install QEMU via winget (~190 MB)\n2. Download & verify the official ISO ({Size(os.Image.Bytes)})\n3. Create the virtual machine & launch it",
                        "Download & install"))
                        return;
                    await EnsureQemuInstalled();
                    if (!File.Exists(S.Machines.Engine)) return;
                }
                else
                {
                    var setup = new List<(string, Func<Task>)>();
                    if (hasWinget)
                    {
                        setup.Add(("Install QEMU automatically", async () =>
                        {
                            await EnsureQemuInstalled();
                            if (File.Exists(S.Machines.Engine)) await Create(os, local, resume);
                        }));
                    }
                    setup.Add(("Choose QEMU folder", async () => { if (await Runtime()) await Create(os, local, resume); }));
                    setup.Add(("QEMU for Windows", () => Now(() => Shell.Browser("https://www.qemu.org/download/#windows"))));
                    if (os != null) setup.Add(("Official source", Source));
                    await Menu(header, meta + "\nQEMU is required to run this OS. Install it automatically via winget or select an existing folder.", setup.ToArray());
                    return;
                }
            }
        }
        if (hyper) meta += "\nRequires a compatible processor, Windows Hyper-V permissions, Generation 2, UEFI Secure Boot, virtual TPM 2.0 and licensed Windows media.";
        var media = os?.Image;
        if (media == null && local == null)
        {
            await Menu(header, meta + "\nBring a trusted x86 or x64 ISO. HazeRun checks the format but cannot verify its publisher.",
                ("Choose downloaded ISO", async () => { if (await Pick(".iso") is { } iso) await Create(os, iso); }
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

    async Task EnsureQemuInstalled()
    {
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        Notice.Text = "Installing QEMU automatically via winget…";
        await Tools.Run(winget, ["install", "--id", "SoftwareFreedomConservancy.QEMU", "--exact", "--accept-package-agreements", "--accept-source-agreements"], Token, 600);
        var found = DetectQemuFolder();
        if (!string.IsNullOrEmpty(found))
        {
            Save(S.Config with { Runtime = found });
            Notice.Text = $"QEMU installed ({found}).";
        }
        else
        {
            await Tell("QEMU installed", "The QEMU installer finished, but qemu-system-x86_64.exe wasn't found in the standard folders. Pick its folder in Settings → App setup.");
        }
    }

    async Task InstallAndroidRelease(Release os, string meta, Func<Task> source)
    {
        var sdk = S.Android;
        if (!File.Exists(sdk.Emulator))
        {
            await Menu(os.Name, meta + "\nAndroid Emulator / SDK is not detected on this PC. Install Android Studio first, then pick your SDK folder in Settings.",
                ("Android Studio download", () => Now(() => Shell.Browser("https://developer.android.com/studio"))),
                ("Manage Android SDK", AndroidDevices),
                ("Source", source));
            return;
        }

        string apiHint = "";
        var match = System.Text.RegularExpressions.Regex.Match(os.Name + " " + (os.Edition ?? ""), @"API\s*(?:level\s*)?(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (match.Success) apiHint = match.Groups[1].Value;

        if (!await Confirm($"Download & install {os.Name}?",
            $"{meta}\n\nHazeRun will automatically:\n1. Find or download the matching Android SDK system image\n2. Create a virtual device (AVD)\n3. Launch the Android Emulator",
            "Download & install"))
            return;

        Notice.Text = "Checking installed Android SDK images…";
        var installed = sdk.Images().ToArray();
        string? image = installed.FirstOrDefault(i => apiHint != "" && i.Contains($"android-{apiHint};"))
                        ?? installed.FirstOrDefault();

        if (image == null)
        {
            Notice.Text = "Fetching available Android system images…";
            var available = await sdk.Available(Token);
            if (available.Length == 0)
                throw new IOException("No Android system images reported. Install Android SDK Command-line Tools and accept licenses in Android Studio.");

            image = available.FirstOrDefault(i => apiHint != "" && i.Contains($"android-{apiHint};") && i.Contains("x86_64"))
                    ?? available.FirstOrDefault(i => i.Contains("x86_64"))
                    ?? available[0];

            Notice.Text = $"Downloading {image}…";
            await sdk.Manager(false, [image], Token);
        }

        var safeName = "HazeRun_" + System.Text.RegularExpressions.Regex.Replace(os.Name, @"[^A-Za-z0-9_.-]+", "_").Trim('_');
        var existing = await sdk.Devices(Token);
        if (!existing.Contains(safeName))
        {
            Notice.Text = $"Creating virtual device {safeName}…";
            await sdk.Create(safeName, image, Token);
        }

        vm.Discover = false;
        vm.Source = "AVD:" + safeName;
        vm.Installed.Clear();
        vm.Platform = "All";
        Go(AppsItem);
        Notice.Text = $"Launching {safeName}…";
        await FindApps();
    }

    static (double Gb, string Label) EstimateAppleDownload(Release os)
    {
        if (os.Image is { Bytes: > 0 } img)
        {
            double exactGb = img.Bytes / 1073741824.0;
            return (exactGb, Size(img.Bytes));
        }

        var n = (os.Name + " " + (os.Version ?? "")).ToLowerInvariant();
        if (os.Family == "iOS")
        {
            double gb =
                n.Contains("ios 12") ? 3.5 :
                n.Contains("ios 15") ? 7.2 :
                n.Contains("ios 16") ? 7.6 :
                n.Contains("ios 17") ? 8.1 :
                n.Contains("ios 18") ? 8.5 :
                n.Contains("ios 26") ? 8.8 :
                n.Contains("ios 27") ? 9.2 :
                8.5;
            return (gb, $"~{gb:0.#} GB");
        }

        double macGb =
            n.Contains("cheetah") || n.Contains("10.0") ? 0.7 :
            n.Contains("puma") || n.Contains("10.1") ? 0.7 :
            n.Contains("jaguar") || n.Contains("10.2") ? 1.4 :
            n.Contains("panther") || n.Contains("10.3") ? 2.2 :
            n.Contains("tiger") || n.Contains("10.4") ? 2.8 :
            n.Contains("snow leopard") || n.Contains("10.6") ? 6.5 :
            n.Contains("leopard") || n.Contains("10.5") ? 7.0 :
            n.Contains("lion") || n.Contains("10.7") ? 4.2 :
            n.Contains("big sur") || n.Contains("11.") ? 12.2 :
            n.Contains("monterey") || n.Contains("12.") ? 12.5 :
            n.Contains("ventura") || n.Contains("13.") ? 13.0 :
            n.Contains("sonoma") || n.Contains("14.") ? 13.8 :
            n.Contains("sequoia") || n.Contains("15.") ? 14.9 :
            n.Contains("tahoe") || n.Contains("26.") ? 16.0 :
            n.Contains("golden gate") || n.Contains("27.") ? 17.0 :
            14.5;
        return (macGb, $"~{macGb:0.#} GB");
    }

    static string FormatEstimatedTime(double gb, double mbPerSecond = 20.0)
    {
        int totalSeconds = Math.Max(15, (int)Math.Round(gb * 1024.0 / mbPerSecond));
        if (totalSeconds < 60) return $"~{totalSeconds} sec";
        int mins = totalSeconds / 60;
        int secs = totalSeconds % 60;
        if (mins >= 5 || secs < 15) return $"~{mins + (secs >= 30 ? 1 : 0)} min";
        return $"~{mins} min {secs} sec";
    }

    async Task ShowAppleInstallDialog(Release os, Func<Task> source)
    {
        bool isIos = os.Family == "iOS";
        var (estGb, sizeLabel) = EstimateAppleDownload(os);
        string timeLabel = FormatEstimatedTime(estGb);
        string folder = Path.Combine(S.Config.Storage, isIos ? "iOS" : "macOS", System.Text.RegularExpressions.Regex.Replace(os.Name, @"[^A-Za-z0-9_.-]+", "_").Trim('_'));

        var folderText = new TextBlock { Text = folder, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var changeBtn = new Button { Content = "Change", MinWidth = 84, CornerRadius = new CornerRadius(6) };
        changeBtn.Click += async (_, _) =>
        {
            if (await Pick() is { } picked)
            {
                folder = picked;
                folderText.Text = picked;
            }
        };

        var folderRow = new Grid { ColumnSpacing = 10 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(folderText, 0); folderRow.Children.Add(folderText);
        Grid.SetColumn(changeBtn, 1); folderRow.Children.Add(changeBtn);

        var statsGrid = new Grid { ColumnSpacing = 14, RowSpacing = 8 };
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        statsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void AddStat(int r, string lbl, string val)
        {
            var l = new TextBlock { Text = lbl, FontSize = 12.5, Opacity = 0.72 };
            var v = new TextBlock { Text = val, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            Grid.SetRow(l, r); Grid.SetColumn(l, 0); statsGrid.Children.Add(l);
            Grid.SetRow(v, r); Grid.SetColumn(v, 1); statsGrid.Children.Add(v);
        }
        AddStat(0, "Total download size", sizeLabel);
        AddStat(1, "Estimated time", timeLabel);

        var statsCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LibraryAccentSoft"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LibraryAccentBorder"],
            BorderThickness = new Thickness(1),
            Child = statsGrid
        };

        var folderHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        folderHeader.Children.Add(new TextBlock { Text = "Install folder", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        var infoBtn = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Padding = new Thickness(5),
            CornerRadius = new CornerRadius(12),
            Content = new FontIcon { Glyph = "\uE946", FontSize = 13, Opacity = 0.75 },
            Flyout = new Flyout
            {
                Content = new TextBlock
                {
                    MaxWidth = 320,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Text = isIos
                        ? "Size and time are estimated by major iOS version (assuming ~20 MB/s), since exact byte counts aren't in the offline catalog. Apple does not permit direct third-party iOS Simulator downloads on Windows; Download & install prepares your folder and opens Apple's Xcode page (a Mac with Xcode is required to run iOS)."
                        : "Size and time are estimated by major macOS version (assuming ~20 MB/s), since exact byte counts aren't in the offline catalog. Apple does not permit direct third-party macOS downloads onto non-Apple Windows hardware; Download & install prepares your folder and opens Apple's download page (a Mac you control is required to run macOS)."
                }
            }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(infoBtn, "Download details");
        folderHeader.Children.Add(infoBtn);

        var body = new StackPanel { Spacing = 14, MinWidth = 400 };
        body.Children.Add(statsCard);
        body.Children.Add(new StackPanel { Spacing = 6, Children = { folderHeader, folderRow } });

        var dialog = Dialog($"Download & install {os.Name}", body, "Download & install", "Cancel");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        Directory.CreateDirectory(folder);
        await source();
        Notice.Text = $"Prepared {folder}. Follow Apple's official download page (Mac required to install/run {os.Name}).";
    }
}
