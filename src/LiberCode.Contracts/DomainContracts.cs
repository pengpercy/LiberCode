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
    FileEdit,
    Tool,
    Search,
    Plan
}

public sealed record ModelDescriptor(
    string Id,
    string Label,
    ProviderDriverKind Driver,
    IReadOnlyList<string> EffortLevels,
    string DefaultEffort,
    bool SupportsFastMode = false,
    bool? SupportsImageInput = null,
    string? ShortName = null,
    string? SubProvider = null,
    bool IsLegacy = false,
    IReadOnlyList<string>? Aliases = null,
    IReadOnlyList<ModelServiceTier>? ServiceTiers = null,
    IReadOnlyList<ModelEffortOption>? EffortOptions = null,
    string? DefaultServiceTier = null,
    bool SupportsThinkingToggle = false,
    bool SupportsUltracode = false,
    IReadOnlyList<string>? ContextWindows = null,
    string? DefaultContextWindow = null,
    string? ClaudeMachineEffortCap = null);

public sealed record ModelServiceTier(string Id, string Label, string Description = "");
public sealed record ModelEffortOption(string Id, string Label, string Description = "");

public sealed record ProviderInstanceInfo(
    string InstanceId,
    ProviderDriverKind Driver,
    string DisplayName,
    string Subtitle,
    bool IsAvailable,
    bool IsAuthenticated,
    IReadOnlyList<ModelDescriptor> Models,
    ProviderConfiguration? Configuration = null,
    IReadOnlyList<ProviderModelUpdateRequirement>? ModelUpdateRequirements = null,
    ProviderModelUpdateChannel? ModelUpdateChannel = null,
    IReadOnlyList<string>? NewModelIds = null);

public sealed record ProviderModelUpdateChannel(string Name, string LatestVersion);

public sealed record ProviderModelUpdateRequirement(string Slug, string Label, string MinimumVersion);

public sealed record ProviderConfiguration(
    string BinaryPath = "",
    string HomePath = "",
    string LaunchArguments = "",
    string LoginMethod = "",
    string ServerUrl = "",
    string CloudProject = "",
    string CloudRegion = "",
    string RegistryAgentId = "",
    string CustomModels = "",
    string RegistryVersion = "",
    string RegistryDistribution = "",
    string RemoteHost = "",
    string RemoteWorkingDirectory = "",
    string CredentialProfileId = "",
    ProviderProxySettings? Proxy = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool AcpV2Preview = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ProviderLocalPaths? LocalPaths = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? AutoCompactWindow = null);

// Only known filesystem settings cross this boundary; no arbitrary names or secret values.
public sealed record ProviderLocalPaths(string PiAgentDirectory = "", string SslCertFile = "", string NodeExtraCaCerts = "");

// Instance-specific settings contain endpoints only. Authenticated proxy URLs remain
// in the user's own environment, not in the persisted provider configuration.
public sealed record ProviderProxySettings(string Http = "", string Https = "", string All = "", string NoProxy = "");

public sealed record ProviderDevice(string Host, string Label);

public sealed record ModelSelection(
    string InstanceId,
    ProviderDriverKind Driver,
    string ModelId,
    string Effort,
    string? ServiceTier = null,
    bool? Thinking = null,
    bool? Ultracode = null,
    string? ContextWindow = null);

public sealed record InlineFileReference(
    string FileName,
    string FullPath,
    string? LineRange,
    string FileSizeLabel,
    string FileTypeBadge,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Column = null);

public enum TurnActivityLifecycle { Unknown, Running, Completed, Failed }

// Inert display excerpts only. Names are not file references; ranges are
// UTF-16 offsets into the exact display-only preview text.
public sealed record ToolSearchMark(int Offset, int Length);
public sealed record ToolSearchDisplayLine(int Number, string Preview, IReadOnlyList<ToolSearchMark> Marks);
public sealed record ToolSearchDisplayGroup(string Label, IReadOnlyList<ToolSearchDisplayLine> Lines);
public sealed record ToolSearchDisplay(IReadOnlyList<ToolSearchDisplayGroup> Groups);

