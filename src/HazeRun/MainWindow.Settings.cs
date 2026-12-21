using HazeRun.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.IO;
using Windows.System;
using static HazeRun.LibraryViewModel;

namespace HazeRun;

public sealed partial class MainWindow
{
    internal void Save(Preferences settings)
    {
        S.Db.Save("settings", "host", settings);
        Draw();
    }

    internal async Task<bool> Runtime()
    {
        if (await Pick() is not { } folder) return false;
        if (!File.Exists(Path.Combine(folder, "qemu-img.exe")) || !File.Exists(Path.Combine(folder, "qemu-system-x86_64.exe")))
            throw new IOException("Select the folder containing qemu-img.exe and qemu-system-x86_64.exe.");
        Save(S.Config with { Runtime = folder });
        return true;
    }

    internal void SettingsPage() => SettingsPageView.Refresh(this);

    internal async Task RunSettingsAction(Func<Task> action, string? successMessage = null)
    {
        if (operation != null) return;
        operation = new();
        SettingsPageView.SetBusy(true);
        try
        {
            await action();
            if (!string.IsNullOrWhiteSpace(successMessage))
                SettingsPageView.ShowStatus(successMessage, InfoBarSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            SettingsPageView.ShowStatus("Operation cancelled.", InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            S.Db.Save("settings", "diagnostic", DateTime.UtcNow.ToString("u") + " · Settings · " + ex.GetType().Name);
            SettingsPageView.ShowStatus(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            operation.Dispose();
            operation = null;
            SettingsPageView.SetBusy(false);
            if (page == SettingsItem) SettingsPageView.Refresh(this);
        }
    }

    internal string DetectQemuFolder()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(S.Config.Runtime)) candidates.Add(S.Config.Runtime);
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "qemu"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "qemu"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps", "qemu", "current"));
        candidates.Add(@"C:\tools\qemu");
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));

