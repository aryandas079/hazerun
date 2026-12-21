using HazeRun.Core;

namespace HazeRun;

public sealed record LibraryRow(string Icon, string Title, string Detail, string Action, Func<Task> Invoke, string? Platform = null)
{
    static readonly Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.SvgImageSource> Logos = new();
    public Action? Immediate { get; set; }
    public Release? Install { get; set; }
    public Func<Task>? Play { get; set; }
    public Func<Task> Command { get; set; } = Invoke;
    public Microsoft.UI.Xaml.Media.Imaging.SvgImageSource? Logo
    {
        get
        {
            if (Platform is null or "Other") return null;
            if (!Logos.TryGetValue(Platform, out var image))
                Logos[Platform] = image = new(new Uri($"ms-appx:///Assets/Platforms/{Platform}.svg"));
            return image;
        }
    }
    public bool HasLogo => Logo != null;
    public string IconText { get; init; } = Platform == "Other" ? "OS" : "";
    public string Description => $"{Title}, {Detail}, {Action}";
}

public sealed class LibraryViewModel(Session session)
{
    public Session Session => session;
    public string Query { get; set; } = "";
    public string Family { get; set; } = "";
    public string Source { get; set; } = "";
    public string ArchFilter { get; set; } = "All";
    public string RoleFilter { get; set; } = "All";
    public string ChannelFilter { get; set; } = "All";
    public bool LightweightOnly { get; set; }
    public bool OpenSourceOnly { get; set; }
    public bool OneClickOnly { get; set; } = true;
    public List<AppEntry> Installed { get; set; } = [];
    public List<AppEntry> Found { get; set; } = [];
    public bool Discover { get; set; }
    public bool Launchable { get; set; }
    public string Platform { get; set; } = "All";

    public AppEntry? Pending
    {
        get => Session.Db.All<AppEntry>("pending").FirstOrDefault() ?? Session.Db.Get<AppEntry>("settings", "pending");
        set
        {
            if (value != null) Session.Db.Save("pending", value.Key, value);
            else if (Pending is { } item)
            {
                Session.Db.Remove("pending", item.Key);
                if (Session.Db.Get<AppEntry>("settings", "pending") == item) Session.Db.Remove("settings", "pending");
            }
        }
    }

    public IEnumerable<Release> Releases => Session.Catalog.Items
        .Where(r => (Family == "" || r.Family == Family) && r.Matches(Query))
        .Where(r => ArchFilter == "All" || string.Equals(r.Arch, ArchFilter, StringComparison.OrdinalIgnoreCase) || (r.SupportedArches?.Contains(ArchFilter, StringComparer.OrdinalIgnoreCase) == true))
        .Where(r => RoleFilter == "All" || string.Equals(r.SubFamily, RoleFilter, StringComparison.OrdinalIgnoreCase))
        .Where(r => ChannelFilter == "All" || string.Equals(r.Channel, ChannelFilter, StringComparison.OrdinalIgnoreCase))
        .Where(r => !LightweightOnly || r.Lightweight)
        .Where(r => !OpenSourceOnly || r.IsOpenSource)
        .Where(r => !OneClickOnly || Capabilities.Resolve(r).Action == "Download & Install")
        .OrderByDescending(r => Capabilities.Resolve(r).Action == "Download & Install")
        .ThenByDescending(r => r.IsOneClick)
        .ThenByDescending(r => r.State == "manual")
        .ThenBy(r => r.Legacy)
        .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
        .ThenByDescending(r => Catalog.VersionKey(r.Version), StringComparer.OrdinalIgnoreCase);

    public IEnumerable<AppEntry> Apps => (Discover ? Found : Installed)
        .Where(a => (Discover || (a.IsVirtualApp && Matches(a.Name + " " + a.Id))) && (Discover || !Launchable || a.IsVirtualApp))
        .Where(a => Platform == "All" || Platform == (a.Source switch { "WinGet" or "Start" => "Windows", "Flathub" or "WSLg" or "Flatpak" => "Linux", "F-Droid" => "Android", _ => a.Source }));

    public bool Matches(string value) => value.Contains(Query.Trim(), StringComparison.OrdinalIgnoreCase);

    public void Remember()
    {
        if (Query.Trim().Length == 0) return;
        var recent = Session.Db.Get<string[]>("settings", "recent") ?? [];
        Session.Db.Save("settings", "recent", recent.Prepend(Query).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray());
    }

    public static string Size(long n) => n >= 1073741824 ? $"{n / 1073741824d:0.#} GB" : $"{n / 1048576d:0.#} MB";

    public static string Summary(Release os) => string.Join(" · ", new[]
    {
        os.SubFamily == "Alternative" ? "Alternative OS" : null,
        os.Version,
        os.Image != null ? Size(os.Image.Bytes) : os.Format,
        os.LicenseLabel,
        os.Status,
        os.Arch
    }.Where(v => !string.IsNullOrWhiteSpace(v)));

    public string Target(AppEntry a) => a.Target.StartsWith("VM:") ? Session.Db.Get<Machine>("vm", a.Target[3..])?.Name ?? "Missing machine" : a.Target;

    public async Task Open(AppEntry app, CancellationToken ct)
    {
        if (!app.IsVirtualApp) throw new IOException("Select a virtual app.");
        await Session.Apps.Open(app, ct);
    }
}
