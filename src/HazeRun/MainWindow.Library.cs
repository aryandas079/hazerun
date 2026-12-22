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
    readonly System.Collections.ObjectModel.ObservableCollection<LibraryRow> displayed = [];
    Func<Task>? main;
    bool navigating, closing;
    string? machineState;
    static string Fingerprint(IEnumerable<Machine> machines) => string.Join("|", machines.Select(m => $"{m.Id}:{m.Pid}:{m.State}:{m.Error}"));
    static Visibility Vis(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
    static Task Now(Action act) { act(); return Task.CompletedTask; }

    string FamilyFor(NavigationViewItem item) =>
        item == WindowsItem ? "Windows" :
        item == LinuxItem ? "Linux" :
        item == AndroidItem ? "Android" :
        item == BsdItem ? "BSD & Unix" : "";

    NavigationViewItem ItemForFamily(string family) => family switch
    {
        "Windows" => WindowsItem,
        "Linux" => LinuxItem,
        "Android" => AndroidItem,
        "BSD & Unix" => BsdItem,
        _ => LinuxItem
    };

    bool IsCatalogPage(NavigationViewItem item) =>
        item == WindowsItem || item == LinuxItem || item == AndroidItem || item == BsdItem;

    void InitializeLibrary(Session session, string? pin)
    {
        vm = new(session);
        InitializeAppearance();
        Go(HomeItem, push: false);
        Primary.Click += (_, _) => Run(main);
        Cancel.Click += (_, _) =>
        {
            installQueue.Clear();
            operation?.Cancel();
            if (page == DownloadsItem || IsCatalogPage(page)) Draw();
        };
        Back.Click += (_, _) => Previous();
        Results.ItemClick += (_, e) => ActivateRow((LibraryRow)e.ClickedItem, false);
        NavView.ItemInvoked += (_, e) =>
        {
            if (e.InvokedItemContainer is NavigationViewItem target)
                Go(target, family: FamilyFor(target));
        };
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(175) };
        debounce.Tick += (_, _) => { debounce.Stop(); if (!closing) Draw(); };
        Search.TextChanged += (_, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput || navigating) return;
            vm.Query = Search.Text;
            debounce.Stop(); debounce.Start();
        };
        Search.QuerySubmitted += (_, e) =>
        {
            debounce.Stop();
            vm.Query = e.QueryText; vm.Remember();
            Draw();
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
            catch (IOException e) { Notice.Text = Diagnostics.Message(e); }
        };
        // Automatic background catalogue refresh every 24 hours.
        var catalogTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(24) };
        catalogTimer.Tick += (_, _) => _ = RefreshCatalogSilently();
        Closed += (_, _) => { closing = true; debounce.Stop(); refresh.Stop(); catalogTimer.Stop(); operation?.Cancel(); if (operation == null) S.Db.Dispose(); };
        RootGrid.Loaded += (_, _) => Run(async () =>
        {
            await Task.Run(S.Machines.Recover);
            refresh.Start();
            var androidRecovery = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            androidRecovery.Tick += (_, _) => CheckPendingAndroid();
            Closed += (_, _) => androidRecovery.Stop();
            androidRecovery.Start();
            try { await Task.Run(S.Load); }
            catch (Exception ex)
            {
                Diagnostics.Record(S.Db.Root, ex);
                Notice.Text = "Catalogue unavailable. Use Install Custom OS or refresh in Settings.";
            }
            var notices = new List<string>();
            if (S.Catalog.Errors.Count != 0) notices.Add(S.Catalog.Errors[0]);
            if (S.Db.HasInvalidRows) notices.Add("Some library records could not be read. Originals retained. Check backups before editing.");
            if (notices.Count != 0) Notice.Text = string.Join(" · ", notices);
            Draw();
            // Non-blocking startup refresh against allowlisted official publishers.
            catalogTimer.Start();
            _ = RefreshCatalogSilently();
            if (pin == null) DispatcherQueue.TryEnqueue(CheckPendingAndroid);
            if (pin != null)
            {
                var entry = S.ResolvePin(pin);
                if (await Confirm("Open with HazeRun", entry.Name + " on " + vm.Target(entry), "Open"))
                {
                    try { await vm.Open(entry, Token); }
                    catch (IOException) { Notice.Text = "Restore this virtual machine and retry."; }
                }
            }
        });
    }

    async Task RefreshCatalogSilently()
    {
        if (closing || S.Catalog.Items.Count == 0) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await Task.Run(() => S.Catalog.Refresh(S.Cache, cts.Token), cts.Token);
            if (!closing && operation == null) DispatcherQueue.TryEnqueue(Draw);
        }
        catch { /* Keep last verified catalogue silently when offline. */ }
    }

    async void Run(Func<Task>? action, bool showBusy = true) => await Execute(action, showBusy: showBusy);
    internal void CancelOperation() => operation?.Cancel();
    async Task Execute(Func<Task>? action, bool settings = false, bool showBusy = true)
    {
        if (action == null || closing) return;
        if (operation != null)
        {
            Notice.Text = "An operation is in progress. Wait or cancel it before trying again.";
            if (page == SettingsItem) SettingsPageView.ShowStatus(Notice.Text, InfoBarSeverity.Warning);
            return;
        }
        SettingsPageView.SetBusy(true);
        operation = new();
        Notice.Text = "";
        Progress.IsIndeterminate = true;
        var current = operation;
        async Task ShowBusy()
        {
            await Task.Delay(300);
            if (showBusy && operation == current) Progress.Visibility = Cancel.Visibility = Visibility.Visible;
        }
        _ = ShowBusy();
        try { await action(); }
        catch (OperationCanceledException) { Notice.Text = "Operation interrupted. Check the target or resume in Download Manager."; }
        catch (Exception ex)
        {
            Notice.Text = Diagnostics.Message(ex);
            ToolTipService.SetToolTip(Notice, Notice.Text);
            Diagnostics.Record(S.Db.Root, ex);
        }
        finally
        {
            SettingsPageView.SetBusy(false);
            if (page == SettingsItem && Notice.Text != "") SettingsPageView.ShowStatus(Notice.Text, InfoBarSeverity.Warning);
            operation.Dispose(); operation = null;
            if (settings && !closing && page == SettingsItem) SettingsPageView.Refresh(this);
            if (closing) S.Db.Dispose();
            Progress.Visibility = Cancel.Visibility = Visibility.Collapsed;
            Cancel.Content = "Cancel";
            if (!closing && page == DownloadsItem) Draw();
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
        NavView.IsPaneOpen = NavModePreference == "Expanded";
        vm.Query = Search.Text = query;
        vm.Family = string.IsNullOrEmpty(family) ? FamilyFor(target) : family;
        navigating = false;
        if (operation == null) Notice.Text = "";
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
    void Row(string icon, string title, string detail, string action, Func<Task> cmd, string? platform = null, Func<Task>? play = null) => rows.Add(new(icon, title, detail, action, cmd, platform) { Play = play });

    void Draw()
    {
        Workspace.Visibility = Vis(page != AboutItem && page != SettingsItem);
        SettingsPageView.Visibility = Vis(page == SettingsItem);
        AboutPage.Visibility = Vis(page == AboutItem);
        if (page == AboutItem) return;
        if (page == SettingsItem) { SettingsPage(); return; }
        Back.Visibility = Vis(history.Count > 0);
        Search.Visibility = Vis(page == HomeItem || page == MachinesItem || IsCatalogPage(page));
        Search.PlaceholderText = page == HomeItem
            ? "Search operating systems and virtual machines   (Ctrl+K)"
            : "Search by name, version, architecture or licence";
        Heading.Text = page.Content.ToString();
        Primary.Visibility = Visibility.Collapsed;
        Actions.Children.Clear(); rows.Clear(); Section.Text = "";

        if (page == HomeItem || page == MachinesItem)
        {
            CTA("Install Custom OS", InstallCustomOs);
            if (page == HomeItem)
            {
                ActionButton("Linux", () => Now(() => Go(LinuxItem)));
                ActionButton("Windows", () => Now(() => Go(WindowsItem)));
                ActionButton("Android", () => Now(() => Go(AndroidItem)));
                ActionButton("Refresh Catalogue", async () =>
                {
                    Notice.Text = "Refreshing allowlisted OS catalogue…";
                    await Task.Run(() => S.Catalog.Refresh(S.Cache, Token));
                    Notice.Text = S.Catalog.Errors.Count == 0
                        ? $"Catalogue updated ({S.Catalog.Items.Count} entries)."
                        : $"Updated with notes: {S.Catalog.Errors.Count} feed(s) kept last-known-good.";
                    Draw();
                });
            }
            else
            {
                ActionButton("Refresh", () => Now(Draw));
                foreach (var saved in S.Db.All<Machine>("detached"))
                    Row("\uE8B7", saved.Name, saved.Folder, "Reattach", async () =>
                    {
                        if (await Confirm("Reattach this disk?", saved.Disk, "Reattach"))
                        { await S.Machines.Attach(saved.Id, Token); Draw(); }
                    });
                foreach (var pending in S.Db.All<Machine>("creating"))
                    Row("\uE7BA", pending.Name, "Incomplete creation · " + pending.Folder, "Review",
                        async () =>
                        {
                            if (await Confirm("Check interrupted disk?", pending.Folder + "\nInspect the standalone disk offline. A passing check makes it available for reattachment.", "Check"))
                            {
                                await S.Machines.RecoverCreation(pending.Id, Token);
                                Draw();
                            }
                        });
            }
            var machines = S.Machines.List();
            machineState = Fingerprint(machines);
            Section.Text = machines.Any(x => x.Active) ? $"{machines.Count(x => x.Active)} active VM sessions" : "Press Play to start a machine. Select its name for management options.";
            foreach (var m in machines.Where(m => vm.Matches(m.Name)).OrderByDescending(m => m.Active))
                Row("\uE7F4", m.Name, $"{m.State} · {m.Resources.Ram} MB · {m.Resources.Cores} CPUs · {(m.Tcg ? "TCG" : "WHPX")}  {m.Error}",
                    m.Active ? "Manage" : "Play", () => MachineActions(m), play: m.Active ? null : async () =>
                    {
                        try { await S.Machines.Start(m.Id, Token); }
                        finally { Draw(); }
                    });
            foreach (var h in S.Db.All<HyperMachine>("hyper").Where(h => vm.Matches(h.Name)))
                Row("\uE7F4", h.Name, "Windows 11 · Hyper-V · " + h.Status, "Play", () => HyperActions(h), play: async () =>
                {
                    var state = (await h.Run("Status", Token)).Trim();
                    if (state is "Off" or "Saved") await h.Run("Start", Token);
                    else if (state == "Paused") await h.Run("Resume", Token);
                    else if (state != "Running") { await HyperActions(h); return; }
                    h.Display();
                });
            foreach (var id in S.Db.Ids("avd"))
            {
                var title = S.Db.Get<string>("avd-name", id) ?? id;
                if (vm.Matches(title)) Row("\uE8EA", title, "Android Emulator · " + id, "Play", async () =>
                {
                    await Menu(title, "Android Emulator · " + id,
                        ("Launch", async () => { await S.Android.Ready(id, Token); }),
                        ("Display resolution", async () =>
                        {
                            var presets = Android.Resolutions;
                            var picker = Choice("Screen resolution", presets.Select(p => p.Label).ToArray(), presets[1].Label);
                            if (await Dialog($"Display resolution · {title}", Stack(Label("Changes take effect on the next launch (close the emulator first if running)."), picker), "Apply").ShowAsync() != ContentDialogResult.Primary) return;
                            var chosen = presets[Math.Max(0, picker.SelectedIndex)];
                            Android.SetResolution(id, chosen.Width, chosen.Height, chosen.Density);
                            Notice.Text = $"{title} resolution set to {chosen.Label}. Restart the emulator to apply.";
                        }),
                        ("Install APK", async () => { if (await Pick(".apk") is { } path) await Install(await S.Android.Inspect(path, id, Token)); }),
                        ("Uninstall OS", async () =>
                        {
                            if (!await Confirm($"Uninstall {title}?", $"Permanently delete {title}, its emulator data ({id}), and its downloaded system image (if unused by other devices)?", "Uninstall")) return;
                            await S.Android.Uninstall(id, true, Token);
                            S.Db.Transaction(() =>
                            {
                                foreach (var pin in S.Db.All<AppEntry>("pin").Where(a => a.Target == id || a.Target == "AVD:" + id))
                                    S.Db.Remove("pin", Session.PinId(pin));
                                S.Db.Remove("avd", id);
                                S.Db.Remove("avd-name", id);
                            });
                            Draw();
                        }));
                }, play: async () => { await S.Android.Ready(id, Token); });
            }
            if (page == HomeItem)
            {
                foreach (var pin in S.Db.All<AppEntry>("pin").Where(a => a.IsVirtualApp && vm.Matches(a.Name)))
                    Row("\uE718", pin.Name, "Pinned · " + vm.Target(pin), "Open", () => Now(() => Run(() => vm.Open(pin, Token))));
                if (vm.Query != "")
                {
                    foreach (var r in vm.Releases) ReleaseRow(r);
                }
                else if (rows.Count == 0)
                {
                    Section.Text = "Select an operating system to download and install, or click Install Custom OS to bring your own image.";
                    foreach (var r in S.Catalog.Items.Where(x => x.IsOneClick).Take(6)) ReleaseRow(r);
                    foreach (var w in S.Catalog.Items.Where(x => x.Family == "Windows")) ReleaseRow(w);
                    foreach (var a in S.Catalog.Items.Where(x => x.Id == "aosp-emulator-images")) ReleaseRow(a);
                }
            }
            if (rows.Count == 0 && page == MachinesItem)
                Section.Text = "No virtual machines yet. Choose an OS tab or click Install Custom OS.";
        }
        else if (IsCatalogPage(page))
        {
            CTA("Install Custom OS", InstallCustomOs);
            ActionButton("Filters", ShowCatalogFilters);
            ActionButton("Refresh Catalogue", async () =>
            {
                Notice.Text = "Refreshing allowlisted OS catalogue…";
                await Task.Run(() => S.Catalog.Refresh(S.Cache, Token));
                Notice.Text = S.Catalog.Errors.Count == 0
                    ? $"Catalogue updated ({S.Catalog.Items.Count} entries)."
                    : $"Updated with notes: {S.Catalog.Errors.Count} feed(s) kept last-known-good.";
                Draw();
            });
            if (page == AndroidItem) ActionButton("Android devices", AndroidDevices);
            foreach (var r in vm.Releases) ReleaseRow(r);
            const string empty = "No matching downloads. Check your search or change Filters to include projects without an image.";
            if (rows.Count == 0) Notice.Text = empty;
            else if (Notice.Text == empty) Notice.Text = "";
            var oneClickCount = vm.Releases.Count(r => Capabilities.Resolve(r).Action == "Download & Install");
            Section.Text = $"{vm.Family} · {rows.Count} allowlisted entries · {oneClickCount} available for Download & Install. " +
                (vm.Family == "Windows" ? "Microsoft downloads require a Windows licence. Select Home in Setup." :
                 vm.Family == "Android" ? "SDK images run in the Android Emulator." :
                 page == BsdItem ? "Includes BSD, Unix and alternative systems. Choose Alternative in Filters to narrow the list." :
                 "Official images download directly from publisher mirrors with checksum verification.");
        }
        else if (page == DownloadsItem) Downloads();

        var hasInfo = !string.IsNullOrWhiteSpace(Section.Text);
        SectionInfoText.Text = Section.Text;
        SectionInfo.Visibility = Vis(hasInfo);
        Section.Visibility = Visibility.Collapsed;

        if (Results.ItemsSource == null) Results.ItemsSource = displayed;
        int common = Math.Min(rows.Count, displayed.Count);
        for (int i = 0; i < common; i++)
        {
            var a = displayed[i]; var b = rows[i];
            if ((a.Icon, a.Title, a.Detail, a.Action, a.Platform) != (b.Icon, b.Title, b.Detail, b.Action, b.Platform))
                displayed[i] = b;
            else { a.Command = b.Invoke; a.Play = b.Play; a.Install = b.Install; a.Immediate = b.Immediate; }
        }
        while (displayed.Count > rows.Count) displayed.RemoveAt(displayed.Count - 1);
        for (int i = common; i < rows.Count; i++) displayed.Add(rows[i]);
    }

    async Task ShowCatalogFilters()
    {
        var arch = Choice("Architecture", ["All", "x86_64", "amd64", "arm64", "x86"], vm.ArchFilter);
        var role = Choice("Role / Subfamily", ["All", "Desktop", "Server", "Lightweight", "AOSP", "Open-Source Android", "Open-Source Mobile", "BSD / Unix-like", "Alternative"], vm.RoleFilter);
        var channel = Choice("Release channel", ["All", "Stable", "Experimental", "Legacy"], vm.ChannelFilter);
        var lite = new CheckBox { Content = "Lightweight systems only", IsChecked = vm.LightweightOnly };
        var oss = new CheckBox { Content = "Open-source licence only", IsChecked = vm.OpenSourceOnly };
        var oneClick = new CheckBox { Content = "Show only available downloads", IsChecked = vm.OneClickOnly };
        var dialog = Dialog("Filter catalogue", Stack(arch, role, channel, lite, oss, oneClick), "Apply", "Cancel");
        dialog.SecondaryButtonText = "Reset";
        var res = await dialog.ShowAsync();
        if (res == ContentDialogResult.Secondary)
        {
            vm.ArchFilter = "All"; vm.RoleFilter = "All"; vm.ChannelFilter = "All";
            vm.LightweightOnly = vm.OpenSourceOnly = false;
            vm.OneClickOnly = true;
            Draw();
            return;
        }
        if (res == ContentDialogResult.Primary)
        {
            vm.ArchFilter = (string)arch.SelectedItem;
            vm.RoleFilter = (string)role.SelectedItem;
            vm.ChannelFilter = (string)channel.SelectedItem;
            vm.LightweightOnly = lite.IsChecked == true;
            vm.OpenSourceOnly = oss.IsChecked == true;
            vm.OneClickOnly = oneClick.IsChecked == true;
            Draw();
        }
    }

    void RowAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LibraryRow row }) ActivateRow(row, true);
    }

    void RowMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LibraryRow row }) ActivateRow(row, false);
    }

    readonly Queue<Release> installQueue = new();
    Release? installing;

    void ReleaseRow(Release r)
    {
        var action = Capabilities.Resolve(r).Action;
        bool available = action == "Download & Install";
        if (installing?.Id == r.Id) action = "In progress";
        else if (installQueue.Any(q => q.Id == r.Id)) action = "Queued";
        Row("", r.Name, Summary(r), action, () => Create(r), ResolveLogo(r));
        if (available) rows[^1].Install = r;
    }

    void ActivateRow(LibraryRow row, bool button)
    {
        if (row.Immediate != null) { row.Immediate(); return; }
        if (row.Install is not { } release) { Run(button ? row.Play ?? row.Command : row.Command, showBusy: false); return; }
        if (installing != null)
        {
            if (installing.Id != release.Id && !installQueue.Any(q => q.Id == release.Id))
                installQueue.Enqueue(release);
            Notice.Text = $"{installing.Name} is in progress. {installQueue.Count} queued. See Download Manager.";
            Draw();
            return;
        }
        Run(async () =>
        {
            try
            {
                var next = release;
                do
                {
                    installing = next;
                    Notice.Text = $"Preparing {next.Name}…";
                    Progress.IsIndeterminate = true;
                    Cancel.Content = "Cancel";
                    Draw();
                    try { await Create(next); }
                    catch (Exception ex) when (!Token.IsCancellationRequested && installQueue.Count > 0 && !closing)
                    {
                        Diagnostics.Record(S.Db.Root, ex);
                        await Tell(next.Name + " installation stopped", Diagnostics.Message(ex));
                    }
                    Token.ThrowIfCancellationRequested();
                } while (installQueue.TryDequeue(out next));
            }
            finally
            {
                installing = null;
                installQueue.Clear();
                if (!closing) Draw();
            }
        });
    }

    static string? ResolveLogo(Release r)
    {
        var n = r.Name.ToLowerInvariant();
        if (n.Contains("windows 11")) return "win11";
        if (n.Contains("windows 10")) return "win10";
        if (n.Contains("windows server")) return "winserver";
        if (n.Contains("windows 8")) return "win8";
        if (n.Contains("windows")) return "Windows";
        if (n.Contains("kubuntu")) return "kubuntu";
        if (n.Contains("lubuntu")) return "lubuntu";
        if (n.Contains("xubuntu")) return "xubuntu";
        if (n.Contains("ubuntu mate")) return "ubuntumate";
        if (n.Contains("ubuntu budgie")) return "ubuntubudgie";
        if (n.Contains("ubuntu studio")) return "ubuntustudio";
        if (n.Contains("ubuntu")) return "ubuntu";
        if (n.Contains("debian")) return "debian";
        if (n.Contains("linux mint") || n.Contains("lmde")) return "mint";
        if (n.Contains("fedora")) return "fedora";
        if (n.Contains("arch linux") || n.Contains("archbang")) return "arch";
        if (n.Contains("alpine")) return "alpine";
        if (n.Contains("rocky")) return "rocky";
        if (n.Contains("alma")) return "alma";
        if (n.Contains("centos")) return "centos";
        if (n.Contains("opensuse")) return "opensuse";
        if (n.Contains("kali")) return "kali";
        if (n.Contains("parrot")) return "parrot";
        if (n.Contains("gentoo")) return "gentoo";
        if (n.Contains("nixos")) return "nixos";
        if (n.Contains("void")) return "voidlinux";
        if (n.Contains("slackware")) return "slackware";
        if (n.Contains("mx linux")) return "mxlinux";
        if (n.Contains("endeavour")) return "endeavouros";
        if (n.Contains("manjaro")) return "manjaro";
        if (n.Contains("solus")) return "solus";
        if (n.Contains("mageia")) return "mageia";
        if (n.Contains("trisquel")) return "trisquel";
        if (n.Contains("guix")) return "guix";
        if (n.Contains("zorin")) return "zorin";
        if (n.Contains("pop!_os")) return "popos";
        if (n.Contains("elementary")) return "elementary";
        if (n.Contains("pureos")) return "pureos";
        if (n.Contains("deepin")) return "deepin";
        if (n.Contains("freebsd") || n.Contains("ghostbsd")) return "freebsd";
        if (n.Contains("openbsd")) return "openbsd";
        if (n.Contains("netbsd")) return "netbsd";
        if (n.Contains("dragonfly")) return "dragonfly";
        if (n.Contains("haiku")) return "haiku";
        if (n.Contains("freedos")) return "freedos";
        if (r.Family == "Android") return "Android";
        if (r.Family == "Linux") return "Linux";
        return "Other";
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
    async Task<string?> PickAny(params string[] extensions)
    {
        var file = new FileOpenPicker();
        foreach (var ext in extensions) file.FileTypeFilter.Add(ext);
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
