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
    void ApplicationsPage()
    {
        ActionButton("Discover", () => Now(() => { vm.Discover = true; vm.Source = "Flathub"; vm.Launchable = false; vm.Platform = "All"; vm.Found.Clear(); Draw(); }));
        ActionButton("Installed", async () =>
        {
            if (vm.Discover) { vm.Source = ""; vm.Installed.Clear(); }
            vm.Discover = false; vm.Platform = "All"; Draw(); await FindApps();
        });
        if (vm.Source != "") ActionButton(vm.Discover ? "Source" : "Target", SelectTarget);
        if (!vm.Discover) ActionButton("Filters", async () =>
        {
            var platform = Choice("Platform", ["All", "Linux", "Android", "macOS", "iOS", "Guest"], vm.Platform);
            if (await Dialog("Show apps", platform, "Apply").ShowAsync() == ContentDialogResult.Primary)
            { vm.Platform = (string)platform.SelectedItem; Draw(); }
        });
        ActionButton("Android devices", AndroidDevices);
        CTA(vm.Discover ? "Search" : vm.Source == "" ? "Choose target" : "Refresh", FindApps);
        if (S.Db.All<AppEntry>("pin").Any(p => !p.IsVirtualApp))
            ActionButton("Legacy shortcuts", async () =>
            {
                if (!await Confirm("Remove old host pins?", "Existing desktop shortcuts will remain inactive. Choose a virtual target to pin replacements.", "Remove host pins")) return;
                foreach (var pin in S.Db.All<AppEntry>("pin").Where(p => !p.IsVirtualApp)) S.Db.Remove("pin", Session.PinId(pin));
                Draw();
            });
        foreach (var app in vm.Apps) AppRow(app);
        Section.Text = (vm.Discover ? "Discover · " : "Installed · ") + vm.Source + (rows.Count == 0 ? (vm.Discover ? " · Choose a source and search online." : " · Choose a target or refresh installed apps.") : $" · {rows.Count} results");
        if (!vm.Discover && vm.Source == "") Section.Text = "Choose a virtual machine or emulator to see its installed apps.";
        if (vm.Pending is { } pending)
        {
            Section.Text += "\nSelected for setup · " + pending.Name;
            ActionButton("Resume setup", () => AppActions(pending));
            ActionButton("Dismiss", () => Now(() => { vm.Pending = null; Draw(); }));
        }
    }
    void AppRow(AppEntry a) => Row("\uE71D", a.Name, a.Source == "WinGet" ? "Windows host · This PC · " + a.Id + " · " + a.Version : $"{a.Source} · {vm.Target(a)} · {a.Id}",
        a.Source is "WinGet" or "Flathub" ? "Details" : a.Link != null ? "Listing" : "Open", () => AppActions(a));
    async Task SelectTarget()
    {
        var options = new List<(string, Func<Task>)>();
        void Option(string text, string source) => options.Add((text, async () =>
        {
            vm.Source = source; vm.Platform = "All"; vm.Found.Clear(); vm.Installed.Clear(); Draw();
            if (!vm.Discover || vm.Query.Length >= 2) await FindApps();
        }
        ));
        if (vm.Discover)
            foreach (var s in new[] { "WinGet", "Flathub", "F-Droid", "macOS", "iOS" }) Option(s == "WinGet" ? "Windows host · WinGet" : s, s);
        else
        {
            try { if (File.Exists(S.Android.Emulator)) foreach (var a in await S.Android.Devices(Token)) Option("Android · " + a, "AVD:" + a); }
            catch (Exception ex) when (ex is IOException or TimeoutException) { options.Add(("Check Android SDK", () => Now(() => Go(SettingsItem)))); }
            if (File.Exists(Tools.SystemExe("wsl.exe")))
            {
                try { foreach (var d in await Applications.Distros(Token)) Option("WSLg · " + d, "WSL:" + d); }
                catch (IOException) { options.Add(("WSLg unavailable", () => Tell("WSLg setup", "Install a WSL 2 Linux distribution with WSLg support on this PC, then refresh targets."))); }
            }
            foreach (var m in S.Machines.List())
                if (S.Db.Get<Pairing>("pair", m.Id) != null) Option("Paired · " + m.Name, "VM:" + m.Id);
                else options.Add(("Open machine · " + m.Name, () => Menu(m.Name, "No helper is paired. Install and open apps manually, or enable pairing when stopped.", ("Open machine", () => MachineActions(m)))));
            foreach (var mac in S.Db.All<RemoteMac>("mac"))
            {
                if (mac.Udid != null) Option("Simulator · " + mac.Host + " · " + mac.Udid, "Simulator:" + mac.Id);
            }
            options.Add(("Create machine", () => Now(() => Go(OsItem))));
            options.Add(("Connect Mac", () => Now(() => Go(RemoteItem))));
        }
        await Menu(vm.Discover ? "Discover apps" : "Choose target", "Selecting a guest may start it to read installed apps.", options.ToArray());
    }
    async Task FindApps()
    {
        var source = vm.Source;
        if (!vm.Discover && source == "") { await SelectTarget(); return; }
        Notice.Text = vm.Discover ? "Searching " + source + "…" : "Reading apps on " + source + "…";
        if (vm.Discover)
        {
            var query = vm.Query;
            var found = await Task.Run(() => S.Apps.Search(source, query, Token));
            if (query != vm.Query || source != vm.Source || page != AppsItem) return;
            vm.Found = found;
        }
        else if (source.StartsWith("Simulator:"))
        {
            var mac = S.Db.Get<RemoteMac>("mac", source.Split(':')[1]) ?? throw new IOException("Mac removed. Select another target.");
            vm.Installed = await mac.Apps(source.StartsWith("Simulator:"), Token);
        }
        else if (source.StartsWith("VM:") || source.StartsWith("WSL:") || source.StartsWith("AVD:"))
            vm.Installed = await S.Apps.Inventory(source, Token);
        else throw new IOException("Choose a virtual machine or emulator.");
        Notice.Text = ""; Draw();
    }
    async Task AppActions(AppEntry app)
    {
        var options = new List<(string, Func<Task>)>();
        if (app.Link != null) options.Add(("Open official listing", () => Now(() => Shell.Browser(app.Link))));
        if (app.Source is "Flathub" or "WinGet")
        {
            options.Add(("Review installation", async () =>
            {
                if (app.Source == "Flathub")
                {
                    string[] distros;
                    try { distros = await Applications.Distros(Token); }
                    catch (IOException) { distros = []; }
                    if (distros.Length == 0) { vm.Pending = app; Draw(); await Tell("WSLg required", "Set up a WSL 2 distribution with WSLg, Flatpak and the user Flathub remote first, then retry inside HazeRun."); return; }
                    var box = Choice("WSL 2 target", distros);
                    if (await Dialog("Choose Linux destination", box, "Continue").ShowAsync() != ContentDialogResult.Primary) return;
                    app = app with { Target = "WSL:" + box.SelectedItem };
                }
                await Install(app);
            }
            ));
        }
        else if (app.Source == "F-Droid") options.Add(("Choose emulator or APK", async () => { vm.Pending = app; Draw(); await AndroidDevices(); }));
        else if (app.Link != null) options.Add(("Connect Mac", () => Now(() => { vm.Pending = app; Go(RemoteItem); })));
        else
        {
            options.Add(("Open on " + vm.Target(app), async () =>
            {
                if (app.Source == "Android" && (!File.Exists(S.Android.Emulator) || !(await S.Android.Devices(Token)).Contains(app.Target)))
                {
                    vm.Pending = app;
                    await AndroidDevices();
                    return;
                }
                if (app.Source == "Guest" && S.Db.Get<Machine>("vm", app.Target[3..]) == null)
                {
                    vm.Pending = app;
                    await Tell("Machine missing", "Restore the original library entry or choose a new target and pin the app again."); return;
                }
                await vm.Open(app, Token);
                if (app.Source == "Guest") Notice.Text = "Launch requested. Check the guest display to confirm the app is visible.";
            }
            ));
            bool pinned = S.Db.All<AppEntry>("pin").Any(x => x.Key == app.Key);
            options.Add((pinned ? "Unpin" : "Pin to Home", () => Now(() => { var key = S.Pin(app); if (pinned) S.Db.Remove("pin", key); Draw(); })));
            options.Add(("Pin and create desktop shortcut", async () =>
            {
                var pinId = S.Pin(app);
                var clean = string.Concat(app.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).Take(55)).TrimEnd(' ', '.');
                if (clean.Length == 0) clean = "app";
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"Open with HazeRun - {clean} - {pinId[..8]}.url");
                using var file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
                await file.WriteLineAsync("[InternetShortcut]\r\nURL=hazerun://open/" + pinId);
                Notice.Text = "Created " + path;
            }
            ));
        }
        await Menu(app.Name, $"{app.Source} · {app.Id}\nDestination · {vm.Target(app)}\n{app.Publisher}", options.ToArray());
    }
    async Task Install(AppEntry app)
    {
        var info = await S.Apps.Describe(app, Token);
        if (app.Source == "WinGet")
        {
            var pkgInfo = await WingetSetup.Show(app.Id, Token);
            if (!await Confirm("Install on this Windows PC",
                $"Package · {pkgInfo.Name} ({pkgInfo.Id})\nVersion · {pkgInfo.Version}\nPublisher · {pkgInfo.Publisher}\nLicense · {pkgInfo.License}\n" +
                (string.IsNullOrEmpty(pkgInfo.Sha256) ? "" : $"SHA-256 · {pkgInfo.Sha256}\n") +
                "\nRun the official interactive installer directly inside HazeRun. Review any UAC prompt and installer terms before continuing.",
                "Install now")) return;
            Notice.Text = $"Installing {pkgInfo.Name} {pkgInfo.Version}…";
            await WingetSetup.Install(pkgInfo, Token);
            Notice.Text = $"{pkgInfo.Name} installed.";
            return;
        }
        if (await Confirm("Review installation", $"Package · {app.Id}\nSource · {app.Source}\nDestination · {vm.Target(app)}\nThis will install the app and any required dependencies.\n{info}", "Install"))
        {
            await S.Apps.Install(app, Token);
            vm.Installed.Clear();
            vm.Discover = false; vm.Source = app.Source == "Local APK" ? "AVD:" + app.Target : app.Target; if (vm.Pending?.Key == app.Key) vm.Pending = null; vm.Platform = "All";
            Go(AppsItem); await FindApps();
        }
    }
    async Task AndroidDevices()
    {
        var sdk = S.Android;
        var actions = new List<(string, Func<Task>)>();
        if (File.Exists(sdk.Emulator))
        {
            foreach (var name in await sdk.Devices(Token))
                actions.Add((name, () => Menu(name, "Only this Android emulator will be targeted.",
                    ("Start and list apps", async () => { vm.Discover = false; vm.Source = "AVD:" + name; vm.Installed.Clear(); vm.Platform = "All"; Go(AppsItem); await FindApps(); }
                ),
                    ("Install APK", async () => { if (await Pick(".apk") is { } path) await Install(await sdk.Inspect(path, name, Token)); }
                ),
                    ("Stop emulator", async () => { if ((await sdk.Running(Token)).TryGetValue(name, out var serial) && await Confirm("Stop emulator?", name, "Stop")) await sdk.On(name, serial, ["emu", "kill"], Token); }
                ))));
            actions.Add(("Create virtual device", async () =>
            {
                var images = sdk.Images().ToArray();
                if (images.Length == 0) throw new IOException("Install an Android SDK system image first.");
                var image = Choice("Installed SDK image", images);
                var name = new TextBox { Header = "AVD name", Text = "HazeRun_" + DateTime.Now.ToString("HHmmss") };
                if (await Dialog("New Android device", Stack(image, name), "Create").ShowAsync() == ContentDialogResult.Primary)
                    await sdk.Create(name.Text, (string)image.SelectedItem, Token);
            }
            ));
            actions.Add(("Available system images", async () =>
            {
                if (!sdk.HasCommandLineTools)
                {
                    if (!await InstallAndroidSdkTools(installRuntimePackages: true)) return;
                }
                var images = await sdk.Available(Token);
                if (images.Length == 0) throw new IOException("No images reported. Check Android SDK Manager.");
                var selected = Choice("API · variant · ABI", images);
                if (await Dialog("Install SDK system image", Stack(selected, Label("Adds the selected system image to " + S.Config.Sdk + ". Continuing confirms acceptance of the Android SDK License Agreement.")), "Accept & install").ShowAsync() == ContentDialogResult.Primary)
                {
                    await sdk.InstallPackages([(string)selected.SelectedItem], licensesApproved: true, Token);
                    if (!sdk.Images().Contains((string)selected.SelectedItem)) throw new IOException("Image unavailable. Check free space and network access.");
                }
            }
            ));
        }
        if (!sdk.HasTools)
            actions.Add(("Set up Android SDK tools here", async () => await InstallAndroidSdkTools(installRuntimePackages: true)));
        actions.Add(("Set SDK folder", () => Now(() => Go(SettingsItem))));
        await Menu("Android devices", $"SDK folder · {S.Config.Sdk}\nManage SDK tools, system images, AVDs and APKs directly inside HazeRun.", actions.ToArray());
    }
}
