using System.Text.Json.Serialization;

namespace LiberCode.Contracts;

public enum ProviderDriverKind
{
    Codex,
    Claude,
    Antigravity,
    Cursor,
    OpenCode,
    Grok,
    Kiro,
    Fx,
    Pi,
    Muse,
    AcpRegistry
}

public enum RuntimeMode
{
    ApprovalRequired,
    AutoAcceptEdits,
    Auto,
    FullAccess
}

public enum InteractionMode
{
    Default,
    Plan
}

public enum ThreadStatus
{
    Idle,
    Preparing,
    Queued,
    Starting,
    Running,
    Waiting,
    Completed,
    Interrupted,
    Failed,
    Cancelled
}

public enum ActivityKind
{
    ReadOrSearch,
    Command,
    Reasoning,
    FileEdit
}

public sealed record ModelDescriptor(
    string Id,
    string Label,
    ProviderDriverKind Driver,
    IReadOnlyList<string> EffortLevels,
    string DefaultEffort,
    bool SupportsFastMode = false);

public sealed record ProviderInstanceInfo(
    string InstanceId,
    ProviderDriverKind Driver,
    string DisplayName,
    string Subtitle,
    bool IsAvailable,
    bool IsAuthenticated,
    IReadOnlyList<ModelDescriptor> Models);

public sealed record ModelSelection(
    string InstanceId,
    ProviderDriverKind Driver,
    string ModelId,
    string Effort);

public sealed record InlineFileReference(
    string FileName,
    string FullPath,
    string? LineRange,
    string FileSizeLabel,
    string FileTypeBadge);

public sealed record TurnActivityItem(
    string Id,
    ActivityKind Kind,
    string Title,
    string Detail,
    string Timestamp,
    int? AddedLines = null,
    int? RemovedLines = null,
    string? CommandOutput = null);

public sealed record ChatTurnRecord(
    string TurnId,
    string UserMessage,
    string AssistantMarkdown,
    string ProviderLabel,
    string ModelLabel,
    string WorkedDurationLabel,
    string Timestamp,
    IReadOnlyList<TurnActivityItem> Activities,
    IReadOnlyList<InlineFileReference> ReferencedFiles);

public sealed record ThreadRecord(
    string ThreadId,
    string ProjectId,
    string ProjectName,
    string ProjectMonogram,
    string Title,
    string DeviceLabel,
    ThreadStatus Status,
    string UpdatedRelative,
    ModelSelection Selection,
    RuntimeMode RuntimeMode,
    InteractionMode InteractionMode,
    bool IsPinned,
    bool IsSettled,
    IReadOnlyList<ProviderDriverKind> ParticipatingDrivers,
    IReadOnlyList<ChatTurnRecord> Turns);

public sealed record OrchestrationEvent(
    long Sequence,
    string ThreadId,
    string EventType,
    DateTimeOffset OccurredAt,
    string PayloadJson);

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ModelDescriptor))]
[JsonSerializable(typeof(ProviderInstanceInfo))]
[JsonSerializable(typeof(ModelSelection))]
[JsonSerializable(typeof(InlineFileReference))]
[JsonSerializable(typeof(TurnActivityItem))]
[JsonSerializable(typeof(ChatTurnRecord))]
[JsonSerializable(typeof(ThreadRecord))]
[JsonSerializable(typeof(OrchestrationEvent))]
[JsonSerializable(typeof(List<ThreadRecord>))]
public partial class LiberCodeJsonContext : JsonSerializerContext;
