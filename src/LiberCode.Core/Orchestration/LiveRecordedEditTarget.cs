using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Identity only. A live selection is not an authorization to read a file.</summary>
public sealed record LiveRecordedEditTarget(string ThreadId, string RunId, string ItemId, string Revision = "live")
{
    public LiveRecordedEditTarget Resolve(LiveRecordedEditObservation? observation) =>
        Revision == "live" && observation is { Kind: ActivityKind.FileEdit, Lifecycle: TurnActivityLifecycle.Completed } item &&
        item.ThreadId == ThreadId && item.RunId == RunId && item.ItemId == ItemId
            ? this with { Revision = item.UpdatedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) }
            : this;
}

public sealed record LiveRecordedEditObservation(string ThreadId, string RunId, string ItemId,
    ActivityKind Kind, TurnActivityLifecycle Lifecycle, DateTimeOffset UpdatedAt);
