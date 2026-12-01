using System.Security.Cryptography;
using Avalonia.Media.Imaging;
using LiberCode.Contracts;
using SkiaSharp;

namespace LiberCode.ViewModels;

public sealed class ComposerAttachment
{
    public const int MaxCount = 100;
    public const int MaxImageBytes = 10 * 1024 * 1024;
    public const int MaxFileBytes = 50 * 1024 * 1024;
    public const int MaxTotalImageBytes = 80 * 1024 * 1024;
    private static readonly string DraftRoot = Path.Combine(Path.GetTempPath(), $"libercode-attachments-{Environment.ProcessId}-{Guid.NewGuid():N}");
    private readonly string _draftPath;
    private readonly string _fingerprint;

    private ComposerAttachment(string path, string fingerprint, string name, string mimeType, long size, Bitmap? preview)
    {
        _draftPath = path;
        _fingerprint = fingerprint;
        Name = name;
        MimeType = mimeType;
        SizeBytes = size;
        Preview = preview;
    }

    public string Name { get; }
    public string MimeType { get; }
    public long SizeBytes { get; }
    public bool IsImage => MimeType.StartsWith("image/", StringComparison.Ordinal);
    public Bitmap? Preview { get; }

    // Drafts and queued turns share immutable snapshots. Releasing a draft cannot delete a file still in a queue.
    ~ComposerAttachment() => DeleteDraft(_draftPath);

    internal static void CleanupDrafts()
    {
        if (!Directory.Exists(DraftRoot)) return;
        try { Directory.Delete(DraftRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void DeleteDraft(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static async Task<ComposerAttachment> ReadAsync(string name, Stream stream)
    {
        if (stream.CanSeek && stream.Length > MaxFileBytes) throw new InvalidDataException("file-size");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(DraftRoot);
        else Directory.CreateDirectory(DraftRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(DraftRoot, Guid.NewGuid().ToString("N"));
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var chunk = new byte[65536];
                while (await stream.ReadAsync(chunk) is > 0 and var count)
                {
                    size += count;
                    if (size > MaxFileBytes) throw new InvalidDataException("file-size");
                    hash.AppendData(chunk, 0, count);
                    await file.WriteAsync(chunk.AsMemory(0, count));
                }
            }
            using var original = File.OpenRead(path);
            using var wrapped = new SKManagedStream(original, false);
            using var codec = SKCodec.Create(wrapped);
            var mime = codec?.EncodedFormat switch
            {
                SKEncodedImageFormat.Png => "image/png", SKEncodedImageFormat.Jpeg => "image/jpeg",
                SKEncodedImageFormat.Gif => "image/gif", SKEncodedImageFormat.Webp => "image/webp",
                _ => "application/octet-stream"
            };
            var fingerprint = Convert.ToHexString(hash.GetHashAndReset());
            if (codec is null || !mime.StartsWith("image/", StringComparison.Ordinal))
                return new(path, fingerprint, name, mime, size, null);
            if (size > MaxImageBytes) throw new InvalidDataException("image-size");
            var width = PreviewWidth(codec, 128);
            using var content = File.OpenRead(path);
            return new(path, fingerprint, name, mime, size, Bitmap.DecodeToWidth(content, width));
        }
        catch
        {
            DeleteDraft(path);
            throw;
        }
    }

    internal bool Matches(ComposerAttachment other) => Name == other.Name && _fingerprint == other._fingerprint;

    internal Bitmap LoadImagePreview()
    {
        using var stream = File.OpenRead(_draftPath);
        return DecodePreview(stream, 960);
    }

    private static int PreviewWidth(SKCodec codec, int maxDimension)
    {
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > 64_000_000)
            throw new InvalidDataException("dimensions");
        return Math.Max(1, (int)Math.Min(info.Width, (long)maxDimension * info.Width / Math.Max(info.Width, info.Height)));
    }

    internal static Bitmap DecodePreview(Stream stream, int maxDimension)
    {
        // Match a tall image to the viewport by height rather than expanding it to the target width.
        int width;
        using (var wrapped = new SKManagedStream(stream, false))
        using (var codec = SKCodec.Create(wrapped) ?? throw new InvalidDataException("image"))
            width = PreviewWidth(codec, maxDimension);
        stream.Position = 0;
        return Bitmap.DecodeToWidth(stream, width);
    }

    internal async Task<MessageAttachment> PersistAsync(string root, CancellationToken ct)
    {
        var folder = Path.Combine(root, _fingerprint);
        Directory.CreateDirectory(folder);
        var basename = Path.GetFileName(Name);
        var safeName = string.Concat(basename.Select(c => c == ',' || Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (safeName is "" or "." or "..") safeName = "attachment";
        var path = Path.Combine(folder, safeName);
        if (!File.Exists(path))
        {
            var staging = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var source = File.OpenRead(_draftPath))
                await using (var target = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    await source.CopyToAsync(target, ct);
                File.Move(staging, path, overwrite: true);
            }
            finally { DeleteDraft(staging); }
        }
        GC.KeepAlive(this);
        return new(Name, MimeType, path);
    }
}

public sealed class SentAttachmentViewModel(MessageAttachment attachment)
{
    private readonly Lazy<Bitmap?> _preview = new(() => LoadPreview(attachment));
    public string Name => attachment.Name;
    public string FilePath => attachment.FilePath;
    public Bitmap? Preview => _preview.Value;

    private static Bitmap? LoadPreview(MessageAttachment attachment)
    {
        if (!attachment.IsImage) return null;
        try
        {
            using var stream = File.OpenRead(attachment.FilePath);
            return ComposerAttachment.DecodePreview(stream, 140);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }
}
