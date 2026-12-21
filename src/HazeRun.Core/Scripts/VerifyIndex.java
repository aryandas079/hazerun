import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.Base64;
import java.util.HexFormat;
import java.util.jar.JarFile;

// Verify only the exact bytes returned to HazeRun. Never load classes from the archive.
final class VerifyIndex {
    // https://f-droid.org/en/docs/Release_Channels_and_Signing_Keys/
    static final String SIGNER = "43238d512c1e5eb2d6569f4a3afbf5523418b82e0a3ed1552770abb9a9c9ccab";

    public static void main(String[] args) throws Exception {
        var source = new BufferedReader(new InputStreamReader(System.in));
        byte[] bytes = Base64.getDecoder().decode(source.readLine());
        if (bytes.length > 1048576) throw new SecurityException("Oversized index manifest");
        var path = Files.createTempFile("hazerun-index-", ".jar");
        try {
            Files.write(path, bytes);
            try (var jar = new JarFile(path.toFile(), true)) {
                if (jar.size() > 16 || jar.stream().anyMatch(e -> e.getSize() < 0 || e.getSize() > 1048576)
                        || jar.stream().filter(e -> e.getName().equals("entry.json")).count() != 1)
                    throw new SecurityException("Invalid index archive");
                var entry = jar.getJarEntry("entry.json");
                byte[] data;
                try (var stream = jar.getInputStream(entry)) {
                    data = stream.readNBytes(1048577);
                    if (data.length != entry.getSize() || stream.read() != -1)
                        throw new SecurityException("Invalid entry size");
                }
                var signers = entry.getCodeSigners();
                if (signers == null || signers.length != 1) throw new SecurityException("Expected one index signer");
                var cert = signers[0].getSignerCertPath().getCertificates().get(0);
                var fingerprint = MessageDigest.getInstance("SHA-256").digest(cert.getEncoded());
                if (!SIGNER.equals(HexFormat.of().formatHex(fingerprint)))
                    throw new SecurityException("Unrecognized F-Droid index signer");
                System.out.println(Base64.getEncoder().encodeToString(data));
            }
        } finally {
            Files.deleteIfExists(path);
        }
    }
}
