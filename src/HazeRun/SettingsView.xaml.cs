using System.IO;
using HazeRun.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using static HazeRun.LibraryViewModel;

namespace HazeRun;

public sealed partial class SettingsView : UserControl
{
    private static readonly (string Key, string Label)[] Categories =
    [
        ("all", "All"),
        ("appearance", "Appearance"),
        ("setup", "App setup"),
        ("hardware", "Hardware"),
        ("os", "Operating systems"),
        ("connections", "Connections"),
        ("maintenance", "Maintenance")
    ];

    private static readonly (string Label, string Glyph, string Uri)[] WindowsQuickLinks =
    [
        ("Optional features", "\uE90F", "ms-settings:optionalfeatures"),
        ("For developers", "\uE756", "ms-settings:developers"),
        ("Colors & theme", "\uE790", "ms-settings:colors"),
        ("Power & battery", "\uE83E", "ms-settings:powersleep"),
        ("Storage", "\uEDA2", "ms-settings:storagesense"),
        ("Windows Update", "\uE895", "ms-settings:windowsupdate")
    ];

    private MainWindow? _host;
    private string _activeCategory = "all";
    private bool _compact;
    private ComboBox? _backdropBox;
    private ComboBox? _navModeBox;
    private ComboBox? _densityBox;
    private bool _syncing;

    public SettingsView()
    {
        InitializeComponent();
        CancelCurrent.Click += (_, _) => _host?.CancelOperation();
        BuildCategoryBar();
        BuildWindowsQuickLinks();
    }

    internal void Refresh(MainWindow host)
    {
        _host = host;
        BuildAppearanceControls();
        BuildSetupRows();
        BuildHardwareSection();
        BuildOsRows();
        BuildConnectionRows();
        BuildMaintenanceRows();
        SyncAppearanceUi();
        ApplyFilter();
    }

    internal void ApplyDensity(bool compact)
    {
        _compact = compact;
        OuterStack.Spacing = compact ? 16 : 22;
        OuterStack.Padding = compact ? new Thickness(24, 10, 24, 28) : new Thickness(28, 12, 28, 36);
        if (_host != null)
        {
            BuildAppearanceControls();
            BuildSetupRows();
            BuildHardwareSection();
            BuildOsRows();
            BuildConnectionRows();
            BuildMaintenanceRows();
            ApplyFilter();
        }
    }

    internal void ShowStatus(string message, InfoBarSeverity severity)
    {
        StatusBanner.Severity = severity;
        StatusBanner.Message = message;
        StatusBanner.IsOpen = true;
    }

    internal void SetBusy(bool busy) =>
        // Keep download/background operation bars off the Settings page.
        CancelCurrent.Visibility = BusyBar.Visibility = Visibility.Collapsed;

    internal void ResetScroll() => RootScroll.ChangeView(null, 0, null);

