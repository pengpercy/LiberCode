using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace LiberCode.Core.Composer;

public enum ComposerMediaStatus { Ready, Unavailable, PermissionDenied, Canceled, Silent, Failed }

public sealed record ComposerVoiceResult(ComposerMediaStatus Status, string? Text = null,
    RetainedComposerAudio? Retry = null);

// PCM is never exposed to callers, logged, serialized, or persisted by this
// handle. A retry transfers its one private buffer to exactly one operation.
public sealed class RetainedComposerAudio : IDisposable
{
    private byte[]? _pcm;
    private readonly int _count;
    private readonly string _language;

    internal RetainedComposerAudio(byte[] pcm, int count, string language) =>
        (_pcm, _count, _language) = (pcm, count, language);

    internal (byte[] Pcm, int Count, string Language)? Take() =>
        Interlocked.Exchange(ref _pcm, null) is { } pcm ? (pcm, _count, _language) : null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _pcm, null) is { } pcm)
            CryptographicOperations.ZeroMemory(pcm);
    }
}
public sealed record ComposerScreenshotResult(ComposerMediaStatus Status, byte[]? Bytes = null);
public sealed record ComposerMediaTools(string? Recorder = null, string? Transcriber = null,
    string? WhisperModel = null, string? Screenshot = null, bool MacScreenshot = false);

/// <summary>Device access occurs only when requested. Audio stays in memory and reaches an offline
/// whisper.cpp process on stdin. Temporary transcript/screenshot output is private and removed.</summary>
public sealed class ComposerMediaCapture(ComposerMediaTools tools, string? temporaryRoot = null)
{
    private const int SampleRate = 16_000;
    private const int MaxAudioBytes = 120 * SampleRate * 2;
    public const int MaxScreenshotBytes = 10 * 1024 * 1024;
    private const int MaxTranscriptCharacters = 24_000;
    private static ReadOnlySpan<byte> PngHeader => [137, 80, 78, 71, 13, 10, 26, 10];

    public static ComposerMediaCapture CreateLocal()
    {
        static string? Binary(string name) => new[] { "/usr/bin", "/usr/local/bin", "/opt/homebrew/bin" }
            .Select(directory => Path.Combine(directory, name)).FirstOrDefault(File.Exists);
        var linux = OperatingSystem.IsLinux();
        var mac = OperatingSystem.IsMacOS();
        return new(new(linux ? Binary("arecord") : null, linux ? Binary("whisper-cli") : null,
            Environment.GetEnvironmentVariable("LIBERCODE_LOCAL_WHISPER_MODEL"),
            mac ? Binary("screencapture") : linux ? Binary("gnome-screenshot") : null, mac));
    }

    public bool VoiceAvailable => IsFile(tools.Recorder) && IsFile(tools.Transcriber) && IsFile(tools.WhisperModel);
    public bool ScreenshotAvailable => IsFile(tools.Screenshot);

