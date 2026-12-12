using System.Text.Json;

namespace LiberCode.Providers;

/// <summary>Coalesces typed output snapshots of commands already opened by this v1 turn.</summary>
internal sealed class AcpCommandProgress
{
    private const int MinimumChangeCharacters = 256;
    private const int ChangedSnapshotsBetweenEmissions = 10;
    private readonly Dictionary<string, Snapshot> _open = new(StringComparer.Ordinal);

    private sealed record Snapshot(ProviderStreamEvent Start, string? Previous, int PreviousLength, int? LastEmitted, int Skipped);

    // The caller admits exact-session IDs using the existing bounded open-tool
    // inventory. Output and terminal replay can never claim a new identity.
    internal ProviderStreamEvent Start(string id, ProviderStreamEvent started, JsonElement update)
    {
        var output = AcpPassiveToolOutput.ReadCommandTail(update, out var length);
        var progress = Math.Max(length, started.Text.Length);
        _open.Add(id, new(started, output, length, output is null ? null : progress, 0));
        return output is null ? started : started with { Detail = output };
    }

    internal void Complete(string id) => _open.Remove(id);

    internal bool TryObserveRunningUpdate(JsonElement update, out ProviderStreamEvent? next)
    {
        next = null;
        if (update.Text("sessionUpdate") != "tool_call_update" || update.Text("kind") != "execute" ||
            update.Text("status") != "in_progress")
            return false;

        if (update.Text("toolCallId") is not { Length: > 0 and <= 512 } id || !_open.TryGetValue(id, out var state) ||
            AcpPassiveToolOutput.ReadCommandTail(update, out var length) is not { } output ||
            length == state.PreviousLength && string.Equals(output, state.Previous, StringComparison.Ordinal))
            return true;

        var progress = Math.Max(length, state.Start.Text.Length);
        var emit = state.LastEmitted is not { } last || Math.Abs(progress - last) >= MinimumChangeCharacters ||
            state.Skipped + 1 >= ChangedSnapshotsBetweenEmissions;
        _open[id] = new(state.Start, output, length, emit ? progress : state.LastEmitted, emit ? 0 : state.Skipped + 1);
        if (emit)
            next = state.Start with { Detail = output };
        return true;
    }
}
