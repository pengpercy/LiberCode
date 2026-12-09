using System.Diagnostics.CodeAnalysis;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Orchestration;

/// <summary>Safely resolves and validates local raster images referenced from chat Markdown.</summary>
public static class LocalMarkdownImage
{
    public const int MaximumBytes = 20 * 1024 * 1024;

    public static string? ResolveLocalPath(string? rawTarget, string? workspaceDirectory = null)
    {
        var target = ExtractDestination(rawTarget);
        if (target.Length == 0) return null;

        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile) return null;
            target = uri.LocalPath;
        }
        else if (target.Contains("://", StringComparison.Ordinal))
        {
            return null;
        }

        if (target.StartsWith("//", StringComparison.Ordinal) || target.StartsWith("\\\\", StringComparison.Ordinal))
            return null;

        if (ResolveCandidate(target, workspaceDirectory) is { } direct && File.Exists(direct))
            return direct;

        if (target.Contains('%', StringComparison.Ordinal))
        {
            try
            {
                var unescaped = Uri.UnescapeDataString(target);
                if (!string.Equals(unescaped, target, StringComparison.Ordinal) &&
                    ResolveCandidate(unescaped, workspaceDirectory) is { } decoded && File.Exists(decoded))
                    return decoded;
            }
            catch (UriFormatException) { }
        }

        return ResolveCandidate(target, workspaceDirectory);
    }

    /// <summary>Checks lexical containment without opening or probing any raw Markdown destination.</summary>
    public static bool TargetsManagedRoot(string? rawTarget, string? workspaceDirectory, string? managedRoot)
    {
        if (string.IsNullOrWhiteSpace(managedRoot) || !Path.IsPathFullyQualified(managedRoot)) return false;
        var target = ExtractDestination(rawTarget);
        if (target.Length == 0) return false;
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile || uri.IsUnc) return false;
            target = uri.LocalPath;
        }

        return Contained(target) || target.Contains('%', StringComparison.Ordinal) &&
            Contained(Uri.UnescapeDataString(target));

        bool Contained(string value) => ResolveCandidate(value, workspaceDirectory) is { } candidate &&
            ProjectWorkspace.ContainsFolder(managedRoot, candidate);
    }

    /// <summary>Opens a verified local raster image (PNG, JPEG, GIF, WebP, BMP). Caller owns the stream.</summary>
    public static bool TryOpenRaster(string? rawTarget, string? workspaceDirectory,
        [NotNullWhen(true)] out FileStream? image, out string? resolvedPath)
    {
        image = null;
        resolvedPath = ResolveLocalPath(rawTarget, workspaceDirectory);
        if (resolvedPath is null) return false;

        FileStream? opened = null;
        try
        {
            var attributes = File.GetAttributes(resolvedPath);
            if ((attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
                return false;

            opened = File.OpenRead(resolvedPath);
            if (opened.Length is < 12 or > MaximumBytes) return false;

            Span<byte> header = stackalloc byte[12];
            opened.ReadExactly(header);
            if (!IsSupportedRasterHeader(header)) return false;

            opened.Position = 0;
            image = opened;
            opened = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            opened?.Dispose();
        }
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool IsSupportedRasterHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 12) return false;
        // PNG
        if (header[..8].SequenceEqual(PngSignature)) return true;
        // JPEG
        if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) return true;
        // GIF87a / GIF89a
        if (header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8)) return true;
        // WebP
        if (header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8)) return true;
        // BMP
        if (header[0] == (byte)'B' && header[1] == (byte)'M') return true;
        return false;
    }

    private static string ExtractDestination(string? rawTarget)
    {
        if (string.IsNullOrWhiteSpace(rawTarget)) return "";
        var span = rawTarget.AsSpan().Trim();
        if (span.Length >= 2 && span[0] == '<')
        {
            var close = span.IndexOf('>');
            if (close > 1) return span[1..close].Trim().ToString();
        }

        // Strip optional trailing Markdown title ("..." or '...') separated by whitespace.
        for (var i = 0; i < span.Length - 1; i++)
        {
            if (char.IsWhiteSpace(span[i]))
            {
                var rest = span[(i + 1)..].TrimStart();
                if (rest.Length >= 2 && ((rest[0] == '"' && rest[^1] == '"') || (rest[0] == '\'' && rest[^1] == '\'')))
                    return span[..i].Trim().ToString();
            }
        }
        return span.ToString();
    }

    private static string? ResolveCandidate(string path, string? workspaceDirectory)
    {
        try
        {
            if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(home)) return null;
                return Path.GetFullPath(Path.Combine(home, path[2..]));
            }
            if (Path.IsPathFullyQualified(path))
                return Path.GetFullPath(path);
            if (!string.IsNullOrWhiteSpace(workspaceDirectory) && Path.IsPathFullyQualified(workspaceDirectory))
                return Path.GetFullPath(Path.Combine(workspaceDirectory, path));
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
