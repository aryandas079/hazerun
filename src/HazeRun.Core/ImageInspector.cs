using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace HazeRun.Core;

public record InspectedImage(
    string Path,
    string Format,
    string Family,
    string Arch,
    bool Bootable,
    string Firmware,
    string Backend,
    Limits Recommended,
    string? Warning = null);

public static class ImageInspector
{
    public static readonly string[] SupportedExtensions =
        [".iso", ".img", ".raw", ".qcow2", ".vhd", ".vhdx", ".vmdk", ".ova", ".ovf"];

    public static InspectedImage Inspect(string path, string requestedFamily)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException("Select an existing local installation image.");

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
            throw new InvalidDataException($"Unsupported format '{ext}'. Supported: {string.Join(", ", SupportedExtensions)}.");

        var file = new FileInfo(path);
        if (file.Length < 512)
            throw new InvalidDataException("The selected file is too small to be a valid OS image.");

        var name = Path.GetFileName(path).ToLowerInvariant();
        if (name.Contains("ota") || name.Contains("firmware") && name.Contains("pixel"))
            throw new InvalidDataException("Smartphone OTA packages cannot run directly as a virtual machine disk.");

        var arch = DetectArch(name);
        var family = requestedFamily is "Linux" or "Android" or "Windows" ? requestedFamily : DetectFamily(name);

        using var stream = File.OpenRead(path);
        var head = new byte[Math.Min(1024, file.Length)];
        stream.ReadExactly(head);

        string format;
        bool bootable;
        string? warning = null;

