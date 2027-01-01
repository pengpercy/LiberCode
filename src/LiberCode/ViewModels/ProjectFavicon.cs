using System.Buffers.Binary;
using LiberCode.Core.Projects;
using LiberCode.Core.Preview;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Svg;
using Svg.Model;
using Svg.Skia;

namespace LiberCode.ViewModels;

internal static partial class ProjectFavicon
{
    internal static readonly string[] Extensions =
        [".avif", ".bmp", ".gif", ".ico", ".heic", ".heif", ".jpeg", ".jpg", ".png", ".svg", ".tif", ".tiff", ".webp", ".icns"];

    private static readonly string[] Candidates =
    [
        "favicon.svg", "favicon.ico", "favicon.png", "public/favicon.svg", "public/favicon.ico", "public/favicon.png",
        "app/favicon.ico", "app/favicon.png", "app/icon.svg", "app/icon.png", "app/icon.ico", "src/favicon.ico", "src/favicon.svg",
        "src/app/favicon.ico", "src/app/icon.svg", "src/app/icon.png", "assets/icon.svg", "assets/icon.png", "assets/logo.svg",
        "assets/logo.png", ".idea/icon.svg", "Resources/AppIcon.icns", "AppIcon.icns"
    ];

    private const string InlinePngPrefix = "data:image/png;base64,";
    private const int InlinePngUrlLimit = 8_192;

    private static readonly string[] IconSources =
        ["index.html", "public/index.html", "app/routes/__root.tsx", "src/routes/__root.tsx", "app/root.tsx", "src/root.tsx", "src/index.html"];

    internal static bool IsImagePath(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    internal static string? WorkspaceImagePath(string root, string relativePath)
    {
        if (!Path.IsPathFullyQualified(root) || Path.IsPathRooted(relativePath))
            return null;
        try
        {
            var candidate = Path.GetFullPath(relativePath, root);
            var relative = Path.GetRelativePath(root, candidate);
            return relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                Path.IsPathRooted(relative) ? null : candidate;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static ProjectIconAppearance? ReadFile(string root, string path)
    {
        var fullPath = Path.IsPathFullyQualified(path) ? path : WorkspaceImagePath(root, path);
        return fullPath is not null && TryLoad(fullPath) is { } bitmap
            ? new(ProjectIconKind.File, path) { Image = bitmap }
            : null;
    }

    internal static ProjectIconAppearance? FindAutomatic(string root)
    {
        if (!Directory.Exists(root) || !Path.IsPathFullyQualified(root))
            return null;
        foreach (var candidate in ConfiguredIcon(root))
            if (LoadWorkspaceIcon(root, candidate) is { } configured) return configured;
        foreach (var candidate in Candidates)
            if (LoadWorkspaceIcon(root, candidate, rootColorVariants: candidate == "favicon.svg") is { } existing)
                return existing;
        foreach (var declaration in DeclaredIcons(root))
        {
            var icon = declaration.StartsWith(InlinePngPrefix, StringComparison.Ordinal)
                ? LoadInlinePng(declaration)
                : declaration.StartsWith(ProjectInlinePercentPng.Prefix, StringComparison.Ordinal)
                    ? LoadInlinePercentPng(declaration)
                    : LoadWorkspaceIcon(root, declaration);
            if (icon is not null) return icon;
        }
        return LoadWorkspaceIcon(root, "web/favicon.png");
    }

    private static ProjectIconAppearance? LoadWorkspaceIcon(string root, string candidate, bool rootColorVariants = false)
    {
        if (WorkspaceImagePath(root, candidate) is not { } path) return null;
        // Only the existing conventional root automatic SVG reaches this
        // branch. Configured, declared, picker and custom files keep their
        // previous path and decoder, even if named favicon.svg.
        if (rootColorVariants) return TryLoadAutomaticRootFavicon(path, candidate);
        return TryLoad(path) is { } bitmap ? new(ProjectIconKind.File, candidate) { Image = bitmap } : null;
    }

    private static ProjectIconAppearance? TryLoadAutomaticRootFavicon(string path, string candidate)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var input = File.OpenRead(path);
            if (input.Length is 0 or > 16 * 1024 * 1024) return null;
            if (TryLoadRootColorPair(input, candidate) is { } pair) return pair;
            // The existing original decoder receives the same already
            // opened file, never a reopened pathname or a new source.
            // Retain the existing size bound if it changed during capture.
            if (input.Length is 0 or > 16 * 1024 * 1024) return null;
            input.Position = 0;
            return LoadOpenedImage(input, ".svg") is { } bitmap
                ? new(ProjectIconKind.File, candidate) { Image = bitmap } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   InvalidOperationException or System.Xml.XmlException or FormatException or NotSupportedException)
        {
            return null;
        }
    }

    private static ProjectIconAppearance? TryLoadRootColorPair(Stream input, string candidate)
    {
        Bitmap? light = null;
        Bitmap? dark = null;
        var published = false;
        try
        {
            var size = input.Length;
            if (size is <= 0 or > ProjectFaviconRootColorVariants.MaximumBytes) return null;
            var bytes = new byte[(int)size];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1 || input.Length != size ||
                !ProjectFaviconRootColorVariants.TryPrepare(bytes, out var lightBytes, out var darkBytes)) return null;
            using var lightInput = new MemoryStream(lightBytes, writable: false);
            using var darkInput = new MemoryStream(darkBytes, writable: false);
            light = LoadOpenedImage(lightInput, ".svg");
            if (light is null) return null;
            dark = LoadOpenedImage(darkInput, ".svg");
            if (dark is null) return null;
            var result = new ProjectIconAppearance(ProjectIconKind.File, candidate) { Image = light, DarkImage = dark };
            published = true;
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   InvalidOperationException or System.Xml.XmlException or FormatException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            // A failed second variant must not retain the first thumbnail.
            // On success the pair belongs to one cached appearance, not an
            // individual badge or a per-theme renderer.
            if (!published)
            {
                light?.Dispose();
                dark?.Dispose();
            }
        }
    }

