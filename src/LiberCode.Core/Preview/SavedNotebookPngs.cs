using System.Text;
using System.Text.Json;

namespace LiberCode.Core.Preview;

public sealed record SavedNotebookPlot(int Cell, int Output, DocxEmbeddedPngPreview Image)
{
    public string Label => $"In [{Cell}] · Out [{Output}]";
}

/// <summary>Admits bounded direct saved notebook PNG data or a narrowly validated literal HTML plot, never executable or external content.</summary>
internal sealed class SavedNotebookPngs
{
    private const int MaxAttempts = 4;
    private const int MaxImageBytes = 512 * 1024;
    private const int MaxTotalBytes = 1024 * 1024;
    private const int MaxTotalPixels = 4 * 1024 * 1024;
    // Allow standard wrapped 76-column base64 under a bounded raw character cap.
    private const int MaxEncoded = ((MaxImageBytes + 2) / 3) * 4;
    private const int MaxWrapped = MaxEncoded + 32 * 1024;
    private readonly List<SavedNotebookPlot> _plots = [];
    private int _attempts, _inputLeft = MaxTotalBytes, _outputLeft = MaxTotalBytes, _pixelsLeft = MaxTotalPixels;
    internal IReadOnlyList<SavedNotebookPlot> Plots => _plots.AsReadOnly();
    internal bool Omitted { get; private set; }

    internal void Observe(JsonElement item, int cell, int output, CancellationToken token)
    {
        if (item.ValueKind != JsonValueKind.Object) return;
        var dataCount = 0;
        var candidates = 0;
        JsonElement png = default;
        var htmlCount = 0;
        string? html = null;
        var htmlCandidate = false;
        foreach (var property in item.EnumerateObject())
        {
            if (property.Name != "data") continue;
            dataCount++;
            if (property.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var mime in property.Value.EnumerateObject())
            {
                if (mime.Name == "image/png") { candidates++; png = mime.Value; }
                if (mime.Name != "text/html") continue;
                htmlCount++;
                if (mime.Value.ValueKind != JsonValueKind.String) continue;
                html = mime.Value.GetString()!;
                // Ordinary HTML is not a failed image attempt. Check the same
                // raw segment budget as the existing text projection before
                // scanning even an untrusted image-looking fragment.
                htmlCandidate |= html.Length > SavedNotebookPreview.MaximumSegmentChars ||
                    (html.Contains("<img", StringComparison.OrdinalIgnoreCase) &&
                     html.Contains("data:image/png", StringComparison.OrdinalIgnoreCase));
            }
        }
        if (candidates == 0 && !htmlCandidate) return;
        var direct = candidates == 1 && htmlCount == 0;
        var embedded = candidates == 0 && htmlCount == 1 && htmlCandidate && html is not null;
        if (++_attempts > MaxAttempts || (!direct && !embedded) || dataCount != 1 ||
            !UniqueDisplayType(item) || _inputLeft <= 0 || _outputLeft <= 0 || _pixelsLeft <= 0)
        {
            Omitted = true;
            return;
        }

        token.ThrowIfCancellationRequested();
        var budget = Math.Min(MaxImageBytes, _inputLeft);
        var decoded = direct ? TryDecode(png, budget, token, out var bytes)
            : TryDecodeLiteralHtml(html!, budget, token, out bytes);
        // Invalid image candidates also consume any allocated decoded budget.
        _inputLeft -= bytes.Length;
        if (!decoded || !DocxEmbeddedPngs.TrySanitize(bytes, _pixelsLeft, Math.Min(MaxImageBytes, _outputLeft), token,
                out var canonical, out var width, out var height, allowSignificantBits: true))
        {
            Omitted = true;
            return;
        }
        _outputLeft -= canonical.Length;
        _pixelsLeft -= width * height;
        _plots.Add(new(cell, output, new(canonical, width, height)));
    }

    private const string LiteralImageStart = "<img src=\"data:image/png;base64,";
    private const string LiteralImageEnd = "\">";

    private static bool TryDecodeLiteralHtml(string html, int budget, CancellationToken token, out byte[] bytes)
    {
        bytes = [];
        if (budget <= 0 || html.Length > SavedNotebookPreview.MaximumSegmentChars ||
            !html.EndsWith(LiteralImageEnd, StringComparison.Ordinal)) return false;
        var image = html.IndexOf(LiteralImageStart, StringComparison.Ordinal);
        if (image <= 0 || image > StaticHtmlDocument.MaximumCharacters ||
            html.Length < image + LiteralImageStart.Length + LiteralImageEnd.Length) return false;
        // No HTML decoder, generic URI parser, other image attribute, or
        // second source. The preceding fragment must be one complete table.
        if (!StaticHtmlDocument.IsNotebookPlotTable(html[..image])) return false;
        token.ThrowIfCancellationRequested();
        var encoded = html.AsSpan(image + LiteralImageStart.Length,
            html.Length - image - LiteralImageStart.Length - LiteralImageEnd.Length);
        if (encoded.Length > ((budget + 2) / 3) * 4) return false;
        foreach (var c in encoded)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return false;
        return TryDecodeCanonical(encoded, budget, out bytes);
    }

    private static bool UniqueDisplayType(JsonElement item)
    {
        var count = 0;
        var valid = false;
        foreach (var property in item.EnumerateObject())
        {
            if (property.Name != "output_type") continue;
            count++;
            valid = property.Value.ValueKind == JsonValueKind.String &&
                property.Value.GetString() is "display_data" or "execute_result";
        }
        return count == 0 || count == 1 && valid;
    }

    private static bool TryDecode(JsonElement value, int budget, CancellationToken token, out byte[] bytes)
    {
        bytes = [];
        if (budget <= 0) return false;
        var encoded = new StringBuilder(Math.Min(4096, MaxEncoded));
        var rawCount = 0;
        var pieces = 0;
        if (value.ValueKind == JsonValueKind.String)
        {
            if (!Append(value)) return false;
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in value.EnumerateArray())
                if (++pieces > 16_384 || !Append(part)) return false;
        }
        else return false;

        return TryDecodeCanonical(encoded.ToString(), budget, out bytes);

        bool Append(JsonElement part)
        {
            token.ThrowIfCancellationRequested();
            if (part.ValueKind != JsonValueKind.String) return false;
            var raw = part.GetString()!;
            if (raw.Length > MaxWrapped - rawCount) return false;
            rawCount += raw.Length;
            var maximum = ((budget + 2) / 3) * 4;
            foreach (var c in raw)
            {
                if (c is '\r' or '\n') continue;
                if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=') || encoded.Length >= maximum)
                    return false;
                encoded.Append(c);
            }
            return true;
        }
    }

    private static bool TryDecodeCanonical(ReadOnlySpan<char> encoded, int budget, out byte[] bytes)
    {
        bytes = [];
        if (encoded.Length == 0 || encoded.Length % 4 != 0) return false;
        var padding = encoded.EndsWith("==", StringComparison.Ordinal) ? 2 :
            encoded[^1] == '=' ? 1 : 0;
        var length = encoded.Length / 4 * 3 - padding;
        if (length <= 0 || length > budget) return false;
        bytes = new byte[length];
        // Require canonical padding and alphabet, not data URLs, non-ASCII,
        // arbitrary whitespace, or noncanonical trailing bits.
        return Convert.TryFromBase64Chars(encoded, bytes, out var written) && written == length &&
            encoded.SequenceEqual(Convert.ToBase64String(bytes).AsSpan());
    }
}