    private static bool IsFile(string? path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && File.Exists(path);

    public async Task<ComposerVoiceResult> RecordAndTranscribeAsync(CancellationToken finish, CancellationToken cancel)
    {
        var result = await RecordAndTranscribeAsync("auto", finish, cancel).ConfigureAwait(false);
        result.Retry?.Dispose();
        return result with { Retry = null };
    }

    public Task<ComposerVoiceResult> RecordAndTranscribeAsync(string language, CancellationToken finish,
        CancellationToken cancel, Func<CancellationToken, Task>? recorderReady = null) =>
        RecordAndTranscribeAsync(language, finish, cancel, recorderReady, microphone: null);

    public async Task<ComposerVoiceResult> RecordAndTranscribeAsync(string language, CancellationToken finish,
        CancellationToken cancel, Func<CancellationToken, Task>? recorderReady, LinuxMicrophoneId? microphone)
    {
        if (cancel.IsCancellationRequested) return new(ComposerMediaStatus.Canceled);
        if (!VoiceAvailable) return new(ComposerMediaStatus.Unavailable);
        if (finish.IsCancellationRequested) return new(ComposerMediaStatus.Silent);
        if (microphone is { } named && (!OperatingSystem.IsLinux() || !named.IsValid))
            return new(ComposerMediaStatus.Unavailable);
        var pcm = new byte[MaxAudioBytes];
        var count = 0;
        var keep = false;
        var captureLanguage = LocalDictationLanguage.Normalize(language);
        try
        {
            using var recording = CancellationTokenSource.CreateLinkedTokenSource(finish, cancel);
            recording.CancelAfter(TimeSpan.FromSeconds(recorderReady is null ? 120 : 5));
            var input = microphone is { } selected
                ? FormattableString.Invariant($"plughw:CARD={selected.Card},DEV={selected.Device}") : null;
            string[] recorderArgs = input is null
                ? ["-q", "-f", "S16_LE", "-r", "16000", "-c", "1", "-t", "raw"]
                : ["-D", input, "-q", "-f", "S16_LE", "-r", "16000", "-c", "1", "-t", "raw"];
            using (var recorder = Start(tools.Recorder!, recorderArgs))
            {
                var error = ReadBoundedTextAsync(recorder.StandardError, 4096);
                try
                {
                    while (count < pcm.Length)
                    {
                        var read = await recorder.StandardOutput.BaseStream.ReadAsync(pcm.AsMemory(count), recording.Token)
                            .ConfigureAwait(false);
                        if (read == 0) break;
                        count += read;
                        // A process handle alone does not prove the device opened.
                        // Hold mode waits for the first complete PCM sample.
                        if (count >= 2 && recorderReady is { } ready)
                        {
                            recorderReady = null;
                            recording.CancelAfter(TimeSpan.FromSeconds(120));
                            await ready(recording.Token).WaitAsync(recording.Token).ConfigureAwait(false);
                        }
                    }
                    if (count < pcm.Length)
                    {
                        await recorder.WaitForExitAsync(recording.Token).ConfigureAwait(false);
                        if (recorder.ExitCode != 0) return new(ReadDeviceError(await error.ConfigureAwait(false)));
                    }
                }
                catch (OperationCanceledException) when (recording.IsCancellationRequested) { }
                finally
                {
                    await StopAsync(recorder).ConfigureAwait(false);
                    await ObserveAsync(error).ConfigureAwait(false);
                }
            }
            cancel.ThrowIfCancellationRequested();
            // The initial click authorizes capture only. An unexpected EOF or timer
            // must not act as the second, explicit stop-and-transcribe action.
            if (!finish.IsCancellationRequested) return new(ComposerMediaStatus.Failed);
            count &= ~1; // S16_LE: remove a partial sample after stopping.
            if (!HasAudibleInput(pcm.AsSpan(0, count))) return new(ComposerMediaStatus.Silent);
            // The input now belongs to the transcribe stage: clean cancellation
            // or success clears it; only a failed transcribe offers exact retry.
            var result = await TranscribeCapturedAsync(pcm, count, captureLanguage, cancel).ConfigureAwait(false);
            keep = result.Retry is not null;
            return result;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new(ComposerMediaStatus.Canceled); }
        catch (Exception e) when (IsDeviceError(e)) { return new(ComposerMediaStatus.Failed); }
        finally { if (!keep) CryptographicOperations.ZeroMemory(pcm); }
    }

    public async Task<ComposerVoiceResult> RetryTranscriptionAsync(RetainedComposerAudio retained, CancellationToken cancel)
    {
        if (retained.Take() is not { } capture) return new(ComposerMediaStatus.Canceled);
        var transferred = false;
        try
        {
            var result = await TranscribeCapturedAsync(capture.Pcm, capture.Count, capture.Language, cancel).ConfigureAwait(false);
            transferred = result.Retry is not null;
            return result;
        }
        finally
        {
            if (!transferred) CryptographicOperations.ZeroMemory(capture.Pcm);
        }
    }

    private async Task<ComposerVoiceResult> TranscribeCapturedAsync(byte[] pcm, int count, string language, CancellationToken cancel)
    {
        ComposerVoiceResult result;
        try
        {
            cancel.ThrowIfCancellationRequested();
            result = await TranscribeAsync(pcm.AsMemory(0, count), language, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new(ComposerMediaStatus.Canceled); }
        catch (Exception error) when (IsDeviceError(error)) { result = new(ComposerMediaStatus.Failed); }
        if (cancel.IsCancellationRequested) return new(ComposerMediaStatus.Canceled);
        return result.Status == ComposerMediaStatus.Failed
            ? result with { Retry = new(pcm, count, language) }
            : result;
    }

    public async Task<ComposerScreenshotResult> CaptureScreenshotAsync(CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return new(ComposerMediaStatus.Canceled);
        if (!ScreenshotAvailable) return new(ComposerMediaStatus.Unavailable);
        DirectoryInfo? directory = null;
        try
        {
            directory = CreateTemporaryDirectory();
            var capture = Path.Combine(directory.FullName, "selection.png");
            // Both tools bring up an OS area picker; there is no whole-screen fallback.
            string[] args = tools.MacScreenshot ? ["-i", "-x", "-t", "png", capture]
                : ["--area", "--file", capture];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            using var process = Start(tools.Screenshot!, args);
            var error = ReadBoundedTextAsync(process.StandardError, 4096);
            var discard = ReadBoundedTextAsync(process.StandardOutput, 0);
            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                var diagnose = await error.WaitAsync(deadline.Token).ConfigureAwait(false);
                var file = new FileInfo(capture);
                if (process.ExitCode != 0)
                    return new(ReadDeviceError(diagnose, noOutputIsCanceled: !file.Exists && diagnose.Length == 0));
                if (!file.Exists) return new(ComposerMediaStatus.Canceled);
                if (file.LinkTarget is not null || file.Length < PngHeader.Length || file.Length > MaxScreenshotBytes)
                    return new(ComposerMediaStatus.Failed);
                await using var stream = File.OpenRead(capture);
                var image = new byte[checked((int)file.Length)];
                await stream.ReadExactlyAsync(image.AsMemory(), deadline.Token).ConfigureAwait(false);
                if (!image.AsSpan(0, PngHeader.Length).SequenceEqual(PngHeader) || stream.ReadByte() != -1)
                    return new(ComposerMediaStatus.Failed);
                cancel.ThrowIfCancellationRequested();
                return new(ComposerMediaStatus.Ready, image);
            }
            finally
            {
                await StopAsync(process).ConfigureAwait(false);
                await ObserveAsync(error).ConfigureAwait(false);
                await ObserveAsync(discard).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { return new(ComposerMediaStatus.Canceled); }
        catch (Exception e) when (IsDeviceError(e)) { return new(ComposerMediaStatus.Failed); }
        finally { DeleteTemporaryDirectory(directory); }
    }

    private async Task<ComposerVoiceResult> TranscribeAsync(ReadOnlyMemory<byte> pcm, string language, CancellationToken cancel)
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var output = Path.Combine(directory.FullName, "transcript");
            // whisper.cpp accepts an in-memory WAV via stdin. A local model path is required;
            // no endpoint, downloaded preset, project executable or cloud fallback is accepted.
            string[] args = ["--model", tools.WhisperModel!, "--file", "-", "--language", language,
                "--no-timestamps", "--output-txt", "--output-file", output, "--no-prints"];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            using var transcriber = Start(tools.Transcriber!, args, input: true);
            var diagnostics = ReadBoundedTextAsync(transcriber.StandardError, 0);
            var discard = ReadBoundedTextAsync(transcriber.StandardOutput, 0);
            try
            {
                var input = transcriber.StandardInput.BaseStream;
                await WritePcmWaveAsync(input, pcm, deadline.Token).ConfigureAwait(false);
                await input.FlushAsync(deadline.Token).ConfigureAwait(false);
                transcriber.StandardInput.Close();
                await transcriber.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                var file = new FileInfo(output + ".txt");
                if (transcriber.ExitCode != 0 || !file.Exists || file.LinkTarget is not null ||
                    file.Length > MaxTranscriptCharacters * 4) return new(ComposerMediaStatus.Failed);
                using var reader = new StreamReader(file.FullName);
                var text = (await ReadBoundedTextAsync(reader, MaxTranscriptCharacters)
                    .WaitAsync(deadline.Token).ConfigureAwait(false)).Trim();
                cancel.ThrowIfCancellationRequested();
                return text.Length == 0 ? new(ComposerMediaStatus.Silent) : new(ComposerMediaStatus.Ready, text);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                return new(ComposerMediaStatus.Failed);
            }
            finally
            {
                await StopAsync(transcriber).ConfigureAwait(false);
                await ObserveAsync(diagnostics).ConfigureAwait(false);
                await ObserveAsync(discard).ConfigureAwait(false);
            }
        }
        finally { DeleteTemporaryDirectory(directory); }
    }

    private DirectoryInfo CreateTemporaryDirectory()
    {
        if (temporaryRoot is not null)
            Directory.CreateDirectory(temporaryRoot);
        var directory = Path.Combine(temporaryRoot ?? Path.GetTempPath(), "libercode-media-" + Guid.NewGuid().ToString("N"));
        return OperatingSystem.IsWindows() ? Directory.CreateDirectory(directory) :
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void DeleteTemporaryDirectory(DirectoryInfo? directory)
    {
        try { directory?.Delete(recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Process Start(string executable, string[] args, bool input = false)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardInput = input,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath()
        };
        if (input)
        {
            info.StandardInputEncoding = new System.Text.UTF8Encoding(false);
            // Do not forward application/provider credentials or proxy settings to inference.
            info.Environment.Clear();
            info.Environment["PATH"] = "/usr/bin:/bin:/usr/local/bin";
            info.Environment["LANG"] = "C.UTF-8";
        }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Could not start local media tool.");
    }

    private static async Task StopAsync(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception e) when (IsDeviceError(e) || e is TimeoutException) { }
    }

    private static async Task ObserveAsync(Task task)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or TimeoutException) { }
    }

