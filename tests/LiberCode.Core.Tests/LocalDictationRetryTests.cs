using System.Buffers.Binary;
using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalDictationRetryTests
{
    [Fact]
    public async Task FailedTranscriptionHandsOffOneBoundedBufferAndRetryReusesLanguageAndBytesOnce()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateTempSubdirectory("libercode-dictation-retry-");
        try
        {
            string PathTo(string name) => Path.Combine(folder.FullName, name);
            await File.WriteAllTextAsync(PathTo("model"), "inert model");
            var pcm = new byte[16_000];
            for (var i = 1; i < pcm.Length; i += 2) pcm[i] = 16;
            await File.WriteAllBytesAsync(PathTo("recorder.pcm"), pcm);
            var recorder = await ExecutableFixture.WriteAsync(PathTo("recorder"), """
                #!/bin/sh
                cat "$0.pcm"
                printf '%s\n' started >> "$0.called"
                exec sleep 30
                """);
            var whisper = await ExecutableFixture.WriteAsync(PathTo("whisper"), """
                #!/bin/sh
                printf '%s\n' "$6" >> "$0.languages"
                cat > "$0.wave"
                if [ ! -f "$0.first" ]; then mv "$0.wave" "$0.first"; exit 1; fi
                cmp "$0.wave" "$0.first" || exit 4
                printf '%s\n' 'bonjour' > "${10}.txt"
                """);
            var media = new ComposerMediaCapture(new(recorder, whisper, PathTo("model")), PathTo("spool"));
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var finish = new CancellationTokenSource();
            var operation = media.RecordAndTranscribeAsync("fr", finish.Token, budget.Token);
            while (!File.Exists(recorder + ".called")) await Task.Delay(10, budget.Token);
            await Task.Delay(100, budget.Token); // Give stdout time to drain before the explicit stop.
            finish.Cancel();
            var failed = await operation;
            Assert.Equal(ComposerMediaStatus.Failed, failed.Status);
            using var retained = Assert.IsType<RetainedComposerAudio>(failed.Retry);
            Assert.Null(failed.Text);
            var recovered = await media.RetryTranscriptionAsync(retained, budget.Token);
            Assert.Equal(new(ComposerMediaStatus.Ready, "bonjour"), recovered);
            Assert.Equal(ComposerMediaStatus.Canceled, (await media.RetryTranscriptionAsync(retained, budget.Token)).Status);
            Assert.Single(await File.ReadAllLinesAsync(recorder + ".called", budget.Token));
            Assert.Equal(new[] { "fr", "fr" }, await File.ReadAllLinesAsync(whisper + ".languages", budget.Token));
            var audio = await File.ReadAllBytesAsync(whisper + ".first", budget.Token);
            Assert.Equal(pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(audio.AsSpan(40, 4)));
            Assert.Equal(pcm, audio[44..]);
            Assert.Empty(Directory.EnumerateFileSystemEntries(PathTo("spool")));
        }
        finally { folder.Delete(recursive: true); }
    }
}
