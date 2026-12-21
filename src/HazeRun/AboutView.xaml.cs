using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.System;

namespace HazeRun;

public sealed partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
        var version = typeof(App).Assembly.GetName().Version?.ToString(3);
        AboutVersionText.Text = $"Version {version}";
        BuildDetails.Text = $"Version {version} · {PackageLabel} · Windows {RuntimeInformation.ProcessArchitecture}";
    }

    internal static string PackageLabel
    {
        get
        {
            try
            {
                var package = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"MSIX {package.Major}.{package.Minor}.{package.Build}.{package.Revision}";
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
                return "Unpackaged";
            }
        }
    }

    private void LayoutChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 600;
        Groups.ColumnSpacing = narrow ? 0 : 36;
        Groups.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(Help, narrow ? 0 : 1);
        Grid.SetRow(Help, narrow ? 1 : 0);
        Help.Margin = new Thickness(0, narrow ? 16 : 0, 0, 0);
        StarLabel.Visibility = e.NewSize.Width < 420 ? Visibility.Collapsed : Visibility.Visible;
    }

    private ContentDialog Dialog(string title, object content) => new()
    {
        XamlRoot = XamlRoot,
        Title = title,
        Content = content,
        CloseButtonText = "Close"
    };

    private async void OpenExternalUrl_Click(object sender, RoutedEventArgs e)
    {
        var uri = new Uri((string)((Button)sender).Tag);
        try
        {
            if (await Launcher.LaunchUriAsync(uri)) return;
        }
        catch (Exception)
        {
            await Dialog("Unable to open link", "Check your default browser and try again.").ShowAsync();
            return;
        }
        await Dialog("Unable to open link", uri.AbsoluteUri).ShowAsync();
    }

    private async void Privacy_Click(object sender, RoutedEventArgs e)
    {
        await Dialog("Privacy and licensing",
            "Your library, machine settings, pairings, pins and recent searches are stored locally in your Windows profile. Protect this folder and your VM disks. Clear recent searches in Settings.\n\n" +
            "Catalogue metadata updates contact only allowlisted official OS publishers over HTTPS. Guest images download directly from official publishers or authorized mirrors and require SHA-256 verification before boot.\n\n" +
            "HazeRun's catalogue is mixed: open-source Linux, BSD, Unix-like and alternative systems are labeled individually, while Windows is proprietary and requires your own licensed media. HazeRun does not redistribute Windows images, bypass activation, or include macOS/iOS.\n\n" +
            "Not yet Microsoft Store certified. Local backups persist until removed and may contain previous searches and pairing data. Diagnostics export is opt-in.").ShowAsync();
    }

    private async void Info_Click(object sender, RoutedEventArgs e)
    {
        var guide = Dialog("Guide and license",
            "Choose your QEMU folder and storage in Settings. Browse Operating Systems, choose a release or ISO, then select Create machine. For a persistent installation, install inside the guest, shut down, eject the ISO in My Machines and start again.\n\n" +
            "Press Ctrl+K to search Home. In Applications, choose Installed and select a target. Pin apps to open them again from Home.\n\n" +
            "To report a problem, choose Report an issue and include your version and steps to reproduce it.\n\n" +
            "HazeRun is licensed under the Apache License, Version 2.0.");
        guide.PrimaryButtonText = "Read license";
        if (await guide.ShowAsync() != ContentDialogResult.Primary) return;

        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
        var license = new TextBlock
        {
            Text = System.IO.File.ReadAllText(path).Trim(),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        await Dialog("Apache License 2.0", new ScrollViewer { Content = license, MaxHeight = 320 }).ShowAsync();
    }
}
