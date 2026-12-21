using HazeRun.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System.IO;
using System.Text.RegularExpressions;

namespace HazeRun;

public sealed partial class MainWindow
{
    async Task InstallWindowsHome(Release release)
    {
        var eleven = release.Id == "windows-11-home";
        var host = S.HostInfo;
        if (host.Arch != "X64") throw new IOException("Windows Home requires an x64 host.");
        if (eleven) await new HyperMachine(Guid.NewGuid().ToString("N"), release.Name, S.Config.Storage).Run("Check", Token);
        else if (host.Runtime == "" || host.Firmware == "")
        {
            await EnsureQemuReady();
            host = S.HostInfo;
            if (host.Runtime == "" || host.Firmware == "") return;
        }

        var spec = new Limits(4096, 2, 64);
        host.Check(spec, S.Machines.List().Where(m => m.Active).Select(m => m.Resources), S.Config.Cap, true);
        Directory.CreateDirectory(S.Downloads);
        var path = Tools.Child(S.Downloads, release.Id + "-" + Guid.NewGuid().ToString("N") + ".iso");
        Capacity.Check(S.Config.Storage, 64L << 30, path, 9L << 30);
        var view = new WebView2 { Height = Math.Clamp(RootGrid.ActualHeight - 310, 180, 500) };
        var status = Label("Choose the multi-edition ISO, language and 64-bit download below. HazeRun will open Windows Setup automatically. Select Home and use your Windows licence.");
        var dialog = Dialog(release.Name, Stack(status, view), cancel: "Cancel");
        CoreWebView2DownloadOperation? download = null;
        bool complete = false;
        string? failure = null;
        var showing = dialog.ShowAsync();
        try
        {
            await view.EnsureCoreWebView2Async();
            var core = view.CoreWebView2;
            // Microsoft serves the Windows 10 ISO selector to non-MCT clients.
            if (!eleven) core.Settings.UserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.NewWindowRequested += (_, e) => { e.Handled = true; if (MicrosoftUrl(e.Uri)) core.Navigate(e.Uri); };
            core.NavigationStarting += (_, e) => e.Cancel = !MicrosoftUrl(e.Uri);
            core.DownloadStarting += (_, e) =>
            {
                var op = e.DownloadOperation;
                e.Handled = true;
                if (download != null || !MicrosoftUrl(op.Uri) ||
                    !Regex.IsMatch(new Uri(op.Uri).AbsolutePath, eleven ? @"/Win11[^/]*x64[^/]*\.iso$" : @"/Win10[^/]*x64[^/]*\.iso$", RegexOptions.IgnoreCase))
                {
                    e.Cancel = true;
                    status.Text = "Select the Microsoft x64 ISO for " + release.Name + ".";
                    return;
                }
                download = op;
                e.ResultFilePath = path;
                status.Text = "Downloading " + release.Name + "…";
                op.BytesReceivedChanged += (_, _) => status.Text = $"Downloading {release.Name} · {op.BytesReceived / 1048576:N0} MB";
                op.StateChanged += (_, _) =>
                {
                    if (op.State == CoreWebView2DownloadState.InProgress) return;
                    complete = op.State == CoreWebView2DownloadState.Completed;
                    if (!complete) failure = "Microsoft download interrupted · " + op.InterruptReason;
                    dialog.Hide();
                };
            };
            core.Navigate("https://www.microsoft.com/en-us/software-download/windows" + (eleven ? "11" : "10ISO"));
            using var cancel = Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
            await showing;
        }
        finally
        {
            if (download?.State == CoreWebView2DownloadState.InProgress) download.Cancel();
            dialog.Hide();
            view.Close();
        }
        Token.ThrowIfCancellationRequested();
        if (failure != null) throw new IOException(failure);
        if (!complete) return;
        Machines.ValidateIso(path);
        if (eleven) await S.Windows11(release.Name, path, spec, Token);
        else
        {
            var machine = await S.Machines.Create(release.Name, path, spec, false, true, !host.Whpx, Token, "Windows");
            Go(MachinesItem);
            await S.Machines.Start(machine.Id, Token);
        }
        Go(MachinesItem);
        Notice.Text = "Select Home in Windows Setup. After setup, use Play to start Windows.";
    }

    static bool MicrosoftUrl(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo == "" && (uri.Host == "microsoft.com" || uri.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase));
}
