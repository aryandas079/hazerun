using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace HazeRun.Core;

public static class IsoArchive
{
    public static string SevenZip => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
    public static bool NeedsSevenZip(Media media) => media.Extension is ".bz2" or ".zst" or ".7z";

    public static async Task VerifyAttached(string path, Media source, string? extractedHash, CancellationToken ct)
    {
        if (!source.Archived) { await Transfers.Verify(path, source, ct); return; }
        Machines.ValidateIso(path);
        await using var iso = File.OpenRead(path);
        if (extractedHash == null || Convert.ToHexString(await SHA256.HashDataAsync(iso, ct)) != extractedHash)
            throw new InvalidDataException("Extracted installation media changed. Download the image again.");
    }

    public static async Task<(string Path, string Hash)> Prepare(string path, Media media, CancellationToken ct)
    {
        // Never extract archive-supplied paths onto the host. Only the ISO bytes
        // are streamed to a fresh file in the selected download directory.
        await using var input = File.OpenRead(path);
        await Transfers.Verify(path, media, ct);
        var dir = Path.GetDirectoryName(path)!;
        var temp = Tools.Child(dir, Guid.NewGuid().ToString("N") + ".iso");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                async Task Copy(Stream data)
                {
                    var buffer = new byte[131072];
                    int size;
                    while ((size = await data.ReadAsync(buffer, ct)) > 0)
                    {
                        if (output.Position + size > 8L << 30) throw new InvalidDataException("Unpacked ISO exceeds the 8 GB limit.");
                        sha.AppendData(buffer, 0, size);
                        await output.WriteAsync(buffer.AsMemory(0, size), ct);
                    }
                }
                if (media.Extension == ".zip")
                {
                    using var zip = new ZipArchive(input, ZipArchiveMode.Read, true);
                    var images = zip.Entries.Where(x => x.Name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (images.Length != 1) throw new InvalidDataException("Expected one ISO in the ZIP file.");
                    using var iso = images[0].Open();
                    await Copy(iso);
                }
                else if (media.Extension == ".gz")
                {
                    using var gz = new GZipStream(input, CompressionMode.Decompress, true);
                    await Copy(gz);
                }
                else if (NeedsSevenZip(media))
                {
                    var args = new List<string> { "x", "-so", "-bd", "-y", "--", path };
                    if (media.Extension == ".7z") args.Add("*.iso");
                    var start = Tools.Start(SevenZip, args);
                    start.RedirectStandardOutput = start.RedirectStandardError = start.RedirectStandardInput = true;
                    using var process = Process.Start(start)!;
                    process.StandardInput.Close();
                    var errors = Tools.ReadBounded(process.StandardError);
                    try
                    {
                        await Copy(process.StandardOutput.BaseStream);
                        await process.WaitForExitAsync(ct);
                        await errors;
                        if (process.ExitCode != 0) throw new IOException("7-Zip could not unpack the ISO. Check the installed 7-Zip version.");
                    }
                    finally { if (!process.HasExited) process.Kill(); }
                }
                else throw new InvalidDataException("Unsupported installation archive.");
            }
            Machines.ValidateIso(temp);
            var hash = Convert.ToHexString(sha.GetHashAndReset());
            var dest = Tools.Child(dir, hash.ToLowerInvariant() + ".iso");
            if (File.Exists(dest)) await VerifyAttached(dest, media, hash, ct);
            else File.Move(temp, dest);
            return (dest, hash);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
