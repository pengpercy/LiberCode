using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>Cold local Claude resume evidence, never a history import or replay.</summary>
internal static class ClaudeResumeTranscript
{
    private enum Status { Unknown, Empty, Conversation }
    private const int MaximumProjectDirectories = 2048;
    private const int MaximumCharacters = 2 * 1024 * 1024;
    private const int MaximumMatchingFiles = 16;

    public static async Task<ProviderResumeRefusal?> CheckAsync(ProcessStartInfo launch, string sessionId,
        bool imported, CancellationToken ct)
    {
        if (!ProviderSessionCheckpoint.IsNativeSessionId(sessionId)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        Status state;
        try { state = await ReadAsync(launch, sessionId, budget.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { state = Status.Unknown; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            state = Status.Unknown;
        }
        ct.ThrowIfCancellationRequested();
        return state switch
        {
            Status.Empty => ProviderResumeRefusal.EmptyClaudeTranscript,
            Status.Unknown when imported => ProviderResumeRefusal.MissingImportedClaudeTranscript,
            _ => null
        };
    }

    private static async Task<Status> ReadAsync(ProcessStartInfo launch, string sessionId, CancellationToken ct)
    {
        launch.Environment.TryGetValue("CLAUDE_CONFIG_DIR", out var home);
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var projects = new DirectoryInfo(Path.Combine(Path.GetFullPath(home, Path.GetFullPath(launch.WorkingDirectory)), "projects"));
        if (!projects.Exists || (projects.Attributes & FileAttributes.ReparsePoint) != 0) return Status.Unknown;

        var found = false;
        var uncertain = false;
        var directories = 0;
        var matches = 0;
        var remaining = MaximumCharacters;
        foreach (var project in projects.EnumerateDirectories())
        {
            ct.ThrowIfCancellationRequested();
            if (++directories > MaximumProjectDirectories) return Status.Unknown;
            if ((project.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                uncertain = true;
                continue;
            }
            var file = new FileInfo(Path.Combine(project.FullName, sessionId + ".jsonl"));
            if (!file.Exists) continue;
            if (++matches > MaximumMatchingFiles || remaining <= 0) return Status.Unknown;
            try
            {
                if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0)
                {
                    uncertain = true;
                    continue;
                }
                if (file.Length == 0)
                {
                    found = true;
                    continue;
                }
                using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var lines = new ProviderStartupFrameReader(reader, maximumCharacters: Math.Min(remaining, 256 * 1024));
                while (await lines.ReadStartupLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    remaining -= line.Length + 1;
                    if (remaining < 0) return Status.Unknown;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    // An incomplete write cannot prove there are no messages.
                    // Keep checking: valid conversation evidence in this file or
                    // another copy still takes precedence over uncertainty.
                    var type = Parse(line).Text("type");
                    if (string.IsNullOrWhiteSpace(type))
                    {
                        uncertain = true;
                        continue;
                    }
                    // Only consult the record type. Never transfer content or paths to the caller.
                    if (type is "user" or "assistant") return Status.Conversation;
                }
                found = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                uncertain = true;
            }
        }
        return found && !uncertain ? Status.Empty : Status.Unknown;
    }
}
