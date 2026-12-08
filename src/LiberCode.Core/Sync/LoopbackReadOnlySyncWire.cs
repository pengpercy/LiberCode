using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace LiberCode.Core.Sync;

internal sealed record LoopbackSyncRequest(string? GuestId, GuestThreadScope? Scope, string? Credential,
    int[]? Versions, string? Epoch, long? Sequence, string Purpose = "read")
{
    public override string ToString() => "Local read-only sync request";
}

internal sealed record LoopbackSyncReply(string Status, int? Version = null, string? Epoch = null, long? Sequence = null,
    ReadOnlyProjectionRow[]? Rows = null, ReadOnlyProjectionIncrement[]? Increments = null, string? Credential = null)
{
    public override string ToString() => "Local read-only sync reply";
}

[JsonSerializable(typeof(LoopbackSyncRequest))]
[JsonSerializable(typeof(LoopbackSyncReply))]
[JsonSourceGenerationOptions(MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
internal partial class LoopbackSyncJson : JsonSerializerContext;

internal static class LoopbackSyncWire
{
    internal const int MaxRequestBytes = 8_192;
    internal const int MaxReplyBytes = 14 * 1024 * 1024; // worst-case escaped UTF-16 snapshot + row metadata

    internal static async Task<T> ReadAsync<T>(Stream stream, JsonTypeInfo<T> contract, int max, CancellationToken token)
    {
        var prefix = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length <= 0 || length > max) throw new InvalidDataException("Invalid local sync frame.");
        var frame = new byte[length];
        try
        {
            await stream.ReadExactlyAsync(frame, token).ConfigureAwait(false);
            return JsonSerializer.Deserialize(frame.AsSpan(), contract) ?? throw new InvalidDataException("Invalid local sync payload.");
        }
        finally { CryptographicOperations.ZeroMemory(frame); }
    }

    internal static async Task WriteAsync<T>(Stream stream, T value, JsonTypeInfo<T> contract, int max, CancellationToken token)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value, contract);
        try
        {
            if (data.Length <= 0 || data.Length > max) throw new InvalidDataException("Invalid local sync frame.");
            var prefix = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32BigEndian(prefix, data.Length);
            await stream.WriteAsync(prefix, token).ConfigureAwait(false);
            await stream.WriteAsync(data, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
}
