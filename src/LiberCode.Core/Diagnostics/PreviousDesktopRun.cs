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
    private const int MaxPreviousSegmentBytes = 512 * 1024 + 8192;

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
                var evidence = new LifecycleEvidence();
                foreach (var segment in candidate)
                    ReadLifecycleEvidence(segment.File, evidence);
                if (evidence.Secondary) continue;
                if (evidence.Failure) return PreviousDesktopRun.FailureRecorded;
                if (evidence.NormalDesktopReturn) return PreviousDesktopRun.NormalExit;
                if (evidence.AnyExitMarker || evidence.Incomplete || !evidence.Started)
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
        var end = name.EndsWith(".older.log", StringComparison.Ordinal) ? ".older.log" : ".log";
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

    private static void ReadLifecycleEvidence(string path, LifecycleEvidence evidence)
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
        if (file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length)
        {
            evidence.Incomplete = true;
            return;
        }

        var text = Encoding.UTF8.GetString(bytes);
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            var endOfLine = remaining.IndexOf('\n');
            if (endOfLine < 0)
            {
                evidence.Incomplete = true;
                break;
            }

            ReadLifecycleLine(remaining[..endOfLine], evidence);
            remaining = remaining[(endOfLine + 1)..];
        }
    }

    private static void ReadLifecycleLine(ReadOnlySpan<char> line, LifecycleEvidence evidence)
    {
        int firstSpace = line.IndexOf(' ');
        if (firstSpace < 0 || !DateTimeOffset.TryParseExact(line[..firstSpace], "O", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _))
            return;

        var rest = line[(firstSpace + 1)..];
        var argumentStart = rest.IndexOf(' ');
        var code = argumentStart < 0 ? rest : rest[..argumentStart];
        int? value = null;
        if (argumentStart >= 0)
        {
            // Only accept syntactically complete structured numeric fields. Never
            // copy or interpret exception text or stack frames as lifecycle events.
            var arguments = rest[(argumentStart + 1)..];
            if (arguments.StartsWith("phase="))
            {
                var phaseEnd = arguments.IndexOf(' ');
                arguments = phaseEnd < 0 ? default : arguments[(phaseEnd + 1)..];
            }
            if (arguments.StartsWith("value="))
            {
                var valueText = arguments[6..];
                var valueEnd = valueText.IndexOf(' ');
                if (valueEnd >= 0) valueText = valueText[..valueEnd];
                if (int.TryParse(valueText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                    value = parsed;
            }
        }

        switch (code)
        {
            case "process.start":
                evidence.Started = true;
                break;
            case "process.secondary-instance":
                evidence.Secondary = true;
                break;
            case "desktop.returned":
                evidence.AnyExitMarker = true;
                if (value == 0) evidence.NormalDesktopReturn = true;
                else if (value.HasValue) evidence.Failure = true;
                break;
            case "process.exit":
                evidence.AnyExitMarker = true;
                if (value.HasValue && value != 0) evidence.Failure = true;
                break;
            case "desktop.cleanup.complete":
                evidence.AnyExitMarker = true;
                break;
            case "desktop.fatal":
                evidence.Failure = true;
                break;
            case "process.unhandled" when value == 1:
                evidence.Failure = true;
                break;
        }
    }

    private sealed class LifecycleEvidence
    {
        public bool Started, Secondary, NormalDesktopReturn, AnyExitMarker, Failure, Incomplete;
    }
}
