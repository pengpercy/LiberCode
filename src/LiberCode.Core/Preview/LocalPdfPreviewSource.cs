using System.Diagnostics;
using System.Security.Cryptography;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

public enum LocalPdfPreviewStatus
{
    Recognized, Unsupported, Missing, TooLarge, Disallowed, Unreadable, Changed, Opened, OpenFailed
}

public sealed class LocalPdfPreviewOffer
{
    internal LocalPdfPreviewOffer(string checkout, string path, string identity, string digest)
    {
        Checkout = checkout;
        FilePath = path;
        Identity = identity;
        Digest = digest;
    }

    public string Checkout { get; }
    public string FilePath { get; }
    internal string Identity { get; }
    internal string Digest { get; }
}

public sealed record LocalPdfPreviewResult(LocalPdfPreviewStatus Status, LocalPdfPreviewOffer? Offer = null);

/// <summary>
/// Classifies a bounded ordinary local PDF candidate. It does not parse PDF
/// objects, interpret active content, render, or launch anything on inspection.
/// </summary>
public static class LocalPdfPreviewSource
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    private const int MaximumFooterBytes = 1024;

    public static bool IsPdfCandidate(string path) =>
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public static async Task<LocalPdfPreviewResult> InspectAsync(string path, string checkout, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!IsPdfCandidate(path)) return new(LocalPdfPreviewStatus.Unsupported);
            if (!IsOrdinaryAbsolutePath(checkout) || !IsOrdinaryAbsolutePath(path))
                return new(LocalPdfPreviewStatus.Disallowed);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
            var file = Path.GetFullPath(path);
            if (!ProjectWorkspace.ContainsFolder(root, file) || ProjectWorkspace.PathComparer.Equals(root, file) ||
                !IsLocalMount(file) || !HasOrdinaryComponents(file))
                return new(LocalPdfPreviewStatus.Disallowed);
            var identity = await ReadRegularIdentityAsync(file, token).ConfigureAwait(false);
            if (identity is null) return new(LocalPdfPreviewStatus.Disallowed);
            var info = new FileInfo(file);
            var size = info.Length;
            var modified = info.LastWriteTimeUtc;
            if (size > MaximumBytes) return new(LocalPdfPreviewStatus.TooLarge);
            if (size < 15) return new(LocalPdfPreviewStatus.Unsupported);

            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length != size) return new(LocalPdfPreviewStatus.Changed);
            var bytes = new byte[(int)size];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (stream.ReadByte() != -1 || !HasOrdinaryComponents(file) ||
                identity != await ReadRegularIdentityAsync(file, token).ConfigureAwait(false) ||
                modified != File.GetLastWriteTimeUtc(file))
                return new(LocalPdfPreviewStatus.Changed);
            if (!LooksLikePdf(bytes)) return new(LocalPdfPreviewStatus.Unsupported);
            return new(LocalPdfPreviewStatus.Recognized,
                new(root, file, identity, Convert.ToHexString(SHA256.HashData(bytes))));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(LocalPdfPreviewStatus.Missing);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return new(LocalPdfPreviewStatus.Unreadable);
        }
    }

    /// <summary>
    /// Rechecks the exact reviewed content and scope immediately before asking
    /// the caller to hand it to the OS. An OS viewer opens by pathname; this
    /// observation is not an exclusive lock against later outside changes.
    /// </summary>
    public static async Task<LocalPdfPreviewStatus> RequestOpenAsync(LocalPdfPreviewOffer offer, string currentCheckout,
        Func<bool> isCurrent, Func<string, CancellationToken, Task<bool>> launch, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!isCurrent() || !ProjectWorkspace.PathComparer.Equals(offer.Checkout, currentCheckout))
            return LocalPdfPreviewStatus.Changed;
        var current = await InspectAsync(offer.FilePath, currentCheckout, token);
        if (!isCurrent() || current.Offer is not { } verified || verified.Identity != offer.Identity ||
            verified.Digest != offer.Digest)
            return LocalPdfPreviewStatus.Changed;
        token.ThrowIfCancellationRequested();
        try { return await launch(verified.FilePath, token) ? LocalPdfPreviewStatus.Opened : LocalPdfPreviewStatus.OpenFailed; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        { return LocalPdfPreviewStatus.OpenFailed; }
    }

    private static bool IsOrdinaryAbsolutePath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl) ||
            path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.Contains("://", StringComparison.Ordinal)) return false;
        var root = Path.GetPathRoot(path);
        return root is not null && !path[root.Length..].Contains(':');
    }

    internal static bool IsLocalMount(string path)
    {
        var containing = DriveInfo.GetDrives()
            .Where(drive => ProjectWorkspace.ContainsFolder(drive.Name, path))
            .OrderByDescending(drive => drive.Name.Length).FirstOrDefault();
        return containing?.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram;
    }

    internal static bool HasOrdinaryComponents(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var entry = root;
        var directoryFlags = File.GetAttributes(root);
        if ((directoryFlags & FileAttributes.ReparsePoint) != 0) return false;
        var pieces = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < pieces.Length; i++)
        {
            entry = Path.Combine(entry, pieces[i]);
            var attrs = File.GetAttributes(entry);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                attrs.HasFlag(FileAttributes.Directory) != (i < pieces.Length - 1)) return false;
        }
        return pieces.Length > 0;
    }

    internal static async Task<string?> ReadRegularIdentityAsync(string path, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
            return File.GetCreationTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return null;
        var start = new ProcessStartInfo("/usr/bin/stat");
        start.Environment["LC_ALL"] = "C";
        string[] args = OperatingSystem.IsMacOS() ? ["-f", "%d:%i:%HT", path] : ["-c", "%d:%i:%F", "--", path];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, token).ConfigureAwait(false);
        var fields = result.StdOut.TrimEnd('\r', '\n').Split(':');
        if (result.ExitCode != 0 || fields.Length != 3 ||
            fields[2].ToLowerInvariant() is not ("regular file" or "regular empty file") ||
            !fields.Take(2).All(value => value.Length != 0 && value.All(char.IsAsciiDigit))) return null;
        return fields[0] + ":" + fields[1];
    }

    private static bool LooksLikePdf(ReadOnlySpan<byte> bytes)
    {
        // Deliberately stricter than a MIME sniff; recognizable markers do
        // not guarantee a well-formed or trusted document.
        if (!bytes.StartsWith("%PDF-"u8) || bytes[5] is < (byte)'0' or > (byte)'9' ||
            bytes[6] != (byte)'.' || bytes[7] is < (byte)'0' or > (byte)'9' ||
            bytes[8] is not ((byte)'\n' or (byte)'\r')) return false;
        var footer = bytes[^Math.Min(bytes.Length, MaximumFooterBytes)..];
        var end = footer.Length;
        while (end > 0 && footer[end - 1] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0C)
            end--;
        return end > 5 && footer[..end].EndsWith("%%EOF"u8) &&
            footer[end - 6] is (byte)'\r' or (byte)'\n';
    }
}
