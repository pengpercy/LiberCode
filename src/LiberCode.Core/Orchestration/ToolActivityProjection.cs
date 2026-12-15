using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Correlates tool lifecycle events within one provider run and its append-only activity list.</summary>
public sealed class ToolActivityProjection
{
    private readonly Dictionary<string, Entry> _keyed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _anonymousInFlight = new(StringComparer.Ordinal);

    private readonly record struct Entry(int Index, bool Completed);

    public int? CompletedIndex(string? correlationId) =>
        correlationId is not null && _keyed.TryGetValue(correlationId, out var row) && row.Completed ? row.Index : null;

    public int? RunningIndex(string? correlationId) =>
        correlationId is not null && _keyed.TryGetValue(correlationId, out var row) && !row.Completed ? row.Index : null;

    /// <summary>Classifies display rows from typed metadata only; names are never execution authority.</summary>
    public static ActivityKind Classify(string? name, string? kind = null)
    {
        var typed = kind?.Trim().ToLowerInvariant();
        if (typed == "execute") return ActivityKind.Command;
        if (typed is "edit" or "move" or "delete" or "write") return ActivityKind.FileEdit;

        var trimmed = name?.Trim();
        var token = trimmed is { Length: > 0 and <= 128 } && !trimmed.Contains("__", StringComparison.Ordinal) &&
            trimmed.AsSpan().IndexOfAny('.', '/') < 0
            ? string.Concat(trimmed.Where(c => c is not ('_' or '-') && !char.IsWhiteSpace(c))).ToLowerInvariant()
            : null;
        if (typed == "search" || token is "find" or "grep" or "glob" or "rg" or "ls" or "search" or "websearch")
            return ActivityKind.Search;
        if (typed == "read") return ActivityKind.ReadOrSearch;
        return token switch
        {
            "terminal" or "shell" or "bash" or "execute" or "runcommand" => ActivityKind.Command,
            "read" or "readfile" => ActivityKind.ReadOrSearch,
            "edit" or "write" or "multiedit" or "applypatch" => ActivityKind.FileEdit,
            _ => ActivityKind.Tool
        };
    }


    /// <returns>Whether a row or its lifecycle state changed.</returns>
    public bool Apply(IList<TurnActivityItem> activities, TurnActivityItem incoming,
        string? correlationId, string? fallbackName, bool completed)
    {
        completed |= incoming.Lifecycle is TurnActivityLifecycle.Completed or TurnActivityLifecycle.Failed;
        incoming = incoming with
        {
            Lifecycle = incoming.Lifecycle == TurnActivityLifecycle.Failed ? TurnActivityLifecycle.Failed
                : completed ? TurnActivityLifecycle.Completed : TurnActivityLifecycle.Running,
        };

        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            if (!_keyed.TryGetValue(correlationId, out var entry))
            {
                _keyed.Add(correlationId, new(activities.Count, completed));
                activities.Add(incoming);
                return true;
            }

            var becameTerminal = completed && !entry.Completed;
            if (becameTerminal) _keyed[correlationId] = entry with { Completed = true };
            // A late start can fill missing metadata, not replace the known outcome.
            var preferIncoming = (!entry.Completed || completed) &&
                (activities[entry.Index].Lifecycle != TurnActivityLifecycle.Failed || incoming.Lifecycle == TurnActivityLifecycle.Failed);
            return Merge(activities, entry.Index, incoming, fallbackName, preferIncoming) || becameTerminal;
        }

        // An anonymous completion can be associated with exactly one outstanding
        // call of the same name and compatible kind. A name alone never deduplicates
        // starts; independent calls of the same tool may run concurrently.
        if (!string.IsNullOrWhiteSpace(fallbackName))
        {
            if (!completed)
            {
                if (!_anonymousInFlight.TryGetValue(fallbackName, out var indexes))
                    _anonymousInFlight.Add(fallbackName, indexes = []);
                indexes.Add(activities.Count);
            }
            else if (_anonymousInFlight.TryGetValue(fallbackName, out var indexes) && indexes.Count == 1)
            {
                var index = indexes.First();
                var previous = activities[index].Kind;
                if (previous == incoming.Kind || previous == ActivityKind.Tool || incoming.Kind == ActivityKind.Tool)
                {
                    _anonymousInFlight.Remove(fallbackName);
                    Merge(activities, index, incoming, fallbackName, preferIncoming: true);
                    return true;
                }
            }
        }

        activities.Add(incoming);
        return true;
    }

    private static bool Merge(IList<TurnActivityItem> activities, int index, TurnActivityItem incoming,
        string? fallbackName, bool preferIncoming)
    {
        var before = activities[index];
        var previousTitleIsGeneric = string.Equals(before.Title, fallbackName, StringComparison.Ordinal);
        var incomingTitleIsGeneric = string.Equals(incoming.Title, fallbackName, StringComparison.Ordinal);
        var preferIncomingTitle = !incomingTitleIsGeneric && (preferIncoming || previousTitleIsGeneric);
        var files = incoming.ChangedFiles is { Count: > 0 } candidate &&
            (preferIncoming || before.ChangedFiles is not { Count: > 0 }) &&
            (before.ChangedFiles is null || !before.ChangedFiles.SequenceEqual(candidate, StringComparer.Ordinal))
                ? candidate
                : before.ChangedFiles;
        var after = before with
        {
            Kind = incoming.Kind != ActivityKind.Tool && (preferIncoming || before.Kind == ActivityKind.Tool)
                ? incoming.Kind : before.Kind,
            Title = ChooseText(before.Title, incoming.Title, preferIncomingTitle)!,
            Detail = ChooseText(before.Detail, incoming.Detail, preferIncoming)!,
            AddedLines = ChooseCount(before.AddedLines, incoming.AddedLines, preferIncoming),
            RemovedLines = ChooseCount(before.RemovedLines, incoming.RemovedLines, preferIncoming),
            CommandOutput = ChooseText(before.CommandOutput, incoming.CommandOutput, preferIncoming),
            CommandExitCode = ChooseCount(before.CommandExitCode, incoming.CommandExitCode, preferIncoming),
            ChangedFiles = files,
            Lifecycle = MergeLifecycle(before.Lifecycle, incoming.Lifecycle),
        };
        if (after == before) return false;
        activities[index] = after;
        return true;
    }

    private static TurnActivityLifecycle MergeLifecycle(TurnActivityLifecycle before, TurnActivityLifecycle incoming) =>
        before == TurnActivityLifecycle.Failed || incoming == TurnActivityLifecycle.Failed ? TurnActivityLifecycle.Failed
        : before == TurnActivityLifecycle.Completed || incoming == TurnActivityLifecycle.Completed ? TurnActivityLifecycle.Completed
        : incoming;

    private static string? ChooseText(string? before, string? incoming, bool preferIncoming) =>
        incoming is { Length: > 0 } && (preferIncoming || string.IsNullOrEmpty(before)) ? incoming : before;

    private static int? ChooseCount(int? before, int? incoming, bool preferIncoming) =>
        incoming is not null && (preferIncoming || before is null) ? incoming : before;
}
