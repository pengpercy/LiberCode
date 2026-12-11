using System.Diagnostics.CodeAnalysis;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public enum SentAttachmentKind { File, Image, Audio }

public enum SentAttachmentStatus
{
    Available,
    Missing,
    Unavailable,
    NotLocalSnapshot
}

public sealed record SentAttachmentInfo(SentAttachmentStatus Status, string? LocalPath, long? SizeBytes,
    string? TypeLabel, bool CanPreviewImage);

/// <summary>Read-only inspection of the app's sent-attachment store. Never resolves network resources.</summary>
public static class SentAttachmentPresentation
{
    public const int MaximumPreviewBytes = 10 * 1024 * 1024;

    // Same projection for cards, in-thread find and sidebar result navigation.
    public static IReadOnlyList<MessageAttachment> DisplayedRecords(IReadOnlyList<MessageAttachment>? attachments)
    {
        if (attachments is null || attachments.Count == 0) return [];
        if (attachments.Count == 1) return attachments;
        HashSet<MessageAttachment>? seenImages = null;
        List<MessageAttachment>? projected = null;
        for (var i = 0; i < attachments.Count; i++)
        {
            var item = attachments[i];
            var image = Classify(item.MimeType) == SentAttachmentKind.Image ||
                AttachmentImagePolicy.IsSvgPreviewHint(item.Name, item.MimeType);
            if (image && !(seenImages ??= []).Add(item))
            {
                projected ??= attachments.Take(i).ToList();
                continue;
            }
            projected?.Add(item);
        }
        return projected ?? attachments;
    }

    // Presentation only. The declared MIME neither authorizes reading a path
    // nor proves that a decoder can open the attachment.
    public static SentAttachmentKind Classify(string? mime)
    {
        if (string.IsNullOrWhiteSpace(mime)) return SentAttachmentKind.File;
        var type = mime.AsSpan();
        if (type.IndexOf(';') is var parameters && parameters >= 0) type = type[..parameters];
        type = type.Trim();
        var separator = type.IndexOf('/');
        if (separator < 0 || separator == type.Length - 1) return SentAttachmentKind.File;
        foreach (var character in type[(separator + 1)..])
            if (!(char.IsAsciiLetterOrDigit(character) || character is '+' or '.' or '-' or '_'))
                return SentAttachmentKind.File;
        var top = type[..separator];
        return top.Equals("image", StringComparison.OrdinalIgnoreCase) ? SentAttachmentKind.Image
            : top.Equals("audio", StringComparison.OrdinalIgnoreCase) ? SentAttachmentKind.Audio : SentAttachmentKind.File;
    }

    public static SentAttachmentInfo Inspect(MessageAttachment attachment, string snapshotRoot)
    {
        var extension = Path.GetExtension(attachment.Name ?? "").AsSpan();
        var label = extension.Length is >= 2 and <= 9 && IsFileType(extension[1..])
            ? extension[1..].ToString().ToUpperInvariant() : null;
        SentAttachmentInfo Unavailable(SentAttachmentStatus reason) => new(reason, null, null, label, false);

        if (!IsLocalAbsolutePath(snapshotRoot) || !IsLocalAbsolutePath(attachment.FilePath))
            return Unavailable(SentAttachmentStatus.NotLocalSnapshot);

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(snapshotRoot));
            var path = Path.GetFullPath(attachment.FilePath);
            // PersistAsync stores <root>/<SHA-256>/<safe name>. A history record
            // can contain a path from another device, but cannot widen this root.
            var folder = Path.GetDirectoryName(path);
            if (folder is null || Path.GetDirectoryName(folder) is not { } owner ||
                !string.Equals(owner, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                Path.GetFileName(folder) is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit) ||
                !string.Equals(path, attachment.FilePath, StringComparison.Ordinal) ||
                !IsPlainFilename(Path.GetFileName(path)))
                return Unavailable(SentAttachmentStatus.NotLocalSnapshot);
            foreach (var directory in new[] { root, folder })
            {
                var flags = File.GetAttributes(directory);
                if ((flags & FileAttributes.ReparsePoint) != 0)
                    return Unavailable(SentAttachmentStatus.NotLocalSnapshot);
                if ((flags & FileAttributes.Directory) == 0)
                    return Unavailable(SentAttachmentStatus.Unavailable);
            }

            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return Unavailable(SentAttachmentStatus.NotLocalSnapshot);
            if ((attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
                return Unavailable(SentAttachmentStatus.Unavailable);
            var size = new FileInfo(path).Length;
            if (attachment.VerifiedSizeBytes is { } expected && size != expected)
                return Unavailable(SentAttachmentStatus.Unavailable);
            return new(SentAttachmentStatus.Available, path, size, label, IsRasterMime(attachment.MimeType) &&
                size is >= 12 and <= MaximumPreviewBytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Unavailable(SentAttachmentStatus.Missing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Unavailable(SentAttachmentStatus.Unavailable);
        }
    }

    /// <summary>Opens the allowlisted image snapshot locally. Caller owns the returned stream.</summary>
    public static bool TryOpenRaster(MessageAttachment attachment, string snapshotRoot,
        [NotNullWhen(true)] out FileStream? image)
    {
        image = null;
        if (Inspect(attachment, snapshotRoot) is not { CanPreviewImage: true, LocalPath: { } path })
            return false;
        FileStream? opened = null;
        try
        {
            opened = File.OpenRead(path);
            var size = opened.Length;
            if (size is < 12 or > MaximumPreviewBytes ||
                (attachment.VerifiedSizeBytes is { } expected && size != expected)) return false;
            Span<byte> header = stackalloc byte[12];
            opened.ReadExactly(header);
            if (!MatchesRasterMime(header, attachment.MimeType)) return false;
            opened.Position = 0;
            image = opened;
            opened = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally { opened?.Dispose(); }
    }

    private static bool IsLocalAbsolutePath(string? path) => !string.IsNullOrWhiteSpace(path) &&
        !path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith("\\\\", StringComparison.Ordinal) &&
        Path.IsPathFullyQualified(path);

    private static bool IsPlainFilename(string name) => name.Length > 0 && name is not ("." or "..") &&
        !name.Contains(':') && !name.Contains('\\') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsFileType(ReadOnlySpan<char> type)
    {
        foreach (var character in type)
            if (!char.IsAsciiLetterOrDigit(character)) return false;
        return true;
    }

    private static bool IsRasterMime(string? mime) => mime is "image/png" or "image/jpeg" or "image/gif" or "image/webp";

    private static bool MatchesRasterMime(ReadOnlySpan<byte> header, string? mime) => mime switch
    {
        "image/png" => header.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        "image/jpeg" => header[0] == 0xff && header[1] == 0xd8 && header[2] == 0xff,
        "image/gif" => header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8),
        "image/webp" => header.StartsWith("RIFF"u8) && header[8..].StartsWith("WEBP"u8),
        _ => false
    };

}
