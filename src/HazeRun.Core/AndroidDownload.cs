using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace HazeRun.Core;

public sealed record AndroidDownload(string Package, long Bytes, string Checksum)
{
    // Only match a complete, stable image from the official Google repository.
    public static AndroidDownload[] Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader);
        var result = new List<AndroidDownload>();
        foreach (var node in document.Descendants().Where(x => x.Name.LocalName == "remotePackage"))
        {
            var id = (string?)node.Attribute("path");
            if (id == null || !Regex.IsMatch(id, @"\Asystem-images;android-[0-9.]+;(?:google_apis|google_apis_playstore);(x86|x86_64|arm64-v8a)\z")) continue;
            var channel = node.Elements().FirstOrDefault(x => x.Name.LocalName == "channelRef");
            if (channel != null && (string?)channel.Attribute("ref") != "channel-0") continue;
            var archive = node.Descendants().FirstOrDefault(x => x.Name.LocalName == "complete");
            var checksum = archive?.Elements().FirstOrDefault(x => x.Name.LocalName == "checksum")?.Value.Trim().ToLowerInvariant();
            if (checksum == null || !Regex.IsMatch(checksum, @"\A[a-f0-9]{40}\z")) continue;
            if (long.TryParse(archive?.Elements().FirstOrDefault(x => x.Name.LocalName == "size")?.Value, out var bytes) && bytes > 0)
                result.Add(new(id, bytes, checksum));
        }
        return result.ToArray();
    }

    public static async Task<AndroidDownload?> Find(string edition, string abi, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            foreach (var repo in new[] { "sys-img/google_apis_playstore/sys-img2-3.xml", "sys-img/google_apis/sys-img2-3.xml" })
            {
                try
                {
                    var images = Parse(await Web.Text(SdkRepository.BaseUrl + repo, deadline.Token));
                    var package = Android.Matching(edition, images.Select(x => x.Package), abi).FirstOrDefault();
                    if (package != null) return images.FirstOrDefault(x => x.Package == package);
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or IOException or XmlException)
                {
                    // Try next official Google repository feed.
                }
            }
            return null;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or IOException or XmlException or OperationCanceledException)
        {
            return null; // Fall back to SDK Manager on older feeds or offline SDKs.
        }
    }

    public long Received(string sdk)
    {
        if (!Regex.IsMatch(Checksum, @"\A[a-f0-9]{40}\z")) throw new InvalidDataException("Invalid SDK archive ID.");
        var archive = Path.Combine(sdk, ".sdk", "arch", Checksum);
        try
        {
            // Explorer and FileInfo may report zero until the SDK closes the writer.
            using var stream = File.Open(File.Exists(archive) ? archive : archive + ".part",
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Math.Min(stream.Length, Bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }
}
