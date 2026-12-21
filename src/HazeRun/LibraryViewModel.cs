using HazeRun.Core;

namespace HazeRun;

public sealed record LibraryRow(string Icon, string Title, string Detail, string Action, Func<Task> Invoke, string? Platform = null)
{
    public Microsoft.UI.Xaml.Media.Imaging.SvgImageSource? Logo { get; } = Platform == null ? null :
        new(new Uri($"ms-appx:///Assets/Platforms/{Platform}.svg"));
    public bool HasLogo => Logo != null;
    public string IconText { get; init; } = "";
    public string Description => $"{Title}, {Detail}, {Action}";
}
public sealed class LibraryViewModel(Session session)
{
    public Session Session => session;
    public string Query { get; set; } = "";
    public string Family { get; set; } = "";
    public string Source { get; set; } = "Windows";
    public List<AppEntry> Installed { get; set; } = [];
    public List<AppEntry> Found { get; set; } = [];
    public bool Discover { get; set; }
    public bool Launchable { get; set; }
    public string Platform { get; set; } = "All";
    public AppEntry? Pending
    {
        get => Session.Db.Get<AppEntry>("settings", "pending");
        set
        {
            if (value == null) Session.Db.Remove("settings", "pending");
            else Session.Db.Save("settings", "pending", value);
        }
    }
    public IEnumerable<Release> Releases => Session.Catalog.Items
        .Where(r => (Family == "" || r.Family == Family) && r.Matches(Query))
        .OrderByDescending(r => r.Image != null).ThenBy(r => r.Legacy).ThenBy(r => r.Name).ThenByDescending(r => r.Version);
    public IEnumerable<AppEntry> Apps => (Discover ? Found : Installed)
        .Where(a => (Discover || Matches(a.Name + " " + a.Id)) && (!Launchable || a.Source is "Start" or "WSLg" or "Flatpak" or "Android" or "Guest" or "Mac" or "Simulator"))
        .Where(a => Platform == "All" || Platform == (a.Source switch { "WinGet" or "Start" => "Windows", "Flathub" or "WSLg" or "Flatpak" => "Linux", "F-Droid" => "Android", "Mac" => "macOS", "Simulator" => "iOS", _ => a.Source }));
    public bool Matches(string value) => value.Contains(Query.Trim(), StringComparison.OrdinalIgnoreCase);
    public void Remember()
    {
        if (Query.Trim().Length == 0) return;
        var recent = Session.Db.Get<string[]>("settings", "recent") ?? [];
        Session.Db.Save("settings", "recent", recent.Prepend(Query).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray());
    }
    public static string Size(long n) => n >= 1073741824 ? $"{n / 1073741824d:0.##} GB" : $"{n / 1048576d:0.#} MB";
    public static string Summary(Release os) => string.Join(" · ", new[]{os.Family,os.Version!=null&&!os.Name.Contains(os.Version)?os.Version:null,
        os.Edition,os.Arch,os.Legacy?"End of support":null,os.Image!=null?Size(os.Image.Bytes):null}.Where(v => !string.IsNullOrWhiteSpace(v)));
    public string Target(AppEntry a) => a.Target.StartsWith("VM:") ? Session.Db.Get<Machine>("vm", a.Target[3..])?.Name ?? "Missing machine" :
        a.Source is "Simulator" or "Mac" ? Session.Db.Get<RemoteMac>("mac", a.Target)?.Host ?? "Missing Mac" : a.Target;
    public async Task Open(AppEntry app, CancellationToken ct)
    {
        if (app.Source is "Simulator" or "Mac")
        {
            var mac = Session.Db.Get<RemoteMac>("mac", app.Target) ?? throw new IOException("Add this Mac again in Remote Devices.");
            await mac.Launch(app, ct);
        }
        else await Session.Apps.Open(app, ct);
    }
}
