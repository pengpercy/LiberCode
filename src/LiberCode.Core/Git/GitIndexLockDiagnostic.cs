namespace LiberCode.Core.Git;

/// <summary>Turns only Git's own checkout-scoped index collision into a safe retry hint.</summary>
public static class GitIndexLockDiagnostic
{
    public const string RetryHint = "Git's index is locked. Wait for other Git operations to finish, then try again.";
    private const string Prefix = "fatal: Unable to create '";
    private const string ExistsSuffix = "': File exists";

    internal static bool MightDescribe(string stderr) =>
        stderr.Length is > 0 and <= 8192 && stderr.StartsWith(Prefix, StringComparison.Ordinal);

    public static string? Describe(int exitCode, string stderr, string expectedAbsoluteIndexLock)
    {
        if (exitCode != 128 || !MightDescribe(stderr) || expectedAbsoluteIndexLock.Length > 4096 ||
            !Path.IsPathFullyQualified(expectedAbsoluteIndexLock) || expectedAbsoluteIndexLock.Any(char.IsControl) ||
            expectedAbsoluteIndexLock.StartsWith("//", StringComparison.Ordinal) ||
            expectedAbsoluteIndexLock.StartsWith(@"\\", StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(expectedAbsoluteIndexLock), "index.lock",
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return null;

        var first = stderr.AsSpan();
        var newline = first.IndexOf('\n');
        if (newline >= 0) first = first[..newline];
        if (first.EndsWith("\r")) first = first[..^1];
        if (first.EndsWith(".")) first = first[..^1];
        if (first.Length <= Prefix.Length + ExistsSuffix.Length ||
            !first.EndsWith(ExistsSuffix, StringComparison.Ordinal)) return null;

        var reported = first[Prefix.Length..^ExistsSuffix.Length];
        if (!OperatingSystem.IsWindows())
            return reported.Equals(expectedAbsoluteIndexLock, StringComparison.Ordinal) ? RetryHint : null;

        // Windows Git can spell separators differently from rev-parse.
        return reported.ToString().Replace('/', '\\').Equals(expectedAbsoluteIndexLock.Replace('/', '\\'),
            StringComparison.OrdinalIgnoreCase) ? RetryHint : null;
    }
}
