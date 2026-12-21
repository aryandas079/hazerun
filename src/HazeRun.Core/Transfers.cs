using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

public record Media(string Url, long Bytes, string Sha256, string Evidence);
public record MachineSetup(string ReleaseId, string Name, Limits Resources, bool Live, bool Nat, bool Tcg, string DraftId = "", string? Storage = null);
public record Transfer(Media Image, string Path, string State, long Received = 0, double Speed = 0, string? Error = null, MachineSetup? Setup = null,
    string? TransferId = null, int Owner = 0, long OwnerStart = 0, DateTime Heartbeat = default)
{
    public string Key => TransferId ?? Image.Sha256;
    public bool Busy => State is "Connecting" or "Downloading" or "Verifying" && Machines.Alive(Owner, OwnerStart);
}

public static class Web
{
    public static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = TimeSpan.FromMinutes(2) };
    public static Uri Secure(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port != 443 ||
            uri.UserInfo != "" || uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback)
            throw new InvalidDataException("Expected an official HTTPS address.");
        return uri;
    }
    public static async Task<string> Text(string url, CancellationToken ct, int max = 16000000)
    {
        using var response = await Client.GetAsync(Secure(url), HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(max).WaitAsync(ct);
        return await response.Content.ReadAsStringAsync(ct);
    }
}

