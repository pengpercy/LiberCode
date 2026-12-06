using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Providers;

/// <summary>Reads only the new terminal step of the local, managed ACP session.</summary>
internal sealed partial class AntigravityUsageLimit : IDisposable
{
    private const int MaxFailureBytes = 16_384;
    private const int ErrorStepType = 17;
    private readonly string _root;
    private readonly string _path;
    private readonly SqliteConnection? _connection;
    private readonly long _lastStep;

    private AntigravityUsageLimit(string root, string path, SqliteConnection? connection, long lastStep)
        => (_root, _path, _connection, _lastStep) = (root, path, connection, lastStep);

    internal static string? ManagedProfile(ProviderLaunch? launch)
    {
        if (launch is not { Remote: null } ||
            !launch.Environment.TryGetValue("GEMINI_HOME", out var root) || !Path.IsPathFullyQualified(root) ||
            !launch.Environment.TryGetValue("AGY_ACP_FORCE_FILE_STORAGE", out var storage) || storage != "1")
            return null;
        var args = launch.Arguments;
        return args.Count == 5 && args[0] == "acp" && args[1] == "--gemini-dir" && args[2] == root &&
            args[3] == "--app-data-dir" && args[4] == "antigravity-acp" ? root : null;
    }

    internal static AntigravityUsageLimit? Watch(ProviderDriverKind kind, ProviderLaunch? launch, string sessionId)
    {
        if (kind != ProviderDriverKind.Antigravity || ManagedProfile(launch) is not { } root ||
            !LiberCode.Core.Orchestration.ProviderSessionCheckpoint.IsNativeSessionId(sessionId))
            return null;
        var path = Path.Combine(root, "antigravity-acp", "conversations", sessionId + ".db");
        SqliteConnection? db = null;
        try
        {
            if (!IsSafePath(root, path, allowAbsent: true)) return null;
            if (!File.Exists(path)) return new(root, path, null, -1);
            db = Open(path);
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT max(idx) FROM steps";
            var idx = cmd.ExecuteScalar();
            var watcher = new AntigravityUsageLimit(root, path, db, idx is long value ? value : -1);
            db = null;
            return watcher;
        }
        catch (Exception error) when (IsReadFailure(error)) { return null; }
        finally { db?.Dispose(); }
    }

    internal static ProviderUsageLimit? ReadTerminal(ProviderDriverKind kind, string? stopReason,
        AntigravityUsageLimit? watcher, DateTimeOffset now)
    {
        if (kind != ProviderDriverKind.Antigravity || stopReason is not ("end_turn" or "refusal")) return null;
        // Antigravity's adapter maps QUOTA_EXHAUSTED to refusal. Generic ACP refusal
        // does not have that meaning and must not be used as a quota signal.
        var raw = watcher?.ReadNewTerminalError();
        return ParseFailure(raw, stopReason == "refusal", now);
    }

