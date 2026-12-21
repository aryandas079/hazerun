using Microsoft.UI.Xaml;
using HazeRun.Core;

namespace HazeRun;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Diagnostics.Record(Profile, e.Exception);
        };
    }

    static string Profile => Environment.GetEnvironmentVariable("HAZERUN_HOME") is string path && System.IO.Path.IsPathFullyQualified(path)
        ? path : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HazeRun");

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var command = Environment.GetCommandLineArgs();
        Library? library = null;
        try
        {
            library = await Task.Run(() => new Library(Profile));
            Launch(new Session(library), command);
        }
        catch (Exception ex)
        {
            library?.Dispose();
            Diagnostics.Record(Profile, ex);
            if (command.Contains("--vm-worker")) { Exit(); return; }
            _window = new Window { Title = "HazeRun · Read-only recovery", Content = new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Margin = new Thickness(32), TextWrapping = TextWrapping.Wrap,
                Text = "HazeRun could not open the library.\n\n" +
                    (ex is System.IO.InvalidDataException ? "Check the library version and use a compatible build." :
                    "Check write access and close other library maintenance tools before reopening.") +
                    "\n\nNo reset has been requested. Preserve library.db and its WAL together with the disks. Restore a backup only into an empty profile.\n\n" + Profile
            }};
            _window.Activate();
        }
    }

    void Launch(Session session, string[] command)
    {
        if (command is [_, "--vm-worker", var id] && Guid.TryParseExact(id, "N", out _))
        {
            try { Task.Run(() => session.Machines.Worker(id)).GetAwaiter().GetResult(); }
            finally { session.Db.Dispose(); Exit(); }
            return;
        }
        string? pin = null;
        if (Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Data
            is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol &&
            protocol.Uri is { Scheme: "hazerun", Host: "open" })
            pin = protocol.Uri.UserInfo == "" && protocol.Uri.Query == "" && protocol.Uri.Fragment == "" &&
                System.Text.RegularExpressions.Regex.IsMatch(protocol.Uri.AbsolutePath, "^/[A-F0-9]{64}$")
                ? protocol.Uri.AbsolutePath[1..] : "";
        _window = new MainWindow(session, pin);
        _window.Activate();
    }
}
