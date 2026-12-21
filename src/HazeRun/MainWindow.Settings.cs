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
        if (Host.Probe(folder, S.Config.Storage).Firmware == "")
            throw new IOException("Select the folder containing qemu-img.exe, qemu-system-x86_64.exe and bios-256k.bin.");
        Save(S.Config with { Runtime = folder });
        return true;
    }

    internal void SettingsPage() => SettingsPageView.Refresh(this);

    internal Task RunSettingsAction(Func<Task> action, string? successMessage = null) => Execute(async () =>
    {
        await action();
        if (!string.IsNullOrWhiteSpace(successMessage))
            SettingsPageView.ShowStatus(successMessage, InfoBarSeverity.Success);
    }, settings: true);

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

    internal async Task<bool> InstallViaWinget(string id, string label, Func<Task>? afterInstall = null)
    {
        if (!WingetSetup.Available)
        {
            await Tell(label, "WinGet is not available on this Windows PC. Choose an existing executable folder instead.");
            return false;
        }
        Notice.Text = $"Checking {label} package details…";
        var info = await WingetSetup.Show(id, Token);
        var details = $"Package · {info.Name} ({info.Id})\n" +
                      $"Version · {info.Version}\n" +
                      $"Publisher · {info.Publisher}\n" +
                      $"License · {info.License}\n" +
                      (string.IsNullOrEmpty(info.Sha256) ? "" : $"SHA-256 · {info.Sha256}\n") +
                      "\nHazeRun will run the official interactive installer directly in this app. Review any UAC prompt and installer terms before continuing.";
        if (!await Confirm($"Install {label}", details, "Install now")) return false;
        Notice.Text = $"Installing {label} {info.Version}…";
        await WingetSetup.Install(info, Token);
        if (afterInstall != null) await afterInstall();
        Notice.Text = $"{label} installed.";
        return true;
    }

    internal async Task<bool> InstallAndroidSdkTools(bool installRuntimePackages = true)
    {
        var sdk = S.Config.Sdk;
        if (!Android.HasJava)
        {
            if (!await Confirm("Java 17 required", "Android SDK tools require Java 17 or newer. Install Microsoft Build of OpenJDK 17 inside HazeRun now?", "Review OpenJDK 17"))
                return false;
            if (!await InstallViaWinget("Microsoft.OpenJDK.17", "OpenJDK 17")) return false;
            if (!Android.HasJava)
                throw new IOException("Java was installed, but java.exe was not detected yet. Restart HazeRun and retry.");
        }
        if (!S.Android.HasCommandLineTools)
        {
            Notice.Text = "Checking latest Android SDK command-line tools…";
            var pkg = await SdkRepository.FetchLatest(Token);
            var review = $"Component · Android SDK Command-line Tools (rev {pkg.Revision})\n" +
                         $"Source · {pkg.Url}\n" +
                         $"Size · {Size(pkg.Size)}\n" +
                         $"SHA-1 · {pkg.Sha1}\n" +
                         $"Destination · {Path.Combine(sdk, "cmdline-tools", "latest")}\n\n" +
                         "By continuing, you agree to download and extract Google's official Android SDK command-line tools directly into your SDK folder.";
            if (!await Confirm("Install Android SDK tools", review, "Install")) return false;
            var progress = new Progress<(long Done, long Total, string Stage)>(p =>
            {
                if (operation == null) return;
                Progress.IsIndeterminate = p.Total <= 0;
                if (p.Total > 0) Progress.Value = 100d * p.Done / p.Total;
                Notice.Text = $"{p.Stage} · {Size(p.Done)} / {Size(p.Total)}";
            });
            await SdkRepository.InstallCommandLineTools(sdk, pkg, progress, Token);
            Progress.IsIndeterminate = true;
        }
        if (installRuntimePackages)
        {
            var missing = new List<string>();
            if (!File.Exists(S.Android.Adb)) missing.Add("platform-tools");
            if (!File.Exists(S.Android.Emulator)) missing.Add("emulator");
            if (missing.Count > 0)
            {
                if (!await Confirm("Install Android runtime",
                    $"Install {string.Join(" and ", missing)} into {sdk}?\n\nContinuing confirms acceptance of the Android Software Development Kit License Agreement inside HazeRun.",
                    "Accept & install")) return false;
                Notice.Text = $"Installing {string.Join(", ", missing)}…";
                await S.Android.InstallPackages(missing.ToArray(), licensesApproved: true, Token);
            }
        }
        var local = Capabilities.Local("SDK", S.HostInfo, S.Android.HasTools);
        S.Db.Save("provider", "SDK", local);
        if (page == SettingsItem)
            SettingsPageView.ShowStatus("SDK · " + local.Reason, local.State == SetupState.Ready ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        return S.Android.HasCommandLineTools;
    }

    internal Task CompleteOneClickSetup() => RunSettingsAction(async () =>
    {
        var host = S.HostInfo;
        var qemuMissing = host.Runtime == "" || host.Firmware == "";
        var javaMissing = !Android.HasJava;
        var sdkMissing = !S.Android.HasTools;
        var vncMissing = DetectTigerVncExe() == "";

        var qemuBox = new CheckBox { Content = "QEMU + BIOS (for Linux, older Windows & custom ISOs)", IsChecked = qemuMissing, IsEnabled = qemuMissing };
        var sdkBox = new CheckBox { Content = "Android SDK tools + Emulator + Platform Tools (with OpenJDK 17 if needed)", IsChecked = sdkMissing, IsEnabled = sdkMissing };
        var vncBox = new CheckBox { Content = "TigerVNC viewer (for Remote Mac desktop tunnels)", IsChecked = vncMissing, IsEnabled = vncMissing };
        var note = Label(
            $"Storage folder · {S.Config.Storage}\n" +
            $"Android SDK folder · {S.Config.Sdk}\n\n" +
            "Selected components are installed directly inside HazeRun using official sources (no external browser redirects). " +
            "You will review each publisher, version, size and license before installation.\n\n" +
            "Note: Windows 11 Hyper-V uses Windows' built-in feature and licensed media. macOS and iOS require a Mac you control under Apple's license.");

        if (await Dialog("Complete one-click setup", Stack(qemuBox, sdkBox, vncBox, note), "Start setup", "Cancel").ShowAsync() != ContentDialogResult.Primary)
            return;

        var report = new List<string>();
        Directory.CreateDirectory(S.Config.Storage);
        using (new FileStream(Tools.Child(S.Config.Storage, Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        report.Add("Storage · Writable");

        if (qemuBox.IsChecked == true)
        {
            try
            {
                var ok = await InstallViaWinget("SoftwareFreedomConservancy.QEMU", "QEMU", () =>
                {
                    var detected = DetectQemuFolder();
                    if (!string.IsNullOrEmpty(detected) && Host.Probe(detected, S.Config.Storage).Firmware != "")
                        Save(S.Config with { Runtime = detected });
                    return Task.CompletedTask;
                });
                var qemuState = Capabilities.Local("QEMU", S.HostInfo, S.Android.HasTools);
                S.Db.Save("provider", "QEMU", qemuState);
                report.Add(ok ? $"QEMU · {qemuState.State} ({qemuState.Reason})" : "QEMU · Skipped");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                S.Db.Save("provider", "QEMU", new SetupResult(SetupState.Failed, Diagnostics.Message(ex)));
                report.Add("QEMU · Failed (" + Diagnostics.Message(ex) + ")");
            }
        }
        else report.Add($"QEMU · {(qemuMissing ? "Skipped" : "Ready")}");

        if (sdkBox.IsChecked == true)
        {
            try
            {
                var ok = await InstallAndroidSdkTools(installRuntimePackages: true);
                var sdkState = Capabilities.Local("SDK", S.HostInfo, S.Android.HasTools);
                S.Db.Save("provider", "SDK", sdkState);
                report.Add(ok ? $"Android SDK · {sdkState.State} ({sdkState.Reason})" : "Android SDK · Skipped");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                S.Db.Save("provider", "SDK", new SetupResult(SetupState.Failed, Diagnostics.Message(ex)));
                report.Add("Android SDK · Failed (" + Diagnostics.Message(ex) + ")");
            }
        }
        else report.Add($"Android SDK · {(sdkMissing ? "Skipped" : "Ready")}");

        if (vncBox.IsChecked == true)
        {
            try
            {
                var ok = await InstallViaWinget("TigerVNC.TigerVNC", "TigerVNC viewer", () =>
                {
                    var detected = DetectTigerVncExe();
                    if (!string.IsNullOrEmpty(detected)) Save(S.Config with { Viewer = detected });
                    return Task.CompletedTask;
                });
                report.Add(ok && DetectTigerVncExe() != "" ? "TigerVNC · Ready" : ok ? "TigerVNC · Installed (pick vncviewer.exe)" : "TigerVNC · Skipped");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Add("TigerVNC · Failed (" + Diagnostics.Message(ex) + ")");
            }
        }
        else report.Add($"TigerVNC · {(vncMissing ? "Skipped" : "Ready")}");

        try
        {
            await Shell.ScriptRun("HyperV", ["-Action", "Check"], Token);
            S.Db.Save("provider", "Hyper-V", new SetupResult(SetupState.Ready, "Hyper-V management available."));
            report.Add("Hyper-V (Windows 11) · Ready (licensed media required)");
        }
        catch (IOException)
        {
            S.Db.Save("provider", "Hyper-V", new SetupResult(SetupState.Missing, "Hyper-V unavailable or access denied."));
            report.Add("Hyper-V (Windows 11) · Not enabled or permission required");
        }

        report.Add("macOS & iOS · Connect a Mac you control in Remote Devices");
        if (javaMissing && sdkBox.IsChecked == true && !Android.HasJava)
            report.Add("Java 17 · Restart HazeRun if freshly installed");

        var summary = string.Join("\n", report);
        SettingsPageView.ShowStatus("Setup pass finished. See summary for each component.", InfoBarSeverity.Informational);
        await Tell("Setup summary", summary);
    });

    internal Task ConfigureQemuRuntime() => RunSettingsAction(() => Menu("QEMU runtime",
        "Install QEMU directly inside HazeRun or choose an existing folder. Detected candidate (unconfirmed) · " + DetectQemuFolder(),
        ("Install QEMU in HazeRun", async () =>
        {
            await InstallViaWinget("SoftwareFreedomConservancy.QEMU", "QEMU", () =>
            {
                var detected = DetectQemuFolder();
                if (!string.IsNullOrEmpty(detected) && Host.Probe(detected, S.Config.Storage).Firmware != "")
                    Save(S.Config with { Runtime = detected });
                return Task.CompletedTask;
            });
        }),
        ("Choose folder…", async () => { await Runtime(); })));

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

        var disk = Number("Per new virtual disk (GB)", cfg.Cap.Disk, 1, 2048);
        var dialog = Dialog("Resource limits", Stack(ram, cpu, disk, hint), "Save", "Cancel");
        dialog.SecondaryButtonText = "Recommended";
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            Save(cfg with { Cap = new(recRam, recCpu, cfg.Cap.Disk) });
            SettingsPageView.ShowStatus($"Applied recommended limits ({recRam} MB, {recCpu} CPUs).", InfoBarSeverity.Success);
        }
        else if (result == ContentDialogResult.Primary)
        {
            int newRam = Capacity.Whole(ram.Value);
            int newCpu = Capacity.Whole(cpu.Value);
            Save(cfg with { Cap = new(newRam, newCpu, Capacity.Whole(disk.Value)) });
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
        var actions = new List<(string, Func<Task>)>
        {
            ("Install TigerVNC in HazeRun", async () =>
            {
                await InstallViaWinget("TigerVNC.TigerVNC", "TigerVNC viewer", () =>
                {
                    var found = DetectTigerVncExe();
                    if (!string.IsNullOrEmpty(found)) Save(S.Config with { Viewer = found });
                    return Task.CompletedTask;
                });
            })
        };
        actions.Add(("Choose vncviewer.exe…", async () =>
        {
            if (await Pick(".exe") is { } exe)
            {
                Save(S.Config with { Viewer = exe });
                SettingsPageView.ShowStatus("TigerVNC viewer updated.", InfoBarSeverity.Success);
            }
        }));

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
            ? "TigerVNC is not installed yet. Install it directly in HazeRun or choose vncviewer.exe."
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

        async Task Export(string dest)
        {
            bool replace = File.Exists(dest);
            if (replace && !await Confirm("Replace existing file?", dest, "Replace")) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (replace)
            {
                var temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(bundled, temp, overwrite: false);
                    File.Move(temp, dest, overwrite: true);
                }
                catch
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    throw;
                }
            }
            else
            {
                await using var input = File.OpenRead(bundled);
                await using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output, Token);
            }
            SettingsPageView.ShowStatus($"Saved to {dest}", InfoBarSeverity.Success);
        }

        await Menu("Guest helper (hazerun.py)",
            "Save a writable copy of hazerun.py or copy it to your clipboard to run inside a trusted guest VM.",
            ("Save to Tools folder", () => Export(defaultDest)),
            ("Save As…", async () =>
            {
                if (await Pick() is not { } picked) return;
                var name = new TextBox { Header = "File name", Text = "hazerun.py" };
                if (await Dialog("Save As", name, "Save").ShowAsync() != ContentDialogResult.Primary) return;
                if (!name.Text.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose a Python (.py) filename.");
                await Export(Tools.Child(picked, name.Text));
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

    internal Task ShowDiagnostics() => RunSettingsAction(async () =>
    {
        var v = Windows.ApplicationModel.Package.Current.Id.Version;
        var report = $"HazeRun {typeof(App).Assembly.GetName().Version?.ToString(3)} · MSIX {v.Major}.{v.Minor}.{v.Build}.{v.Revision} · .NET {Environment.Version}\n" + Diagnostics.Report(S.Db.Root);
        await Menu("Diagnostics", report,
            ("Export this report…", async () =>
            {
                if (await Pick() is not { } folder) return;
                await using var stream = new FileStream(Tools.Child(folder, $"HazeRun-{Guid.NewGuid():N}.txt"), FileMode.CreateNew);
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(report));
            }),
            ("Back up private library locally", async () =>
            {
                if (await Confirm("Back up library?", "Includes settings, searches and private pairing records. Disks and media are listed separately. Keep this backup private.", "Back up"))
                    await Tell("Backup location", await Task.Run(S.Db.Backup));
            }));
    });

    internal Task ShowNotices() => RunSettingsAction(() =>
        Tell("Third-party notices", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "NOTICES.md"))));

    internal Task ClearRecentSearches() => RunSettingsAction(async () =>
    {
        if (await Confirm("Clear search history?", "Remove saved queries from this PC.", "Clear"))
        {
            S.Db.Remove("settings", "recent"); Search.ItemsSource = null;
            SettingsPageView.ShowStatus("Recent searches cleared.", InfoBarSeverity.Success);
        }
    });

    internal Task OpenExternal(string url) => RunSettingsAction(() => Now(() => Shell.Browser(url)));

    internal Task OpenWindowsSetting(string uri) => RunSettingsAction(async () =>
    {
        if (!await Launcher.LaunchUriAsync(new Uri(uri)))
            throw new IOException("Could not open " + uri);
    });

    internal Task StartOsEnvironmentSetup(string osGroup) => RunSettingsAction(async () =>
    {
        if (osGroup == "macOS and iOS") { Go(RemoteItem); return; }
        var provider = osGroup switch { "Windows" => "Hyper-V", "Android" => "SDK", _ => "QEMU" };
        var cfg = S.Config;
        if (provider == "SDK" && !S.Android.HasTools)
        {
            await InstallAndroidSdkTools(installRuntimePackages: true);
            return;
        }
        if (provider == "QEMU" && (S.HostInfo.Runtime == "" || S.HostInfo.Firmware == ""))
        {
            await ConfigureQemuRuntime();
            return;
        }
        if (!await Confirm("Check " + provider, provider == "SDK" ? cfg.Sdk :
            $"Machines · {cfg.Storage}\nImages · {S.Downloads}\nNo space is reserved. Limits remain unchanged.", "Check")) return;
        void SaveState(SetupResult result) => S.Db.Save("provider", provider, result);
        SaveState(new(SetupState.Configuring, "Checking prerequisites"));
        try
        {
            var result = Capabilities.Local(provider, S.HostInfo, S.Android.HasTools);
            if (provider == "Hyper-V")
            {
                await Shell.ScriptRun("HyperV", ["-Action", "Check"], Token);
                result = new(SetupState.Ready, "Hyper-V management is available. Media and guest requirements are checked separately.");
            }
            if (provider == "QEMU" && result.State == SetupState.Ready)
            {
                await Tools.Run(S.Machines.Engine, ["--version"], Token);
                await Tools.Run(Path.Combine(cfg.Runtime, "qemu-img.exe"), ["--version"], Token);
                Directory.CreateDirectory(cfg.Storage);
                using var probe = new FileStream(Tools.Child(cfg.Storage, Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            if (provider == "SDK" && result.State == SetupState.Ready) await S.Android.Devices(Token);
            Token.ThrowIfCancellationRequested();
            SaveState(result);
            SettingsPageView.ShowStatus(provider + " · " + result.Reason, result.State == SetupState.Ready ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            if (result.State != SetupState.Ready) return;
            if (await Confirm(provider, result.Reason, "Browse releases")) Go(OsItem, "", osGroup == "Other systems" ? "Other" : osGroup);
        }
        catch (OperationCanceledException) { SaveState(new(SetupState.Cancelled, "Check cancelled.")); throw; }
        catch { SaveState(new(SetupState.Failed, "Check provider access and configuration.")); throw; }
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
                mac.Validate();
                S.Db.Save("mac", mac.Id, mac);
                Draw();
            }
        });
        ActionButton("Install TigerVNC", async () =>
        {
            await InstallViaWinget("TigerVNC.TigerVNC", "TigerVNC viewer", () =>
            {
                var found = DetectTigerVncExe();
                if (!string.IsNullOrEmpty(found)) Save(S.Config with { Viewer = found });
                return Task.CompletedTask;
            });
        });
        foreach (var mac in S.Db.All<RemoteMac>("mac"))
            Row("\uE8AF", mac.Host, mac.User + " · SSH + Screen Sharing", "Connect", () => Menu(mac.Host,
                "Test SSH and Screen Sharing before connecting. In Xcode install a Simulator runtime, choose a device and run a compatible build. App Store IPAs cannot be used as simulator builds.",
                ("Test connection", async () => await Tell("Connection", await mac.Test(Token))),
                ("Connect desktop", () => mac.Connect(S.Config.Viewer, Token)),
                ("Choose simulator", async () =>
                {
                    var devices = await mac.Devices(Token);
                    if (devices.Count == 0) throw new IOException("Install a simulator runtime on the Mac first.");
                    var box = Choice("Simulator and runtime", devices.Select(d => $"{d.Name} · {d.Runtime} · {d.Id}").ToArray());
                    if (await Dialog("Select simulator", box, "Save").ShowAsync() != ContentDialogResult.Primary) return;
                    var chosen = devices[box.SelectedIndex];
                    S.Db.Save("mac", mac.Id, mac with { Udid = chosen.Id, Runtime = chosen.Runtime });
                    Draw();
                }),
                ("Mac applications", async () =>
                {
                    var apps = await mac.Apps(false, Token);
                    await Menu(mac.Host, "Open on the remote Mac", apps.Select(a => (a.Name, (Func<Task>)(() => mac.Launch(a, Token)))).ToArray());
                }),
                ("Open Simulator", () => mac.Simulator(Token)),
                ("Remove profile", async () => { if (await Confirm("Remove local profile?", mac.Host, "Remove")) { S.Db.Remove("mac", mac.Id); Draw(); } }
            )));
    }
}