    private static ProjectIconAppearance? LoadInlinePng(string declaration)
    {
        if (declaration.Length > InlinePngUrlLimit) return null;
        var payload = declaration.AsSpan(InlinePngPrefix.Length);
        if (payload.IsEmpty || (payload.Length & 3) != 0) return null;
        foreach (var c in payload)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return null;
        var data = new byte[payload.Length / 4 * 3];
        if (!Convert.TryFromBase64Chars(payload, data, out var length) || length == 0) return null;
        return RenderInlinePng(data, length);
    }

    private static ProjectIconAppearance? LoadInlinePercentPng(string declaration) =>
        ProjectInlinePercentPng.TryPrepare(declaration, out var canonical)
            ? RenderInlinePng(canonical.ToArray(), canonical.Length) : null;

    private static ProjectIconAppearance? RenderInlinePng(byte[] data, int length)
    {
        try
        {
            // The data URL is never stored or fetched. Decode a bounded
            // actual PNG and retain only its small rendered badge.
            using var input = new MemoryStream(data, 0, length, writable: false);
            using var thumbnail = ReadRaster(input, inlinePng: true);
            using var encoded = thumbnail?.Encode(SKEncodedImageFormat.Png, 100);
            if (encoded is null) return null;
            using var stream = encoded.AsStream();
            return new(ProjectIconKind.Image, "inline-png") { Image = new Bitmap(stream) };
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static string[] ConfiguredIcon(string root) =>
        ProjectFileResult.Read(root).File?.IconPath?.Trim() is { Length: > 0 and <= 512 } path ? [path] : [];

    private static IEnumerable<string> DeclaredIcons(string root)
    {
        foreach (var sourcePath in IconSources)
        {
            if (ReadSource(Path.Combine(root, sourcePath)) is not { } source) continue;
            var links = LinkTag().Matches(source).Select(match =>
            {
                var attributes = HtmlAttribute().Matches(match.Value[5..]).Cast<Match>();
                var rel = attributes.FirstOrDefault(attribute => attribute.Groups[1].Value.Equals("rel", StringComparison.OrdinalIgnoreCase));
                var href = attributes.FirstOrDefault(attribute => attribute.Groups[1].Value.Equals("href", StringComparison.OrdinalIgnoreCase));
                var value = AttributeValue(href);
                if (value.Trim().StartsWith(ProjectInlinePercentPng.Prefix, StringComparison.Ordinal) &&
                    (attributes.Count(attribute => attribute.Groups[1].Value.Equals("rel", StringComparison.OrdinalIgnoreCase)) != 1 ||
                     attributes.Count(attribute => attribute.Groups[1].Value.Equals("href", StringComparison.OrdinalIgnoreCase)) != 1))
                    return ""; // The new literal percent spelling requires an unambiguous declaration.
                return AttributeValue(rel).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("icon", StringComparer.OrdinalIgnoreCase)
                    ? value : "";
            });
            var inlineAllowed = sourcePath.EndsWith(".html", StringComparison.Ordinal);
            var declarations = links.Select(value => (Value: value, InlinePng: inlineAllowed))
                .Concat(ObjectIcon().Matches(source).Select(match => (Value: match.Groups[1].Value, InlinePng: false)));
            foreach (var (value, inlinePng) in declarations)
            {
                var declared = value.Trim();
                if (declared.StartsWith(InlinePngPrefix, StringComparison.Ordinal))
                {
                    if (inlinePng && declared.Length <= InlinePngUrlLimit) yield return declared;
                    continue;
                }
                if (declared.StartsWith(ProjectInlinePercentPng.Prefix, StringComparison.Ordinal))
                {
                    // Unlike a relative path, this exact literal byte spelling
                    // cannot be trimmed or decoded by a permissive URI parser.
                    if (inlinePng && value == declared && declared.Length <= ProjectInlinePercentPng.MaximumUrlLength)
                        yield return declared;
                    continue;
                }
                var href = declared.Split(['?', '#'], 2)[0].Trim();
                if (href.Length is 0 or > 1024 || href.StartsWith("//", StringComparison.Ordinal) ||
                    href.StartsWith('{') || UrlScheme().IsMatch(href))
                    continue;
                var path = Uri.UnescapeDataString(href.TrimStart('/'));
                // A declaration is not a URI or a file picker. Apply the
                // local-image rule to the decoded path, not only the source spelling.
                if (path.Length == 0 || path[0] is '/' or '{' || path.Contains(':') || path.Contains('\\') ||
                    path.Any(char.IsControl) || path.Split('/').Any(part => part.Length == 0 || part == "..") ||
                    !IsImagePath(path)) continue;
                yield return "public/" + path;
                yield return path;
            }
        }
    }

    private static string AttributeValue(Match? match) => match is null ? "" :
        match.Groups.Cast<Group>().Skip(2).FirstOrDefault(group => group.Success)?.Value ?? "";

    private static string? ReadSource(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            using var reader = new StreamReader(stream);
            var buffer = new char[128 * 1024];
            return new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static Bitmap? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var input = File.OpenRead(path);
            if (input.Length is 0 or > 16 * 1024 * 1024) return null;
            return LoadOpenedImage(input, Path.GetExtension(path).ToLowerInvariant());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   InvalidOperationException or System.Xml.XmlException or FormatException or NotSupportedException)
        {
            return null;
        }
    }

    private static Bitmap? LoadOpenedImage(Stream input, string extension)
    {
        using var thumbnail = extension switch
        {
            ".svg" => ReadVector(input),
            ".icns" => ReadIcns(input),
            _ => ReadRaster(input)
        };
        if (thumbnail is null) return null;
        using var png = thumbnail.Encode(SKEncodedImageFormat.Png, 100);
        if (png is null) return null;
        using var stream = png.AsStream();
        return new Bitmap(stream);
    }

    private static SKBitmap? ReadRaster(Stream stream, bool inlinePng = false)
    {
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
            (long)codec.Info.Width * codec.Info.Height > 32_000_000 ||
            inlinePng && (codec.EncodedFormat != SKEncodedImageFormat.Png || codec.Info.Width > 512 || codec.Info.Height > 512))
            return null;
        var info = codec.Info.WithColorType(SKColorType.Bgra8888);
        if (info.AlphaType != SKAlphaType.Opaque)
            info = info.WithAlphaType(SKAlphaType.Premul);
        using var original = new SKBitmap(info);
        if (codec.GetPixels(info, original.GetPixels()) != SKCodecResult.Success) return null;
        var scale = Math.Min(1, 128.0 / Math.Max(info.Width, info.Height));
        return original.Resize(new SKSizeI(Math.Max(1, (int)Math.Round(info.Width * scale)),
            Math.Max(1, (int)Math.Round(info.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear));
    }

    internal static SKBitmap? ReadVector(Stream stream, int maximumDimension = 128)
    {
        using (var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Ignore,
            XmlResolver = null
        }))
        {
            while (reader.Read())
                if (reader.Depth > 128) return null;
        }
        stream.Position = 0;
        using var svg = new SKSvg();
        var picture = svg.Load(stream, new SvgParameters(null, null, LoadOptions: new SvgDocumentLoadOptions
        {
            ProcessingMode = SvgProcessingMode.SecureStatic,
            ExternalResources = SvgExternalResourcePolicy.SameDocumentAndDataOnly
        }));
        if (picture is null) return null;
        var bounds = picture.CullRect;
        if (!float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) || bounds.Width <= 0 || bounds.Height <= 0)
            return null;
        var scale = maximumDimension / Math.Max(bounds.Width, bounds.Height);
        if (!float.IsFinite(scale) || scale <= 0 || !float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top))
            return null;
        var thumbnail = new SKBitmap(Math.Clamp((int)Math.Ceiling(bounds.Width * scale), 1, maximumDimension),
            Math.Clamp((int)Math.Ceiling(bounds.Height * scale), 1, maximumDimension));
        using var canvas = new SKCanvas(thumbnail);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        canvas.Translate(-bounds.Left, -bounds.Top);
        canvas.DrawPicture(picture);
        return thumbnail;
    }

    private static SKBitmap? ReadIcns(Stream stream)
    {
        const int preferredWidth = 96;
        Span<byte> header = stackalloc byte[8];
        Span<byte> pngHeader = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("icns"u8)) return null;
        var end = Math.Min(stream.Length, BinaryPrimitives.ReadUInt32BigEndian(header[4..]));
        var best = (Offset: 0L, Length: 0, Width: 0U);
        while (end - stream.Position >= header.Length)
        {
            stream.ReadExactly(header);
            var length = (long)BinaryPrimitives.ReadUInt32BigEndian(header[4..]) - header.Length;
            var offset = stream.Position;
            if (length < 0 || length > end - offset) break;
            if (length >= pngHeader.Length)
            {
                stream.ReadExactly(pngHeader);
                if (pngHeader[..8].SequenceEqual<byte>([137, 80, 78, 71, 13, 10, 26, 10]) && pngHeader[12..16].SequenceEqual("IHDR"u8))
                {
                    var width = BinaryPrimitives.ReadUInt32BigEndian(pngHeader[16..20]);
                    if (best.Width < preferredWidth ? width > best.Width : width >= preferredWidth && width < best.Width)
                        best = (offset, (int)length, width);
                }
            }
            stream.Position = offset + length;
        }
        if (best.Length == 0) return null;
        var bytes = new byte[best.Length];
        stream.Position = best.Offset;
        stream.ReadExactly(bytes);
        using var image = new MemoryStream(bytes);
        return ReadRaster(image);
    }

    [GeneratedRegex("<link\\b[^<>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkTag();
    [GeneratedRegex("([^\\s\"'<>/=]+)(?:\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s\"'<>`=]+)))?")]
    private static partial Regex HtmlAttribute();
    [GeneratedRegex("\\brel\\s*:\\s*['\"][^'\"}]*\\bicon\\b[^'\"}]*['\"][^}]*?\\bhref\\s*:\\s*['\"]([^'\"?#]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ObjectIcon();
    [GeneratedRegex("^[a-z][a-z0-9+.-]*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlScheme();
}