    private void BuildCategoryBar()
    {
        CategoryBar.Children.Clear();
        foreach (var (key, label) in Categories)
        {
            var btn = new Button
            {
                Content = label,
                Tag = key,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 5, 14, 5),
                FontSize = 12.5
            };
            btn.Click += (_, _) =>
            {
                _activeCategory = key;
                UpdateCategoryChips();
                ApplyFilter();
            };
            CategoryBar.Children.Add(btn);
        }
        UpdateCategoryChips();
    }

    private void UpdateCategoryChips()
    {
        if (_host == null) return;
        bool dark = _host.IsDarkTheme;
        var accent = (Brush)Application.Current.Resources["LibraryAccent"];
        var accentFg = (Brush)Application.Current.Resources["LibraryAccentForeground"];
        var unselectedBg = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(24, 255, 255, 255) : Windows.UI.Color.FromArgb(14, 0, 0, 0));
        var unselectedFg = MainWindow.Solid(dark ? Colors.White : Windows.UI.Color.FromArgb(225, 0, 0, 0));
        var unselectedBorder = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(28, 0, 0, 0));

        foreach (var btn in CategoryBar.Children.OfType<Button>())
        {
            bool selected = (string)btn.Tag == _activeCategory;
            if (selected)
            {
                btn.Background = accent;
                btn.Foreground = accentFg;
                btn.BorderBrush = accent;
                btn.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                btn.Background = unselectedBg;
                btn.Foreground = unselectedFg;
                btn.BorderBrush = unselectedBorder;
                btn.FontWeight = FontWeights.Normal;
            }
        }
    }

    private void BuildWindowsQuickLinks()
    {
        WindowsLinksGrid.Children.Clear();
        for (int i = 0; i < WindowsQuickLinks.Length; i++)
        {
            var (label, glyph, uri) = WindowsQuickLinks[i];
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(8),
                Content = new Grid
                {
                    ColumnSpacing = 9,
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Auto },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = GridLength.Auto }
                    },
                    Children =
                    {
                        Place(new FontIcon { Glyph = glyph, FontSize = 13, Foreground = (Brush)Application.Current.Resources["LibraryAccent"] }, 0),
                        Place(new TextBlock { Text = label, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }, 1),
                        Place(new FontIcon { Glyph = "\uE8A7", FontSize = 11, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center }, 2)
                    }
                }
            };
            btn.Click += (_, _) => { if (_host != null) _ = _host.OpenWindowsSetting(uri); };
            Grid.SetRow(btn, i / 3);
            Grid.SetColumn(btn, i % 3);
            WindowsLinksGrid.Children.Add(btn);
        }
    }

    private void BuildAppearanceControls()
    {
        if (_host == null) return;
        _syncing = true;
        try
        {
            // Accent swatches
            AccentSwatches.Children.Clear();
            bool dark = _host.IsDarkTheme;
            for (int i = 0; i < MainWindow.AccentPalette.Length; i++)
            {
                int index = i;
                var option = MainWindow.AccentPalette[i];
                var color = _host.ResolveAccentColor(i, dark);
                var btn = new Button
                {
                    Width = 32,
                    Height = 32,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(16),
                    Background = MainWindow.Solid(color),
                    BorderThickness = new Thickness(index == _host.AccentIndex ? 2 : 1),
                    BorderBrush = index == _host.AccentIndex
                        ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                        : (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
                    Foreground = MainWindow.Solid(MainWindow.ContrastForeground(color)),
                    Content = index == _host.AccentIndex ? new FontIcon { Glyph = "\uE73E", FontSize = 13 } : null
                };
                ToolTipService.SetToolTip(btn, option.Name);
                AutomationProperties.SetName(btn, option.Name + (index == _host.AccentIndex ? ", selected" : ""));
                btn.Click += (_, _) =>
                {
                    _host.ApplyAccentIndex(index);
                    SyncAppearanceUi();
                    UpdateCategoryChips();
                    BuildAppearanceControls();
                    ApplyFilter();
                    ((Button)AccentSwatches.Children[index]).Focus(FocusState.Keyboard);
                };
                AccentSwatches.Children.Add(btn);
            }

            // Backdrop, Navigation & Density rows
            AppearanceRows.Children.Clear();

            _backdropBox = CreateCombo(MainWindow.BackdropOptions, _host.BackdropPreference, "Window backdrop");
            _backdropBox.SelectionChanged += (_, _) =>
            {
                if (_syncing || _backdropBox.SelectedItem is not string val) return;
                _host.ApplyBackdrop(val);
            };
            AddSettingRow(AppearanceRows, "\uE7B3", "Window backdrop", "Choose Mica, Mica Alt, Acrylic, or a solid surface.", _backdropBox, "backdrop material mica acrylic solid");

            _navModeBox = CreateCombo(MainWindow.NavModeOptions, _host.NavModePreference, "Navigation menu style");
            _navModeBox.SelectionChanged += (_, _) =>
            {
                if (_syncing || _navModeBox.SelectedItem is not string val) return;
                _host.ApplyNavMode(val);
            };
            AddSettingRow(AppearanceRows, "\uE700", "Navigation menu", "Minimal hamburger button, compact icon rail, or expanded sidebar.", _navModeBox, "sidebar hamburger navigation menu minimal compact expanded");

            _densityBox = CreateCombo(MainWindow.DensityOptions, _host.DensityPreference, "Layout spacing");
            _densityBox.SelectionChanged += (_, _) =>
            {
                if (_syncing || _densityBox.SelectedItem is not string val) return;
                _host.ApplyDensity(val);
            };
            AddSettingRow(AppearanceRows, "\uE8FD", "Layout spacing", "Switch between comfortable breathing room and compact rows.", _densityBox, "density spacing compact comfortable");
        }
        finally
        {
            _syncing = false;
        }
    }

    internal void SyncAppearanceUi()
    {
        if (_host == null) return;
        bool dark = _host.IsDarkTheme;
        var accent = _host.ResolveAccentColor(_host.AccentIndex, dark);
        var accentBrush = (Brush)Application.Current.Resources["LibraryAccent"];

        UpdateThemeCard(ThemeWindowsCard, ThemeWindowsCheck, _host.ThemePreference == "Windows", accentBrush);
        UpdateThemeCard(ThemeLightCard, ThemeLightCheck, _host.ThemePreference == "Light", accentBrush);
        UpdateThemeCard(ThemeDarkCard, ThemeDarkCheck, _host.ThemePreference == "Dark", accentBrush);

        AccentReadoutDot.Fill = MainWindow.Solid(accent);
        AccentReadoutText.Text = $"{MainWindow.AccentPalette[_host.AccentIndex].Name} · {MainWindow.Hex(accent)}";

        UpdateCategoryChips();
        _syncing = true;
        try
        {
            if (_backdropBox != null) _backdropBox.SelectedItem = _host.BackdropPreference;
            if (_navModeBox != null) _navModeBox.SelectedItem = _host.NavModePreference;
            if (_densityBox != null) _densityBox.SelectedItem = _host.DensityPreference;
        }
        finally { _syncing = false; }
    }

    private static void UpdateThemeCard(Button card, FontIcon check, bool selected, Brush accent)
    {
        card.BorderBrush = selected ? accent : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        card.BorderThickness = new Thickness(selected ? 2 : 1);
        check.Foreground = accent;
        check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildSetupRows()
    {
        if (_host == null) return;
        var cfg = _host.CurrentSession.Config;
        var hostInfo = _host.CurrentSession.HostInfo;
        var detectedQemu = cfg.Runtime;
        bool qemuReady = Capabilities.Local("QEMU", hostInfo, false).State == SetupState.Ready;
        bool androidReady = _host.CurrentSession.Android.HasTools;
        bool biosReady = !string.IsNullOrEmpty(hostInfo.Firmware);

        PcSummaryText.Text = $"{hostInfo.Arch}  ·  {hostInfo.Cpu} CPUs  ·  {Size((long)hostInfo.FreeRam << 20)} RAM free  ·  {Size(hostInfo.FreeDisk)} disk free";

        PcStatusChips.Children.Clear();
        PcStatusChips.Children.Add(StatusChip(hostInfo.Whpx ? "WHPX Ready" : "TCG Fallback", hostInfo.Whpx));
        PcStatusChips.Children.Add(StatusChip(qemuReady ? "QEMU files present" : "Check QEMU", qemuReady));
        PcStatusChips.Children.Add(StatusChip(androidReady ? "Android tools present" : "Check Android SDK", androidReady));
        PcStatusChips.Children.Add(StatusChip(biosReady ? "BIOS Ready" : (qemuReady ? "BIOS Missing" : "BIOS Pending"), biosReady));

        SetupRows.Children.Clear();

        AddSettingRow(SetupRows, "\uE7F4", "QEMU runtime",
            qemuReady ? detectedQemu : "Choose a folder containing QEMU, qemu-img and BIOS firmware.",
            PrimaryOrSecondary("Configure", () => _ = _host.ConfigureQemuRuntime()),
            "qemu runtime engine emulator whpx bios install detect");

        AddSettingRow(SetupRows, "\uE211", "Android SDK", cfg.Sdk,
            ActionStack(SubtleButton("Devices", () => _ = _host.ManageAndroidDevices()),
                PrimaryOrSecondary("Choose folder", () => _ = _host.ChooseAndroidSdk())), "sdk emulator android avd");

        var storageActions = ActionStack(
            SubtleButton("Open", () => _ = _host.OpenStorageFolder()),
            PrimaryOrSecondary("Change", () => _ = _host.ChangeStorageFolder()));
        AddSettingRow(SetupRows, "\uE8B7", "Machine & image storage", cfg.Storage, storageActions, "storage disk folder images path");

        AddSettingRow(SetupRows, "\uE945", "Resource limits", $"{cfg.Cap.Ram} MB combined RAM · {cfg.Cap.Cores} processors for QEMU sessions · {cfg.Cap.Disk} GB per new disk.",
            PrimaryOrSecondary("Edit", () => _ = _host.EditResourceLimits()), "resource limits ram cpu memory cores");
    }

    private void BuildOsRows()
    {
        if (_host == null) return;
        OsRows.Children.Clear();

        AddOsRow(OsRows, "Linux", "Linux", "Check QEMU and storage. WSLg is separate.",
            SetupButton("Linux"),
            "linux ubuntu alpine debian fedora wsl wslg iso setup");

        AddOsRow(OsRows, "Windows", "Windows", "Check Hyper-V for Windows 11. Earlier releases use QEMU. Licensed media required.",
            SetupButton("Windows"),
            "windows 11 10 server hyper-v tpm secure boot setup");

        AddOsRow(OsRows, "Android", "Android", "Check the SDK and manage emulator images.",
            SetupButton("Android"),
            "android emulator avd apk sdk setup");

        AddOsRow(OsRows, "Other", "Other systems", "Check QEMU for custom x86 and x64 media.",
            SetupButton("Other systems"),
            "other custom iso x86 x64 bsd solaris haiku dos setup");
    }

    private Button SetupButton(string osGroup)
    {
        var btn = new Button
        {
            Content = "Setup",
            MinWidth = 96,
            CornerRadius = new CornerRadius(8)
        };
        btn.Click += (_, _) => { if (_host != null) _ = _host.StartOsEnvironmentSetup(osGroup); };
        return btn;
    }

    private void BuildConnectionRows()
    {
        if (_host == null) return;
        var detectedVnc = _host.DetectTigerVncExe();
        bool vncReady = !string.IsNullOrEmpty(detectedVnc);
        ConnectionRows.Children.Clear();

        var vncBtn = PrimaryOrSecondary("Configure", () => _ = _host.ConfigureTigerVnc());
        AddSettingRow(ConnectionRows, "\uE8AF", "TigerVNC viewer",
            vncReady ? $"Detected · {detectedVnc}" : "Install TigerVNC in-app or select vncviewer.exe for encrypted SSH display tunnels.",
            vncBtn, "tigervnc vnc viewer ssh remote display install download");

        AddSettingRow(ConnectionRows, "\uE8A7", "Guest helper",
            "Save hazerun.py to a writable folder or copy it to clipboard to run inside your guest machine.",
            PrimaryOrSecondary("Setup", () => _ = _host.SetupGuestHelper()),
            "guest helper hazerun.py python pairing save install copy");
    }

    private void BuildMaintenanceRows()
    {
        if (_host == null) return;
        MaintenanceRows.Children.Clear();

        AddSettingRow(MaintenanceRows, "\uE774", "Operating system catalog",
            $"{_host.CurrentSession.Catalog.Items.Count:N0} entries available offline.",
            ActionStack(
                SubtleButton("Sources", () => _ = _host.ShowCatalogSources()),
                PrimaryOrSecondary("Refresh", () => _ = _host.RefreshCatalogFromSettings())),
            "catalog offline refresh sources metadata");

        AddSettingRow(MaintenanceRows, "\uE9D9", "Diagnostics",
            "Last local error timestamp and type without arguments or credentials.",
            PrimaryOrSecondary("Inspect", () => _ = _host.ShowDiagnostics()),
            "diagnostics error log debug");

        AddSettingRow(MaintenanceRows, "\uE8A5", "Third-party notices",
            "Catalog sources, attribution, and open-source software licenses.",
            PrimaryOrSecondary("Read", () => _ = _host.ShowNotices()),
            "notices license third-party attribution");

        AddSettingRow(MaintenanceRows, "\uE81C", "Recent searches",
            "Saved query history stored locally on this PC.",
            PrimaryOrSecondary("Clear", () => _ = _host.ClearRecentSearches()),
            "recent searches history clear");
    }

    private void AddSettingRow(StackPanel container, string glyph, string title, string detail, FrameworkElement control, string keywords)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 17,
            Foreground = (Brush)Application.Current.Resources["LibraryAccent"],
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AddRowCore(container, icon, title, detail, control, keywords);
    }

    private void AddOsRow(StackPanel container, string? platform, string title, string detail, FrameworkElement control, string keywords)
    {
        FrameworkElement badge;
        if (platform is not (null or "Other"))
        {
            badge = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                Background = MainWindow.Solid(Colors.White),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Child = new Image
                {
                    Source = new SvgImageSource(new Uri($"ms-appx:///Assets/Platforms/{platform}.svg")),
                    Stretch = Stretch.Uniform
                }
            };
        }
        else
        {
            badge = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["LibraryAccentSoft"],
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["LibraryAccentBorder"],
                Child = new TextBlock
                {
                    Text = "OS",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)Application.Current.Resources["LibraryAccent"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }
        AddRowCore(container, badge, title, detail, control, keywords);
    }

    private void AddRowCore(StackPanel container, FrameworkElement leading, string title, string detail, FrameworkElement control, string keywords)
    {
        bool dark = _host?.IsDarkTheme ?? false;
        if (container.Children.Count > 0)
        {
            container.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(16, 0, 16, 0),
                Background = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(28, 255, 255, 255) : Windows.UI.Color.FromArgb(20, 0, 0, 0)),
                Tag = "divider"
            });
        }

        var padV = _compact ? 9 : 13;
        var grid = new Grid
        {
            ColumnSpacing = 14,
            Padding = new Thickness(16, padV, 16, padV),
            Tag = $"{title} {detail} {keywords}".ToLowerInvariant()
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(Place(leading, 0));

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            Foreground = MainWindow.Solid(dark ? Colors.White : Windows.UI.Color.FromArgb(230, 0, 0, 0)),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrWhiteSpace(detail))
        {
            var infoBtn = new Button
            {
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Padding = new Thickness(5),
                CornerRadius = new CornerRadius(12),
                VerticalAlignment = VerticalAlignment.Center,
                Content = new FontIcon
                {
                    Glyph = "\uE946",
                    FontSize = 13,
                    Foreground = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(190, 255, 255, 255) : Windows.UI.Color.FromArgb(150, 0, 0, 0))
                },
                Flyout = new Flyout
                {
                    Content = new TextBlock
                    {
                        Text = detail,
                        MaxWidth = 300,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12.5
                    }
                }
            };
            AutomationProperties.SetName(infoBtn, $"{title} info");
            titleRow.Children.Add(infoBtn);
        }
        grid.Children.Add(Place(titleRow, 1));

        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(Place(control, 2));

        container.Children.Add(grid);
    }

    private void BuildHardwareSection()
    {
        if (_host == null) return;
        bool dark = _host.IsDarkTheme;
        var hw = _host.Session.Hardware;
        HardwareSummaryText.Text = $"{hw.Preset} · {hw.Summary}";
        HardwareSummaryText.Foreground = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(190, 255, 255, 255) : Windows.UI.Color.FromArgb(180, 0, 0, 0));

        var accent = (Brush)Application.Current.Resources["LibraryAccent"];
        var accentFg = (Brush)Application.Current.Resources["LibraryAccentForeground"];
        var unselectedBg = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(24, 255, 255, 255) : Windows.UI.Color.FromArgb(14, 0, 0, 0));
        var unselectedFg = MainWindow.Solid(dark ? Colors.White : Windows.UI.Color.FromArgb(225, 0, 0, 0));
        var unselectedBorder = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(28, 0, 0, 0));

        HardwarePresetBar.Children.Clear();
        foreach (var preset in HardwareProfile.Presets)
        {
            bool selected = string.Equals(hw.Preset, preset, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Content = preset,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 7, 14, 7),
                FontSize = 12.5,
                Background = selected ? accent : unselectedBg,
                Foreground = selected ? accentFg : unselectedFg,
                BorderBrush = selected ? accent : unselectedBorder,
                BorderThickness = new Thickness(1),
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal
            };
            btn.Click += async (_, _) =>
            {
                if (_host == null) return;
                if (preset == "Custom") { await EditCustomHardwareAsync(); return; }
                var next = HardwareProfile.ForPreset(preset, Environment.ProcessorCount, _host.Session.HostInfo.FreeRam);
                _host.Session.SaveHardware(next);
                BuildHardwareSection();
                ShowStatus($"Preset set to {preset}: {next.Summary}. Click \"Apply to VMs\" to update existing VMs.", InfoBarSeverity.Success);
            };
            HardwarePresetBar.Children.Add(btn);
        }

        HardwareRows.Children.Clear();
        AddSettingRow(HardwareRows, "\uE950", "CPU cores", $"Allocated to Android and new QEMU virtual machines ({hw.Cores} of {Environment.ProcessorCount} threads).", new TextBlock { Text = $"{hw.Cores} cores", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = unselectedFg }, "cpu cores processor performance");
        AddSettingRow(HardwareRows, "\uE964", "Memory (RAM)", $"Target RAM per VM while keeping headroom for Windows ({hw.RamMb:N0} MB).", new TextBlock { Text = $"{hw.RamMb:N0} MB", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = unselectedFg }, "ram memory performance");
        AddSettingRow(HardwareRows, "\uE7F8", "Android GPU & resolution", $"Renderer: {hw.AndroidGpu} · Default display: {hw.AndroidWidth}×{hw.AndroidHeight} @ {hw.AndroidDensity} dpi.", new TextBlock { Text = $"{hw.AndroidGpu} · {hw.AndroidWidth}×{hw.AndroidHeight}", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = unselectedFg }, "gpu graphics resolution android");
        AddSettingRow(HardwareRows, "\uEDA2", "Storage & cache", $"Per-VM disk limit: {hw.DiskGb} GB · QEMU disk cache: {hw.DiskCache}.", new TextBlock { Text = $"{hw.DiskGb} GB · {hw.DiskCache}", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = unselectedFg }, "disk storage cache writeback");
    }

    private async void EditCustomHardware_Click(object sender, RoutedEventArgs e) => await EditCustomHardwareAsync();

    private async Task EditCustomHardwareAsync()
    {
        if (_host == null) return;
        var hw = _host.Session.Hardware;
        var maxCpu = Math.Max(1, Environment.ProcessorCount);
        var maxRam = Math.Max(2048, _host.Session.HostInfo.FreeRam - 512);
        var cpu = new NumberBox { Header = $"CPU cores (1–{maxCpu})", Value = Math.Clamp(hw.Cores, 1, maxCpu), Minimum = 1, Maximum = maxCpu, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var ram = new NumberBox { Header = $"Memory MB (1024–{maxRam})", Value = Math.Clamp(hw.RamMb, 1024, maxRam), Minimum = 1024, Maximum = maxRam, SmallChange = 512, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var disk = new NumberBox { Header = "Disk limit GB (16–512)", Value = Math.Clamp(hw.DiskGb, 16, 512), Minimum = 16, Maximum = 512, SmallChange = 16, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var cache = new ComboBox { Header = "QEMU disk cache", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var c in new[] { "writeback", "writethrough", "none" }) cache.Items.Add(c);
        cache.SelectedItem = hw.DiskCache;
        var gpu = new ComboBox { Header = "Android GPU acceleration", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var g in new[] { "auto", "host", "angle_indirect", "swiftshader_indirect" }) gpu.Items.Add(g);
        gpu.SelectedItem = hw.AndroidGpu;
        var res = new ComboBox { Header = "Android default resolution", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var r in Android.Resolutions) res.Items.Add(r.Label);
        var matchIdx = Array.FindIndex(Android.Resolutions, r => r.Width == hw.AndroidWidth && r.Height == hw.AndroidHeight);
        res.SelectedIndex = matchIdx >= 0 ? matchIdx : 1;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Custom hardware profile",
            Content = new StackPanel { Spacing = 10, Children = { cpu, ram, disk, cache, gpu, res } },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var chosenRes = Android.Resolutions[Math.Max(0, res.SelectedIndex)];
        var custom = new HardwareProfile(
            "Custom",
            (int)Math.Clamp(double.IsNaN(cpu.Value) ? hw.Cores : cpu.Value, 1, maxCpu),
            (int)Math.Clamp(double.IsNaN(ram.Value) ? hw.RamMb : ram.Value, 1024, maxRam),
            (int)Math.Clamp(double.IsNaN(disk.Value) ? hw.DiskGb : disk.Value, 16, 512),
            (string?)cache.SelectedItem ?? "writeback",
            (string?)gpu.SelectedItem ?? "auto",
            chosenRes.Width, chosenRes.Height, chosenRes.Density);
        _host.Session.SaveHardware(custom);
        BuildHardwareSection();
        ShowStatus($"Saved Custom profile: {custom.Summary}. Click \"Apply to VMs\" to update existing VMs.", InfoBarSeverity.Success);
    }

    private void ApplyHardwareVms_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        var hw = _host.Session.Hardware;
        int updated = 0;
        foreach (var id in _host.Session.Db.Ids("avd"))
        {
            try { Android.ApplyHardware(id, hw); updated++; } catch { }
        }
        foreach (var m in _host.Session.Machines.List().Where(x => !x.Active))
        {
            try
            {
                _host.Session.Machines.Change(m.Id, new(Math.Min(hw.RamMb, Math.Max(256, _host.Session.HostInfo.FreeRam - 768)), Math.Min(hw.Cores, Environment.ProcessorCount), m.Resources.Disk), false, m.Tcg);
                updated++;
            }
            catch { }
        }
        ShowStatus(updated > 0
            ? $"Applied {hw.Preset} profile to {updated} installed VM(s). Restart any running VM to take effect."
            : $"Saved {hw.Preset} profile for future VMs.", InfoBarSeverity.Success);
    }

    private void ApplyFilter()
    {
        var query = FilterBox.Text?.Trim().ToLowerInvariant() ?? string.Empty;
        var sections = new (StackPanel Section, StackPanel[] RowContainers)[]
        {
            (AppearanceSection, [AppearanceRows]),
            (SetupSection, [SetupRows]),
            (HardwareSection, [HardwareRows]),
            (OsSection, [OsRows]),
            (ConnectionsSection, [ConnectionRows]),
            (MaintenanceSection, [MaintenanceRows])
        };

        int visibleSections = 0;
        foreach (var (section, rowContainers) in sections)
        {
            string tag = (string)section.Tag;
            bool categoryMatch = _activeCategory == "all" || _activeCategory == tag;

            if (!categoryMatch)
            {
                section.Visibility = Visibility.Collapsed;
                continue;
            }

            if (string.IsNullOrEmpty(query))
            {
                section.Visibility = Visibility.Visible;
                foreach (var rc in rowContainers)
                    foreach (var child in rc.Children)
                        child.Visibility = Visibility.Visible;
                visibleSections++;
                continue;
            }

            bool sectionMatches = tag.Contains(query) ||
                (tag == "appearance" && "theme accent color light dark windows backdrop mica acrylic".Contains(query)) ||
                (tag == "hardware" && "performance preset cpu ram memory gpu cache eco maximum recommended lower custom resolution speed lag".Contains(query));

            int matchingRows = 0;
            foreach (var rc in rowContainers)
            {
                bool prevVisibleRow = false;
                for (int i = 0; i < rc.Children.Count; i++)
                {
                    if (rc.Children[i] is Border { Tag: "divider" } divider)
                    {
                        divider.Visibility = Visibility.Collapsed;
                        continue;
                    }
                    if (rc.Children[i] is Grid row && row.Tag is string searchable)
                    {
                        bool show = sectionMatches || searchable.Contains(query);
                        row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                        if (show)
                        {
                            if (prevVisibleRow && i > 0 && rc.Children[i - 1] is Border { Tag: "divider" } prevDiv)
                                prevDiv.Visibility = Visibility.Visible;
                            prevVisibleRow = true;
                            matchingRows++;
                        }
                    }
                }
            }

            bool showSection = sectionMatches || matchingRows > 0;
            section.Visibility = showSection ? Visibility.Visible : Visibility.Collapsed;
            if (showSection) visibleSections++;
        }

        NoMatchesCard.Visibility = visibleSections == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border StatusChip(string text, bool ok)
    {
        bool dark = _host?.IsDarkTheme ?? false;
        var dotColor = MainWindow.Solid(ok
            ? Windows.UI.Color.FromArgb(255, 34, 197, 94)
            : Windows.UI.Color.FromArgb(255, 245, 158, 11));
        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            Background = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(28, 255, 255, 255) : Windows.UI.Color.FromArgb(14, 0, 0, 0)),
            BorderBrush = MainWindow.Solid(dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(24, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = dotColor, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock
                    {
                        Text = text,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = MainWindow.Solid(dark ? Colors.White : Windows.UI.Color.FromArgb(225, 0, 0, 0)),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
    }

    private static ComboBox CreateCombo(string[] items, string selected, string name)
    {
        var box = new ComboBox { ItemsSource = items, MinWidth = 148, SelectedItem = selected };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static StackPanel ActionStack(params UIElement[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons) panel.Children.Add(b);
        return panel;
    }

    private static Button PrimaryOrSecondary(string label, Action onClick)
    {
        var btn = new Button { Content = label, MinWidth = 96, CornerRadius = new CornerRadius(6) };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button SubtleButton(string label, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(6)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static T Place<T>(T element, int column) where T : FrameworkElement
    {
        Grid.SetColumn(element, column);
        return element;
    }

    private void FilterBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

    private void ThemeCard_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null || sender is not Button { Tag: string theme } button) return;
        _host.ApplyTheme(theme);
        SyncAppearanceUi();
        BuildAppearanceControls();
        BuildSetupRows();
        BuildHardwareSection();
        BuildOsRows();
        BuildConnectionRows();
        BuildMaintenanceRows();
        ApplyFilter();
        button.Focus(FocusState.Keyboard);
    }

    private void ResetAppearance_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        _host.ResetAppearance();
        BuildAppearanceControls();
        ApplyFilter();
        ShowStatus("Appearance reset to defaults.", InfoBarSeverity.Informational);
    }

    private void PcCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_host != null) _ = _host.RunSettingsAction(_host.ShowPcCheckDialog);
    }

    private void CompleteSetup_Click(object sender, RoutedEventArgs e)
    {
        if (_host != null) _ = _host.CompleteOneClickSetup();
    }

    private void CreateMachine_Click(object sender, RoutedEventArgs e)
    {
        if (_host != null) _ = _host.BrowseOsFamily("");
    }
}