public sealed class Transfers(Library db, HttpClient client)
{
    public static string Id(Media image, string dir, MachineSetup? setup) => Convert.ToHexString(SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(Destination(image, dir)).ToUpperInvariant() + "|" + setup?.DraftId)));
    public static void Validate(Media image)
    {
        var uri = Web.Secure(image.Url);
        var evidence = Web.Secure(image.Evidence);
        if (uri.Host is not ("dl-cdn.alpinelinux.org" or "releases.ubuntu.com" or "cdimage.ubuntu.com" or "cdimage.kali.org" or "kali.download" or "deb.parrot.sh"
                or "cdimage.debian.org" or "laotzu.ftp.acc.umu.se" or "geo.mirror.pkgbuild.com" or "mirrors.edge.kernel.org"
                or "dl.rockylinux.org" or "repo.almalinux.org" or "download.freebsd.org" or "download.fedoraproject.org"
                or "mirror.stream.centos.org" or "repo-default.voidlinux.org" or "ftp.openbsd.org" or "distfiles.gentoo.org")
            || !uri.AbsolutePath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || image.Sha256 == null || !Regex.IsMatch(image.Sha256, @"\A[a-fA-F0-9]{64}\z") ||
            image.Bytes is < 1 or > 34359738368) throw new InvalidDataException("Missing official size or checksum. Use manual import.");
    }
    public static string Destination(Media image, string dir)
    {
        Validate(image);
        return Tools.Child(dir, image.Sha256.ToLowerInvariant() + ".iso");
    }
    public static async Task Verify(string path, Media image, CancellationToken ct)
    {
        Validate(image);
        await using var stream = File.OpenRead(path);
        if (stream.Length != image.Bytes || !Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(image.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Image size or SHA-256 mismatch. Blocked. Retry with a fresh download.");
        Machines.CheckSignature(path);
    }
    public static string? EstimateTime(Library db, long bytes)
    {
        var bps = db.Get<double>("settings", "throughput-bps");
        if (bps < 1000 || bytes <= 0) return null;
        var secs = (long)Math.Ceiling(bytes / bps);
        if (secs < 60) return $"~{secs} seconds";
        var mins = (long)Math.Ceiling(secs / 60d);
        return mins == 1 ? "~1 minute" : $"~{mins} minutes";
    }
    public async Task<string> Fetch(Media image, string dir, IProgress<Transfer>? progress, CancellationToken ct, MachineSetup? setup = null, string[]? mirrors = null)
    {
        var dest = Destination(image, dir);
        Directory.CreateDirectory(dir);
        var part = Tools.Child(dir, Path.GetFileName(dest) + ".partial");
        using var held = File.Open(Tools.Child(dir, image.Sha256 + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var key = Id(image, dir, setup);
        if (db.Get<Transfer>("download", image.Sha256) is { TransferId: null } legacy && legacy.Path == dest && legacy.Setup?.ReleaseId == setup?.ReleaseId)
        {
            db.Transaction(() =>
            {
                db.Save("download", key, legacy with { TransferId = key, Setup = setup });
                db.Remove("download", image.Sha256);
            });
        }
        using var owner = System.Diagnostics.Process.GetCurrentProcess();
        long total = 0;
        void Update(string state, double speed = 0, string? error = null)
        {
            if (speed >= 10000) db.Save("settings", "throughput-bps", speed);
            var t = new Transfer(image, dest, state, total, speed, error, setup, key, owner.Id, owner.StartTime.ToUniversalTime().Ticks, DateTime.UtcNow);
            db.Save("download", key, t);
            progress?.Report(t);
        }
        try
        {
            if (!File.Exists(dest))
            {
                await using var f = File.Open(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                if (f.Length > image.Bytes || (f.Length == image.Bytes && db.Get<Transfer>("download", key)?.State == "Failed"))
                    f.SetLength(0);
                total = f.Length;
                if (!Capacity.Fits(new DriveInfo(Path.GetPathRoot(dest)!).AvailableFreeSpace, image.Bytes - total))
                    throw new IOException("Insufficient space for the ISO.");
                if (total < image.Bytes)
                {
                    Update("Connecting");
                    if (total == 0 || image.Bytes - total <= 16L << 20 || !await ResumeRanges(f))
                        await Receive(f);
                }
            }
            total = image.Bytes;
            Update("Verifying");
            bool cached = File.Exists(dest);
            await Verify(cached ? dest : part, image, ct);
            if (!cached) File.Move(part, dest);
            Update("Verified");
            return dest;

            // Only append consecutive verified ranges. After a pause, the file length
            // is still a valid resume offset even if another request finished first.
            async Task<bool> ResumeRanges(FileStream f)
            {
                const int chunk = 8 << 20;
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                async Task<byte[]?> ReadRange(long start)
                {
                    var end = Math.Min(image.Bytes, start + chunk) - 1;
                    using var request = new HttpRequestMessage(HttpMethod.Get, image.Url);
                    request.Headers.Range = new RangeHeaderValue(start, end);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    if (response.RequestMessage?.RequestUri is { } uri && uri != request.RequestUri)
                        throw new InvalidDataException("Unexpected redirect.");
                    if (response.StatusCode == HttpStatusCode.OK) return null;
                    var range = response.Content.Headers.ContentRange;
                    if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
                        range.From != start || range.To != end || range.Length != image.Bytes)
                        throw new InvalidDataException("Server returned an invalid range.");
                    var data = new byte[end - start + 1];
                    await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    await stream.ReadExactlyAsync(data, timeout.Token).ConfigureAwait(false);
                    return data;
                }
                var timer = System.Diagnostics.Stopwatch.StartNew();
                long last = total, next = total;
                var pending = new Queue<Task<byte[]?>>();
                int count = 1;
                f.Position = total;
                try
                {
                    while (total < image.Bytes)
                    {
                        // Probe support before issuing concurrent requests.
                        while (next < image.Bytes && pending.Count < count)
                        {
                            pending.Enqueue(ReadRange(next));
                            next += chunk;
                        }
                        var data = await pending.Dequeue();
                        if (data == null) return false;
                        count = 4;
                        await f.WriteAsync(data, ct);
                        total += data.Length;
                        if (timer.ElapsedMilliseconds >= 500)
                        {
                            Update("Downloading", (total - last) / timer.Elapsed.TotalSeconds);
                            last = total;
                            timer.Restart();
                        }
                    }
                    return true;
                }
                finally
                {
                    stop.Cancel();
                    foreach (var task in pending)
                        try { await task; } catch (Exception) when (stop.IsCancellationRequested) { }
                }
            }

            async Task Receive(FileStream f)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, image.Url);
                if (total > 0) req.Headers.Range = new RangeHeaderValue(total, null);
                using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri != null && response.RequestMessage.RequestUri != new Uri(image.Url))
                    throw new InvalidDataException("Unexpected redirect.");
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    var range = response.Content.Headers.ContentRange;
                    if (range?.From != total || range.Length != image.Bytes) throw new InvalidDataException("Server returned an invalid range.");
                }
                else { f.SetLength(0); total = 0; }
                f.Position = total;
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                byte[] buffer = new byte[131072];
                var timer = System.Diagnostics.Stopwatch.StartNew();
                long last = total;
                while (true)
                {
                    using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    read.CancelAfter(60000);
                    int n = await input.ReadAsync(buffer, read.Token);
                    if (n == 0) break;
                    if (total + n > image.Bytes) throw new InvalidDataException("Download exceeds published size.");
                    await f.WriteAsync(buffer.AsMemory(0, n), ct);
                    total += n;
                    if (timer.ElapsedMilliseconds > 500) { Update("Downloading", (total - last) / timer.Elapsed.TotalSeconds); last = total; timer.Restart(); }
                }
                if (total != image.Bytes) throw new IOException("Transfer interrupted. Resume to continue.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Update("Paused"); throw; }
        catch (OperationCanceledException) { Update("Failed", 0, "Timed out. Resume to retry."); throw new TimeoutException("Download timed out. Resume to retry."); }
        catch (Exception e) { Update("Failed", 0, Diagnostics.Message(e)); throw; }
    }
}
