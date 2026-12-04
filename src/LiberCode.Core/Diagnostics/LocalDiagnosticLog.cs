using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LiberCode.Core.Diagnostics;

/// <summary>Local structured breadcrumbs. Callers supply fixed event codes, never message or path text.</summary>
public sealed partial class LocalDiagnosticLog
{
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

    public void Write(string eventCode, Exception? exception = null, int? value = null, string? phase = null)
    {
        try
        {
            if (!IsCode(eventCode) || phase is not null && !IsCode(phase)) return;
            var line = new StringBuilder().Append(DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture))
                .Append(' ').Append(eventCode);
            if (phase is not null) line.Append(" phase=").Append(phase);
            if (value is { } numeric) line.Append(" value=").Append(numeric.ToString(CultureInfo.InvariantCulture));
            for (var depth = 0; exception is not null && depth < 4; depth++, exception = exception.InnerException)
            {
                line.Append(depth == 0 ? " exception=" : " inner=")
                    .Append(exception.GetType().FullName).Append(" hresult=0x")
                    .Append(exception.HResult.ToString("X8", CultureInfo.InvariantCulture));
                // No Exception.Message, Data, source paths, argument values or free-form stack strings.
                // Reflection metadata may be incomplete in NativeAOT; the phase and type remain useful.
                if (exception is Microsoft.Data.Sqlite.SqliteException sqlite)
                    line.Append(" sqlite=").Append(sqlite.SqliteErrorCode).Append('/').Append(sqlite.SqliteExtendedErrorCode);
                AppendFrames(line, exception);
            }
            var bytes = Encoding.UTF8.GetBytes(line.Append('\n').ToString());
            lock (_gate) Append(bytes);
        }
        catch (Exception)
        {
            // A full disk, unavailable directory or diagnostic code failure must not change app behavior.
        }
    }

    private static void AppendFrames(StringBuilder line, Exception exception)
    {
        try
        {
            foreach (var frame in new StackTrace(exception, fNeedFileInfo: false).GetFrames().Take(16))
                {
                var method = DiagnosticMethodInfo.Create(frame);
                if (method is not null)
                    line.Append(" | ").Append(method.DeclaringTypeName).Append('.').Append(method.Name);
            }
        }
        catch (Exception) { /* keep the rest of the record without unavailable method metadata */ }
    }

    private void Append(byte[] bytes)
    {
        var path = Path.Combine(_directory, _name + ".log");
        if (!_started)
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_directory);
            else Directory.CreateDirectory(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _started = true;
            try { Prune(); }
            catch (Exception) { /* writing the current log matters more than cleanup */ }
        }
        if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > _maxBytes)
            File.Move(path, Path.Combine(_directory, _name + ".older.log"), overwrite: true);
        var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(path, options);
        file.Write(bytes);
        file.Flush();
    }

    private void Prune()
    {
        foreach (var file in Directory.EnumerateFiles(_directory, "libercode-*.log")
            .Where(file => TryGetRunName(file) is not null && IsOwnLogFile(file))
            .OrderByDescending(file => file, StringComparer.Ordinal).Skip(14))
            File.Delete(file);
    }

    private static bool IsCode(string value) => value.Length is > 0 and <= 80 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');
}
