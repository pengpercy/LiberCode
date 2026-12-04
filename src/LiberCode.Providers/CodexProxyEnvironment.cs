using System.Diagnostics;
using System.Text;

namespace LiberCode.Providers;

/// <summary>Prepare the local Codex child's proxy environment without sourcing a shell script.</summary>
internal static class CodexProxyEnvironment
{
    private const int MaxFileBytes = 64 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);
    private static readonly string[] ProxyKeys = ["HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY",
        "http_proxy", "https_proxy", "all_proxy", "no_proxy"];

    internal static void Apply(ProcessStartInfo start)
    {
        // Resolve the same home as the child, including explicit per-account homes and
        // the child's working directory for a relative CODEX_HOME.
        var env = start.Environment;
        env.TryGetValue(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME", out var home);
        if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        env.TryGetValue("CODEX_HOME", out var codexHome);
        if (string.IsNullOrEmpty(codexHome))
        {
            if (string.IsNullOrEmpty(home)) return;
            codexHome = Path.Combine(home, ".codex");
        }

        try
        {
            var workingDirectory = start.WorkingDirectory.Length == 0
                ? Environment.CurrentDirectory : Path.GetFullPath(start.WorkingDirectory);
            var file = new FileInfo(Path.Combine(Path.GetFullPath(codexHome, workingDirectory), ".env"));
            if (!file.Exists || file.Length is <= 0 or > MaxFileBytes) return;

            using var input = file.OpenRead();
            var buffer = new byte[MaxFileBytes + 1];
            var count = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (count > MaxFileBytes) return;
            using var lines = new StringReader(Utf8.GetString(buffer, 0, count));
            var entries = new Dictionary<string, string>(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            while (lines.ReadLine() is { } line)
            {
                var pair = line.AsSpan().Trim().TrimStart('\uFEFF');
                if (pair.StartsWith("export ", StringComparison.Ordinal) || pair.StartsWith("export\t", StringComparison.Ordinal))
                    pair = pair[7..].TrimStart();
                var equals = pair.IndexOf('=');
                if (equals < 1) continue;
                var key = pair[..equals].Trim().ToString();
                if (key.Length == 0 || key[0] == '#') continue;
                var assignment = pair[(equals + 1)..].TrimStart();
                // Avoid interpreting lines inside multiline values or changing the order
                // in which Codex's dotenv loader expands references to other variables.
                if (!IsIndependentLine(assignment)) return;
                if (!ProxyKeys.Contains(key, entries.Comparer)) continue;
                if (TryReadLiteral(assignment, out var value))
                    entries[key] = value;
                else
                    return; // Leave unsupported syntax to Codex's own dotenv loader.
            }

            // Like T3's per-provider environment, an explicit value overrides the
            // same inherited key. POSIX names remain case-sensitive.
            foreach (var (key, value) in entries)
                env[key] = value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A missing, invalid, or unreadable optional file does not block launch.
            // Never log the file contents or proxy credentials.
        }
    }

    private static bool IsIndependentLine(ReadOnlySpan<char> text)
    {
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote == '\0' && ch == '#' && (i == 0 || char.IsWhiteSpace(text[i - 1])))
                break;
            if (ch == '\\' && quote != '\'')
            {
                if (++i >= text.Length) return false;
                continue;
            }
            if (ch == '$' && quote != '\'') return false;
            if (ch is not ('\'' or '"')) continue;
            if (quote == '\0') quote = ch;
            else if (quote == ch) quote = '\0';
        }
        return quote == '\0';
    }

    private static bool TryReadLiteral(ReadOnlySpan<char> input, out string value)
    {
        value = "";
        var text = input.Trim();
        if (text.IsEmpty || text[0] == '#') return true;
        if (text[0] is '\'' or '"')
        {
            var quote = text[0];
            var end = text[1..].IndexOf(quote);
            if (end < 0) return false;
            var body = text.Slice(1, end);
            var rest = text[(end + 2)..].TrimStart();
            if ((!rest.IsEmpty && rest[0] != '#') || body.Contains('\0') ||
                (quote == '"' && body.IndexOfAny('$', '\\') >= 0)) return false;
            value = body.ToString();
            return true;
        }

        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (char.IsWhiteSpace(ch))
            {
                var rest = text[index..].TrimStart();
                if (!rest.IsEmpty && rest[0] != '#') return false;
                text = text[..index];
                break;
            }
            if (ch is '$' or '\\' or '\0' or '\'' or '"') return false;
        }
        value = text.ToString();
        return true;
    }
}
