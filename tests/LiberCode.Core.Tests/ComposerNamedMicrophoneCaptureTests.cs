using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerNamedMicrophoneCaptureTests
{
    [Fact]
    public async Task NamedRecorderGetsOneDeviceArgumentAndDoesNotFallbackAfterFailure()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new RecorderFixture();
        var capture = await fixture.ConfigureAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var result = await capture.RecordAndTranscribeAsync("auto", CancellationToken.None, timeout.Token,
            recorderReady: null, microphone: new("USB_Mic", 7));

        Assert.Equal(ComposerMediaStatus.PermissionDenied, result.Status);
        Assert.Null(result.Text);
        Assert.Null(result.Retry);
        // The fixture emits argc and exactly one line per argv entry. A joined
        // value/shell string or an unexpected second (fallback) launch fails.
        Assert.Equal(new[]
        {
            "11", "-D", "plughw:CARD=USB_Mic,DEV=7", "-q", "-f", "S16_LE", "-r", "16000", "-c", "1", "-t", "raw"
        }, await File.ReadAllLinesAsync(fixture.RecorderOutput, timeout.Token));
        Assert.False(File.Exists(fixture.TranscriberOutput));
    }

    [Theory]
    [InlineData("USB,DEV=0", 7)]
    [InlineData("-default", 0)]
    [InlineData("USB", -1)]
    [InlineData("USB", 256)]
    [InlineData("", 0)]
    public async Task InvalidNamedTargetCannotLaunchEitherProgram(string card, int device)
    {
        var id = new LinuxMicrophoneId(card, device);
        Assert.False(id.IsValid);
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new RecorderFixture();
        var capture = await fixture.ConfigureAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var result = await capture.RecordAndTranscribeAsync("auto", CancellationToken.None, timeout.Token,
            recorderReady: null, microphone: id);

        Assert.Equal(new ComposerVoiceResult(ComposerMediaStatus.Unavailable), result);
        Assert.False(File.Exists(fixture.RecorderOutput));
        Assert.False(File.Exists(fixture.TranscriberOutput));
    }

    private sealed class RecorderFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-named-mic-");
        private string Recorder => Path.Combine(_directory.FullName, "fixture-recorder");
        private string Transcriber => Path.Combine(_directory.FullName, "fixture-transcriber");
        internal string RecorderOutput => Recorder + ".argv";
        internal string TranscriberOutput => Transcriber + ".used";

        internal async Task<ComposerMediaCapture> ConfigureAsync()
        {
            var model = Path.Combine(_directory.FullName, "fixture-model");
            await File.WriteAllTextAsync(model, "fixture model only");
            await ExecutableFixture.WriteAsync(Recorder, """
                #!/bin/sh
                printf '%s\n' "$#" "$@" >> "$0.argv"
                printf '%s\n' 'fixture audio device: Permission denied' >&2
                exit 13
                """);
            await ExecutableFixture.WriteAsync(Transcriber, "#!/bin/sh\ntouch \"$0.used\"\n");
            var media = new ComposerMediaCapture(new(Recorder, Transcriber, model), _directory.FullName);
            Assert.True(media.VoiceAvailable);
            return media;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
