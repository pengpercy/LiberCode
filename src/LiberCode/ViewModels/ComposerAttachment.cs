using System.Text;
using System.Security.Cryptography;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Core.Orchestration;
using System.Diagnostics.CodeAnalysis;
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
    private readonly ComposerQueueFiles? _queueFiles;
    private readonly Lazy<Bitmap?> _preview;

    private ComposerAttachment(string path, string fingerprint, string name, string mimeType, long size, Bitmap? preview, ComposerQueueFiles? queueFiles = null)
    {
        _draftPath = path;
        _fingerprint = fingerprint;
        Name = name;
        DisplayName = ComposerContextPresentation.SanitizeLabel(name, "file");
        MimeType = mimeType;
        SizeBytes = size;
        _queueFiles = queueFiles;
        _preview = new Lazy<Bitmap?>(() =>
        {
            if (queueFiles is null || !IsImage || !SnapshotIsAvailable) return preview;
            try { using var file = File.OpenRead(_draftPath); return DecodePreview(file, 128); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
        });
    }

    public string Name { get; }
    public string DisplayName { get; }
    public string MimeType { get; }
    public long SizeBytes { get; }
    public bool IsImage => !AttachmentImagePolicy.HasSvgExtension(Name) && AttachmentImagePolicy.IsProviderRaster(MimeType);
    public bool CanPreviewDraftSvg => SizeBytes is > 0 and <= StaticSvgAttachmentPreview.MaximumBytes &&
        AttachmentImagePolicy.IsSvgPreviewHint(Name, MimeType);

    internal Bitmap? ReadDraftSvgPreview()
    {
        if (!CanPreviewDraftSvg || string.IsNullOrEmpty(_draftPath) || !SnapshotIsAvailable) return null;
        try
        {
            using var input = File.OpenRead(_draftPath);
            return NativeStaticSvgAttachmentPreview.Render(StaticSvgAttachmentPreview.ReadOwnedDraft(input, SizeBytes, _fingerprint), 960);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public Bitmap? Preview => _preview.Value;
    internal Bitmap? CachedPreview => _preview.IsValueCreated ? _preview.Value : null;
    internal ComposerQueueAttachment? QueueSnapshot => _queueFiles is null ? null : Descriptor;
    private ComposerQueueAttachment Descriptor => new(_fingerprint, Name, MimeType, SizeBytes);
    internal AttachmentSnapshotStatus SnapshotStatus => _queueFiles?.Inspect(Descriptor) ?? AttachmentSnapshotStatus.Available;
    internal bool SnapshotIsAvailable => SnapshotStatus == AttachmentSnapshotStatus.Available;
    internal Task<AttachmentSnapshotStatus> VerifySnapshotAsync(CancellationToken ct) =>
        _queueFiles?.VerifyIntegrityAsync(Descriptor, ct) ?? Task.FromResult(AttachmentSnapshotStatus.Available);

    internal static ComposerAttachment FromQueue(ComposerQueueFiles files, ComposerQueueAttachment item)
    {
        string path;
        try { path = files.PathFor(item); }
        catch (InvalidDataException) { path = ""; }
        return new(path, item.Hash, item.Name, item.MimeType, item.SizeBytes, null, files);
    }

    internal async Task<ComposerAttachment> SnapshotForQueueAsync(ComposerQueueFiles files, CancellationToken ct)
    {
        if (ReferenceEquals(_queueFiles, files))
        {
            if (!SnapshotIsAvailable) throw new InvalidDataException("Queued attachment is missing.");
            return this;
        }
        await using (var source = File.OpenRead(_draftPath))
            await files.SaveAsync(Descriptor, source, ct);
        GC.KeepAlive(this);
        return FromQueue(files, Descriptor);
    }

    // Drafts and queued turns share immutable snapshots. Releasing a draft cannot delete a file still in a queue.
    ~ComposerAttachment() { if (_queueFiles is null) DeleteDraft(_draftPath); }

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

    public static Task<ComposerAttachment> ReadAsync(string name, Stream stream,
        CancellationToken cancellationToken = default, IProgress<int>? progress = null) =>
        ReadCoreAsync(name, stream, cancellationToken, progress, compressSelectedPng: false);

    internal static Task<ComposerAttachment> ReadSelectedAttachmentAsync(string name, Stream stream,
        CancellationToken cancellationToken, IProgress<int>? progress) =>
        ReadCoreAsync(name, stream, cancellationToken, progress, compressSelectedPng: true);

    private static async Task<ComposerAttachment> ReadCoreAsync(string name, Stream stream,
        CancellationToken cancellationToken, IProgress<int>? progress, bool compressSelectedPng)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var total = stream.CanSeek ? Math.Max(0, stream.Length - stream.Position) : (long?)null;
        if (total > MaxFileBytes) throw new InvalidDataException("file-size");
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
                var last = -1;
                while (await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false) is > 0 and var count)
                {
                    size += count;
                    if (size > MaxFileBytes) throw new InvalidDataException("file-size");
                    hash.AppendData(chunk, 0, count);
                    await file.WriteAsync(chunk.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    if (progress is not null && total is > 0)
                    {
                        // Leave 100% for the completed copy/probe, not an early size estimate.
                        var percentage = (int)Math.Min(99, size * 100 / total.Value);
                        if (percentage != last)
                        {
                            last = percentage;
                            progress.Report(percentage);
                        }
                    }
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            string mime;
            var fingerprint = Convert.ToHexString(hash.GetHashAndReset());
            // The opt-in oversized PNG path applies geometry, chunk and format
            // gates before any native codec construction. All other imports
            // retain their existing byte-preserving probe/admission.
            if (size > MaxImageBytes && compressSelectedPng && DeclaredImageMime(name) == "image/png")
            {
                var encoded = SelectedPngCompression.TryEncode(path, cancellationToken)
                    ?? throw new InvalidDataException("image-size");
                cancellationToken.ThrowIfCancellationRequested();
                var converted = Path.Combine(DraftRoot, Guid.NewGuid().ToString("N"));
                try
                {
                    await using (var file = new FileStream(converted, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                        await file.WriteAsync(encoded, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    // The original private snapshot has no owners and no open
                    // streams. Only the derived bytes enter queue admission.
                    DeleteDraft(path);
                    path = converted;
                }
                catch
                {
                    DeleteDraft(converted);
                    throw;
                }
                fingerprint = Convert.ToHexString(SHA256.HashData(encoded));
                size = encoded.Length;
                name = CompressedPngName(name);
                mime = "image/webp";
            }
            else
            {
                using var original = File.OpenRead(path);
                using var wrapped = new SKManagedStream(original, false);
                using var codec = SKCodec.Create(wrapped);
                mime = codec?.EncodedFormat switch
                {
                    SKEncodedImageFormat.Png => "image/png", SKEncodedImageFormat.Jpeg => "image/jpeg",
                    SKEncodedImageFormat.Gif => "image/gif", SKEncodedImageFormat.Webp => "image/webp",
                    _ => "application/octet-stream"
                };
                // Keep the existing byte-derived type agreement for all other
                // paths, including annotation and draft package validation.
                if (DeclaredImageMime(name) is { } declared && declared != mime)
                    throw new InvalidDataException("image-type");
                cancellationToken.ThrowIfCancellationRequested();
                if (mime == "application/octet-stream")
                    return new(path, fingerprint, name, mime, size, null);
                if (size > MaxImageBytes) throw new InvalidDataException("image-size");
            }
            using var content = File.OpenRead(path);
            var preview = DecodePreview(content, 128);
            if (cancellationToken.IsCancellationRequested)
            {
                preview.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return new(path, fingerprint, name, mime, size, preview);
        }
        catch
        {
            DeleteDraft(path);
            throw;
        }
    }

    private static string CompressedPngName(string name)
    {
        const string suffix = ".compressed.webp";
        var stem = Path.GetFileNameWithoutExtension(name);
        var length = Math.Min(stem.Length, 255 - suffix.Length);
        if (length > 0 && char.IsHighSurrogate(stem[length - 1])) length--;
        return stem[..length] + suffix;
    }

    private static string? DeclaredImageMime(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => null
    };

    internal bool Matches(ComposerAttachment other) => Name == other.Name && _fingerprint == other._fingerprint;

    internal string? LocalPath => !string.IsNullOrWhiteSpace(_draftPath) && File.Exists(_draftPath) ? _draftPath : null;

    internal bool TryOpenImageStream([NotNullWhen(true)] out FileStream? stream)
    {
        stream = null;
        if (!IsImage || !SnapshotIsAvailable || string.IsNullOrWhiteSpace(_draftPath)) return false;
        try
        {
            stream = File.OpenRead(_draftPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal Bitmap LoadImagePreview()
    {
        using var stream = File.OpenRead(_draftPath);
        return DecodePreview(stream, 960);
    }

    internal static Bitmap DecodePreview(Stream stream, int maxDimension) =>
        NativeRasterPreview.Decode(stream, maxDimension);

    // The caller should discard only a newly imported attachment that was
    // never made visible, queued, or given to another owner.
    internal void DiscardTemporaryImport()
    {
        if (_queueFiles is null) DeleteDraft(_draftPath);
    }

    internal async Task<MessageAttachment> PersistAsync(string root, CancellationToken ct)
    {
        if (!SnapshotIsAvailable) throw new InvalidDataException("Queued attachment is missing.");
        await using var source = File.OpenRead(_draftPath);
        var saved = await SentAttachmentStore.PersistAsync(root, Descriptor, source, ct);
        GC.KeepAlive(this);
        return saved;
    }
}

public sealed partial class SentAttachmentViewModel(MessageAttachment attachment, string? snapshotRoot = null, bool generated = false) : ObservableObject
{
    [ObservableProperty]
    private bool _isActiveFindMatch;

    private readonly Lazy<Bitmap?> _preview = new(() => LoadPreview(attachment, snapshotRoot, generated ? 550 : 140));
    private readonly Lazy<SentAttachmentInfo> _info = new(() => SentAttachmentPresentation.Inspect(attachment, snapshotRoot ?? ""));
    public string Name => string.IsNullOrWhiteSpace(attachment.Name) ? UiText.T("附件") : attachment.Name;
    public bool IsGenerated => generated;
    internal bool IsMarkdownPreviewCandidate => !generated &&
        (string.Equals(Path.GetExtension(attachment.Name), ".md", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Path.GetExtension(attachment.Name), ".markdown", StringComparison.OrdinalIgnoreCase)) &&
        (attachment.MimeType ?? "").Split(';', 2)[0].Trim().ToLowerInvariant() is
            "text/markdown" or "text/plain" or "application/octet-stream" or "";

    internal string? ReadOwnedMarkdown()
    {
        const int maximumBytes = 128 * 1024;
        if (!IsMarkdownPreviewCandidate || ReadOwnedAttachmentBytes(maximumBytes) is not { } bytes)
            return null;
        ReadOnlySpan<byte> payload = bytes;
        if (payload.StartsWith("\uFEFF"u8)) payload = payload[3..];
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(payload);
        return text.Contains('\0') || text.Count(character => character == '\n') > 4_000 ? null : text;
    }

    internal bool BlocksOriginalMermaidOpen => !generated &&
        (Path.GetExtension(attachment.Name)?.ToLowerInvariant() is ".mmd" or ".mermaid" || IsMermaidMime);

    private bool IsMermaidMime => string.Equals(attachment.MimeType?.Split(';', 2)[0].Trim(),
        "text/vnd.mermaid", StringComparison.OrdinalIgnoreCase);

    internal string? ReadOwnedMermaid()
    {
        const int maximumBytes = 32 * 1024;
        if (!BlocksOriginalMermaidOpen || ReadOwnedAttachmentBytes(maximumBytes) is not { } bytes) return null;
        ReadOnlySpan<byte> payload = bytes;
        if (payload.StartsWith("\uFEFF"u8)) payload = payload[3..];
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(payload);
        return text.Contains('\0') ? null : text;
    }

    internal bool BlocksOriginalSqliteOpen => !generated &&
        Path.GetExtension(attachment.Name)?.ToLowerInvariant() is ".sqlite" or ".sqlite3" or ".db";

    private bool IsSqlitePreviewCandidate => BlocksOriginalSqliteOpen &&
        (attachment.MimeType ?? "").Split(';', 2)[0].Trim().ToLowerInvariant() is
            "application/vnd.sqlite3" or "application/x-sqlite" or "application/x-sqlite3" or "application/octet-stream" or "";

    internal IReadOnlyList<OwnedSqlitePreviewTable>? ReadOwnedSqlitePreview(CancellationToken cancellationToken) =>
        IsSqlitePreviewCandidate && ReadOwnedAttachmentBytes(OwnedSqliteAttachmentPreview.MaximumFileBytes) is { } bytes
            ? OwnedSqliteAttachmentPreview.Read(bytes, cancellationToken) : null;

    private byte[]? ReadOwnedAttachmentBytes(int maximumBytes)
    {
        if (SentAttachmentPresentation.Inspect(attachment, snapshotRoot ?? "") is not
            { Status: SentAttachmentStatus.Available, LocalPath: { } path, SizeBytes: > 0 } inspected ||
            inspected.SizeBytes > maximumBytes)
            return null;
        using var stream = File.OpenRead(path);
        if (stream.Length != inspected.SizeBytes || stream.Length is <= 0 || stream.Length > maximumBytes) return null;
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return stream.ReadByte() == -1 && string.Equals(Convert.ToHexString(SHA256.HashData(bytes)),
            Path.GetFileName(Path.GetDirectoryName(path)), StringComparison.OrdinalIgnoreCase) ? bytes : null;
    }

    internal bool MatchesGeneratedAttachment(MessageAttachment candidate) => generated && attachment == candidate;
    internal bool IsSvgPreviewCandidate => AttachmentImagePolicy.IsSvgPreviewHint(attachment.Name, attachment.MimeType);
    internal bool BlocksOriginalVectorOpen => IsSvgPreviewCandidate || AttachmentImagePolicy.HasSvgExtension(attachment.Name);
    internal Bitmap? DecodeSvgPreview(int maxDimension) =>
        NativeStaticSvgAttachmentPreview.Decode(attachment, snapshotRoot ?? "", maxDimension);
    private SentAttachmentKind Kind => IsSvgPreviewCandidate ? SentAttachmentKind.Image : SentAttachmentPresentation.Classify(attachment.MimeType);
    public bool IsImage => Kind == SentAttachmentKind.Image;
    public bool IsAudio => Kind == SentAttachmentKind.Audio;
    public bool IsFile => Kind == SentAttachmentKind.File;
    public string KindLabel => UiText.T(Kind switch
    {
        SentAttachmentKind.Image => "图片附件",
        SentAttachmentKind.Audio => "音频附件",
        _ => "附件",
    });
    public string AccessibleName => $"{KindLabel}: {Name}";
    // A viewed-image receipt may reuse a thumbnail but must never trigger
    // loading one. Only the original sent card populates this lazy preview.
    public Bitmap? CachedPreview => _preview.IsValueCreated ? _preview.Value : null;
    public Bitmap? Preview
    {
        get
        {
            var first = !_preview.IsValueCreated;
            var preview = _preview.Value;
            if (first && preview is not null) OnPropertyChanged(nameof(CachedPreview));
            return preview;
        }
    }
    public string StatusLabel => _info.Value.Status switch
    {
        SentAttachmentStatus.Missing => UiText.T("附件文件已丢失"),
        SentAttachmentStatus.NotLocalSnapshot => UiText.T("附件不在此设备"),
        SentAttachmentStatus.Unavailable => UiText.T("附件不可用"),
        _ => _info.Value.TypeLabel ?? ""
    };

    internal string? ValidatedLocalPath =>
        SentAttachmentPresentation.Inspect(attachment, snapshotRoot ?? "").LocalPath;

    internal bool TryOpenPreview([NotNullWhen(true)] out FileStream? stream) =>
        SentAttachmentPresentation.TryOpenRaster(attachment, snapshotRoot ?? "", out stream);

    private static Bitmap? LoadPreview(MessageAttachment attachment, string? snapshotRoot, int maxDimension)
    {
        try
        {
            if (AttachmentImagePolicy.IsSvgPreviewHint(attachment.Name, attachment.MimeType))
                return NativeStaticSvgAttachmentPreview.Decode(attachment, snapshotRoot ?? "", maxDimension);
            if (!SentAttachmentPresentation.TryOpenRaster(attachment, snapshotRoot ?? "", out var stream)) return null;
            using (stream) return ComposerAttachment.DecodePreview(stream, maxDimension);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { return null; }
    }
}
