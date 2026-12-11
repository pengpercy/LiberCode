using System.Globalization;
using System.Text;

namespace LiberCode.Core.Diagnostics;

public enum PreviousDesktopRun
{
    None,
    NormalExit,
    ClosureNotRecorded,
    FailureRecorded,
    Unclassified
}

public sealed partial class LocalDiagnosticLog
{
    private const int MaxPreviousRecordBytes = 512 * 1024;
    private const int MaxPreviousSegmentBytes = MaxPreviousRecordBytes + 8192;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    public PreviousDesktopRun ReadPreviousDesktopRun()
    {
        try
        {
            if (!Directory.Exists(_directory)) return PreviousDesktopRun.None;

            var candidates = Directory.EnumerateFiles(_directory, "libercode-*.log")
                .Select(file => (File: file, Run: TryGetRunName(file)))
                // Ignore this process and logs started after it (e.g. another
                // launch still waiting to record its secondary-instance marker).
                .Where(item => item.Run is not null && string.CompareOrdinal(item.Run, _name) < 0 && IsOwnLogFile(item.File))
                .GroupBy(item => item.Run!)
                .OrderByDescending(run => run.Key, StringComparer.Ordinal)
                .Take(16);
            foreach (var candidate in candidates)
            {
                var segments = candidate.ToArray();
                var staged = segments.SingleOrDefault(segment => segment.File.EndsWith(RotationStageSuffix, StringComparison.Ordinal)).File;
                var hasCurrent = segments.Any(segment => !segment.File.EndsWith(".older.log", StringComparison.Ordinal) &&
                    !segment.File.EndsWith(RotationStageSuffix, StringComparison.Ordinal));

                // If staging and active coexist, the prepared record has not
                // replaced the active history. Do not trust a partial outcome.
                // If active has already moved, a complete staged record is the
                // logical successor, without rewriting any other process's logs.
                if (hasCurrent == (staged is not null)) return PreviousDesktopRun.Unclassified;

                var evidence = new LifecycleEvidence();
                foreach (var segment in segments)
                    ReadLifecycleEvidence(segment.File, evidence, singleRecord: segment.File == staged);
                // An unread or malformed segment could contain a contradictory
                // lifecycle marker. Do not use even positive partial evidence.
                if (evidence.Incomplete) return PreviousDesktopRun.Unclassified;
                if (evidence.Secondary) continue;
                if (evidence.Failure) return PreviousDesktopRun.FailureRecorded;
                if (evidence.NormalDesktopReturn) return PreviousDesktopRun.NormalExit;
                if (evidence.AnyExitMarker || !evidence.Started)
                    return PreviousDesktopRun.Unclassified;
                return PreviousDesktopRun.ClosureNotRecorded;
            }

            return PreviousDesktopRun.None;
        }
        catch (Exception)
        {
            // Diagnostic reads must not affect startup or imply an abnormal exit.
            return PreviousDesktopRun.Unclassified;
        }
    }

