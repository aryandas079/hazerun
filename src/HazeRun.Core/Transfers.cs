using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HazeRun.Core;

public record Media(string Url, long Bytes, string Sha256, string Evidence, string? Sha512 = null, string? PieceListSha256 = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Digest => PieceListSha256 ?? Sha512 ?? Sha256;
    [System.Text.Json.Serialization.JsonIgnore]
    public string DigestType => PieceListSha256 != null ? "Piece list SHA-256" : Sha512 != null ? "SHA-512" : "SHA-256";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Extension => Path.GetExtension(Web.Secure(Url).AbsolutePath).ToLowerInvariant();
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Archived => Extension != ".iso";
}
public record MachineSetup(string ReleaseId, string Name, Limits Resources, bool Live, bool Nat, bool Tcg, string DraftId = "", string? Storage = null);
public record Transfer(Media Image, string Path, string State, long Received = 0, double Speed = 0, string? Error = null, MachineSetup? Setup = null,
    string? TransferId = null, int Owner = 0, long OwnerStart = 0, DateTime Heartbeat = default)
{
    public string Key => TransferId ?? Image.Digest;
    public bool Busy => State is "Connecting" or "Reconnecting" or "Downloading" or "Verifying" && Machines.Alive(Owner, OwnerStart);
}

public static class Web
{
    public static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = TimeSpan.FromMinutes(2) };
    static Web() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("HazeRun/1.0 (Windows; OS image manager)");
    public static Uri Secure(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port != 443 ||
            uri.UserInfo != "" || uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback)
            throw new InvalidDataException("Expected an official HTTPS address.");
        return uri;
    }
    // Follow publisher-selected HTTPS mirrors only for media protected by a
    // separately published digest. Never redirect the checksum request itself.
    public static async Task<HttpResponseMessage> MediaResponse(HttpClient client, HttpMethod method, string url, RangeHeaderValue? range, CancellationToken ct)
    {
        var uri = Secure(url);
        for (int hop = 0; hop <= 6; hop++)
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Range = range;
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri is { } final && final != uri)
            {
                response.Dispose();
                throw new InvalidDataException("Unexpected redirect.");
            }
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                var location = response.Headers.Location ?? throw new InvalidDataException("Missing mirror URL.");
                uri = Secure(new Uri(uri, location).AbsoluteUri);
                if (!uri.Host.Contains('.') || uri.Host.EndsWith(".local") || uri.Host.EndsWith(".localhost"))
                    throw new InvalidDataException("Invalid mirror host.");
            }
        }
        throw new HttpRequestException("Too many mirror redirects.");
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
                or "mirror.stream.centos.org" or "repo-default.voidlinux.org" or "ftp.openbsd.org" or "distfiles.gentoo.org"
                or "iso.artixlinux.org" or "download.ghostbsd.org" or "download.opensuse.org" or "cdn.netbsd.org" or "ftp.osuosl.org" or "mirrors.rit.edu"
                or "www.ibiblio.org" or "builds.kolibrios.org" or "downloads.sourceforge.net" or "static.redox-os.org"
                or "www.minix3.org" or "build.9front.org")
            || image.Extension is not (".iso" or ".zip" or ".7z" or ".bz2" or ".gz" or ".zst") || image.Digest == null ||
            !Regex.IsMatch(image.Digest, image.Sha512 == null ? @"\A[a-fA-F0-9]{64}\z" : @"\A[a-fA-F0-9]{128}\z") ||
            image.PieceListSha256 != null && (uri.Host != "build.9front.org" || image.Extension != ".gz" || image.Sha512 != null) ||
            image.Bytes is < 1 or > 34359738368) throw new InvalidDataException("Missing official size or checksum. Use manual import.");
    }
    public static string Destination(Media image, string dir)
    {
        Validate(image);
        return Tools.Child(dir, image.Digest.ToLowerInvariant() + image.Extension);
    }
    public static async Task Verify(string path, Media image, CancellationToken ct)
    {
        Validate(image);
        await using var stream = File.OpenRead(path);
        if (stream.Length != image.Bytes) throw new InvalidDataException("Image length mismatch. Retry the download.");
        var hash = image.PieceListSha256 != null ? await HashPieceList(stream, ct)
            : image.Sha512 == null ? await SHA256.HashDataAsync(stream, ct) : await SHA512.HashDataAsync(stream, ct);
        if (!Convert.ToHexString(hash).Equals(image.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Image size or checksum mismatch. Blocked. Retry with a fresh download.");
        if (!image.Archived) Machines.CheckSignature(path);
    }
    // 9front publishes 256 KiB piece hashes. The catalogue pins the SHA-256
    // of that exact ordered list. Media still comes directly over HTTPS.
    static async Task<byte[]> HashPieceList(Stream input, CancellationToken ct)
    {
        using var list = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var piece = new byte[262144];
        int count;
        while ((count = await input.ReadAtLeastAsync(piece, piece.Length, false, ct)) != 0)
            list.AppendData(SHA1.HashData(piece.AsSpan(0, count)));
        return list.GetHashAndReset();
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
        using var held = File.Open(Tools.Child(dir, image.Digest + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var key = Id(image, dir, setup);
        if (db.Get<Transfer>("download", image.Digest) is { TransferId: null } legacy && legacy.Path == dest && legacy.Setup?.ReleaseId == setup?.ReleaseId)
        {
            db.Transaction(() =>
            {
                db.Save("download", key, legacy with { TransferId = key, Setup = setup });
                db.Remove("download", image.Digest);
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
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            if (total == 0 || image.Bytes - total <= 16L << 20 || !await ResumeRanges(f))
                                await Receive(f);
                            break;
                        }
                        catch (Exception ex) when (attempt < 2 && !ct.IsCancellationRequested &&
                            (ex is HttpRequestException or HttpIOException or OperationCanceledException))
                        {
                            Update("Reconnecting");
                            await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
                        }
                    }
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
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    using var response = await Web.MediaResponse(client, HttpMethod.Get, image.Url, new RangeHeaderValue(start, end), timeout.Token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return null;
                    response.EnsureSuccessStatusCode();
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
                using var response = await Web.MediaResponse(client, HttpMethod.Get, image.Url,
                    total > 0 ? new RangeHeaderValue(total, null) : null, ct);
                response.EnsureSuccessStatusCode();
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