public sealed record TurnActivityItem(
    string Id,
    ActivityKind Kind,
    string Title,
    string Detail,
    string Timestamp,
    int? AddedLines = null,
    int? RemovedLines = null,
    string? CommandOutput = null,
    IReadOnlyList<string>? ChangedFiles = null, TurnActivityLifecycle Lifecycle = TurnActivityLifecycle.Unknown,
    ProviderTurnPlan? Plan = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MessageAttachment? GeneratedImage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GeneratedImageSourceKey = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CommandExitCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolSearchDisplay? SearchDisplay { get; init; }
}

public sealed record MessageAttachment(string Name, string MimeType, string FilePath)
{
    // Optional: old history snapshots were recorded without a verified size.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? VerifiedSizeBytes { get; init; }

    public bool IsImage => !AttachmentImagePolicy.HasSvgExtension(Name) && AttachmentImagePolicy.IsProviderRaster(MimeType);
}

public sealed record CodexAsyncQuestion(string NativeThreadId, string NativeTurnId, string NativeItemId,
    IReadOnlyList<CodexAsyncQuestionItem> Questions);
public sealed record CodexAsyncQuestionItem(string Title, IReadOnlyList<string> Options);

public sealed record ClaudeChecklistReplacement(string ReplacedTurnId, string ReplacedPlanId, string NewPlanId);

public sealed record ScheduledPromptOrigin(string TaskId, string Title, string ProjectId);

public sealed record ClaudeNativeTitleSyncReceipt(string SessionId, string LocalTitle);

public sealed record TurnExecutionInfo(ModelSelection Selection, ModelSelection? PreviousSelection, string? Handoff,
    string? SessionScope = null, string? SessionId = null, ThreadStatus Status = ThreadStatus.Completed,
    bool IsAgentWake = false, bool Started = true, IReadOnlyList<string>? DeliveredTaskIds = null,
    string? DeliveryRunId = null, string? SenderThreadId = null, string? SenderTitle = null, bool FreshContext = false,
    DateTimeOffset? ProviderCompletedAt = null, DateTimeOffset? LocalSettlementStartedAt = null, Guid? ComposerQueueId = null,
    string? ContinuationScope = null, bool ContextTransferAttached = false, bool SharedContinuation = false,
    IReadOnlyList<string>? NativeFollowUps = null, string? ApplicationRunId = null,
    DateTimeOffset? UserMessageAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProviderUsageLimit? UsageLimit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] UsageLimitResumeAnchor? UsageLimitAnchor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UsageLimitRecoveryOf = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<TurnSteerMessage>? NativeSteerMessages = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProviderRetryProgress? ProviderRetry = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NativeSessionConfirmed = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CodexTurnUsage? CodexUsage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GitTurnCheckpoint? GitCheckpoint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MuseCredentialProof = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ClaudeTurnUsage? ClaudeUsage = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CodexAsyncQuestion>? CodexAsyncQuestions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProviderResumeRefusal? ResumeRefusal { get; init; }

    // A terminal, permanent size refusal; never persist the gateway body.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProviderRequestTooLarge { get; init; }

    // A clean EOF without a completion event. Never persist transport diagnostics here.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProviderStreamEndedEarly { get; init; }

    // Set only for a user-requested Stop acknowledged by this locally owned native turn.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CodexUserStoppedNativeTurnId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClaudeContextSnapshot? ClaudeContext { get; init; }

    // A display-only observation of an already-confirmed successful local
    // manual compaction. Missing post count is an explicit unknown boundary.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClaudeContextCompactionSnapshot? ClaudeContextCompaction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClaudeChecklistReplacement? ClaudeChecklistReplaces { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClaudeChecklistDetached { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScheduledPromptOrigin? ScheduledPrompt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClaudeNativeTitleSyncReceipt? ClaudeTitleSync { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClaudeUnreadGuideAtStop { get; init; }

    public string[] SteerTexts() => NativeSteerMessages?.Select(steer => steer.Text).ToArray() ?? NativeFollowUps?.ToArray() ?? [];
}

// Read-only evidence of one committed checkout at turn settlement. This
// does not authorize rollback or claim a provider snapshot can be reapplied.
public sealed record GitTurnCheckpoint(string ThreadId, string ApplicationRunId, string CheckoutFingerprint,
    string Commit, string NativeTurnId);