    private static bool IsOwnLogFile(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? TryGetRunName(string file)
    {
        var name = Path.GetFileName(file);
        var end = name.EndsWith(RotationStageSuffix, StringComparison.Ordinal) ? RotationStageSuffix
            : name.EndsWith(".older.log", StringComparison.Ordinal) ? ".older.log" : ".log";
        if (!name.EndsWith(end, StringComparison.Ordinal)) return null;
        var run = name[..^end.Length];
        var parts = run.Split('-');
        if (parts.Length != 4 || parts[0] != "libercode" ||
            !DateTime.TryParseExact(parts[1], "yyyyMMdd'T'HHmmssfffffff", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            pid <= 0 || parts[2] != pid.ToString(CultureInfo.InvariantCulture) ||
            !Guid.TryParseExact(parts[3], "N", out var id) || parts[3] != id.ToString("N"))
            return null;
        return run;
    }

    private static void ReadLifecycleEvidence(string path, LifecycleEvidence evidence, bool singleRecord)
    {
        // Do not open empty/special files or unbounded user-provided content.
        var size = new FileInfo(path).Length;
        if (size is <= 0 or > MaxPreviousSegmentBytes)
        {
            evidence.Incomplete = true;
            return;
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var fileSize = file.Length;
        if (fileSize is <= 0 or > MaxPreviousSegmentBytes)
        {
            evidence.Incomplete = true;
            return;
        }

        var bytes = new byte[(int)fileSize];
        if (file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length ||
            file.Length != fileSize)
        {
            evidence.Incomplete = true;
            return;
        }

        ReadOnlySpan<byte> remaining = bytes;
        try
        {
            while (!remaining.IsEmpty)
            {
                var endOfLine = remaining.IndexOf((byte)'\n');
                if (endOfLine < 0 || endOfLine >= MaxPreviousRecordBytes ||
                    (singleRecord && endOfLine != remaining.Length - 1) ||
                    !TryReadLifecycleLine(StrictUtf8.GetString(remaining[..endOfLine]), evidence))
                {
                    evidence.Incomplete = true;
                    return;
                }

                remaining = remaining[(endOfLine + 1)..];
            }
        }
        catch (DecoderFallbackException) { evidence.Incomplete = true; }
    }

    private static bool TryReadLifecycleLine(ReadOnlySpan<char> line, LifecycleEvidence evidence)
    {
        foreach (var character in line)
            if (char.IsControl(character)) return false;
        int firstSpace = line.IndexOf(' ');
        if (firstSpace < 0 || !DateTimeOffset.TryParseExact(line[..firstSpace], "O", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _))
            return false;

        var rest = line[(firstSpace + 1)..];
        var code = ReadField(ref rest);
        if (!IsFieldCode(code) || line[^1] == ' ') return false;

        // Only lifecycle records affect classification. Do not parse arbitrary
        // event payloads, exception type names, or stack frames as markers.
        if (code is not ("process.start" or "process.secondary-instance" or "desktop.returned" or
            "process.exit" or "desktop.exit.requested" or "desktop.cleanup.complete" or "desktop.fatal" or "process.unhandled"))
            return true;

        if (rest.StartsWith("phase=") && !IsFieldCode(ReadField(ref rest)[6..]))
            return false;

        if (code is "desktop.returned" or "process.exit" or "desktop.exit.requested" or "process.unhandled")
        {
            var valueField = ReadField(ref rest);
            if (!valueField.StartsWith("value=") || !TryReadExitValue(valueField[6..], out var value))
                return false;

            if (code is "process.unhandled")
            {
                if (value is not (0 or 1) || !IsOptionalExceptionTail(rest)) return false;
                if (value == 1) evidence.Failure = true;
            }
            else
            {
                if (!rest.IsEmpty) return false;
                if (code is not "desktop.exit.requested") evidence.AnyExitMarker = true;
                if (code is not "desktop.exit.requested" && value != 0) evidence.Failure = true;
                if (code is "desktop.returned" && value == 0) evidence.NormalDesktopReturn = true;
            }
            return true;
        }

        if (code is "desktop.fatal")
        {
            if (!IsOptionalExceptionTail(rest)) return false;
            evidence.Failure = true;
            return true;
        }

        if (!rest.IsEmpty) return false;
        switch (code)
        {
            case "process.start": evidence.Started = true; break;
            case "process.secondary-instance": evidence.Secondary = true; break;
            case "desktop.cleanup.complete": evidence.AnyExitMarker = true; break;
        }
        return true;
    }

    private static ReadOnlySpan<char> ReadField(ref ReadOnlySpan<char> remaining)
    {
        var separator = remaining.IndexOf(' ');
        var field = separator < 0 ? remaining : remaining[..separator];
        remaining = separator < 0 ? default : remaining[(separator + 1)..];
        return field;
    }

    private static bool IsFieldCode(ReadOnlySpan<char> value)
    {
        if (value.Length is < 1 or > 80) return false;
        foreach (var character in value)
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_'))
                return false;
        return true;
    }

    private static bool TryReadExitValue(ReadOnlySpan<char> field, out int value)
    {
        Span<char> canonical = stackalloc char[11];
        return int.TryParse(field, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) &&
            value.TryFormat(canonical, out var written, provider: CultureInfo.InvariantCulture) &&
            field.SequenceEqual(canonical[..written]);
    }

    private static bool IsOptionalExceptionTail(ReadOnlySpan<char> tail) =>
        tail.IsEmpty || tail.Length > 10 && tail.StartsWith("exception=") && !char.IsWhiteSpace(tail[10]);

    private sealed class LifecycleEvidence
    {
        public bool Started, Secondary, NormalDesktopReturn, AnyExitMarker, Failure, Incomplete;
    }
}
