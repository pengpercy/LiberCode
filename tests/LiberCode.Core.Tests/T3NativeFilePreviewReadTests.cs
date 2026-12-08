using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeFilePreviewReadTests
{
    [Fact]
    public void NativeDecoderAcceptsCompleteTextWithoutAnExternalSignal()
    {
        const string text = "native text\r\n后一行 🚀";
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(new DecodedPreviewText(text, false), PreviewTextDecoder.Decode(bytes));
    }

    [Fact]
    public void NativeDecoderDropsAnIncompleteScalarAtTheByteBudgetAndMarksTruncation()
    {
        var prefix = new string('a', PreviewTextDecoder.MaximumBytes - 1);
        var bytes = Encoding.UTF8.GetBytes(prefix + "🚀" + "not included");
        var decoded = PreviewTextDecoder.Decode(bytes);
        Assert.True(decoded.Truncated);
        Assert.Equal(prefix, decoded.Text);
        Assert.DoesNotContain('\uFFFD', decoded.Text);
    }

    [Fact]
    public async Task NativeRasterReadRejectsAnOversizedLocalFileWithoutReturningBytes()
    {
        var root = Directory.CreateTempSubdirectory("libercode-file-preview-bound-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.png");
            await using (var file = File.Create(path))
                file.SetLength(LocalMediaPreviewPolicy.MaxBytes + 1L);
            var result = await LocalMediaPreviewSource.ReadAsync(path, [root.FullName]);
            Assert.Equal(LocalMediaPreviewError.TooLarge, result.Error);
            Assert.Null(result.Bytes);
            Assert.Equal(LocalMediaPreviewPolicy.MaxBytes + 1L, new FileInfo(path).Length);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AlreadyCancelledNativePdfInspectionStopsBeforeOpeningAndDoesNotPoisonLaterRead()
    {
        var root = Directory.CreateTempSubdirectory("libercode-file-preview-cancel-");
        try
        {
            // The PDF recognizer needs an ordinary physical path; these are the
            // macOS aliases used by its existing disposable fixtures.
            var pathRoot = OperatingSystem.IsMacOS() &&
                (root.FullName.StartsWith("/var/", StringComparison.Ordinal) || root.FullName.StartsWith("/tmp/", StringComparison.Ordinal))
                ? "/private" + root.FullName : root.FullName;
            var path = Path.Combine(pathRoot, "fixture.pdf");
            await File.WriteAllTextAsync(path, "%PDF-1.7\nfixture bytes only\n%%EOF\n");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                LocalPdfPreviewSource.InspectAsync(path, pathRoot, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            var fresh = await LocalPdfPreviewSource.InspectAsync(path, pathRoot);
            Assert.Equal(LocalPdfPreviewStatus.Recognized, fresh.Status);
            Assert.NotNull(fresh.Offer);
        }
        finally { root.Delete(recursive: true); }
    }
}
