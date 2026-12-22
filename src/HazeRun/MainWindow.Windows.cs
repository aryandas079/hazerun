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
        bool useHyperV = false;
        if (eleven)
        {
            try
            {
                await new HyperMachine(Guid.NewGuid().ToString("N"), release.Name, S.Config.Storage).Run("Check", Token);
                useHyperV = true;
            }
            catch
            {
                useHyperV = false;
            }
        }
        if (!useHyperV && (host.Runtime == "" || host.Firmware == ""))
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
        var view = new WebView2 { Height = 1, Opacity = 0 };
        var bar = new ProgressBar { IsIndeterminate = true, Margin = new Microsoft.UI.Xaml.Thickness(0, 4, 0, 2) };
        var status = Label($"Preparing official {release.Name} ISO from Microsoft…");
        var meta = new TextBlock
        {
            Text = $"Saving to {Path.GetFileName(Path.GetDirectoryName(path))}\\{Path.GetFileName(path)}",
            FontSize = 12,
            Opacity = 0.65,
            TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis
        };
        var dialog = Dialog(release.Name, Stack(status, bar, meta, view), cancel: "Cancel");
        dialog.PrimaryButtonText = "Hide";
        dialog.DefaultButton = ContentDialogButton.Primary;
        CoreWebView2DownloadOperation? download = null;
        var sw = new System.Diagnostics.Stopwatch();
        bool complete = false;
        bool hidden = false;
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
            core.NavigationCompleted += async (_, e) =>
            {
                if (!e.IsSuccess || download != null) return;
                // Automatically select multi-edition ISO, English International, and 64-bit download.
                // If Microsoft presents a verification prompt, reveal the view so the user can complete it.
                const string script = """
                    (() => {
                      let tries = 0;
                      const timer = setInterval(() => {
                        tries++;
                        if (tries > 60) { clearInterval(timer); return; }
                        const links = [...document.querySelectorAll('a')];
                        const dl64 = links.find(a => /64-bit\s+download/i.test(a.textContent || '') && a.href && /\.iso(\?|$)/i.test(a.href));
                        if (dl64) { clearInterval(timer); dl64.click(); return; }
                        const lang = document.querySelector('#product-languages');
                        if (lang && lang.options.length > 1) {
                          const opt = [...lang.options].find(o => /english\s*international/i.test(o.text))
                            || [...lang.options].find(o => /english\s*\(united states\)/i.test(o.text))
                            || [...lang.options].find(o => /^english$/i.test(o.text.trim()));
                          if (opt && lang.value !== opt.value) {
                            lang.value = opt.value;
                            lang.dispatchEvent(new Event('change', { bubbles: true }));
                          }
                          const confirm = document.querySelector('#submit-sku');
                          if (confirm && !confirm.disabled) { confirm.click(); }
                          return;
                        }
                        const ed = document.querySelector('#product-edition');
                        if (ed && ed.options.length > 1) {
                          const opt = [...ed.options].find(o => /multi-edition/i.test(o.text))
                            || [...ed.options].find(o => o.value && o.value !== 'null');
                          if (opt && ed.value !== opt.value) {
                            ed.value = opt.value;
                            ed.dispatchEvent(new Event('change', { bubbles: true }));
                          }
                          const btn = document.querySelector('#submit-product-edition');
                          if (btn && !btn.disabled) { btn.click(); }
                        }
                      }, 700);
                    })();
                    """;
                try { await core.ExecuteScriptAsync(script); } catch { }
            };
            var finished = new TaskCompletionSource();
            core.DownloadStarting += (_, e) =>
            {
                var op = e.DownloadOperation;
                e.Handled = true;
                var uriOk = MicrosoftUrl(op.Uri) && Regex.IsMatch(new Uri(op.Uri).AbsolutePath, @"\.iso$", RegexOptions.IgnoreCase);
                if (download != null || !uriOk)
                {
                    e.Cancel = true;
                    view.Height = Math.Clamp(RootGrid.ActualHeight - 310, 260, 500);
                    view.Opacity = 1;
                    status.Text = "Select the Microsoft x64 ISO for " + release.Name + ".";
                    return;
                }
                download = op;
                e.ResultFilePath = path;
                sw.Restart();
                bar.IsIndeterminate = false;
                status.Text = "Downloading " + release.Name + "…";
                op.BytesReceivedChanged += (_, _) =>
                {
                    var mb = op.BytesReceived / 1048576.0;
                    var elapsed = Math.Max(0.2, sw.Elapsed.TotalSeconds);
                    var bps = op.BytesReceived / elapsed;
                    var mbps = bps / 1048576.0;
                    var total = op.TotalBytesToReceive > 0
                        ? op.TotalBytesToReceive / 1048576.0 : 0;
                    string line;
                    if (total > 0)
                    {
                        var pct = Math.Clamp(mb / total * 100.0, 0, 100);
                        bar.Value = pct;
                        var rem = bps > 0 ? TimeSpan.FromSeconds(Math.Max(0, (op.TotalBytesToReceive - op.BytesReceived) / bps)) : TimeSpan.Zero;
                        var eta = rem.TotalHours >= 1 ? $"{(int)rem.TotalHours}h {rem.Minutes:D2}m left"
                            : rem.TotalMinutes >= 1 ? $"{rem.Minutes}m {rem.Seconds:D2}s left"
                            : $"{Math.Max(1, rem.Seconds)}s left";
                        line = $"{mb:N0} / {total:N0} MB · {mbps:N1} MB/s · {eta}";
                        if (hidden) { Progress.IsIndeterminate = false; Progress.Value = pct; Notice.Text = $"Downloading {release.Name} · {line}"; }
                    }
                    else
                    {
                        line = $"{mb:N0} MB · {mbps:N1} MB/s";
                        if (hidden) { Progress.IsIndeterminate = true; Notice.Text = $"Downloading {release.Name} · {line}"; }
                    }
                    status.Text = line;
                };
                op.StateChanged += (_, _) =>
                {
                    if (op.State == CoreWebView2DownloadState.InProgress) return;
                    complete = op.State == CoreWebView2DownloadState.Completed;
                    if (!complete) failure = "Microsoft download interrupted · " + op.InterruptReason;
                    finished.TrySetResult();
                    if (!hidden) dialog.Hide();
                };
            };
            core.Navigate("https://www.microsoft.com/en-us/software-download/windows" + (eleven ? "11" : "10ISO"));
            using var cancel = Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
            var result = await showing;
            if (result == ContentDialogResult.Primary && !finished.Task.IsCompleted)
            {
                hidden = true;
                Progress.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                Notice.Text = $"Downloading {release.Name} in the background…";
                await finished.Task;
            }
            else if (!complete && download?.State == CoreWebView2DownloadState.InProgress)
            {
                download.Cancel();
            }
        }
        finally
        {
            if (download?.State == CoreWebView2DownloadState.InProgress) download.Cancel();
            if (!complete)
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
                try { if (File.Exists(path + ".crdownload")) File.Delete(path + ".crdownload"); } catch { }
            }
            dialog.Hide();
            view.Close();
            if (hidden) Progress.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        Token.ThrowIfCancellationRequested();
        if (failure != null) throw new IOException(failure);
        if (!complete) return;
        Machines.ValidateIso(path);
        if (useHyperV) await S.Windows11(release.Name, path, spec, Token);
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
