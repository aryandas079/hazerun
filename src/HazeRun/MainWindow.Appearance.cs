using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace HazeRun;

public sealed record AccentOption(string Name, uint Light, uint Dark);

public sealed partial class MainWindow
{
    public static readonly AccentOption[] AccentPalette =
    [
        new("Windows", 0, 0),
        new("Blue", 0x135DB8, 0x82BBFF),
        new("Teal", 0x006E70, 0x67DBD1),
        new("Green", 0x256743, 0x86D9A2),
        new("Indigo", 0x4338CA, 0xA5B4FC),
        new("Violet", 0x6940B9, 0xC3A5FF),
        new("Rose", 0xB12659, 0xFF99BA),
        new("Orange", 0xA64309, 0xFFB781),
        new("Slate", 0x475569, 0xCBD5E1)
    ];

    public static readonly string[] ThemeOptions = ["Windows", "Light", "Dark"];
    public static readonly string[] BackdropOptions = ["Mica", "Mica Alt", "Acrylic", "Solid"];
    public static readonly string[] NavModeOptions = ["Minimal", "Compact", "Expanded"];
    public static readonly string[] DensityOptions = ["Comfortable", "Compact"];

    private readonly UISettings systemColors = new();
    private readonly AccessibilitySettings accessibility = new();

    internal bool IsDarkTheme => RootGrid.ActualTheme == ElementTheme.Dark;
    internal HazeRun.Core.Session CurrentSession => S;
    internal int AccentIndex { get; private set; }
    internal string ThemePreference { get; private set; } = "Windows";
    internal string BackdropPreference { get; private set; } = "Mica";
    internal string NavModePreference { get; private set; } = "Minimal";
    internal string DensityPreference { get; private set; } = "Comfortable";

    internal static SolidColorBrush Solid(Color color) => new(color);

    internal static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    internal static Color ContrastForeground(Color background)
    {
        double luminance = (0.2126 * background.R + 0.7152 * background.G + 0.0722 * background.B) / 255.0;
        return luminance > 0.56 ? Colors.Black : Colors.White;
    }

    internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    internal Color ResolveAccentColor(int index, bool dark)
    {
        if (index <= 0 || index >= AccentPalette.Length)
        {
            return systemColors.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        }

        uint value = dark ? AccentPalette[index].Dark : AccentPalette[index].Light;
        return Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    internal bool IsHighContrast()
    {
        try { return accessibility.HighContrast; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    internal void InitializeAppearance()
    {
        var savedAccent = S.Db.Get<string>("settings", "accent") ?? "Windows";
        AccentIndex = Math.Max(0, Array.FindIndex(AccentPalette, p => p.Name == savedAccent));

        ThemePreference = Normalize(S.Db.Get<string>("settings", "theme"), ThemeOptions, "Windows");
        BackdropPreference = Normalize(S.Db.Get<string>("settings", "backdrop"), BackdropOptions, "Mica");
        NavModePreference = Normalize(S.Db.Get<string>("settings", "navmode"), NavModeOptions, "Minimal");
        DensityPreference = Normalize(S.Db.Get<string>("settings", "density"), DensityOptions, "Comfortable");

        RootGrid.ActualThemeChanged += (_, _) =>
        {
            UpdateTitleBarCaptionColors(RootGrid.ActualTheme);
            if (BackdropPreference == "Solid") ApplyBackdrop("Solid", false);
            ApplyAccent();
            ApplyDensity(DensityPreference, persist: false);
            UpdateTitleBarLogo(RootGrid.ActualTheme == ElementTheme.Dark);
            SettingsPageView.SyncAppearanceUi();
        };
        systemColors.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            ApplyAccent();
            SettingsPageView.SyncAppearanceUi();
        });

        ApplyTheme(ThemePreference, persist: false);
        ApplyBackdrop(BackdropPreference, persist: false);
        ApplyNavMode(NavModePreference, persist: false);
        ApplyDensity(DensityPreference, persist: false);
        ApplyAccent();
    }

    private static string Normalize(string? value, string[] allowed, string fallback) =>
        value != null && allowed.Contains(value) ? value : fallback;

    internal void ApplyTheme(string mode, bool persist = true)
    {
        ThemePreference = Normalize(mode, ThemeOptions, "Windows");
        if (persist) S.Db.Save("settings", "theme", ThemePreference);

        RootGrid.RequestedTheme = ThemePreference switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        UpdateTitleBarCaptionColors(RootGrid.ActualTheme);
        UpdateTitleBarLogo(RootGrid.ActualTheme == ElementTheme.Dark);
        ApplyAccent();
        ApplyDensity(DensityPreference, persist: false);
        if (BackdropPreference == "Solid")
        {
            ApplyBackdrop("Solid", persist: false);
        }
    }

    private void UpdateTitleBarLogo(bool dark)
    {
        if (dark)
        {
            TitleLogoBorder.Background = new ImageBrush
            {
                ImageSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/AppIcon.png")),
                Stretch = Stretch.UniformToFill
            };
            TitleLogoSurface.Background = Solid(Color.FromArgb(235, 255, 255, 255));
            TitleLogoSurface.CornerRadius = new CornerRadius(6);
            TitleLogoSurface.Padding = new Thickness(4, 0, 4, 0);
        }
        else
        {
            TitleLogoSurface.Background = Solid(Colors.Transparent);
            TitleLogoSurface.Padding = new Thickness(0);
        }
    }

    internal void ApplyAccentIndex(int index, bool persist = true)
    {
        AccentIndex = Math.Clamp(index, 0, AccentPalette.Length - 1);
        if (persist) S.Db.Save("settings", "accent", AccentPalette[AccentIndex].Name);
        ApplyAccent();
    }

    internal void ApplyBackdrop(string mode, bool persist = true)
    {
        BackdropPreference = Normalize(mode, BackdropOptions, "Mica");
        if (persist) S.Db.Save("settings", "backdrop", BackdropPreference);

        switch (BackdropPreference)
        {
            case "Mica Alt":
                SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
                RootGrid.Background = Solid(Colors.Transparent);
                break;
            case "Acrylic":
                SystemBackdrop = new DesktopAcrylicBackdrop();
                RootGrid.Background = Solid(Colors.Transparent);
                break;
            case "Solid":
                SystemBackdrop = null;
                bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
                RootGrid.Background = Solid(dark ? Color.FromArgb(255, 24, 24, 24) : Color.FromArgb(255, 243, 243, 243));
                break;
            default:
                SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                RootGrid.Background = Solid(Colors.Transparent);
                break;
        }
    }

    internal void ApplyNavMode(string mode, bool persist = true)
    {
        NavModePreference = Normalize(mode, NavModeOptions, "Minimal");
        if (persist) S.Db.Save("settings", "navmode", NavModePreference);

        switch (NavModePreference)
        {
            case "Compact":
                NavView.PaneDisplayMode = NavigationViewPaneDisplayMode.LeftCompact;
                NavView.IsPaneOpen = false;
                break;
            case "Expanded":
                NavView.PaneDisplayMode = NavigationViewPaneDisplayMode.Left;
                NavView.IsPaneOpen = true;
                break;
            default:
                NavView.PaneDisplayMode = NavigationViewPaneDisplayMode.LeftMinimal;
                NavView.IsPaneOpen = false;
                break;
        }
    }

    internal void ApplyDensity(string mode, bool persist = true)
    {
        DensityPreference = Normalize(mode, DensityOptions, "Comfortable");
        if (persist) S.Db.Save("settings", "density", DensityPreference);

        bool compact = DensityPreference == "Compact";
        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        Workspace.RowSpacing = compact ? 8 : 12;

        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, compact ? new Thickness(0, 2, 0, 2) : new Thickness(0, 4, 0, 4)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Solid(Colors.Transparent)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        Results.ItemContainerStyle = style;

        SettingsPageView.ApplyDensity(compact);
    }

    internal void ResetAppearance()
    {
        ApplyTheme("Windows");
        ApplyAccentIndex(0);
        ApplyBackdrop("Mica");
        ApplyNavMode("Minimal");
        ApplyDensity("Comfortable");
        SettingsPageView.SyncAppearanceUi();
    }

    internal void ApplyAccent()
    {
        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        bool highContrast = IsHighContrast();
        Color accentColor = highContrast
            ? systemColors.GetColorValue(UIColorType.Foreground)
            : ResolveAccentColor(AccentIndex, dark);
        Color contrastFg = ContrastForeground(accentColor);

        if (Application.Current.Resources["LibraryAccent"] is SolidColorBrush accentBrush)
            accentBrush.Color = accentColor;
        if (Application.Current.Resources["LibraryAccentSoft"] is SolidColorBrush softBrush)
            softBrush.Color = WithAlpha(accentColor, dark ? (byte)42 : (byte)26);
        if (Application.Current.Resources["LibraryAccentBorder"] is SolidColorBrush borderBrush)
            borderBrush.Color = WithAlpha(accentColor, dark ? (byte)110 : (byte)90);
        if (Application.Current.Resources["LibraryAccentForeground"] is SolidColorBrush fgBrush)
            fgBrush.Color = contrastFg;

        if (AccentIndex == 0 || highContrast)
        {
            Primary.ClearValue(Control.BackgroundProperty);
            Primary.ClearValue(Control.ForegroundProperty);
            Primary.ClearValue(Control.BorderBrushProperty);
        }
        else
        {
            Primary.Background = Solid(accentColor);
            Primary.Foreground = Solid(contrastFg);
            Primary.BorderBrush = Solid(WithAlpha(accentColor, 180));
        }

        // Sync NavigationView selection indicator smoothly
        if (AccentIndex > 0 && !highContrast)
        {
            NavView.Resources["NavigationViewSelectionIndicatorForeground"] = Solid(accentColor);
        }
        else
        {
            NavView.Resources.Remove("NavigationViewSelectionIndicatorForeground");
        }
    }
}
