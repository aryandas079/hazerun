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
    LibraryViewModel vm = null!;
    Session S => vm.Session;
    CancellationTokenSource? operation;
    CancellationToken Token => operation?.Token ?? default;
    readonly Stack<(NavigationViewItem page, string query, string family)> history = new();
    NavigationViewItem page = null!;
    readonly List<LibraryRow> rows = [];
    Func<Task>? main;
    bool navigating;
    string? machineState;
    static string Fingerprint(IEnumerable<Machine> machines) => string.Join("|", machines.Select(m => $"{m.Id}:{m.Pid}:{m.State}:{m.Error}"));
    static Visibility Vis(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
    static Task Now(Action act) { act(); return Task.CompletedTask; }

    void InitializeLibrary(Session session, string? pin)
    {
        vm = new(session);
        InitializeAppearance();
        Go(HomeItem, push: false);
        Primary.Click += (_, _) => Run(main);
        Cancel.Click += (_, _) => operation?.Cancel();
        Back.Click += (_, _) => Previous();
        Results.ItemClick += (_, e) => Run(((LibraryRow)e.ClickedItem).Invoke);
        NavView.ItemInvoked += (_, e) => { if (e.InvokedItemContainer is NavigationViewItem target) Go(target); };
        Search.TextChanged += (_, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput || navigating) return;
            vm.Query = Search.Text;
            if (page == AppsItem && vm.Discover) vm.Found.Clear();
            Draw();
        };
        Search.QuerySubmitted += (_, e) =>
        {
            vm.Query = e.QueryText; vm.Remember();
            if (page == AppsItem && vm.Discover) Run(FindApps); else Draw();
        };
        Search.GotFocus += (_, _) => Search.ItemsSource = S.Db.Get<string[]>("settings", "recent");
        var key = new KeyboardAccelerator { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control };
        key.Invoked += (_, e) => { Go(HomeItem); Search.Focus(FocusState.Keyboard); e.Handled = true; };
        RootGrid.KeyboardAccelerators.Add(key);
        var back = new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu };
        back.Invoked += (_, e) => { Previous(); e.Handled = true; };
        RootGrid.KeyboardAccelerators.Add(back);
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        refresh.Tick += (_, _) =>
        {
            if (operation != null || (page != HomeItem && page != MachinesItem)) return;
            try
            {
                if (machineState != Fingerprint(S.Machines.List()))
                {
                    Notice.Text = "";
                    Draw();
                }
            }
            catch (IOException e) { Notice.Text = e.Message; }
        };
        Closed += (_, _) => { refresh.Stop(); operation?.Cancel(); };
        RootGrid.Loaded += (_, _) => Run(async () =>
        {
            await Task.Run(S.Load);
            refresh.Start();
            Draw();
            if (pin != null)
            {
                var entry = S.Db.Get<AppEntry>("pin", pin) ?? throw new IOException("Shortcut no longer pinned. Pin an installed app again.");
                if (await Confirm("Open with HazeRun", entry.Name + " on " + vm.Target(entry), "Open")) await vm.Open(entry, Token);
            }
        });
    }
    async void Run(Func<Task>? action)
    {
        if (operation != null || action == null) return;
        operation = new();
        Notice.Text = "";
        Progress.IsIndeterminate = true;
        var current = operation;
        async Task ShowBusy()
        {
            await Task.Delay(300);
            if (operation == current) Progress.Visibility = Cancel.Visibility = Visibility.Visible;
        }
        _ = ShowBusy();
        try { await action(); }
        catch (OperationCanceledException) { Notice.Text = "Operation interrupted. Check the target or resume in Downloads."; }
        catch (Exception ex)
        {
            Notice.Text = ex.Message;
            ToolTipService.SetToolTip(Notice, ex.Message);
            S.Db.Save("settings", "diagnostic", DateTime.UtcNow.ToString("u") + " · " + page.Content + " · " + ex.GetType().Name);
        }
        finally
        {
            operation.Dispose(); operation = null;
            Progress.Visibility = Cancel.Visibility = Visibility.Collapsed;
            Cancel.Content = "Cancel";
            if (page == DownloadsItem) Draw();
        }
    }
    void Previous()
    {
        if (!history.TryPop(out var prev)) return;
        Go(prev.page, prev.query, prev.family, false);
    }
    void Go(NavigationViewItem target, string query = "", string family = "", bool push = true)
    {
        if (target == HomeItem) history.Clear();
        else if (push && (page != target || vm.Family != family || vm.Query != query)) history.Push((page, vm.Query, vm.Family));
        page = target;
        if (target == SettingsItem) SettingsPageView.ResetScroll();
        navigating = true;
        NavView.SelectedItem = target;
        NavView.IsPaneOpen = false;
        vm.Query = Search.Text = query;
        vm.Family = family;
        navigating = false;
        Notice.Text = "";
        Draw();
    }
    void CTA(string title, Func<Task> command)
    {
        main = command; Primary.Content = title; Primary.Visibility = Visibility.Visible;
    }
    Button ButtonFor(string title, Func<Task> command)
    {
        var button = new Button { Content = title };
        button.Click += (_, _) => Run(command);
        return button;
    }
    void ActionButton(string title, Func<Task> command) => Actions.Children.Add(ButtonFor(title, command));
    void Row(string icon, string title, string detail, string action, Func<Task> cmd, string? platform = null) => rows.Add(new(icon, title, detail, action, cmd, platform));
    void Draw()
    {
        Workspace.Visibility = Vis(page != AboutItem && page != SettingsItem);
        SettingsPageView.Visibility = Vis(page == SettingsItem);
        AboutPage.Visibility = Vis(page == AboutItem);
        if (page == AboutItem) return;
        if (page == SettingsItem) { SettingsPage(); return; }
        Back.Visibility = Vis(history.Count > 0);
        Search.Visibility = Vis(page == HomeItem || page == OsItem || page == AppsItem || page == MachinesItem);
        Search.PlaceholderText = page == HomeItem ? "Search apps, machines and operating systems   (Ctrl+K)" : page == AppsItem && vm.Discover ? "Search this source and press Enter" : "Filter by name, version or architecture";
        Heading.Text = page.Content.ToString();
        Primary.Visibility = Visibility.Collapsed;
        Actions.Children.Clear(); rows.Clear(); Section.Text = "";
        if (page == HomeItem || page == MachinesItem)
        {
            CTA("Create machine", () => Now(() => Go(OsItem)));
            if (page == HomeItem)
            {
                ActionButton("Browse operating systems", () => Now(() => Go(OsItem)));
                ActionButton("Use my own image", () => Create(null));
                ActionButton("Find apps", () => Now(() => Go(AppsItem)));
            }
            else ActionButton("Refresh", () => Now(Draw));
            var machines = S.Machines.List();
            machineState = Fingerprint(machines);
            Section.Text = machines.Any(x => x.Active) ? $"{machines.Count(x => x.Active)} active QEMU sessions" : "Your library";
            foreach (var m in machines.Where(m => vm.Matches(m.Name)).OrderByDescending(m => m.Active))
                Row("\uE7F4", m.Name, $"{m.State} · {m.Resources.Ram} MB · {m.Resources.Cores} CPUs · {(m.Tcg ? "TCG · slower" : "WHPX")}  {m.Error}",
                    m.Active ? "Manage" : "Start", () => MachineActions(m));
            foreach (var h in S.Db.All<HyperMachine>("hyper").Where(h => vm.Matches(h.Name)))
                Row("\uE7F4", h.Name, "Windows 11 · Hyper-V generation 2", "Manage", () => HyperActions(h));
            if (page == HomeItem)
            {
                foreach (var pin in S.Db.All<AppEntry>("pin").Where(a => a.IsVirtualApp && vm.Matches(a.Name)))
                    Row("\uE718", pin.Name, "Pinned · " + vm.Target(pin), "Open", () => AppActions(pin));
                if (vm.Query != "")
                {
                    foreach (var a in vm.Installed.Where(a => a.IsVirtualApp && vm.Matches(a.Name))) AppRow(a);
                    foreach (var r in vm.Releases) ReleaseRow(r);
                }
            }
            if (rows.Count == 0 && vm.Query == "" && page == HomeItem)
            {
                Section.Text = "Get started";
                foreach (var release in new[]{S.Catalog.Items.FirstOrDefault(r=>r.Edition=="alpine-virt"&&r.Image!=null),
                    S.Catalog.Items.FirstOrDefault(r=>r.Source=="Ubuntu"&&r.Edition=="desktop"&&r.Image!=null)})
                    if (release != null) ReleaseRow(release);
                Row("\uE8EA", "Android Emulator", "Choose a virtual device or import an APK", "Devices", AndroidDevices, "Android");
                Row("\uE8AF", "Remote Mac", "Use macOS or Xcode Simulator on a Mac you control", "Connect", () => Now(() => Go(RemoteItem)), "macOS");
            }
            if (rows.Count == 0) Section.Text = vm.Query == "" ? "No machines yet. Choose an operating system or bring your own ISO." : "No matches. Try another name or version.";
        }
        if (page == OsItem)
        {
            CTA("Use my own image", () => Create(null));
            ActionButton("All families", () => Now(() => Go(OsItem)));
            if (vm.Family == "Android") ActionButton("Android devices", AndroidDevices);
            if (vm.Family == "" && vm.Query == "")
            {
                Section.Text = $"{S.Catalog.Items.Count:N0} catalog entries · Availability depends on your PC";
                foreach (var f in new[] { "Linux", "Windows", "Android", "macOS", "iOS", "Other" })
                    rows.Add(new LibraryRow("", f, $"{S.Catalog.Items.Count(x => x.Family == f)} entries · " + (f switch
                    {
                        "macOS" or "iOS" => "Requires a Mac",
                        "Android" => "Android Emulator",
                        "Windows" => "Licensed media required",
                        _ => "Browse versions and architectures"
                    }),
                        "Browse", () => Now(() => Go(OsItem, "", f)), f));
            }
            else
            {
                foreach (var r in vm.Releases) ReleaseRow(r);
                Section.Text = $"{(vm.Family == "" ? "All families" : vm.Family)} · {rows.Count} entries";
            }
        }
        if (page == DownloadsItem) Downloads();
        if (page == AppsItem) ApplicationsPage();
        if (page == RemoteItem) RemotePage();
        Results.ItemsSource = rows.ToArray();
    }
    void ReleaseRow(Release r) => Row("\uE774", r.Name, Summary(r), r.Route switch
    {
        "Mac" => "Connect Mac",
        "SDK" => "View options",
        "Details" => "Details",
        "Hyper-V" => "Check Hyper-V",
        _ => r.Image == null ? "Provide media" : "View image"
    }, () => Create(r), ResolveLogo(r));
    static string? ResolveLogo(Release r)
    {
        var n = (r.Name + " " + r.Source).ToLowerInvariant();
        if (n.Contains("windows"))
        {
            if (n.Contains("windows 11")) return "win11";
            if (n.Contains("windows 10")) return "win10";
            if (n.Contains("windows 8")) return "win8";
            if (n.Contains("windows 7")) return "win7";
            if (n.Contains("vista")) return "winvista";
            if (n.Contains("windows xp")) return "winxp";
            if (n.Contains("windows 95") || n.Contains("windows 98") || n.Contains("millennium") || n.Contains("windows 2000")) return "win9x";
            if (n.Contains("windows nt") || n.Contains("server 2003")) return "winnt";
            if (n.Contains("windows 1.") || n.Contains("windows 2.") || n.Contains("windows 3.")) return "win1x";
            if (n.Contains("server")) return "winserver";
            return "Windows";
        }
        if (r.Family == "macOS" || n.Contains("macos") || n.Contains("mac os"))
        {
            if (n.Contains("golden gate")) return "macos-golden";
            if (n.Contains("tahoe")) return "macos-tahoe";
            if (n.Contains("sequoia")) return "macos-sequoia";
            if (n.Contains("sonoma")) return "macos-sonoma";
            if (n.Contains("ventura")) return "macos-ventura";
            if (n.Contains("monterey")) return "macos-monterey";
            if (n.Contains("big sur")) return "macos-bigsur";
            if (n.Contains("os x")) return "macos-osx";
            return "macOS";
        }
        if (r.Family == "iOS" || n.StartsWith("ios "))
        {
            if (n.Contains("ios 27")) return "ios-27";
            if (n.Contains("ios 26")) return "ios-26";
            if (n.Contains("ios 18")) return "ios-18";
            if (n.Contains("ios 17")) return "ios-17";
            if (n.Contains("ios 16")) return "ios-16";
            if (n.Contains("ios 15")) return "ios-15";
            if (n.Contains("ios 12")) return "ios-12";
            return "iOS";
        }
        if (n.Contains("ms-dos")) return "msdos";
        if (n.Contains("freedos")) return "freedos";
        if (n.Contains("netware")) return "netware";
        if (n.Contains("kubuntu")) return "kubuntu";
        if (n.Contains("lubuntu")) return "lubuntu";
        if (n.Contains("xubuntu")) return "xubuntu";
        if (n.Contains("ubuntu mate")) return "ubuntumate";
        if (n.Contains("ubuntu budgie")) return "ubuntubudgie";
        if (n.Contains("ubuntu studio")) return "ubuntustudio";
        if (n.Contains("ubuntu")) return "ubuntu";
        if (n.Contains("kali")) return "kali";
        if (n.Contains("alpine")) return "alpine";
        if (n.Contains("debian")) return "debian";
        if (n.Contains("fedora")) return "fedora";
        if (n.Contains("arch linux") || n.Contains("archlinux")) return "arch";
        if (n.Contains("mint")) return "mint";
        if (n.Contains("opensuse")) return "opensuse";
        if (n.Contains("suse")) return "suse";
        if (n.Contains("manjaro")) return "manjaro";
        if (n.Contains("centos")) return "centos";
        if (n.Contains("rocky")) return "rocky";
        if (n.Contains("alma")) return "alma";
        if (n.Contains("gentoo")) return "gentoo";
        if (n.Contains("nixos")) return "nixos";
        if (n.Contains("pop!_os") || n.Contains("pop os")) return "popos";
        if (n.Contains("elementary")) return "elementary";
        if (n.Contains("zorin")) return "zorin";
        if (n.Contains("red hat") || n.Contains("rhel")) return "redhat";
        if (n.Contains("parrot")) return "parrot";
        if (n.Contains("oracle linux") || n.Contains("oracle enterprise")) return "oracle";
        if (n.Contains("slackware")) return "slackware";
        if (n.Contains("gnome")) return "gnome";
        if (n.Contains("void")) return "voidlinux";
        if (n.Contains("endeavouros")) return "endeavouros";
        if (n.Contains("mx linux")) return "mxlinux";
        if (n.Contains("solus")) return "solus";
        if (n.Contains("deepin")) return "deepin";
        if (n.Contains("pureos")) return "pureos";
        if (n.Contains("alt linux") || n.StartsWith("alt ")) return "altlinux";
        if (n.Contains("scientific")) return "scientific";
        if (n.Contains("endless")) return "endless";
        if (n.Contains("anolis")) return "anolis";
        if (n.Contains("mageia")) return "mageia";
        if (n.Contains("mandriva") || n.Contains("mandrake")) return "mandriva";
        if (n.Contains("circle linux")) return "circle";
        if (n.Contains("cirros")) return "cirros";
        if (n.Contains("asianux")) return "asianux";
        if (n.Contains("univention")) return "univention";
        if (n.Contains("eurolinux")) return "eurolinux";
        if (n.Contains("miracle linux")) return "miracle";
        if (n.Contains("trisquel")) return "trisquel";
        if (n.Contains("clear linux")) return "clearlinux";
        if (n.Contains("freenix")) return "freenix";
        if (n.Contains("hyperbola")) return "hyperbola";
        if (n.Contains("guix") || n.Contains("gnu hurd")) return "guix";
        if (n.Contains("freebsd")) return "freebsd";
        if (n.Contains("openbsd")) return "openbsd";
        if (n.Contains("netbsd")) return "netbsd";
        if (n.Contains("dragonfly")) return "dragonfly";
        if (n.Contains("haiku")) return "haiku";
        if (n.Contains("smartos")) return "smartos";
        if (n.Contains("solaris") || n.Contains("openindiana") || n.Contains("omnios")) return "solaris";
        return r.Family is "Linux" or "Windows" or "Android" or "macOS" or "iOS" ? r.Family : "Other";
    }

    static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    static StackPanel Stack(params UIElement[] children)
    {
        var p = new StackPanel { Spacing = 12 };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }
    ContentDialog Dialog(string title, UIElement content, string ok = "", string cancel = "Close") => new()
    {
        XamlRoot = RootGrid.XamlRoot,
        Title = title,
        Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(115, RootGrid.ActualHeight - 210) },
        PrimaryButtonText = ok,
        CloseButtonText = cancel
    };
    async Task<bool> Confirm(string title, string detail, string ok) => await Dialog(title, Label(detail), ok, "Cancel").ShowAsync() == ContentDialogResult.Primary;
    async Task Tell(string title, string detail) => await Dialog(title, Label(detail)).ShowAsync();
    async Task Menu(string title, string info, params (string title, Func<Task> run)[] commands)
    {
        var panel = Stack(Label(info)); var modal = Dialog(title, panel);
        Func<Task>? next = null;
        foreach (var c in commands)
        {
            var b = new Button { Content = c.title, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => { next = c.run; modal.Hide(); };
            panel.Children.Add(b);
        }
        await modal.ShowAsync();
        if (next != null) await next();
    }
    async Task<string?> Pick(string? ext = null)
    {
        if (ext == null)
        {
            var picker = new FolderPicker(); picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        var file = new FileOpenPicker(); file.FileTypeFilter.Add(ext);
        InitializeWithWindow.Initialize(file, WindowNative.GetWindowHandle(this));
        return (await file.PickSingleFileAsync())?.Path;
    }
    static NumberBox Number(string label, int value, int min, int max) => new() { Header = label, Value = value, Minimum = min, Maximum = max, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
    static ComboBox Choice(string label, string[] choices, string? selected = null)
    {
        var box = new ComboBox { Header = label, ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectedIndex = Math.Max(0, Array.IndexOf(choices, selected));
        return box;
    }
}
