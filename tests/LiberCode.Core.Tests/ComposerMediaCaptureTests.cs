using System.Buffers.Binary;
using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerMediaCaptureTests
{
    [Theory]
    [InlineData(16_000, false, false, false, ComposerMediaStatus.Ready)]
    [InlineData(16_000, true, false, false, ComposerMediaStatus.Silent)]
    [InlineData(16_000, false, false, true, ComposerMediaStatus.Canceled)]
    [InlineData(6_400, false, false, false, ComposerMediaStatus.Ready)]
    [InlineData(6_400, true, false, false, ComposerMediaStatus.Silent)]
    [InlineData(6_400, true, true, false, ComposerMediaStatus.Silent)]
    [InlineData(3_168, false, false, false, ComposerMediaStatus.Silent)]
    public async Task RecorderStreamsOnlyMemoryAndSilenceOrCancellationCannotInvokeWhisper(
        int byteCount, bool silent, bool click, bool canceled, ComposerMediaStatus expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var home = Directory.CreateTempSubdirectory("libercode-voice-fixture-");
        try
        {
            string Fixture(string name) => Path.Combine(home.FullName, name);
            var spool = Fixture("private");
            var model = Fixture("model.bin");
            await File.WriteAllTextAsync(model, "fixture model only");
            var signal = new byte[byteCount + 1];
            if (!silent)
                for (var i = 1; i < signal.Length; i += 2) signal[i] = 16;
            if (click) signal[1] = 16;
            signal[^1] = 0xA5; // Incomplete final sample must never leave the capture boundary.
            await File.WriteAllBytesAsync(Fixture("arecord.pcm"), signal);
            var recorder = await ExecutableFixture.WriteAsync(Fixture("arecord"), """
                #!/bin/sh
                [ "$*" = '-q -f S16_LE -r 16000 -c 1 -t raw' ] || exit 11
                cat "$0.pcm"
                touch "$0.ready"
                exec sleep 30
                """);
            var whisper = await ExecutableFixture.WriteAsync(Fixture("whisper-cli"), """
                #!/bin/sh
                [ "$1" = '--model' ] && [ -f "$2" ] &&
                    [ "$3" = '--file' ] && [ "$4" = '-' ] &&
                    [ "$5 $6 $7 $8 $9" = '--language auto --no-timestamps --output-txt --output-file' ] || exit 21
                output=${10}
                cat > "$0.received"
                [ "$(head -c 4 "$0.received")" = 'RIFF' ] || exit 22
                printf '%s\n' 'Locally transcribed fixture' > "$output.txt"
                touch "$0.used"
                """);
            var media = new ComposerMediaCapture(new(recorder, whisper, model), spool);
            Assert.True(media.VoiceAvailable);
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var userCancel = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            using var stop = new CancellationTokenSource();
            var capture = media.RecordAndTranscribeAsync(stop.Token, userCancel.Token);
            while (!File.Exists(recorder + ".ready")) await Task.Delay(10, budget.Token);
            // Wait for stdout to drain the complete fixture before taking the stop sample.
            await Task.Delay(100, budget.Token);
            if (canceled) userCancel.Cancel(); else stop.Cancel();
            var result = await capture;
            Assert.Equal(expected, result.Status);
            if (expected == ComposerMediaStatus.Ready)
            {
                Assert.Equal("Locally transcribed fixture", result.Text);
                var received = await File.ReadAllBytesAsync(whisper + ".received", budget.Token);
                Assert.Equal(byteCount + 44, received.Length);
                Assert.Equal(byteCount, BinaryPrimitives.ReadInt32LittleEndian(received.AsSpan(40, 4)));
                Assert.Equal(signal[..^1], received[44..]);
            }
            else
            {
                Assert.Null(result.Text);
                Assert.False(File.Exists(whisper + ".received"));
            }
            Assert.Equal(expected == ComposerMediaStatus.Ready, File.Exists(whisper + ".used"));
            Assert.False(Directory.Exists(spool) && Directory.EnumerateFileSystemEntries(spool).Any());
        }
        finally { home.Delete(true); }
    }

    [Theory]
    [InlineData(false, ComposerMediaStatus.PermissionDenied)]
    [InlineData(true, ComposerMediaStatus.Unavailable)]
    public async Task MissingConfigurationAndPermissionErrorsNeverInvokeTheTranscriber(bool missing, ComposerMediaStatus expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var home = Directory.CreateTempSubdirectory("libercode-voice-permission-");
        try
        {
            var model = Path.Combine(home.FullName, "model");
            if (!missing) await File.WriteAllTextAsync(model, "synthetic model");
            var record = await ExecutableFixture.WriteAsync(Path.Combine(home.FullName, "record"), """
                #!/bin/sh
                touch "$0.used"
                printf '%s\n' 'audio device: Permission denied' >&2
                exit 13
                """);
            var transcribe = await ExecutableFixture.WriteAsync(Path.Combine(home.FullName, "transcribe"),
                "#!/bin/sh\ntouch \"$0.used\"\n");
            var media = new ComposerMediaCapture(new(record, transcribe, model), home.FullName);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.Equal(expected, (await media.RecordAndTranscribeAsync(default, deadline.Token)).Status);
            Assert.Equal(!missing, File.Exists(record + ".used"));
            Assert.False(File.Exists(transcribe + ".used"));
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public async Task CancelDuringTranscriptionDeletesPartialOutputAndReturnsNoText()
    {
        if (!OperatingSystem.IsLinux()) return;
        var home = Directory.CreateTempSubdirectory("libercode-voice-transcribe-cancel-");
        try
        {
            var record = Path.Combine(home.FullName, "record");
            var whisper = Path.Combine(home.FullName, "whisper");
            var model = Path.Combine(home.FullName, "model");
            var spool = Path.Combine(home.FullName, "private");
            await File.WriteAllTextAsync(model, "model fixture");
            var pcm = new byte[16_000];
            for (var i = 1; i < pcm.Length; i += 2) pcm[i] = 16;
            await File.WriteAllBytesAsync(record + ".pcm", pcm);
            await ExecutableFixture.WriteAsync(record, """
                #!/bin/sh
                cat "$0.pcm"
                touch "$0.ready"
                exec sleep 30
                """);
            await ExecutableFixture.WriteAsync(whisper, """
                #!/bin/sh
                cat >/dev/null
                printf '%s\n' 'incomplete local text' > "${10}.txt"
                touch "$0.ready"
                exec sleep 30
                """);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            using var stop = new CancellationTokenSource();
            var media = new ComposerMediaCapture(new(record, whisper, model), spool);
            var capturing = media.RecordAndTranscribeAsync(stop.Token, cancel.Token);
            while (!File.Exists(record + ".ready")) await Task.Delay(10, timeout.Token);
            await Task.Delay(100, timeout.Token);
            stop.Cancel();
            while (!File.Exists(whisper + ".ready")) await Task.Delay(10, timeout.Token);
            cancel.Cancel();
            Assert.Equal(new(ComposerMediaStatus.Canceled), await capturing);
            Assert.Empty(Directory.EnumerateFileSystemEntries(spool));
        }
        finally { home.Delete(true); }
    }

    [Theory]
    [InlineData("linux", ComposerMediaStatus.Ready)]
    [InlineData("mac-argv", ComposerMediaStatus.Ready)]
    [InlineData("permission", ComposerMediaStatus.PermissionDenied)]
    [InlineData("closed", ComposerMediaStatus.Canceled)]
    [InlineData("invalid", ComposerMediaStatus.Failed)]
    [InlineData("cancel", ComposerMediaStatus.Canceled)]
    public async Task AreaPickerIsExplicitScopeAndLeavesNoTemporaryCapture(string scenario, ComposerMediaStatus expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var home = Directory.CreateTempSubdirectory("libercode-screenshot-fixture-");
        try
        {
            var spool = Path.Combine(home.FullName, "private");
            var tool = Path.Combine(home.FullName, "screenshot");
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==");
            await File.WriteAllBytesAsync(tool + ".png", png);
            await File.WriteAllTextAsync(tool + ".scenario", scenario);
            await ExecutableFixture.WriteAsync(tool, """
                #!/bin/sh
                scenario=$(cat "$0.scenario")
                if [ "$scenario" = 'mac-argv' ]; then
                  [ "$1 $2 $3 $4" = '-i -x -t png' ] || exit 19
                  output="$5"
                else
                  [ "$1 $2" = '--area --file' ] || exit 20
                  output="$3"
                fi
                case "$scenario" in
                  permission) printf '%s\n' 'access denied' >&2; exit 1;;
                  closed) exit 0;;
                  invalid) printf '%s' 'not a PNG' > "$output"; exit 0;;
                  cancel) touch "$0.ready"; exec sleep 30;;
                  *) cp "$0.png" "$output";;
                esac
                """);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var media = new ComposerMediaCapture(new(Screenshot: tool, MacScreenshot: scenario == "mac-argv"), spool);
            Assert.True(media.ScreenshotAvailable);
            var capturing = media.CaptureScreenshotAsync(cancel.Token);
            if (scenario == "cancel")
            {
                while (!File.Exists(tool + ".ready")) await Task.Delay(10, deadline.Token);
                cancel.Cancel();
            }
            var result = await capturing;
            Assert.Equal(expected, result.Status);
            if (expected == ComposerMediaStatus.Ready) Assert.Equal(png, result.Bytes);
            else Assert.Null(result.Bytes);
            Assert.Empty(Directory.EnumerateFileSystemEntries(spool));
        }
        finally { home.Delete(true); }
    }
}
