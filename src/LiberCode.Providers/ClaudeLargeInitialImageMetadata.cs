using System.Text;
using System.Text.Json;

namespace LiberCode.Providers;

/// <summary>
/// Completes one recognized, bounded Claude prompt record on the already opened local
/// transcript reader. Never decodes images, opens paths or reads another record for metadata.
/// </summary>
internal sealed class ClaudeLargeInitialImageMetadata
{
    private const int MaxRowUnits = 2 * 1024 * 1024;
    private const int ReadBuffer = 8192;
    private const int ReaderReserveBytes = 4096;
    private const int ScanAllowance = 8 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private int _remainingChars = ScanAllowance;
    private long _remainingBytes = ScanAllowance;

    internal sealed record Completed(string Metadata, string SessionId, string Folder);

    internal async Task<Completed?> TryCompleteAsync(StreamReader reader, string metadata, int previewLimit,
        CancellationToken token)
    {
        if (metadata.Length != previewLimit || metadata.Length == 0 || metadata[^1] is '\r' or '\n' ||
            _remainingChars <= 0 || _remainingBytes <= ReaderReserveBytes || !reader.BaseStream.CanSeek)
            return null;
        var rowStart = metadata.LastIndexOfAny(['\r', '\n']) + 1;
        if (!PrecedesFirstUser(metadata.AsSpan(0, rowStart))) return null;
        var tail = metadata[rowStart..];
        byte[] prefix;
        try { prefix = StrictUtf8.GetBytes(tail); }
        catch (EncoderFallbackException) { return null; }
        if (!RecognizesImageData(prefix, incomplete: true, expectedOffset: -1, out var imageOffset)) return null;

        var row = new StringBuilder(tail);
        var buffer = new char[ReadBuffer];
        long rowReadBytes = prefix.Length;
        var ended = false;
        while (row.Length < MaxRowUnits)
        {
            token.ThrowIfCancellationRequested();
            // Reserve more than StreamReader's default read-ahead and four bytes
            // per requested character; charge all bytes actually consumed from
            // this same stream, even if the returned chunk crosses the newline.
            var bytesAvailable = Math.Min(_remainingBytes, MaxRowUnits - rowReadBytes) - ReaderReserveBytes;
            var count = (int)Math.Min(Math.Min(ReadBuffer, MaxRowUnits - row.Length),
                Math.Min(_remainingChars, bytesAvailable / 4));
            if (bytesAvailable <= 0 || count <= 0) return null;
            var before = reader.BaseStream.Position;
            var read = await reader.ReadAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            var consumed = reader.BaseStream.Position - before;
            if (consumed < 0) return null;
            _remainingChars -= read;
            _remainingBytes -= consumed;
            rowReadBytes += consumed;
            if (_remainingBytes < 0 || rowReadBytes > MaxRowUnits) return null;
            if (read == 0) { ended = true; break; }
            var separator = buffer.AsSpan(0, read).IndexOfAny('\r', '\n');
            row.Append(buffer, 0, separator < 0 ? read : separator);
            if (separator >= 0) { ended = true; break; }
        }
        if (!ended) return null; // Never parse a cap-truncated final row.
        token.ThrowIfCancellationRequested();
        var text = row.ToString();
        byte[] bytes;
        try { bytes = StrictUtf8.GetBytes(text); }
        catch (EncoderFallbackException) { return null; }
        if (bytes.Length > MaxRowUnits ||
            !RecognizesImageData(bytes, incomplete: false, imageOffset, out _)) return null;

        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (!UniqueObject(root) || !StringEquals(root, "type", "user") ||
                !FalseOrAbsent(root, "isSidechain") || !FalseOrAbsent(root, "isMeta") ||
                !FalseOrAbsent(root, "isCompactSummary") ||
                !root.TryGetProperty("sessionId", out var id) || id.ValueKind != JsonValueKind.String ||
                id.GetString() is not { Length: > 0 and <= 256 } sessionId ||
                !root.TryGetProperty("cwd", out var cwd) || cwd.ValueKind != JsonValueKind.String ||
                cwd.GetString() is not { Length: > 0 and <= 4096 } folder ||
                !root.TryGetProperty("message", out var message) || !UniqueObject(message) ||
                !StringEquals(message, "role", "user") ||
                !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                return null;
            // Reject duplicate structural keys even when they occur AFTER the
            // large image. The complete parse owns final identity and flags.
            foreach (var block in content.EnumerateArray())
            {
                if (!UniqueObject(block)) return null;
                if (block.TryGetProperty("source", out var source) &&
                    source.ValueKind == JsonValueKind.Object && !UniqueObject(source)) return null;
            }
            if (!Path.IsPathFullyQualified(folder)) return null;
            token.ThrowIfCancellationRequested();
            return new(metadata[..rowStart] + text, sessionId.Trim(), folder);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // The extension is only for the first user record. Earlier complete
    // malformed records or user records cannot silently redefine that boundary.
    private static bool PrecedesFirstUser(ReadOnlySpan<char> preceding)
    {
        foreach (var line in preceding.EnumerateLines())
        {
            if (line.IsWhiteSpace()) continue;
            try
            {
                using var document = JsonDocument.Parse(line.ToString(), new JsonDocumentOptions { MaxDepth = 16 });
                var root = document.RootElement;
                if (!UniqueObject(root) || StringEquals(root, "type", "user") ||
                    (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object &&
                     StringEquals(message, "role", "user"))) return false;
            }
            catch (JsonException) { return false; }
        }
        return true;
    }

    private enum Node { Other, Root, Message, Content, Block, Source }
    private enum Key { Other, Type, Role, Message, Content, Source, MediaType, Data }
    private struct Frame
    {
        public Node Node;
        public Key Pending;
        public uint Seen;
        public bool User;
        public bool Image;
        public bool Base64;
        public bool ImageMedia;
    }

    private static bool RecognizesImageData(ReadOnlySpan<byte> bytes, bool incomplete, long expectedOffset,
        out long imageOffset)
    {
        imageOffset = -1;
        try
        {
            var reader = new Utf8JsonReader(bytes, isFinalBlock: !incomplete,
                new JsonReaderState(new JsonReaderOptions { MaxDepth = 16 }));
            Span<Frame> frames = stackalloc Frame[17];
            frames.Clear();
            var activeDepth = -1;
            while (reader.Read())
            {
                var depth = reader.CurrentDepth;
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                    {
                        var array = reader.TokenType == JsonTokenType.StartArray;
                        if (depth == 0)
                        {
                            if (array) return false;
                            frames[0] = new() { Node = Node.Root };
                        }
                        else
                        {
                            ref var parent = ref frames[depth - 1];
                            var child = (parent.Node, parent.Pending, array) switch
                            {
                                (Node.Root, Key.Message, false) => Node.Message,
                                (Node.Message, Key.Content, true) => Node.Content,
                                (Node.Content, _, false) => Node.Block,
                                (Node.Block, Key.Source, false) => Node.Source,
                                _ => Node.Other
                            };
                            parent.Pending = Key.Other;
                            frames[depth] = new() { Node = child };
                        }
                        activeDepth = depth;
                        break;
                    }
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        frames[depth] = default;
                        activeDepth = depth - 1;
                        break;
                    case JsonTokenType.PropertyName:
                    {
                        if (depth < 1) return false;
                        ref var frame = ref frames[depth - 1];
                        var key = ReadKey(ref reader);
                        if (frame.Node != Node.Other && key != Key.Other)
                        {
                            var flag = 1u << (int)key;
                            if ((frame.Seen & flag) != 0) return false;
                            frame.Seen |= flag;
                        }
                        frame.Pending = key;
                        break;
                    }
                    case JsonTokenType.String:
                    {
                        if (depth < 1) return false;
                        ref var frame = ref frames[depth - 1];
                        if ((frame.Node is Node.Root && frame.Pending == Key.Type) ||
                            (frame.Node is Node.Message && frame.Pending == Key.Role))
                            frame.User = reader.ValueTextEquals("user"u8);
                        else if (frame.Node == Node.Block && frame.Pending == Key.Type)
                            frame.Image = reader.ValueTextEquals("image"u8);
                        else if (frame.Node == Node.Source && frame.Pending == Key.Type)
                            frame.Base64 = reader.ValueTextEquals("base64"u8);
                        else if (frame.Node == Node.Source && frame.Pending == Key.MediaType)
                            frame.ImageMedia = !reader.ValueIsEscaped && reader.ValueSpan.Length is > 6 and <= 64 &&
                                reader.ValueSpan.StartsWith("image/"u8) && IsMediaToken(reader.ValueSpan[6..]);
                        else if (!incomplete && depth == 5 && IsImagePath(frames) &&
                            frame.Pending == Key.Data && reader.TokenStartIndex == expectedOffset)
                            return !reader.ValueIsEscaped && IsCompleteBase64(reader.ValueSpan);
                        frame.Pending = Key.Other;
                        break;
                    }
                    default:
                        if (depth >= 1) frames[depth - 1].Pending = Key.Other;
                        break;
                }
            }
            if (!incomplete || activeDepth != 4 || !IsImagePath(frames) || frames[4].Pending != Key.Data)
                return false;
            var offset = checked((int)reader.BytesConsumed);
            while (offset < bytes.Length && bytes[offset] is (byte)' ' or (byte)'\t') offset++;
            if (offset >= bytes.Length - 1 || bytes[offset] != (byte)'"') return false;
            foreach (var value in bytes[(offset + 1)..])
                if (!IsBase64Character(value)) return false;
            imageOffset = offset;
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool IsImagePath(ReadOnlySpan<Frame> frames) =>
        frames[0].Node == Node.Root && frames[0].User &&
        frames[1].Node == Node.Message && frames[1].User &&
        frames[2].Node == Node.Content &&
        frames[3].Node == Node.Block && frames[3].Image &&
        frames[4].Node == Node.Source && frames[4].Base64 && frames[4].ImageMedia;

    private static Key ReadKey(ref Utf8JsonReader reader) =>
        reader.ValueTextEquals("type"u8) ? Key.Type : reader.ValueTextEquals("role"u8) ? Key.Role :
        reader.ValueTextEquals("message"u8) ? Key.Message : reader.ValueTextEquals("content"u8) ? Key.Content :
        reader.ValueTextEquals("source"u8) ? Key.Source : reader.ValueTextEquals("media_type"u8) ? Key.MediaType :
        reader.ValueTextEquals("data"u8) ? Key.Data : Key.Other;

    private static bool IsMediaToken(ReadOnlySpan<byte> value)
    {
        foreach (var ch in value)
            if (ch is not (>= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or
                >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'.' or (byte)'+')) return false;
        return true;
    }

    private static bool IsBase64Character(byte value) =>
        value is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9'
            or (byte)'+' or (byte)'/';

    private static bool IsCompleteBase64(ReadOnlySpan<byte> value)
    {
        if (value.Length == 0 || value.Length % 4 != 0) return false;
        var padding = 0;
        while (padding < value.Length && value[^(padding + 1)] == (byte)'=') padding++;
        if (padding > 2) return false;
        foreach (var ch in value[..(value.Length - padding)])
            if (!IsBase64Character(ch)) return false;
        return true;
    }

    private static bool UniqueObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (seen.Count >= 128 || !seen.Add(property.Name)) return false;
        return true;
    }

    private static bool StringEquals(JsonElement value, string name, string expected) =>
        value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String &&
        item.ValueEquals(expected);
    private static bool FalseOrAbsent(JsonElement value, string name) =>
        !value.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.False;
}
