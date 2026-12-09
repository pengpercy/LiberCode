using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Composer;

public sealed record ComposerDraftExchangePackage(int Version, string ProjectId, string ThreadId,
    string Body, ComposerQueueAttachment[] Attachments);

[JsonSerializable(typeof(ComposerDraftExchangePackage))]
internal sealed partial class ComposerDraftExchangeJson : JsonSerializerContext;

/// <summary>Bounded, data-only exchange for an explicitly selected local conversation.</summary>
public static class ComposerDraftExchange
{
    private const int MaxManifest = 512 * 1024;
    private const long MaxTotal = 128L * 1024 * 1024;
    private const int MaxObject = 50 * 1024 * 1024;

    public static async Task<bool> IsRegularLocalPackageAsync(string path, CancellationToken token)
    {
        var full = Path.GetFullPath(path);
        return string.Equals(Path.GetExtension(full), ".lcdraft", StringComparison.OrdinalIgnoreCase) &&
            LocalPdfPreviewSource.IsLocalMount(full) && LocalPdfPreviewSource.HasOrdinaryComponents(full) &&
            (await LocalPdfPreviewSource.ReadRegularIdentityAsync(full, token)) is not null &&
            new FileInfo(full).Length <= MaxTotal + MaxManifest + 4;
    }

    private static ComposerQueueAttachment[] Validate(ComposerDraftExchangePackage package, string project, string thread)
    {
        if (package.Version != 1 || string.IsNullOrEmpty(project) || string.IsNullOrEmpty(thread) ||
            project.Length > 256 || thread.Length > 256 || package.ProjectId != project || package.ThreadId != thread ||
            package.Body is null || package.Body.Length > ComposerSubmissionValidator.ProviderTurnLimit ||
            package.Attachments is not { Length: <= 100 } || (package.Body.Length == 0 && package.Attachments.Length == 0))
            throw new InvalidDataException("draft-scope-or-format");
        var names = new HashSet<(string Hash, string Name)>();
        var objects = new Dictionary<string, ComposerQueueAttachment>(StringComparer.Ordinal);
        long total = 0, images = 0;
        foreach (var item in package.Attachments)
        {
            if (item is null || item.Hash is not { Length: 64 } ||
                !item.Hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') ||
                item.Name is not { Length: > 0 and <= 255 } || item.Name is "." or ".." ||
                item.Name.Any(c => char.IsControl(c) || c is '/' or '\\' or ':') ||
                item.MimeType is not ("application/octet-stream" or "image/png" or "image/jpeg" or "image/gif" or "image/webp") ||
                item.SizeBytes is < 0 or > MaxObject || !names.Add((item.Hash, item.Name)))
                throw new InvalidDataException("draft-object");
            if (item.MimeType != "application/octet-stream" &&
                (item.SizeBytes > 10 * 1024 * 1024 || (images += item.SizeBytes) > 80L * 1024 * 1024))
                throw new InvalidDataException("draft-image-limit");
            if (objects.TryGetValue(item.Hash, out var existing))
            {
                if (item.SizeBytes != existing.SizeBytes || item.MimeType != existing.MimeType)
                    throw new InvalidDataException("draft-object-conflict");
            }
            else if ((total += item.SizeBytes) > MaxTotal) throw new InvalidDataException("draft-package-limit");
            else objects.Add(item.Hash, item);
        }
        return objects.Values.OrderBy(file => file.Hash, StringComparer.Ordinal).ToArray();
    }

    public static async Task WriteAsync(Stream target, ComposerDraftExchangePackage package, ComposerQueueFiles files,
        CancellationToken ct)
    {
        var objects = Validate(package, package.ProjectId, package.ThreadId);
        var manifest = JsonSerializer.SerializeToUtf8Bytes(package, ComposerDraftExchangeJson.Default.ComposerDraftExchangePackage);
        if (manifest.Length > MaxManifest) throw new InvalidDataException("draft-manifest-limit");
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, manifest.Length);
        await target.WriteAsync(size, ct);
        await target.WriteAsync(manifest, ct);
        foreach (var item in objects)
        {
            if (!files.Exists(item)) throw new InvalidDataException("draft-object-unavailable");
            await using var source = File.OpenRead(files.PathFor(item));
            var bytes = new byte[checked((int)item.SizeBytes)];
            await source.ReadExactlyAsync(bytes, ct);
            if (await source.ReadAsync(size.AsMemory(0, 1), ct) != 0 || Convert.ToHexString(SHA256.HashData(bytes)) != item.Hash)
                throw new InvalidDataException("draft-object-corrupt");
            await target.WriteAsync(bytes, ct);
        }
    }

    public static async Task<ComposerDraftExchangePackage> ReadAsync(Stream source, string project, string thread,
        ComposerQueueFiles files, CancellationToken ct)
    {
        var size = new byte[4];
        await source.ReadExactlyAsync(size, ct);
        var length = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (length is <= 0 or > MaxManifest) throw new InvalidDataException("draft-manifest-limit");
        var json = new byte[length];
        await source.ReadExactlyAsync(json, ct);
        var package = JsonSerializer.Deserialize(json, ComposerDraftExchangeJson.Default.ComposerDraftExchangePackage)
            ?? throw new InvalidDataException("draft-format");
        var objects = Validate(package, project, thread);
        foreach (var item in objects)
        {
            var bytes = new byte[checked((int)item.SizeBytes)];
            await source.ReadExactlyAsync(bytes, ct);
            if (Convert.ToHexString(SHA256.HashData(bytes)) != item.Hash) throw new InvalidDataException("draft-object-corrupt");
            if (!await files.VerifyAsync(item, ct))
            {
                using var content = new MemoryStream(bytes, writable: false);
                await files.SaveAsync(item, content, ct);
            }
        }
        if (await source.ReadAsync(size.AsMemory(0, 1), ct) != 0) throw new InvalidDataException("draft-trailing-content");
        ct.ThrowIfCancellationRequested();
        return package;
    }
}
