using System.Diagnostics;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalPdfPreviewSourceTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-pdf-source-");
    private string Root => OperatingSystem.IsMacOS() &&
        (_fixture.FullName.StartsWith("/var/", StringComparison.Ordinal) || _fixture.FullName.StartsWith("/tmp/", StringComparison.Ordinal))
        ? "/private" + _fixture.FullName : _fixture.FullName;
    private const string Recognizable = "%PDF-1.7\nsynthetic bytes only\n%%EOF\n";

    [Fact]
    public async Task RecognitionDoesNotOpenAndExplicitFakeOpenerReceivesOnlyExactReviewedFile()
    {
        var path = Path.Combine(Root, "Report.PDF");
        await File.WriteAllTextAsync(path, Recognizable);
        var report = await LocalPdfPreviewSource.InspectAsync(path, Root);
        Assert.Equal(LocalPdfPreviewStatus.Recognized, report.Status);
        var offer = Assert.IsType<LocalPdfPreviewOffer>(report.Offer);
        var attempts = new List<string>();

        Task<bool> FakeOpen(string target, CancellationToken token)
        {
            attempts.Add(target);
            return Task.FromResult(true);
        }

        Assert.Empty(attempts);
        Assert.Equal(LocalPdfPreviewStatus.Changed,
            await LocalPdfPreviewSource.RequestOpenAsync(offer, Root, () => false, FakeOpen));
        Assert.Empty(attempts);
        Assert.Equal(LocalPdfPreviewStatus.Changed,
            await LocalPdfPreviewSource.RequestOpenAsync(offer, Path.GetDirectoryName(Root)!, () => true, FakeOpen));
        Assert.Empty(attempts);
        Assert.Equal(LocalPdfPreviewStatus.Opened,
            await LocalPdfPreviewSource.RequestOpenAsync(offer, Root, () => true, FakeOpen));
        Assert.Equal([path], attempts);
    }

    [Fact]
    public async Task SameLengthReplacementAndScopeSwitchDuringValidationRefuseViewerHandoff()
    {
        var path = Path.Combine(Root, "report.pdf");
        await File.WriteAllTextAsync(path, Recognizable);
        var offer = Assert.IsType<LocalPdfPreviewOffer>((await LocalPdfPreviewSource.InspectAsync(path, Root)).Offer);
        var checks = 0;
        Task<bool> FakeOpen(string target, CancellationToken token) =>
            throw new InvalidOperationException("The fake platform opener must not be called.");

        Assert.Equal(LocalPdfPreviewStatus.Changed,
            await LocalPdfPreviewSource.RequestOpenAsync(offer, Root, () => ++checks == 1, FakeOpen));
        Assert.Equal(2, checks);

        await File.WriteAllTextAsync(path, Recognizable.Replace("synthetic", "different", StringComparison.Ordinal));
        Assert.Equal(Recognizable.Length, new FileInfo(path).Length);
        Assert.Equal(LocalPdfPreviewStatus.Changed,
            await LocalPdfPreviewSource.RequestOpenAsync(offer, Root, () => true, FakeOpen));
    }

    [Fact]
    public async Task RejectsExternalLocationsOversizeAndMisleadingPdfSuffixWithoutRendering()
    {
        var project = Directory.CreateDirectory(Path.Combine(Root, "active")).FullName;
        var other = Path.Combine(Root, "outside.pdf");
        await File.WriteAllTextAsync(other, Recognizable);
        var marked = Path.Combine(project, "renamed.pdf");
        await File.WriteAllTextAsync(marked, "<script>alert('not a PDF')</script>");
        var trailing = Path.Combine(project, "bad-eof.pdf");
        await File.WriteAllTextAsync(trailing, Recognizable + "<html>appended content</html>");
        var tooBig = Path.Combine(project, "too-big.pdf");
        await using (var stream = File.Create(tooBig))
            stream.SetLength(LocalPdfPreviewSource.MaximumBytes + 1L);

        await Verify(other, LocalPdfPreviewStatus.Disallowed);
        await Verify("https://invalid.example/document.pdf", LocalPdfPreviewStatus.Disallowed);
        await Verify("//untrusted/share/document.pdf", LocalPdfPreviewStatus.Disallowed);
        await Verify(marked, LocalPdfPreviewStatus.Unsupported);
        await Verify(trailing, LocalPdfPreviewStatus.Unsupported);
        await Verify(tooBig, LocalPdfPreviewStatus.TooLarge);
        await Verify(Path.Combine(project, "missing.pdf"), LocalPdfPreviewStatus.Missing);

        async Task Verify(string path, LocalPdfPreviewStatus status)
        {
            var inspected = await LocalPdfPreviewSource.InspectAsync(path, project);
            Assert.Equal(status, inspected.Status);
            Assert.Null(inspected.Offer);
        }
    }

    [PosixFact]
    public async Task SymlinksAndNonRegularLeafCannotBeReadEvenInsideCheckout()
    {
        var normal = Path.Combine(Root, "real.pdf");
        await File.WriteAllTextAsync(normal, Recognizable);
        var link = Path.Combine(Root, "link.pdf");
        File.CreateSymbolicLink(link, normal);
        var namedPipe = Path.Combine(Root, "pipe.pdf");
        var mkfifo = new ProcessStartInfo("/usr/bin/mkfifo") { WorkingDirectory = Root };
        mkfifo.ArgumentList.Add(namedPipe);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal(0, (await ProjectMachine.RunProcessAsync(mkfifo, null, timeout.Token)).ExitCode);
        Assert.Equal(LocalPdfPreviewStatus.Disallowed,
            (await LocalPdfPreviewSource.InspectAsync(link, Root, timeout.Token)).Status);
        Assert.Equal(LocalPdfPreviewStatus.Disallowed,
            (await LocalPdfPreviewSource.InspectAsync(namedPipe, Root, timeout.Token)).Status);
    }

    private sealed class PosixFactAttribute : FactAttribute
    {
        public PosixFactAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                Skip = "Uses POSIX symbolic link and named-pipe fixtures.";
        }
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
