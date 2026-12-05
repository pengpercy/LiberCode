using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Inert export of the original proposal, not its folded display text.</summary>
public static class ProviderPlanMarkdownExport
{
    private static readonly UTF8Encoding Encoding = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    public const string SuggestedFileName = "plan.md";

    public static byte[] Encode(string body) => Encoding.GetBytes(body);

    public static bool IsLocalTarget(Uri uri, string? path) => uri.IsAbsoluteUri && uri.IsFile && !uri.IsUnc &&
        string.IsNullOrEmpty(uri.Host) && !string.IsNullOrWhiteSpace(path) &&
        !path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith("\\\\", StringComparison.Ordinal) &&
        Path.IsPathFullyQualified(path);

    public static async Task WriteAsync(Stream target, ReadOnlyMemory<byte> contents)
    {
        if (!target.CanWrite || !target.CanSeek)
            throw new IOException("The chosen file is not writable as a local seekable file.");
        target.Position = 0;
        target.SetLength(0);
        await target.WriteAsync(contents).ConfigureAwait(false);
        await target.FlushAsync().ConfigureAwait(false);
    }
}