    private static bool IsDeviceError(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException;

    private static ComposerMediaStatus ReadDeviceError(string error, bool noOutputIsCanceled = false) =>
        new[] { "permission denied", "access denied", "not authorized", "operation not permitted", "access is denied" }
            .Any(token => error.Contains(token, StringComparison.OrdinalIgnoreCase))
                ? ComposerMediaStatus.PermissionDenied
                : noOutputIsCanceled ? ComposerMediaStatus.Canceled : ComposerMediaStatus.Failed;

    private static async Task<string> ReadBoundedTextAsync(StreamReader reader, int maximum)
    {
        var text = new System.Text.StringBuilder();
        var buffer = new char[2048];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) is var count && count > 0)
                text.Append(buffer, 0, Math.Min(count, maximum - text.Length));
            return text.ToString();
        }
        finally { Array.Clear(buffer); }
    }

    private static bool HasAudibleInput(ReadOnlySpan<byte> pcm)
    {
        // Require 100 ms of audible samples, without a separate minimum recording length.
        var audible = 0;
        for (var i = 0; i < pcm.Length; i += 2)
        {
            if (Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm[i..])) >= 256 &&
                ++audible >= SampleRate / 10) return true;
        }
        return false;
    }

    // This only frames an already authorized local recording for stdin. The
    // memory slice is byte-exact, independent of its backing offset.
    internal static async ValueTask WritePcmWaveAsync(Stream input, ReadOnlyMemory<byte> pcm, CancellationToken token)
    {
        if (pcm.Length == 0 || pcm.Length > MaxAudioBytes || (pcm.Length & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(pcm), "Local PCM must contain complete mono S16_LE samples within the recording limit.");
        token.ThrowIfCancellationRequested();
        await input.WriteAsync(WaveHeader(pcm.Length), token).ConfigureAwait(false);
        await input.WriteAsync(pcm, token).ConfigureAwait(false);
    }

    private static byte[] WaveHeader(int length)
    {
        var header = new byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), length + 36);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), length);
        return header;
    }
}
