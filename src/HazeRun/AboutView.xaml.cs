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
        BuildDetails.Text = $"Version {version}  ·  Windows {RuntimeInformation.ProcessArchitecture}";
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
        catch (Exception ex)
        {
            await Dialog("Unable to open link", ex.Message).ShowAsync();
            return;
        }
        await Dialog("Unable to open link", uri.AbsoluteUri).ShowAsync();
    }

    private async void Privacy_Click(object sender, RoutedEventArgs e)
    {
        await Dialog("Privacy and security",
            "HazeRun displays app details and the license locally. It does not collect usage data.\n\n" +
            "Opening a link takes you to GitHub, LinkedIn or Microsoft Store. Each service applies its own privacy policy.").ShowAsync();
    }

    private async void Info_Click(object sender, RoutedEventArgs e)
    {
        var guide = Dialog("Guide and license",
            "Use the menu in the upper left to switch between Home, Settings and About. " +
            "Select the information icon beside HazeRun to check your version and architecture.\n\n" +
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