public sealed record ProviderRetryProgress(int Attempt, int? MaxAttempts, string Detail, DateTimeOffset StartedAt);

public sealed record TurnSteerMessage(string Text, int AfterActivityCount, int AfterProgressCount, string Timestamp,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SessionOnly = false)
{
    [JsonIgnore] public bool Pending { get; init; }
    [JsonIgnore] public bool ShowNativeBadge => !Pending && !SessionOnly;
    [JsonIgnore] public bool ShowSessionBadge => !Pending && SessionOnly;
}

public enum TurnNoticeKind { ContextCompaction, ContextHandoff, Interrupted, Failed, ClaudeUnreadGuide }
public sealed record TurnNotice(TurnNoticeKind Kind, string? Detail = null);

// A note comes after this many activities in the turn's original order.
public sealed record TurnProgressMessage(int AfterActivityCount, string Markdown, string Timestamp);
public sealed record TurnReplyReference(string ThreadId, string TurnId, string Excerpt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActivityId = null);
public sealed record ThreadForkOrigin(string ThreadId, string TurnId);
public sealed record ImportedProviderConversation(string InstanceId, string SessionId, string Folder, string Host,
    string ConfiguredHome, string LastImportedTurn);

public sealed record TurnWorkLog(string StartedAt, long? DurationMilliseconds,
    IReadOnlyList<TurnProgressMessage> ProgressMessages, string FinalMarkdown, bool IsContinuation = false,
    string? AssistantUpdatedAt = null, long? ActivityDurationMilliseconds = null);

public sealed record ChatTurnRecord(
    string TurnId,
    string UserMessage,
    string AssistantMarkdown,
    string ProviderLabel,
    string ModelLabel,
    string WorkedDurationLabel,
    string Timestamp,
    IReadOnlyList<TurnActivityItem> Activities,
    IReadOnlyList<InlineFileReference> ReferencedFiles,
    IReadOnlyList<MessageAttachment>? Attachments = null,
    TurnExecutionInfo? Execution = null, IReadOnlyList<TurnNotice>? Notices = null, TurnWorkLog? WorkLog = null,
    TurnReplyReference? ReplyTo = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsInherited { get; init; }
}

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
    IReadOnlyList<ChatTurnRecord> Turns, ThreadForkOrigin? ForkedFrom = null)
{
    public DateTimeOffset? LastActivityAt { get; init; }
    public ImportedProviderConversation? ImportedConversation { get; init; }
    // Initial import snapshot only; later exact appends do not recount it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int ImportedOmittedMessageCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LocalSideChatParentId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool IsBorrowedWorktree { get; init; }
}

public sealed record OrchestrationEvent(
    long Sequence,
    string ThreadId,
    string EventType,
    DateTimeOffset OccurredAt,
    string PayloadJson);

public sealed record ModelFavorite(string ProviderInstanceId, string ModelId);

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ModelDescriptor))]
[JsonSerializable(typeof(ProviderInstanceInfo))]
[JsonSerializable(typeof(List<ProviderInstanceInfo>))]
[JsonSerializable(typeof(List<ProviderDevice>))]
[JsonSerializable(typeof(ModelSelection))]
[JsonSerializable(typeof(ModelFavorite[]))]
[JsonSerializable(typeof(InlineFileReference))]
[JsonSerializable(typeof(TurnActivityItem))]
[JsonSerializable(typeof(ChatTurnRecord))]
[JsonSerializable(typeof(ThreadRecord))]
[JsonSerializable(typeof(OrchestrationEvent))]
[JsonSerializable(typeof(List<ThreadRecord>))]
public partial class LiberCodeJsonContext : JsonSerializerContext;

public sealed record ClaudeContextSnapshot(string NativeSessionId, long UsedTokens, TimeSpan? PromptCacheTtl, DateTimeOffset ObservedAt);

public sealed record ClaudeCompactionReceipt(string NativeSessionId, string NativeBoundaryId, long? PostTokens);

public sealed record ClaudeContextCompactionSnapshot(string NativeSessionId, string NativeBoundaryId,
    long? PostTokens, DateTimeOffset ObservedAt);
