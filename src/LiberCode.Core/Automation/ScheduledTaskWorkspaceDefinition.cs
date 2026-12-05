namespace LiberCode.Core.Automation;

public sealed partial class ScheduledTaskService
{
    private static bool HasValidWorkspaceDefinition(ScheduledTaskRecord record)
    {
        // A routing identifier, not a login or a connection string. Credential lookup
        // remains with the environment registry.
        if (record.EnvironmentHost is { } host &&
            (host.Length is 0 or > 255 || !host.Any(char.IsLetterOrDigit) ||
             host.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '[' or ']'))))
            return false;

        if ((record.EnvironmentHost is not null || record.WorkspaceMode is "worktree" or "checkout") &&
            string.IsNullOrWhiteSpace(record.ProjectId))
            return false;

        return record.WorkspaceMode switch
        {
            null or "project" => record.WorkspaceBaseBranch is null && record.WorkspaceCheckout is null,
            "worktree" => record.DestinationThreadId is null && record.WorkspaceCheckout is null &&
                IsWorkspaceBranch(record.WorkspaceBaseBranch),
            "checkout" => record.DestinationThreadId is null && record.WorkspaceBaseBranch is null &&
                IsWorkspacePath(record.WorkspaceCheckout),
            _ => false
        };
    }

    private static bool IsWorkspaceBranch(string? branch) =>
        branch is { Length: > 0 and <= 512 } && branch is not ("HEAD" or "@") && branch[0] != '-' &&
        branch[^1] != '.' && !branch.Contains("..", StringComparison.Ordinal) &&
        !branch.Contains("@{", StringComparison.Ordinal) &&
        branch.All(c => !char.IsControl(c) && !char.IsWhiteSpace(c) && c is not ('~' or '^' or ':' or '?' or '*' or '[' or '\\')) &&
        branch.Split('/').All(part => part.Length > 0 && part[0] != '.' && !part.EndsWith(".lock", StringComparison.Ordinal));

    private static bool IsWorkspacePath(string? path)
    {
        if (path is not { Length: > 0 and <= 4096 } || path != path.Trim() || path.Any(char.IsControl))
            return false;

        // Classify syntax independent of the host doing the validation. Do not call
        // Path.GetFullPath here: it interprets a remote POSIX path using the local OS.
        if (path[0] == '/')
            return path.Length > 1 && !path.Contains('\\') && HasOrdinarySegments(path[1..], ['/']);

        return path is [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ':', '/' or '\\', _, ..] &&
            path[3..].All(c => c is not (':' or '*' or '?' or '"' or '<' or '>' or '|')) &&
            HasOrdinarySegments(path[3..], ['/', '\\']);
    }

    private static bool HasOrdinarySegments(string path, char[] separators) =>
        path.Split(separators).All(segment => segment.Length > 0 && segment is not ("." or ".."));
}