        switch (ext)
        {
            case ".iso":
                format = "ISO";
                bootable = HasIsoSignature(stream);
                if (!bootable)
                    throw new InvalidDataException("No ISO 9660 or UDF signature found. The ISO may be corrupted or incomplete.");
                break;

            case ".qcow2":
                format = "QCOW2";
                if (head.Length < 104 || !head.AsSpan(0, 4).SequenceEqual(new byte[] { 81, 70, 73, 251 }))
                    throw new InvalidDataException("Invalid QCOW2 header.");
                if (head[7] is not (2 or 3) || head.AsSpan(8, 12).IndexOfAnyExcept((byte)0) >= 0 ||
                    (head[7] == 3 && (head[79] & 4) != 0))
                    throw new InvalidDataException("QCOW2 images with external backing files or data files are blocked for safety.");
                bootable = true;
                break;

            case ".vhdx":
                format = "VHDX";
                if (!Encoding.ASCII.GetString(head, 0, 8).Equals("vhdxfile", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid VHDX header signature.");
                bootable = true;
                break;

            case ".vhd":
                format = "VHD";
                if (!HasVhdFooter(stream))
                    throw new InvalidDataException("Invalid VHD footer signature.");
                bootable = true;
                break;

            case ".vmdk":
                format = "VMDK";
                var isSparse = Encoding.ASCII.GetString(head, 0, 4) == "KDMV";
                var isDesc = Encoding.ASCII.GetString(head, 0, Math.Min(head.Length, 32)).Contains("# Disk DescriptorFile", StringComparison.OrdinalIgnoreCase);
                if (!isSparse && !isDesc)
                    throw new InvalidDataException("Invalid VMDK header.");
                bootable = true;
                warning = "VMDK images are converted or verified before launch in QEMU.";
                break;

            case ".ova":
                format = "OVA";
                if (!HasTarSignature(stream))
                    throw new InvalidDataException("Invalid OVA archive header.");
                bootable = true;
                warning = "OVA appliances require extraction and inspection before boot.";
                break;

            case ".ovf":
                format = "OVF";
                ValidateOvf(path);
                bootable = true;
                warning = "OVF descriptors require their referenced disk files to be present and verified.";
                break;

            default: // .img / .raw
                format = IsAndroidSparseOrExt4(stream, head) ? "Android System Image" : ext == ".raw" ? "RAW" : "IMG";
                bootable = format == "Android System Image" || HasBootSectorOrGpt(stream, head);
                if (!bootable)
                    warning = "No MBR/GPT boot sector detected. Verify this image is bootable before launching.";
                break;
        }

        if (format == "Android System Image" || name == "system.img")
        {
            family = "Android";
            if (!name.Contains("system"))
                warning ??= "Ensure this is a compatible x86_64/arm64 Android Emulator system image, not a phone partition dump.";
        }

        var isWin11 = family == "Windows" && (name.Contains("win11") || name.Contains("windows11") || name.Contains("windows-11") || name.Contains("server2025"));
        var firmware = isWin11 ? "UEFI + Secure Boot + TPM 2.0" : family == "Android" ? "Android Emulator" : "BIOS / UEFI";
        var backend = family == "Android" && format == "Android System Image"
            ? "Android Emulator"
            : isWin11 ? "Hyper-V" : "QEMU";

        var recommended = family switch
        {
            "Windows" => new Limits(4096, 2, 64),
            "Android" => new Limits(3072, 2, 16),
            _ => new Limits(2048, 2, 24)
        };

        return new(path, format, family, arch, bootable, firmware, backend, recommended, warning);
    }

    static string DetectArch(string lowerName)
    {
        if (lowerName.Contains("arm64") || lowerName.Contains("aarch64")) return "arm64";
        if (lowerName.Contains("i386") || lowerName.Contains("i686") || lowerName.Contains("32bit") || Regex.IsMatch(lowerName, @"(^|[^a-z0-9])x86([^_0-9]|$)")) return "x86";
        if (lowerName.Contains("amd64") || lowerName.Contains("x86_64") || lowerName.Contains("x64") || lowerName.Contains("64bit")) return "x86_64";
        return "x86_64";
    }

    static string DetectFamily(string lowerName)
    {
        if (lowerName.Contains("win") || lowerName.Contains("server20")) return "Windows";
        if (lowerName.Contains("android") || lowerName.Contains("bliss") || lowerName == "system.img") return "Android";
        return "Linux";
    }

    static bool HasIsoSignature(FileStream s)
    {
        Span<byte> magic = stackalloc byte[5];
        for (int n = 16; n < 32; n++)
        {
            long pos = n * 2048L + 1;
            if (pos + 5 > s.Length) break;
            s.Position = pos;
            if (s.Read(magic) == 5 && (magic.SequenceEqual("CD001"u8) || magic.SequenceEqual("BEA01"u8))) return true;
        }
        return false;
    }

    static bool HasVhdFooter(FileStream s)
    {
        if (s.Length < 512) return false;
        Span<byte> cookie = stackalloc byte[8];
        s.Position = s.Length - 512;
        return s.Read(cookie) == 8 && cookie.SequenceEqual("conectix"u8);
    }

    static bool HasTarSignature(FileStream s)
    {
        if (s.Length < 265) return false;
        Span<byte> ustar = stackalloc byte[5];
        s.Position = 257;
        return s.Read(ustar) == 5 && ustar.SequenceEqual("ustar"u8);
    }

    static bool HasBootSectorOrGpt(FileStream s, byte[] head)
    {
        if (head.Length >= 512 && head[510] == 0x55 && head[511] == 0xAA) return true;
        if (s.Length >= 520)
        {
            Span<byte> gpt = stackalloc byte[8];
            s.Position = 512;
            if (s.Read(gpt) == 8 && gpt.SequenceEqual("EFI PART"u8)) return true;
        }
        return false;
    }

    static bool IsAndroidSparseOrExt4(FileStream s, byte[] head)
    {
        // Android sparse image magic: 0xED26FF3A (little endian)
        if (head.Length >= 4 && head[0] == 0x3A && head[1] == 0xFF && head[2] == 0x26 && head[3] == 0xED) return true;
        // ext2/3/4 superblock magic at offset 1080: 0xEF53 (little endian)
        if (s.Length >= 1082)
        {
            Span<byte> magic = stackalloc byte[2];
            s.Position = 1080;
            if (s.Read(magic) == 2 && magic[0] == 0x53 && magic[1] == 0xEF) return true;
        }
        return false;
    }

    static void ValidateOvf(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 4_000_000
        });
        var doc = XDocument.Load(reader);
        if (doc.Root?.Name.LocalName != "Envelope")
            throw new InvalidDataException("OVF descriptor is missing the root Envelope element.");
    }
}
