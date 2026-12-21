namespace HazeRun.Core;

public record Decision(string Action, string Reason, string Target, string Tools, long? Bytes, string Evidence);
public enum SetupState { Missing, Configuring, Ready, Failed, Cancelled, RestartRequired }
public record SetupResult(SetupState State, string Reason);

public static class Capabilities
{
    public static Decision Resolve(Release r) => r.State switch
    {
        "verified_download" when !r.Retired && r.Image != null =>
            new("Download & Install", "Official HTTPS image verified against the publisher checksum before boot.", r.Backend, r.Backend, r.Image.Bytes, r.Image.Evidence),
        "microsoft" when r.Family == "Windows" && r.Id is "windows-10-home" or "windows-11-home" =>
            new("Download & Install", "Select your language in HazeRun and choose Home during Microsoft Setup.", r.Route, r.Route, null, r.Url),
        _ when r.Backend == "Android Emulator" && r.Family == "Android" && r.State != "source_only" && (r.Id == "aosp-emulator-images" || r.Edition != null) =>
            new("Download & Install", "Download the official Android Emulator system image via SDK Manager and launch it.", "SDK", "Android SDK", null, r.Url),
        "source_only" =>
            new("Details", "Source-only or hardware-specific project; no verified VM binary available.", "Details", "", null, r.Url),
        _ =>
            new("Details", "No verified one-click VM binary available yet. You can supply your own trusted image via Install Custom OS.", "Details", "", null, r.Url)
    };

    public static SetupResult Local(string provider, Host host, bool sdkPresent) => provider switch
    {
        "QEMU" when host.Runtime.Length == 0 || host.Firmware.Length == 0 => new(SetupState.Missing, "Select QEMU with qemu-img and BIOS firmware."),
        "QEMU" when !Capacity.Fits(host.FreeDisk, 1L << 30) => new(SetupState.Failed, "Choose storage with more space."),
        "SDK" when !sdkPresent => new(SetupState.Missing, "Choose an SDK with Emulator, ADB and command-line tools."),
        "SDK" or "QEMU" => new(SetupState.Ready, "Local tools present. Guest readiness is checked when you launch."),
        _ => new(SetupState.Missing, "Check this provider before use.")
    };
}

public static class Capacity
{
    public static int Whole(double n) => double.IsFinite(n) && n == Math.Truncate(n) && n is > 0 and <= int.MaxValue
        ? (int)n : throw new ArgumentException("Enter a positive whole number.");
    public static bool Fits(long available, params long[] sizes) => sizes.All(n => n >= 0) && available - (512L << 20) >= sizes.Sum();
    public static void Check(string storage, long disk, string destination, long bytes)
    {
        static string Volume(string path) => Path.GetPathRoot(Path.GetFullPath(path))!;
        var part = destination + ".partial";
        long remaining = File.Exists(destination) ? 0 : Math.Max(0, bytes - (File.Exists(part) ? new FileInfo(part).Length : 0));
        foreach (var group in new[] { (storage, disk), (destination, remaining) }.GroupBy(p => Volume(p.Item1), StringComparer.OrdinalIgnoreCase))
            if (!Fits(new DriveInfo(group.Key).AvailableFreeSpace, group.Sum(p => p.Item2)))
                throw new IOException("Insufficient space for the image, disk and 512 MB free margin.");
    }
}
