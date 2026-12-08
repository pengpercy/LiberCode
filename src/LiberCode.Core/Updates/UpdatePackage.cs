using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace LiberCode.Core.Updates;

public enum UpdatePackageKind { MacDiskImage, MacPortable, LinuxAppImage, LinuxDebian, LinuxRpm, WindowsPortable }

/// <summary>Package identity from the repository's packaging contracts. Format checks do not
/// substitute for signature verification, nor authorize executing a downloaded program.</summary>
public readonly record struct UpdatePackage(UpdatePackageKind Kind, Architecture Cpu, bool Windows7 = false)
{
    public static UpdatePackage? ForRelease(Version version, string name)
    {
        foreach (var (rid, elf, deb, arch) in new[]
        {
            ("x64", "x86_64", "amd64", Architecture.X64),
            ("arm64", "aarch64", "arm64", Architecture.Arm64)
        })
        {
            if (name == $"LiberCode_{version}.osx-{rid}.dmg") return new(UpdatePackageKind.MacDiskImage, arch);
            if (name == $"LiberCode_{version}.osx-{rid}.zip") return new(UpdatePackageKind.MacPortable, arch);
            if (name == $"LiberCode_{version}.win-{rid}.zip") return new(UpdatePackageKind.WindowsPortable, arch);
            if (name == $"LiberCode-{version}.linux.{elf}.AppImage") return new(UpdatePackageKind.LinuxAppImage, arch);
            if (name == $"LiberCode_{version}-1_{deb}.deb") return new(UpdatePackageKind.LinuxDebian, arch);
            if (name == $"LiberCode-{version}-1.{elf}.rpm") return new(UpdatePackageKind.LinuxRpm, arch);
        }
        return name == $"LiberCode_{version}.win7-x64.zip"
            ? new(UpdatePackageKind.WindowsPortable, Architecture.X64, Windows7: true) : null;
    }

    public bool MatchesCurrentPlatform() => Cpu == RuntimeInformation.ProcessArchitecture && Kind switch
    {
        UpdatePackageKind.MacDiskImage or UpdatePackageKind.MacPortable => OperatingSystem.IsMacOS(),
        UpdatePackageKind.LinuxAppImage or UpdatePackageKind.LinuxDebian or UpdatePackageKind.LinuxRpm => OperatingSystem.IsLinux(),
        UpdatePackageKind.WindowsPortable => OperatingSystem.IsWindows() &&
            Windows7 != OperatingSystem.IsWindowsVersionAtLeast(10),
        _ => false
    };

    internal bool MatchesContainer(Stream file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        file.Position = 0;
        try
        {
            return Kind switch
            {
                UpdatePackageKind.LinuxAppImage => IsType2AppImage(file),
                UpdatePackageKind.LinuxDebian => IsDebianArchive(file),
                UpdatePackageKind.LinuxRpm => IsRpm(file),
                UpdatePackageKind.WindowsPortable => IsWindowsArchive(file, ct),
                // The existing macOS installer independently validates its mounted
                // bundle, version, architecture and signature. ZIP remains manual only.
                UpdatePackageKind.MacDiskImage or UpdatePackageKind.MacPortable => true,
                _ => false
            };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException) { return false; }
    }

    private bool IsType2AppImage(Stream file)
    {
        Span<byte> header = stackalloc byte[64];
        if (file.ReadAtLeast(header, header.Length, false) != header.Length) return false;
        var machine = BinaryPrimitives.ReadUInt16LittleEndian(header[18..]);
        return header[..4].SequenceEqual("\u007fELF"u8) && header[4] == 2 && header[5] == 1 && header[6] == 1 &&
            header[8] == (byte)'A' && header[9] == (byte)'I' && header[10] == 2 &&
            machine == (Cpu == Architecture.Arm64 ? 0xb7 : 0x3e) &&
            BinaryPrimitives.ReadUInt16LittleEndian(header[52..]) == 64;
    }

    private static bool IsDebianArchive(Stream file)
    {
        Span<byte> prefix = stackalloc byte[72];
        return file.ReadAtLeast(prefix, prefix.Length, false) == prefix.Length &&
            prefix[..8].SequenceEqual("!<arch>\n"u8) &&
            (prefix.Slice(8, 16).SequenceEqual("debian-binary   "u8) ||
                prefix.Slice(8, 16).SequenceEqual("debian-binary/  "u8)) &&
            prefix.Slice(56, 10).SequenceEqual("4         "u8) &&
            prefix.Slice(66, 2).SequenceEqual("`\n"u8) && prefix[68..].SequenceEqual("2.0\n"u8);
    }

    private static bool IsRpm(Stream file)
    {
        Span<byte> prefix = stackalloc byte[4];
        return file.ReadAtLeast(prefix, prefix.Length, false) == prefix.Length &&
            prefix.SequenceEqual(new byte[] { 0xed, 0xab, 0xee, 0xdb });
    }

    private bool IsWindowsArchive(Stream file, CancellationToken ct)
    {
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count is < 1 or > 2_000) return false;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? executable = null;
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName;
            // Compress-Archive wraps the release in one LiberCode directory. Do
            // not extract it here or tolerate ambiguous/malicious Windows names.
            var parts = name.TrimEnd('/').Split('/');
            if (parts[0] != "LiberCode" || parts.Any(IsAmbiguousWindowsComponent) ||
                !paths.Add(name.TrimEnd('/')) || ((uint)entry.ExternalAttributes >> 16 & 0xf000) == 0xa000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                return false;
            if (entry.Length < 0 || entry.Length > 1024L * 1024 * 1024 - expanded) return false;
            expanded += entry.Length;
            if (name == "LiberCode/LiberCode.exe") executable = entry;
        }
        if (executable is null) return false;
        using var pe = executable.Open();
        Span<byte> header = stackalloc byte[64];
        if (pe.ReadAtLeast(header, header.Length, false) != header.Length ||
            !header[..2].SequenceEqual("MZ"u8)) return false;
        var offset = BinaryPrimitives.ReadInt32LittleEndian(header[60..]);
        if (offset < header.Length || offset > 64 * 1024) return false;
        Span<byte> scratch = stackalloc byte[256];
        for (var skip = offset - header.Length; skip > 0;)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = scratch[..Math.Min(skip, scratch.Length)];
            if (pe.ReadAtLeast(chunk, chunk.Length, false) != chunk.Length) return false;
            skip -= chunk.Length;
        }
        Span<byte> signature = stackalloc byte[26];
        return pe.ReadAtLeast(signature, signature.Length, false) == signature.Length &&
            signature[..4].SequenceEqual("PE\0\0"u8) &&
            BinaryPrimitives.ReadUInt16LittleEndian(signature[4..]) == (Cpu == Architecture.Arm64 ? 0xaa64 : 0x8664) &&
            BinaryPrimitives.ReadUInt16LittleEndian(signature[24..]) == 0x20b;
    }

    private static bool IsAmbiguousWindowsComponent(string value)
    {
        if (value.Length == 0 || value is "." or ".." || value.EndsWith(' ') || value.EndsWith('.') ||
            value.Any(c => char.IsControl(c) || c is '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*'))
            return true;
        var stem = value.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                (stem[3] is >= '1' and <= '9' or '¹' or '²' or '³');
    }
}
