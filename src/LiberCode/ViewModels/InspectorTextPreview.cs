using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private enum InspectorTextFailure { None, Binary, InvalidEncoding }
    private sealed record InspectorTextSnapshot(string Text, bool Truncated, InspectorTextFailure Failure = InspectorTextFailure.None, long Bytes = 0, bool IsUtf8 = true, byte[]? Digest = null, bool Utf8Bom = false, bool IsStrictObservedUtf8 = false, byte[]? CapturedSvgBytes = null);

    private static readonly UTF8Encoding StrictObservedUtf8 = new(false, true);
    private static readonly UnicodeEncoding StrictLittleEndianUtf16 = new(false, true, true);
    private static readonly UnicodeEncoding StrictBigEndianUtf16 = new(true, true, true);
    private static readonly UTF32Encoding StrictLittleEndianUtf32 = new(false, true, true);
    private static readonly UTF32Encoding StrictBigEndianUtf32 = new(true, true, true);

    private static async Task<InspectorTextSnapshot> ReadInspectorTextAsync(string path, bool captureSvg = false)
    {
        const int byteLimit = 256 * 1024;
        var buffer = new byte[byteLimit + 1];
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length;
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false);
        var bytes = buffer.AsSpan(0, Math.Min(read, byteLimit));
        var preview = DecodeInspectorText(bytes, read > byteLimit);
        return preview with
        {
            Bytes = length, IsUtf8 = HasInspectorUtf8Encoding(bytes),
            CapturedSvgBytes = captureSvg && read == length && read is > 0 and <= StaticSvgAttachmentPreview.MaximumBytes &&
                !preview.Truncated && preview.Failure == InspectorTextFailure.None ? bytes.ToArray() : null,
            Utf8Bom = bytes.StartsWith(Encoding.UTF8.Preamble),
            IsStrictObservedUtf8 = read == length && read is > 0 and <= 64 * 1024 &&
                !preview.Truncated && preview.Failure == InspectorTextFailure.None && IsStrictObservedSourceEncoding(bytes),
            Digest = read == length && !preview.Truncated && preview.Failure == InspectorTextFailure.None &&
                preview.Text.Length is > 0 and <= 65536 ? System.Security.Cryptography.SHA256.HashData(bytes) : null
        };
    }

    private static bool IsStrictObservedSourceEncoding(ReadOnlySpan<byte> bytes)
    {
        if (!HasInspectorUtf8Encoding(bytes) || bytes.Contains((byte)0)) return false;
        try
        {
            _ = StrictObservedUtf8.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }

    private static bool HasInspectorUtf8Encoding(ReadOnlySpan<byte> bytes) =>
        !bytes.StartsWith(StrictLittleEndianUtf16.Preamble) && !bytes.StartsWith(StrictBigEndianUtf16.Preamble) &&
        !bytes.StartsWith(StrictBigEndianUtf32.Preamble);

    private static InspectorTextSnapshot DecodeInspectorText(ReadOnlySpan<byte> bytes, bool truncated)
    {
        // The native inspector already supports explicit UTF-16/32 BOMs. An
        // unmarked NUL never enters the T3-compatible text decoder.
        Encoding? marked = null;
        if (bytes.StartsWith(StrictLittleEndianUtf32.Preamble)) marked = StrictLittleEndianUtf32;
        else if (bytes.StartsWith(StrictBigEndianUtf32.Preamble)) marked = StrictBigEndianUtf32;
        else if (bytes.StartsWith(StrictLittleEndianUtf16.Preamble)) marked = StrictLittleEndianUtf16;
        else if (bytes.StartsWith(StrictBigEndianUtf16.Preamble)) marked = StrictBigEndianUtf16;

        try
        {
            if (marked is null)
            {
                if (bytes.Contains((byte)0)) return new("", false, InspectorTextFailure.Binary);
                var decoded = PreviewTextDecoder.Decode(bytes, truncated);
                return new(decoded.Text, decoded.Truncated);
            }

            var payload = bytes[marked.Preamble.Length..];
            if (!truncated)
            {
                var decoded = marked.GetString(payload);
                return decoded.Contains('\0') ? new("", false, InspectorTextFailure.Binary) : new(decoded, false);
            }
            var decodedChars = new char[marked.GetDecoder().GetCharCount(payload, flush: false)];
            var count = marked.GetDecoder().GetChars(payload, decodedChars, flush: false);
            return decodedChars.AsSpan(0, count).Contains('\0')
                ? new("", false, InspectorTextFailure.Binary) : new(new string(decodedChars, 0, count), true);
        }
        catch (Exception error) when (error is InvalidDataException or DecoderFallbackException)
        {
            return new("", false, InspectorTextFailure.InvalidEncoding);
        }
    }

    private static string FormatInspectorText(InspectorTextSnapshot preview)
    {
        if (preview.Failure == InspectorTextFailure.Binary)
            return UiText.T("此文件包含二进制数据，无法以文本显示。");
        if (preview.Failure == InspectorTextFailure.InvalidEncoding)
            return UiText.T("无法识别文件的文本编码。请用其他应用查看。");

        const int characterLimit = 64 * 1024;
        var length = Math.Min(preview.Text.Length, characterLimit);
        if (length < preview.Text.Length && char.IsHighSurrogate(preview.Text[length - 1])) length--;
        var rows = PreviewTextDecoder.SplitSourceLines(preview.Text.AsSpan(0, length));
        var output = string.Join('\n', rows.Take(200).Select((line, index) => $"{index + 1,4}  {line}"));
        if (preview.Truncated || length < preview.Text.Length || rows.Length > 200)
            output += "\n" + UiText.T("预览已截断。");
        return output;
    }
}
