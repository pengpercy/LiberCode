using System.Globalization;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

/// <summary>Presentation bounds for a parsed hunk body, never a replacement for the Git source.</summary>
public readonly record struct GitHunkLinePreview(int VisibleLength, int Omitted)
{
    private const int Limit = 1000;

    public static GitHunkLinePreview Measure(string marker, string source)
    {
        var length = source.EndsWith('\r') ? source.Length - 1 : source.Length;
        if (marker is not ("+" or "-" or " ") || length <= Limit) return new(source.Length, 0);
        // T3 counts UTF-16 units, but never cuts through a surrogate pair.
        var kept = char.IsSurrogatePair(source, Limit - 1) ? Limit - 1 : Limit;
        return new(kept, length - kept);
    }

    // Only check the byte count on an explicit full-line copy, never during layout.
    public static bool FitsClipboard(string source) =>
        source.Length <= PreviewTextDecoder.MaximumBytes &&
        Encoding.UTF8.GetByteCount(source) <= PreviewTextDecoder.MaximumBytes;

    public string FormatNote(string format = "…[{0:N0} more characters]") =>
        Omitted == 0 ? "" : string.Format(CultureInfo.InvariantCulture, format, Omitted);
}
