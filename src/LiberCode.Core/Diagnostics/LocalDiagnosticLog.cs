using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LiberCode.Core.Diagnostics;

/// <summary>Local structured breadcrumbs. Callers supply fixed event codes, never message or path text.</summary>
public sealed partial class LocalDiagnosticLog
{
    private const int RetainedSegments = 14;
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _name;
    private readonly int _maxBytes;
    private bool _started;

    public LocalDiagnosticLog(string directory, int maxBytes = 512 * 1024)
    {
        _directory = directory;
        _name = FormattableString.Invariant($"libercode-{DateTime.UtcNow:yyyyMMddTHHmmssfffffff}-{Environment.ProcessId}-{Guid.NewGuid():N}");
        _maxBytes = Math.Max(4096, maxBytes);
    }

    public static string DefaultDirectory()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return OperatingSystem.IsMacOS() ? Path.Combine(user, "Library", "Logs", "LiberCode")
            : OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiberCode", "logs")
            : Path.Combine(user, ".libercode", "logs");
    }

    public void Write(string eventCode, Exception? exception = null, int? value = null, string? phase = null,
        long? elapsedMicroseconds = null)
    {
        try
        {
            if (!IsCode(eventCode) || phase is not null && !IsCode(phase)) return;
            var line = new StringBuilder().Append(DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture))
                .Append(' ').Append(eventCode);
            if (phase is not null) line.Append(" phase=").Append(phase);
            if (value is { } numeric) line.Append(" value=").Append(numeric.ToString(CultureInfo.InvariantCulture));
            if (elapsedMicroseconds is >= 0)
                line.Append(" elapsed_us=").Append(elapsedMicroseconds.Value.ToString(CultureInfo.InvariantCulture));
            for (var depth = 0; exception is not null && depth < 4; depth++, exception = exception.InnerException)
            {
                var typeName = exception.GetType().FullName;
                if (!TryAppendMetadata(line, depth == 0 ? " exception=" : " inner=") ||
                    !TryAppendMetadata(line, IsSafeMetadataName(typeName) ? typeName! : "<unavailable>"))
                    break;
                line.Append(" hresult=0x").Append(exception.HResult.ToString("X8", CultureInfo.InvariantCulture));
                // No Exception.Message, Data, source paths, argument values or free-form stack strings.
                // Reflection metadata may be incomplete in NativeAOT; the phase and type remain useful.
                if (exception is Microsoft.Data.Sqlite.SqliteException sqlite)
                    line.Append(" sqlite=").Append(sqlite.SqliteErrorCode).Append('/').Append(sqlite.SqliteExtendedErrorCode);
                if (exception is HttpRequestException { StatusCode: { } status } && (int)status is >= 400 and <= 599)
                    line.Append(" http_status=").Append(((int)status).ToString(CultureInfo.InvariantCulture));
                AppendFrames(line, exception);
                if (line.Length >= _maxBytes) break;
            }
            var bytes = EncodeRecord(line.ToString());
            lock (_gate) Append(bytes);
        }
        catch (Exception)
        {
            // A full disk, unavailable directory or diagnostic code failure must not change app behavior.
        }
    }

    private void AppendFrames(StringBuilder line, Exception exception)
    {
        if (line.Length >= _maxBytes) return;
        try
        {
            var trace = new StackTrace(exception, fNeedFileInfo: false);
            for (var index = 0; index < Math.Min(16, trace.FrameCount); index++)
            {
                if (trace.GetFrame(index) is not { } frame) continue;
                var method = DiagnosticMethodInfo.Create(frame);
                if (method is not null && IsSafeMetadataName(method.DeclaringTypeName) && IsSafeMetadataName(method.Name) &&
                    (!TryAppendMetadata(line, " | ") || !TryAppendMetadata(line, method.DeclaringTypeName!) ||
                        !TryAppendMetadata(line, ".") || !TryAppendMetadata(line, method.Name!)))
                    break;
            }
        }
        catch (Exception) { /* keep the rest of the record without unavailable method metadata */ }
    }

    private bool TryAppendMetadata(StringBuilder line, string value)
    {
        // A UTF-16-length ceiling also bounds the intermediate before UTF-8
        // encoding. EncodeRecord applies the precise byte limit and suffix.
        var remaining = Math.Max(0, _maxBytes - line.Length);
        line.Append(value.AsSpan(0, Math.Min(remaining, value.Length)));
        return line.Length < _maxBytes;
    }

    private static bool IsSafeMetadataName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        // Metadata is not free-form diagnostic text. Reflection/IL can supply names
        // that contain newlines and paths even when Exception.Message is excluded.
        foreach (var rune in name.EnumerateRunes())
            if (!Rune.IsLetterOrDigit(rune) && rune.Value is not ('.' or '+' or '_' or '<' or '>' or
                '`' or '[' or ']' or ',' or '=' or ' ' or '-' or '&' or '*' or '$'))
                return false;
        return true;
    }

    private byte[] EncodeRecord(string line)
    {
        if (Encoding.UTF8.GetByteCount(line) < _maxBytes)
            return Encoding.UTF8.GetBytes(line + "\n");

        // Leave room for a complete line terminator. The encoder avoids
        // splitting a UTF-8 code point while trimming unusually long metadata.
        ReadOnlySpan<byte> suffix = " [truncated]\n"u8;
        var buffer = new byte[_maxBytes];
        Encoding.UTF8.GetEncoder().Convert(line, buffer.AsSpan(0, buffer.Length - suffix.Length), flush: true,
            out _, out var written, out _);
        suffix.CopyTo(buffer.AsSpan(written));
        return buffer[..(written + suffix.Length)];
    }

    private void Append(byte[] bytes)
    {
        var path = Path.Combine(_directory, _name + ".log");
        if (!_started || !Directory.Exists(_directory))
        {
            // A temporary file blocker or missing volume must never disable
            // diagnostics permanently. The next write can recreate the usual
            // private path once it is available again, without replacing it.
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_directory);
            else Directory.CreateDirectory(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (!_started)
            {
                _started = true;
                try { Prune(); }
                catch (Exception) { /* writing the current log matters more than cleanup */ }
            }
        }
        var older = Path.Combine(_directory, _name + ".older.log");
        var staged = Path.Combine(_directory, _name + RotationStageSuffix);
        RecoverRotation(path, older, staged);

        if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > _maxBytes)
        {
            // Publish a complete next segment before moving the active one.
            // A blocked rename keeps the candidate available to the next write.
            using (var pending = OpenPrivateLog(staged, FileMode.CreateNew))
            {
                pending.Write(bytes);
                pending.Flush(flushToDisk: true);
            }
            RecoverRotation(path, older, staged);
            return;
        }

        using var file = OpenPrivateLog(path, FileMode.Append);
        file.Write(bytes);
        file.Flush();
    }

    private static FileStream OpenPrivateLog(string path, FileMode mode)
    {
        if (File.Exists(path) && !IsOwnLogFile(path)) throw new IOException("Invalid diagnostic segment.");
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.ReadWrite };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private const string RotationStageSuffix = ".rotating.log";

    private void RecoverRotation(string current, string older, string staged)
    {
        if (!File.Exists(staged)) return;
        if (!IsOwnLogFile(staged)) throw new IOException("Invalid diagnostic rotation candidate.");
        // Check the metadata before opening; empty/special files and
        // unbounded candidates must not block the diagnostic write.
        var size = new FileInfo(staged).Length;
        var complete = false;
        if (size is > 0 && size <= _maxBytes)
        {
            using var candidate = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read);
            // An interrupted staging write must not replace the active file.
            // A flushed record always has exactly one newline at its end.
            complete = candidate.Length == size && HasCompleteStagedRecord(candidate);
        }
        if (!complete)
        {
            File.Delete(staged);
            return;
        }
        if (File.Exists(current))
        {
            if (!IsOwnLogFile(current) || (File.Exists(older) && !IsOwnLogFile(older)))
                throw new IOException("Invalid diagnostic rotation companion.");
            File.Move(current, older, overwrite: true);
        }
        File.Move(staged, current, overwrite: false);
    }

    private static bool HasCompleteStagedRecord(FileStream candidate)
    {
        var bytes = new byte[checked((int)candidate.Length)];
        if (candidate.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length ||
            candidate.Length != bytes.Length || bytes.AsSpan().IndexOf((byte)'\n') != bytes.Length - 1)
            return false;
        try { return TryReadLifecycleLine(StrictUtf8.GetString(bytes.AsSpan(0, bytes.Length - 1)), new LifecycleEvidence()); }
        catch (DecoderFallbackException) { return false; }
    }

    private void Prune()
    {
        // A run can own the current and rotated segment. Reserve two slots
        // for this run; never prune an older segment on its own merely because
        // it sorts differently by filename suffix.
        var previousRuns = Directory.EnumerateFiles(_directory, "libercode-*.log")
            .Select(file => (File: file, Run: TryGetRunName(file)))
            .Where(item => item.Run is not null && string.CompareOrdinal(item.Run, _name) < 0 && IsOwnLogFile(item.File))
            .Select(item => (item.File, Run: item.Run!));

        foreach (var candidate in SelectRetiredSegments(previousRuns, RetainedSegments))
        {
            try
            {
                if (IsOwnLogFile(candidate)) File.Delete(candidate);
            }
            catch (IOException) { /* Another writer or local policy can keep one old file. */ }
            catch (UnauthorizedAccessException) { /* Never force removal. */ }
        }
    }

    // Takes prefiltered owned segments from previous runs only; pure accounting.
    internal static IEnumerable<string> SelectRetiredSegments(IEnumerable<(string File, string Run)> priorSegments, int retainedSegments)
    {
        var remaining = Math.Max(0, retainedSegments - 2);
        foreach (var run in priorSegments.GroupBy(item => item.Run, StringComparer.Ordinal)
                     .OrderByDescending(group => group.Key, StringComparer.Ordinal))
        {
            var count = run.Count();
            if (count <= remaining)
            {
                remaining -= count;
                continue;
            }

            // Keep the newest complete prefix, not an older single segment
            // squeezed into the final slot instead of a newer rotated run.
            remaining = 0;
            foreach (var segment in run)
                yield return segment.File;
        }
    }

    private static bool IsCode(string value) => IsFieldCode(value);
}