    private string? ReadNewTerminalError()
    {
        try
        {
            if (!IsSafePath(_root, _path, allowAbsent: false)) return null;
            using var opened = _connection is null ? Open(_path) : null;
            using var cmd = (_connection ?? opened!).CreateCommand();
            cmd.CommandText = """
                SELECT step_type, CASE WHEN typeof(step_payload) = 'blob' THEN substr(step_payload, 1, $bytes) END
                FROM steps WHERE idx > $baseline ORDER BY idx DESC LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$bytes", MaxFailureBytes);
            cmd.Parameters.AddWithValue("$baseline", _lastStep);
            using var rows = cmd.ExecuteReader();
            return rows.Read() && rows.GetValue(0) is long kind && kind == ErrorStepType &&
                rows.GetValue(1) is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;
        }
        catch (Exception error) when (IsReadFailure(error)) { return null; }
    }

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1
        }.ToString());
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA trusted_schema = OFF; PRAGMA query_only = ON";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "SELECT 1 FROM pragma_table_list('steps') WHERE schema = 'main' AND type = 'table'";
            if (cmd.ExecuteScalar() is null) throw new InvalidDataException("Missing native ACP steps table.");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static bool IsReadFailure(Exception error)
        => error is IOException or UnauthorizedAccessException or SqliteException or ArgumentException or NotSupportedException or InvalidDataException;

    private static bool IsSafePath(string root, string file, bool allowAbsent)
    {
        // Protect both the database and SQLite's sidecars inside the managed profile root;
        // stop at root so macOS system ancestors like /var -> /private/var are allowed.
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(file);
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparer))
            return false;
        for (var current = Path.GetDirectoryName(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return false;
            }
            catch (FileNotFoundException) when (allowAbsent) { }
            catch (DirectoryNotFoundException) when (allowAbsent) { }
            if (string.Equals(Path.TrimEndingDirectorySeparator(current), fullRoot, comparer))
                break;
        }
        return IsSafeFile(path, allowAbsent) && IsSafeFile(path + "-wal", true) &&
            IsSafeFile(path + "-shm", true) && IsSafeFile(path + "-journal", true);
    }

    private static bool IsSafeFile(string path, bool allowAbsent)
    {
        try { return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0; }
        catch (FileNotFoundException) { return allowAbsent; }
        catch (DirectoryNotFoundException) { return allowAbsent; }
    }

    // Recognition runs only on a native terminal error step, not assistant text,
    // tool output, stderr, other ACP agents, or generic HTTP 429s.
    internal static ProviderUsageLimit? ParseFailure(string? text, bool typedRefusal, DateTimeOffset now)
    {
        if (text is { Length: > MaxFailureBytes }) text = text[..MaxFailureBytes];
        if (!typedRefusal && (text is null || !QuotaReason().IsMatch(text) &&
            !text.Contains("RESOURCE_EXHAUSTED (code 429): Individual quota reached.", StringComparison.Ordinal)))
            return null;
        if (text is null) return new(null);
        var stamp = QuotaTimestamp().Match(text).Groups[1].Value;
        if (stamp.Length > 0 && ExplicitOffset().IsMatch(stamp) &&
            DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return new(parsed);
        var delay = QuotaDelay().Match(text);
        if (!delay.Success) delay = RetryDelay().Match(text);
        if (!delay.Success) delay = TextDelay().Match(text);
        if (!delay.Success) return new(null);

        decimal seconds = 0;
        foreach (Match part in DurationPart().Matches(delay.Groups[1].Value))
        {
            if (!decimal.TryParse(part.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
                || amount > 31_536_000) return new(null);
            seconds += amount * (part.Groups[2].Value switch
            {
                "ns" => .000000001m, "us" or "µs" or "μs" => .000001m, "ms" => .001m,
                "h" => 3600m, "m" => 60m, _ => 1m
            });
        }
        if (seconds is <= 0 or > 31_536_000) return new(null);
        try { return new(now.AddSeconds((double)seconds)); }
        catch (ArgumentOutOfRangeException) { return new(null); }
    }

    public void Dispose() => _connection?.Dispose();

    [GeneratedRegex("\\breason\"?\\s*:\\s*\"?QUOTA_EXHAUSTED\\b", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex QuotaReason();
    [GeneratedRegex("\\bquotaResetTimeStamp\"?\\s*:\\s*\"?([^\\s\\]\",}]+)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex QuotaTimestamp();
    [GeneratedRegex("(?:Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ExplicitOffset();
    private const string Duration = @"((?:[0-9]+(?:\.[0-9]+)?(?:ns|us|µs|μs|ms|h|m|s))+)";
    [GeneratedRegex("\\bquotaResetDelay\"?\\s*:\\s*\"?" + Duration + "(?:[\\s\\]\",}]|$)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex QuotaDelay();
    [GeneratedRegex("\\bretryDelay\"?\\s*:\\s*\"?" + Duration + "(?:[\\s\\]\",}]|$)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex RetryDelay();
    [GeneratedRegex("\\bResets in " + Duration + "(?:\\s|[.]|$)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex TextDelay();
    [GeneratedRegex(@"([0-9]+(?:\.[0-9]+)?)(ns|us|µs|μs|ms|h|m|s)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex DurationPart();
}
