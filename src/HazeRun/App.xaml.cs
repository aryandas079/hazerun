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
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HazeRun", "startup.log"), e.Exception.GetType().Name + "\n" + e.Exception.StackTrace); }
            catch { }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HazeRun");
        if (Environment.GetEnvironmentVariable("HAZERUN_HOME") is string custom && System.IO.Path.IsPathFullyQualified(custom))
            root = custom;
        var session = new Session(new Library(root));
        var command = Environment.GetCommandLineArgs();
        if (command is [_, "--vm-worker", var id] && Guid.TryParseExact(id, "N", out _))
        {
            try { Task.Run(() => session.Machines.Worker(id)).GetAwaiter().GetResult(); }
            finally { Exit(); }
            return;
        }
        string? pin = null;
        if (Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Data
            is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol &&
            protocol.Uri is { Scheme: "hazerun", Host: "open" })
            pin = protocol.Uri.AbsolutePath.Trim('/');
        _window = new MainWindow(session, pin);
        _window.Activate();
    }
}
