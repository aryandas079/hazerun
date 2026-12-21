using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HazeRun.Core;

public record Pairing(int Port, string Key, string? Certificate = null)
{
    [StructLayout(LayoutKind.Sequential)]
    struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptProtectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob result);
    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob result);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr ptr);

    static byte[] Protect(byte[] bytes, bool encrypt)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = bytes.Length, Data = pin.AddrOfPinnedObject() };
            Blob output;
            bool ok = encrypt ? CryptProtectData(ref input, 0, 0, 0, 0, 1, out output) : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out output);
            if (!ok) throw new IOException("Windows cannot access this pairing. Pair again using the current Windows account.");
            try
            {
                byte[] copy = new byte[output.Size];
                Marshal.Copy(output.Data, copy, 0, copy.Length);
                return copy;
            }
            finally { LocalFree(output.Data); }
        }
        finally { pin.Free(); CryptographicOperations.ZeroMemory(bytes); }
    }
    internal Pairing Seal() => Key.StartsWith("dpapi:", StringComparison.Ordinal) ? this :
        this with { Key = "dpapi:" + Convert.ToBase64String(Protect(Convert.FromHexString(Key), true)) };

    public static string Enable(Library db, string machine, int port, string fingerprint)
    {
        if (port is < 1024 or > 65535 || fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit))
            throw new InvalidDataException("Enter the guest certificate SHA-256 and a valid port.");
        using var probe = new TcpListener(IPAddress.Loopback, port);
        probe.ExclusiveAddressUse = true;
        probe.Start();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        db.Transaction(() =>
        {
            if (db.Get<Machine>("vm", machine) is not { Nat: true, Active: false }) throw new IOException("Stop the selected NAT guest first.");
            if (db.All<Pairing>("pair").Any(x => x.Port == port)) throw new IOException("Port already reserved. Choose another.");
            db.Save("pair", machine, new Pairing(port, secret, fingerprint).Seal());
        });
        return secret;
    }

    public async Task<Dictionary<string, string>> Request(string action, string id, CancellationToken ct, string? operation = null)
    {
        if (action is not ("ready" or "list" or "open") || Port is < 1024 or > 65535) throw new InvalidOperationException();
        if (Certificate == null || !Key.StartsWith("dpapi:")) throw new IOException("Replace the legacy pairing with a verified helper certificate.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, Port, timeout.Token);
        using var tls = new SslStream(socket.GetStream(), false, (_, cert, _, _) =>
            cert != null && cert.GetCertHashString(HashAlgorithmName.SHA256).Equals(Certificate, StringComparison.OrdinalIgnoreCase));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "HazeRun" }, timeout.Token);
        var key = Protect(Convert.FromBase64String(Key[6..]), false);
        try
        {
            var nonce = Guid.NewGuid().ToString("N");
            var body = JsonSerializer.SerializeToUtf8Bytes(new { action, id, nonce, operation = operation ?? Guid.NewGuid().ToString("N"), time = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
            byte[] request = [.. Encoding.ASCII.GetBytes(Convert.ToHexString(HMACSHA256.HashData(key, body)) + " "), .. body, 10];
            if (request.Length > 4096) throw new InvalidDataException("Application ID too long.");
            await tls.WriteAsync(request, timeout.Token);
            using var response = new MemoryStream();
            byte[] block = new byte[8192];
            while (response.Length < 1048576)
            {
                var n = await tls.ReadAsync(block, timeout.Token);
                if (n == 0) break;
                response.Write(block, 0, n);
                if (block[n-1] == 10) break;
            }
            var data = response.ToArray();
            if (data.Length < 67 || data[64] != 32 || data[^1] != 10) throw new IOException("Guest refused the request. Check pairing, login and app availability.");
            var tag = Convert.FromHexString(Encoding.ASCII.GetString(data, 0, 64));
            var payload = data[65..^1];
            byte[] authenticated = [.. Encoding.ASCII.GetBytes(nonce), .. payload];
            if (!CryptographicOperations.FixedTimeEquals(tag, HMACSHA256.HashData(key, authenticated))) throw new IOException("Guest identity mismatch.");
            return JsonSerializer.Deserialize<Dictionary<string, string>>(payload)!;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
