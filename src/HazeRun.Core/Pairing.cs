using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HazeRun.Core;

public record Pairing(int Port, string Key)
{
    static readonly HttpClient Local = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
    { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 1048576 };
    public async Task<Dictionary<string, string>> Request(string action, string id, CancellationToken ct)
    {
        if (action is not ("ready" or "list" or "open") || Port is < 1024 or > 65535) throw new InvalidOperationException();
        var key = Convert.FromHexString(Key);
        var nonce = Guid.NewGuid().ToString("N");
        var body = JsonSerializer.SerializeToUtf8Bytes(new { action, id, nonce, time = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
        using var content = new ByteArrayContent(body);
        content.Headers.Add("X-Signature", Convert.ToHexString(HMACSHA256.HashData(key, body)));
        using var result = await Local.PostAsync($"http://127.0.0.1:{Port}/apps", content, ct);
        if (!result.IsSuccessStatusCode) throw new IOException("Guest refused request. Check pairing, system clocks and installed apps.");
        byte[] response = await result.Content.ReadAsByteArrayAsync(ct);
        var tag = Convert.FromHexString(result.Headers.GetValues("X-Signature").Single());
        byte[] authenticated = [.. Encoding.ASCII.GetBytes(nonce), .. response];
        if (!CryptographicOperations.FixedTimeEquals(tag, HMACSHA256.HashData(key, authenticated)))
            throw new IOException("Guest identity mismatch.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(response)!;
    }
}
