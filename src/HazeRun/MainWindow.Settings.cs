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

    internal async Task ShowPcCheckDialog()
    {
        var host = S.HostInfo;
        var report =
            $"Architecture · {host.Arch}\n" +
            $"Processors · {host.Cpu}\n" +
            $"Available RAM · {Size((long)host.FreeRam << 20)}\n" +
            $"Free storage · {Size(host.FreeDisk)}\n\n" +
            $"WHPX · {(host.Whpx ? "Available (hardware acceleration)" : "Unavailable (TCG software fallback)")}\n" +
            $"QEMU runtime · {(File.Exists(S.Machines.Engine) ? S.Config.Runtime : "Not configured")}\n" +
            $"Firmware · {(host.Firmware == "" ? "BIOS not detected" : host.Firmware)}\n" +
            $"Android Emulator · {(File.Exists(S.Android.Emulator) ? "Detected" : "Check SDK folder")}";
        await Tell("This PC check", report);
    }

    internal Task ChooseQemuRuntime() => RunSettingsAction(async () =>
    {
        if (await Runtime())
            SettingsPageView.ShowStatus("QEMU runtime folder saved.", InfoBarSeverity.Success);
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
        var ram = Number("Combined memory (MB)", cfg.Cap.Ram, 256, 524288);
        var cpu = Number("Combined processors", cfg.Cap.Cores, 1, host.Cpu);
        if (await Dialog("Resource limits", Stack(ram, cpu), "Save").ShowAsync() == ContentDialogResult.Primary)
        {
            Save(cfg with { Cap = new((int)ram.Value, (int)cpu.Value, 64) });
            SettingsPageView.ShowStatus("Resource limits updated.", InfoBarSeverity.Success);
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

    internal Task ChooseVncViewer() => RunSettingsAction(async () =>
    {
        if (await Pick(".exe") is { } exe)
        {
            Save(S.Config with { Viewer = exe });
            SettingsPageView.ShowStatus("TigerVNC viewer updated.", InfoBarSeverity.Success);
        }
    });

    internal Task ClearVncViewer() => RunSettingsAction(() =>
    {
        Save(S.Config with { Viewer = "" });
        return Task.CompletedTask;
    }, "TigerVNC viewer cleared.");

    internal Task RevealGuestHelper() => RunSettingsAction(() =>
    {
        Process.Start(Tools.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            ["/select,", Path.Combine(AppContext.BaseDirectory, "Scripts", "hazerun.py")]));
        return Task.CompletedTask;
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
