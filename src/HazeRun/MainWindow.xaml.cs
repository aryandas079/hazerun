using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace HazeRun;

public sealed partial class MainWindow : Window
{
    public MainWindow(HazeRun.Core.Session session, string? pin)
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SystemBackdrop = new MicaBackdrop();

        ConfigureWindow();
        UpdateTitleBarCaptionColors(RootGrid.ActualTheme);
        RootGrid.ActualThemeChanged += (_, _) => UpdateTitleBarCaptionColors(RootGrid.ActualTheme);
        InitializeLibrary(session, pin);
    }

    private void ConfigureWindow()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow is not null)
        {
            appWindow.Title = "HazeRun";
            appWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
            var displayArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
            var size = Environment.GetCommandLineArgs().Contains("--compact")
                ? new SizeInt32(640, 480) : new SizeInt32(1274, 855);
            if (displayArea is not null)
            {
                size.Width = Math.Min(size.Width, displayArea.WorkArea.Width);
                size.Height = Math.Min(size.Height, displayArea.WorkArea.Height);
            }
            appWindow.Resize(size);

            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 640;
                presenter.PreferredMinimumHeight = 480;
            }

            if (displayArea is not null)
            {
                var work = displayArea.WorkArea;
                var x = work.X + (work.Width - appWindow.Size.Width) / 2;
                var y = work.Y + (work.Height - appWindow.Size.Height) / 2;
                appWindow.Move(new PointInt32(Math.Max(work.X, x), Math.Max(work.Y, y)));
            }
        }
    }

    private void UpdateTitleBarCaptionColors(ElementTheme theme)
    {
        if (AppWindow is null) return;
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (theme == ElementTheme.Dark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(24, 255, 255, 255);
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(40, 255, 255, 255);
            titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(140, 255, 255, 255);
        }
        else if (theme == ElementTheme.Light)
        {
            titleBar.ButtonForegroundColor = Colors.Black;
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(20, 0, 0, 0);
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(35, 0, 0, 0);
            titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(120, 0, 0, 0);
        }
    }
}