        foreach (var dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Path.IsPathFullyQualified(dir) &&
                File.Exists(Path.Combine(dir, "qemu-system-x86_64.exe")) &&
                File.Exists(Path.Combine(dir, "qemu-img.exe")))
            {
                return dir;
            }
        }
        return "";
    }

    internal async Task ShowPcCheckDialog()
    {
        var detectedQemu = DetectQemuFolder();
        if (!string.IsNullOrEmpty(detectedQemu) && !string.Equals(S.Config.Runtime, detectedQemu, StringComparison.OrdinalIgnoreCase))
        {
            Save(S.Config with { Runtime = detectedQemu });
        }

        var host = S.HostInfo;
        SettingsPageView.Refresh(this);
        var biosStatus = !string.IsNullOrEmpty(host.Firmware)
            ? host.Firmware
            : (string.IsNullOrEmpty(detectedQemu) ? "Pending (install QEMU)" : "Not found in QEMU folder");

        var report =
            $"Architecture · {host.Arch}\n" +
            $"Processors · {host.Cpu}\n" +
            $"Available RAM · {Size((long)host.FreeRam << 20)}\n" +
            $"Free storage · {Size(host.FreeDisk)} ({S.Config.Storage})\n\n" +
            $"WHPX · {(host.Whpx ? "Ready (hardware acceleration)" : "Unavailable (TCG software fallback)")}\n" +
            $"QEMU runtime · {(string.IsNullOrEmpty(detectedQemu) ? "Not installed / not set" : detectedQemu)}\n" +
            $"Firmware / BIOS · {biosStatus}\n" +
            $"Android Emulator · {(File.Exists(S.Android.Emulator) ? S.Config.Sdk : "Not detected")}";
        await Tell("This PC check", report);
    }

    internal Task ConfigureQemuRuntime() => RunSettingsAction(async () =>
    {
        var detected = DetectQemuFolder();
        bool hasWinget = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe"));

        var actions = new List<(string, Func<Task>)>();
        if (hasWinget && string.IsNullOrEmpty(detected))
        {
            actions.Add(("Install QEMU via winget", async () =>
            {
                var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
                SettingsPageView.ShowStatus("Installing QEMU via winget…", InfoBarSeverity.Informational);
                await Tools.Run(winget, ["install", "--id", "SoftwareFreedomConservancy.QEMU", "--exact", "--accept-package-agreements", "--accept-source-agreements"], Token, 600);
                var found = DetectQemuFolder();
                if (!string.IsNullOrEmpty(found))
                {
                    Save(S.Config with { Runtime = found });
                    SettingsPageView.ShowStatus($"QEMU installed and configured ({found}).", InfoBarSeverity.Success);
                }
                else
                {
                    SettingsPageView.ShowStatus("QEMU installer finished. Choose its folder if installed in a custom path.", InfoBarSeverity.Warning);
                }
            }));
        }

        actions.Add(("Auto-detect QEMU", () =>
        {
            var found = DetectQemuFolder();
            if (!string.IsNullOrEmpty(found))
            {
                Save(S.Config with { Runtime = found });
                SettingsPageView.ShowStatus($"QEMU detected at {found}.", InfoBarSeverity.Success);
            }
            else
            {
                SettingsPageView.ShowStatus("QEMU not found in Program Files, PATH, Scoop, or C:\\tools\\qemu.", InfoBarSeverity.Warning);
            }
            return Task.CompletedTask;
        }));

        actions.Add(("Choose folder…", async () =>
        {
            if (await Runtime())
                SettingsPageView.ShowStatus("QEMU runtime folder saved.", InfoBarSeverity.Success);
        }));

        actions.Add(("Official download page", () => Now(() => Shell.Browser("https://www.qemu.org/download/#windows"))));

        var info = string.IsNullOrEmpty(detected)
            ? "QEMU is not detected yet. Install it with winget, auto-detect an existing installation, or select the folder containing qemu-img.exe and qemu-system-x86_64.exe."
            : $"Current QEMU runtime:\n{detected}";

        await Menu("QEMU runtime", info, actions.ToArray());
    });

    internal Task ChangeStorageFolder() => RunSettingsAction(async () =>
    {
        if (await Pick() is not { } folder) return;
        string path = Path.GetFullPath(folder);
        if (new[] { Path.GetTempPath(), AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Packages\" }
            .Any(baseDir => path.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Select a durable storage folder outside app and cache directories.");
        Save(S.Config with { Storage = path });
        SettingsPageView.ShowStatus("Storage folder updated.", InfoBarSeverity.Success);
    });

    internal Task OpenStorageFolder() => RunSettingsAction(() =>
    {
        var path = S.Config.Storage;
        Directory.CreateDirectory(path);
        Process.Start(Tools.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), [path]));
        return Task.CompletedTask;
    });

    internal Task EditResourceLimits() => RunSettingsAction(async () =>
    {
        var cfg = S.Config;
        var host = S.HostInfo;
        var recRam = Math.Clamp(host.FreeRam / 2 / 256 * 256, 2048, 8192);
        var recCpu = Math.Max(1, host.Cpu - 1);

        var ram = new NumberBox
        {
            Header = "Combined memory limit (MB)",
            Value = cfg.Cap.Ram,
            Minimum = 256,
            Maximum = 524288,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var cpu = new NumberBox
        {
            Header = $"Combined processor limit (1–{host.Cpu})",
            Value = Math.Clamp(cfg.Cap.Cores, 1, host.Cpu),
            Minimum = 1,
            Maximum = host.Cpu,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var hint = new TextBlock
        {
            Text = $"Available now: {Size((long)host.FreeRam << 20)} RAM · {host.Cpu} CPUs (recommended: {recRam} MB, {recCpu} CPUs).",
            FontSize = 12,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap
        };

        var dialog = Dialog("Resource limits", Stack(ram, cpu, hint), "Save", "Cancel");
        dialog.SecondaryButtonText = "Recommended";
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            Save(cfg with { Cap = new(recRam, recCpu, cfg.Cap.Disk) });
            SettingsPageView.ShowStatus($"Applied recommended limits ({recRam} MB, {recCpu} CPUs).", InfoBarSeverity.Success);
        }
        else if (result == ContentDialogResult.Primary)
        {
            int newRam = (int)Math.Clamp(double.IsNaN(ram.Value) ? recRam : ram.Value, 256, 524288);
            int newCpu = (int)Math.Clamp(double.IsNaN(cpu.Value) ? recCpu : cpu.Value, 1, host.Cpu);
            Save(cfg with { Cap = new(newRam, newCpu, cfg.Cap.Disk) });
            SettingsPageView.ShowStatus($"Resource limits saved ({newRam} MB, {newCpu} CPUs).", InfoBarSeverity.Success);
        }
    });

    internal Task BrowseOsFamily(string family) => RunSettingsAction(() => Now(() => Go(OsItem, "", family)));

    internal Task CheckHyperV() => RunSettingsAction(async () =>
    {
        await Shell.ScriptRun("HyperV", ["-Action", "Check"], Token);
        await Tell("Hyper-V", "Management access is available. Check CPU and media requirements before installation.");
    });

    internal Task ManageAndroidDevices() => RunSettingsAction(AndroidDevices);

    internal Task ChooseAndroidSdk() => RunSettingsAction(async () =>
    {
        if (await Pick() is { } folder)
        {
            Save(S.Config with { Sdk = folder });
            SettingsPageView.ShowStatus("Android SDK folder updated.", InfoBarSeverity.Success);
        }
    });

    internal Task OpenRemoteDevices() => RunSettingsAction(() => Now(() => Go(RemoteItem)));

    internal Task ChooseCustomIso() => RunSettingsAction(() => Create(null));

    internal string DetectTigerVncExe()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(S.Config.Viewer)) candidates.Add(S.Config.Viewer);
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TigerVNC", "vncviewer.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "TigerVNC", "vncviewer.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps", "tigervnc", "current", "vncviewer.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "bin", "vncviewer.exe"));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Path.IsPathFullyQualified(dir))
            {
                candidates.Add(Path.Combine(dir, "vncviewer.exe"));
                candidates.Add(Path.Combine(dir, "tigervnc.exe"));
            }
        }
        return candidates.FirstOrDefault(p => Path.IsPathFullyQualified(p) && File.Exists(p)) ?? "";
    }

    internal Task ConfigureTigerVnc() => RunSettingsAction(async () =>
    {
        var detected = DetectTigerVncExe();
        bool hasWinget = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe"));

        var actions = new List<(string, Func<Task>)>();
        if (hasWinget && string.IsNullOrEmpty(detected))
        {
            actions.Add(("Download & install TigerVNC via winget", async () =>
            {
                var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
                SettingsPageView.ShowStatus("Installing TigerVNC (TigerVNC.TigerVNC) via winget…", InfoBarSeverity.Informational);
                await Tools.Run(winget, ["install", "--id", "TigerVNC.TigerVNC", "--exact", "--accept-package-agreements", "--accept-source-agreements"], Token, 300);
                var found = DetectTigerVncExe();
                if (!string.IsNullOrEmpty(found))
                {
                    Save(S.Config with { Viewer = found });
                    SettingsPageView.ShowStatus($"TigerVNC installed and configured ({found}).", InfoBarSeverity.Success);
                }
                else
                {
                    SettingsPageView.ShowStatus("TigerVNC installer finished. Select vncviewer.exe if installed in a custom path.", InfoBarSeverity.Warning);
                }
            }));
        }

        actions.Add(("Auto-detect TigerVNC", () =>
        {
            var found = DetectTigerVncExe();
            if (!string.IsNullOrEmpty(found))
            {
                Save(S.Config with { Viewer = found });
                SettingsPageView.ShowStatus($"TigerVNC detected at {found}.", InfoBarSeverity.Success);
            }
            else
            {
                SettingsPageView.ShowStatus("TigerVNC not found in Program Files, Scoop, Chocolatey, or PATH.", InfoBarSeverity.Warning);
            }
            return Task.CompletedTask;
        }));

        actions.Add(("Choose vncviewer.exe…", async () =>
        {
            if (await Pick(".exe") is { } exe)
            {
                Save(S.Config with { Viewer = exe });
                SettingsPageView.ShowStatus("TigerVNC viewer updated.", InfoBarSeverity.Success);
            }
        }));

        actions.Add(("Official download page", () => Now(() => Shell.Browser("https://tigervnc.org/"))));

        if (!string.IsNullOrEmpty(S.Config.Viewer))
        {
            actions.Add(("Clear configured path", () =>
            {
                Save(S.Config with { Viewer = "" });
                SettingsPageView.ShowStatus("TigerVNC viewer cleared.", InfoBarSeverity.Informational);
                return Task.CompletedTask;
            }));
        }

        var info = string.IsNullOrEmpty(detected)
            ? "TigerVNC is not installed yet. Install it automatically via winget (~15 MB), auto-detect an existing copy, or choose vncviewer.exe."
            : $"Current TigerVNC viewer:\n{detected}";

        await Menu("TigerVNC viewer", info, actions.ToArray());
    });

    internal Task SetupGuestHelper() => RunSettingsAction(async () =>
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Scripts", "hazerun.py");
        if (!File.Exists(bundled))
            throw new FileNotFoundException("Bundled hazerun.py was not found.");

        var defaultDir = Path.Combine(S.Config.Storage, "Tools");
        var defaultDest = Path.Combine(defaultDir, "hazerun.py");

        await Menu("Guest helper (hazerun.py)",
            "Save a writable copy of hazerun.py or copy it to your clipboard to run inside a trusted guest VM.",
            ("Save to Tools folder & open", () =>
            {
                Directory.CreateDirectory(defaultDir);
                File.Copy(bundled, defaultDest, overwrite: true);
                Process.Start(Tools.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    ["/select,", defaultDest]));
                SettingsPageView.ShowStatus($"Saved hazerun.py to {defaultDest}.", InfoBarSeverity.Success);
                return Task.CompletedTask;
            }),
            ("Save to custom folder…", async () =>
            {
                if (await Pick() is not { } picked) return;
                var dest = Path.Combine(picked, "hazerun.py");
                File.Copy(bundled, dest, overwrite: true);
                Process.Start(Tools.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    ["/select,", dest]));
                SettingsPageView.ShowStatus($"Saved hazerun.py to {dest}.", InfoBarSeverity.Success);
            }),
            ("Copy run command (python3 hazerun.py)", () =>
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText("python3 hazerun.py");
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                SettingsPageView.ShowStatus("Copied 'python3 hazerun.py' to clipboard.", InfoBarSeverity.Success);
                return Task.CompletedTask;
            }),
            ("Copy script contents", () =>
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(File.ReadAllText(bundled));
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                SettingsPageView.ShowStatus("Copied hazerun.py contents to clipboard.", InfoBarSeverity.Success);
                return Task.CompletedTask;
            }));
    });

    internal Task RefreshCatalogFromSettings() => RunSettingsAction(async () =>
    {
        SettingsPageView.ShowStatus("Refreshing release metadata…", InfoBarSeverity.Informational);
        await Task.Run(() => S.Catalog.Refresh(S.Cache, Token));
        if (S.Catalog.Errors.Count == 0)
            SettingsPageView.ShowStatus("Catalog refreshed.", InfoBarSeverity.Success);
        else
            SettingsPageView.ShowStatus(string.Join(" · ", S.Catalog.Errors), InfoBarSeverity.Warning);
    });

    internal Task ShowCatalogSources() => RunSettingsAction(async () =>
    {
        var summary = string.Join("\n", S.Catalog.Items.GroupBy(x => x.Source)
            .Select(g => $"{g.Key} · {g.Count()} entries · {(g.Max(x => x.Checked) ?? "Reviewed")}"));
        if (S.Catalog.Errors.Count > 0) summary += "\n\n" + string.Join("\n", S.Catalog.Errors);
        await Tell("Catalog source coverage", summary);
    });

    internal Task ShowDiagnostics() => RunSettingsAction(() =>
        Tell("Diagnostics", S.Db.Get<string>("settings", "diagnostic") ?? "No recorded errors."));

    internal Task ShowNotices() => RunSettingsAction(() =>
        Tell("Third-party notices", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "NOTICES.md"))));

    internal Task ClearRecentSearches() => RunSettingsAction(async () =>
    {
        if (await Confirm("Clear search history?", "Remove saved queries from this PC.", "Clear"))
        {
            S.Db.Remove("settings", "recent");
            SettingsPageView.ShowStatus("Recent searches cleared.", InfoBarSeverity.Success);
        }
    });

    internal Task OpenExternal(string url) => RunSettingsAction(() => Now(() => Shell.Browser(url)));

    internal Task OpenWindowsSetting(string uri) => RunSettingsAction(async () =>
    {
        if (!await Launcher.LaunchUriAsync(new Uri(uri)))
            throw new IOException("Could not open " + uri);
    });

    internal sealed record OsEnvRecord(string Group, int DiskGb, string Folder, string ConfiguredUtc, string Status);

    internal Task StartOsEnvironmentSetup(string osGroup) => RunSettingsAction(async () =>
    {
        var host = S.HostInfo;
        var cfg = S.Config;
        var detectedQemuForSetup = DetectQemuFolder();
        bool qemuReady = !string.IsNullOrEmpty(detectedQemuForSetup);
        bool androidReady = File.Exists(S.Android.Emulator);
        var detectedVncForSetup = DetectTigerVncExe();
        bool vncReady = !string.IsNullOrEmpty(detectedVncForSetup);
        bool sshReady = File.Exists(Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe"));
        bool wslReady = File.Exists(Tools.SystemExe("wsl.exe"));

        var (key, defaultGb, minGb, maxGb, baseDownloadMb, overheadGb, familyNav, componentsText, noteText) = osGroup switch
        {
            "Linux" => ("linux", 32, 8, 1024, qemuReady ? 0 : 190, 2, "Linux",
                $"• Virtualization runtime: {(qemuReady ? "QEMU detected" : "Install QEMU via winget (~190 MB)")}\n" +
                $"• Acceleration: {(host.Whpx ? "WHPX hardware acceleration ready" : "TCG software fallback")}\n" +
                $"• Desktop apps: {(wslReady ? "WSL 2 available" : "Optional WSL 2 / WSLg")}\n" +
                "• Environment folder for Linux disks & ISOs",
                "After setup, pick any Linux distro in Operating Systems to download & install."),

            "Windows" => ("windows", 64, 20, 1024, qemuReady ? 0 : 190, 3, "Windows",
                $"• Virtualization runtime: {(qemuReady ? "QEMU detected" : "Install QEMU via winget (~190 MB)")}\n" +
                $"• Acceleration: {(host.Whpx ? "WHPX ready" : "TCG fallback")}\n" +
                "• Hyper-V check for Windows 11 (TPM 2.0 & Secure Boot)\n" +
                "• Environment folder for Windows disks & licensed ISOs",
                "Licensed Windows ISO media is required for Windows installations."),

            "Android" => ("android", 16, 4, 256, androidReady ? 0 : 1600, 2, "Android",
                $"• Android Emulator: {(androidReady ? "Detected" : "Android Studio / SDK required (~1.6 GB)")}\n" +
                $"• SDK path: {cfg.Sdk}\n" +
                "• Environment folder for AVD profiles & APKs",
                "If Android SDK is missing, setup prepares the folder and lets you pick the SDK after installing Android Studio."),

            "macOS and iOS" => ("apple", 64, 20, 1024, vncReady ? 0 : 15, 1, "macOS",
                $"• OpenSSH client: {(sshReady ? "Detected" : "Install via Windows Optional Features")}\n" +
                $"• TigerVNC viewer: {(vncReady ? "Detected" : "Install TigerVNC via winget (~15 MB)")}\n" +
                "• Environment folder for remote Mac & Simulator profiles",
                "macOS and iOS Simulator require a Mac you control with Remote Login and Xcode."),

            _ => ("other", 20, 4, 1024, qemuReady ? 0 : 190, 2, "Other",
                $"• Virtualization runtime: {(qemuReady ? "QEMU detected" : "Install QEMU via winget (~190 MB)")}\n" +
                $"• Acceleration: {(host.Whpx ? "WHPX ready" : "TCG fallback")}\n" +
                "• Environment folder for BSD, Haiku, Solaris, DOS & custom ISOs",
                "Ready for any compatible x86/x64 ISO after setup finishes.")
        };

        var freeGb = Math.Max(0, host.FreeDisk / (1024.0 * 1024 * 1024));
        var savedEnv = S.Db.Get<OsEnvRecord>("env", key);

        var diskBox = new NumberBox
        {
            Value = savedEnv?.DiskGb > 0 ? Math.Clamp(savedEnv.DiskGb, minGb, maxGb) : defaultGb,
            Minimum = minGb,
            Maximum = maxGb,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var storagePathText = new TextBlock
        {
            Text = Path.Combine(cfg.Storage, "Environments", key),
            FontSize = 12,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        };

        var downloadVal = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13 };
        var spaceVal = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13 };
        var timeVal = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13 };
        var diskWarn = new TextBlock { FontSize = 12, Foreground = Solid(Windows.UI.Color.FromArgb(255, 217, 119, 6)), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

        void UpdateEstimates()
        {
            double selectedGb = double.IsNaN(diskBox.Value) ? defaultGb : diskBox.Value;
            double totalGb = selectedGb + overheadGb;

            // Runtime download + rough typical OS image estimate for transparency
            int typicalImageMb = osGroup switch
            {
                "Linux" => 650,
                "Windows" => 5200,
                "Android" => 1400,
                "macOS and iOS" => 0,
                _ => 450
            };
            int runtimeMb = baseDownloadMb;
            int totalEstMb = runtimeMb + typicalImageMb;

            downloadVal.Text = totalEstMb == 0
                ? "Minimal (remote Mac host)"
                : runtimeMb > 0
                    ? typicalImageMb > 0
                        ? $"~{Size(runtimeMb * 1024L * 1024)} runtime + ~{Size(typicalImageMb * 1024L * 1024)} typical OS"
                        : $"~{Size(runtimeMb * 1024L * 1024)} runtime"
                    : $"Runtime ready · ~{Size(typicalImageMb * 1024L * 1024)} per OS image";

            spaceVal.Text = $"{totalGb:0.#} GB reserved ({freeGb:0.#} GB free)";

            // Realistic setup time estimate: runtime download at ~20 MB/s + disk/folder init
            int seconds = (int)Math.Ceiling((runtimeMb / 20.0) + (runtimeMb > 0 ? 35 : 5));
            timeVal.Text = seconds < 60 ? $"~{seconds} sec" : $"~{Math.Ceiling(seconds / 60.0):0} min";

            bool lowSpace = totalGb > freeGb;
            diskWarn.Text = lowSpace
                ? $"Selected size ({totalGb:0.#} GB) exceeds available space ({freeGb:0.#} GB). Reduce size or change storage folder."
                : string.Empty;
            diskWarn.Visibility = lowSpace ? Visibility.Visible : Visibility.Collapsed;
        }

        diskBox.ValueChanged += (_, _) => UpdateEstimates();
        UpdateEstimates();

        var estGrid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        estGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        estGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        estGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        estGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        estGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void AddEstRow(int r, string lbl, FrameworkElement val)
        {
            var t = new TextBlock { Text = lbl, FontSize = 12.5, Opacity = 0.72, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(t, r); Grid.SetColumn(t, 0); estGrid.Children.Add(t);
            Grid.SetRow(val, r); Grid.SetColumn(val, 1); estGrid.Children.Add(val);
        }
        AddEstRow(0, "Estimated download", downloadVal);
        AddEstRow(1, "Total disk required", spaceVal);
        AddEstRow(2, "Estimated setup time", timeVal);

        var estCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LibraryAccentSoft"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LibraryAccentBorder"],
            BorderThickness = new Thickness(1),
            Child = estGrid
        };

        bool installMissingRuntime = true;
        CheckBox? installCheck = null;
        bool hasWinget = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe"));
        bool needsQemu = osGroup is "Linux" or "Windows" or "Other systems" && !qemuReady;
        bool needsVnc = osGroup == "macOS and iOS" && !vncReady;

        var sizeHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        sizeHeader.Children.Add(new TextBlock { Text = "Storage size (GB)", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var infoContent = new StackPanel { Spacing = 8, MaxWidth = 340 };
        infoContent.Children.Add(new TextBlock { Text = "Components", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12.5 });
        infoContent.Children.Add(new TextBlock { Text = componentsText, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        infoContent.Children.Add(new TextBlock { Text = "Environment folder", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) });
        infoContent.Children.Add(storagePathText);
        infoContent.Children.Add(new TextBlock { Text = noteText, FontSize = 12, Opacity = 0.78, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        var infoBtn = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Padding = new Thickness(5),
            CornerRadius = new CornerRadius(12),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = "\uE946", FontSize = 13, Opacity = 0.75 },
            Flyout = new Flyout { Content = infoContent }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(infoBtn, "Setup details");
        sizeHeader.Children.Add(infoBtn);

        var body = new StackPanel { Spacing = 14, MinWidth = 400 };
        body.Children.Add(new StackPanel { Spacing = 6, Children = { sizeHeader, diskBox } });
        body.Children.Add(estCard);
        body.Children.Add(diskWarn);
        if ((needsQemu || needsVnc) && hasWinget)
        {
            installCheck = new CheckBox
            {
                Content = needsQemu ? "Automatically install QEMU via winget" : "Automatically install TigerVNC via winget",
                IsChecked = true
            };
            body.Children.Add(installCheck);
        }

        var confirmDialog = Dialog($"Set up {osGroup}", body, "Start setup", "Cancel");
        if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary) return;

        int chosenGb = (int)Math.Clamp(double.IsNaN(diskBox.Value) ? defaultGb : diskBox.Value, minGb, maxGb);
        if (chosenGb + overheadGb > freeGb && freeGb > 0)
            throw new IOException($"Not enough free space for {chosenGb + overheadGb} GB ({freeGb:0.#} GB available).");

        installMissingRuntime = installCheck?.IsChecked == true;
        SettingsPageView.ShowStatus($"Setting up {osGroup} environment…", InfoBarSeverity.Informational);

        var envFolder = Path.Combine(cfg.Storage, "Environments", key);
        Directory.CreateDirectory(envFolder);
        Directory.CreateDirectory(Path.Combine(envFolder, "disks"));
        Directory.CreateDirectory(Path.Combine(envFolder, "images"));

        var notes = new List<string>();
        notes.Add($"Created environment folder: {envFolder}");
        notes.Add($"Allocated limit: {chosenGb} GB");

        if (installMissingRuntime && hasWinget)
        {
            var wingetExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            if (needsQemu)
            {
                SettingsPageView.ShowStatus("Installing QEMU via winget…", InfoBarSeverity.Informational);
                try
                {
                    await Tools.Run(wingetExe, ["install", "--id", "SoftwareFreedomConservancy.QEMU", "--exact", "--accept-package-agreements", "--accept-source-agreements"], Token, 600);
                    var defaultQemu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "qemu");
                    if (File.Exists(Path.Combine(defaultQemu, "qemu-system-x86_64.exe")))
                    {
                        Save(S.Config with { Runtime = defaultQemu });
                        notes.Add("QEMU installed and configured.");
                    }
                    else notes.Add("QEMU installer finished. Restart HazeRun or select its folder if installed elsewhere.");
                }
                catch (Exception ex)
                {
                    notes.Add($"QEMU auto-install skipped/failed: {ex.Message}");
                }
            }
            else if (needsVnc)
            {
                SettingsPageView.ShowStatus("Installing TigerVNC via winget…", InfoBarSeverity.Informational);
                try
                {
                    await Tools.Run(wingetExe, ["install", "--id", "TigerVNC.TigerVNC", "--exact", "--accept-package-agreements", "--accept-source-agreements"], Token, 300);
                    var vncExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TigerVNC", "vncviewer.exe");
                    if (File.Exists(vncExe))
                    {
                        Save(S.Config with { Viewer = vncExe });
                        notes.Add("TigerVNC installed and configured.");
                    }
                    else notes.Add("TigerVNC installer finished. Select vncviewer.exe if needed.");
                }
                catch (Exception ex)
                {
                    notes.Add($"TigerVNC auto-install skipped/failed: {ex.Message}");
                }
            }
        }

        if (osGroup == "Android" && !androidReady)
            notes.Add("Android SDK not detected yet. Install Android Studio / SDK tools, then select the SDK folder under App setup.");
        if (osGroup == "Windows")
            notes.Add("For Windows 11, enable Hyper-V (TPM 2.0 & Secure Boot) and supply licensed media.");
        if (osGroup == "macOS and iOS")
            notes.Add("Add your Mac under Remote Devices to connect over SSH + Screen Sharing.");

        var updatedCap = new Limits(Math.Max(S.Config.Cap.Ram, host.FreeRam >= 6144 ? 4096 : 2048), Math.Max(S.Config.Cap.Cores, Math.Min(4, host.Cpu)), Math.Max(S.Config.Cap.Disk, chosenGb));
        Save(S.Config with { Cap = updatedCap });

        S.Db.Save("env", key, new OsEnvRecord(osGroup, chosenGb, envFolder, DateTime.UtcNow.ToString("u"), "Ready"));

        SettingsPageView.ShowStatus($"{osGroup} environment setup complete.", InfoBarSeverity.Success);
        var doneDialog = Dialog($"{osGroup} setup complete", Label(string.Join("\n", notes)), $"Browse {osGroup}", "Close");
        if (await doneDialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (osGroup == "macOS and iOS") Go(RemoteItem);
            else Go(OsItem, "", familyNav);
        }
    });

    internal void RemotePage()
    {
        Section.Text = "Requires a Mac you control, Remote Login with a trusted SSH key, Screen Sharing and a local TigerVNC viewer. iOS requires Xcode on the Mac.";
        CTA("Add Mac", async () =>
        {
            var host = new TextBox { Header = "Mac hostname", PlaceholderText = "studio.local" };
            var user = new TextBox { Header = "Mac username" };
            if (await Dialog("Add remote Mac", Stack(host, user, Label("Verify the Mac host key in Windows OpenSSH first. Credentials stay in your SSH agent and viewer.")), "Save").ShowAsync() == ContentDialogResult.Primary)
            {
                var mac = new RemoteMac(Guid.NewGuid().ToString("N"), host.Text.Trim(), user.Text.Trim());
                S.Db.Save("mac", mac.Id, mac);
                Draw();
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
