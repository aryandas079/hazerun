namespace HazeRun.Core;

public record Decision(string Action, string Reason, string Target, string Tools, long? Bytes, string Evidence);
public enum SetupState { Missing, Configuring, Ready, Failed, Cancelled, RestartRequired }
public record SetupResult(SetupState State, string Reason);

public static class Capabilities
{
    public static Decision Resolve(Release r) => r.Route switch
    {
        "Mac" => new("Connect Mac", "Requires a Mac you control. iOS also needs Xcode.", "Mac", "SSH and Screen Sharing", null, r.Url),
        "SDK" when r.Source == "AOSP" => new("Choose SDK image", "Only matching emulator images can be used.", "SDK", "Android SDK", null, r.Url),
        "SDK" => new("Open official guide", "Device-specific builds require separate media.", "Guide", "Browser", null, r.Url),
        "Hyper-V" => new("Check Hyper-V", "Requires licensed Windows media.", "Hyper-V", "Hyper-V", null, r.Url),
        "Details" => new("Details", "Architecture unsupported by this profile.", "Details", "", null, r.Url),
        _ when !r.Retired && r.Image != null && r.Arch != null && r.Family != "Windows" =>
            new("Download verified image", "SHA-256 checked before boot.", "QEMU", "QEMU with BIOS", r.Image.Bytes, r.Image.Evidence),
        _ => new("Provide ISO", "Supply a trusted x86 or x64 ISO. Publisher unverified.", "QEMU", "QEMU with BIOS", null, r.Url)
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
