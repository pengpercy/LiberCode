using System.Collections.ObjectModel;
using LiberCode.Core.Orchestration;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed record CodexAsyncQuestionCard(ChatTurnViewModel Turn, CodexAsyncQuestion Source, CodexAsyncQuestionItem Item)
{
    public string Title => Item.Title;
    public IReadOnlyList<string> Options => Item.Options;
}

public sealed partial class TurnActivityViewModel(TurnActivityItem item, InlineFileReference? file) : ViewModelBase
{
    public TurnActivityItem Item { get; private set; } = item;
    public InlineFileReference? File { get; private set; } = file;
    internal int Revision { get; private set; }

    internal void UpdateItem(TurnActivityItem nextItem, InlineFileReference? nextFile)
    {
        if (Item == nextItem && File == nextFile) return;
        var itemChanged = Item != nextItem;
        var fileChanged = File != nextFile;
        var couldExpand = CanExpand;
        var hadOutput = HasCommandOutput;
        var hadGroupedEditCaption = HasExactGroupedSettledEditCaption;
        // A same-ID replacement must not publish its new item under an
        // admission belonging to the previous exact durable source.
        if (!ReferenceEquals(Item, nextItem)) _groupedSettledEditCaptionOwner = null;
        Item = nextItem;
        File = nextFile;
        Revision++;
        if (itemChanged)
        {
            if (!hadOutput && HasSearchPreview) IsOutputExpanded = false;
            ShowRecordedEdit(null);
            foreach (var property in new[] { nameof(Item), nameof(HasCommandOutput), nameof(CommandOutputPreview), nameof(SearchPreviewGroups), nameof(HasSearchPreview), nameof(OutputDisclosureTitle), nameof(HasCommandExitCode), nameof(CommandExitLabel), nameof(DisplayChangedFiles), nameof(Title), nameof(Timestamp),
                         nameof(Icon), nameof(RowLabel), nameof(RowCaption), nameof(HasRunningProgram), nameof(RunningProgram), nameof(Detail), nameof(HasDiff), nameof(Added), nameof(Removed),
                         nameof(IsCommand), nameof(IsReasoning), nameof(IsEdit), nameof(IsToolFailed), nameof(HasCommandText), nameof(CommandDisplayText),
                         nameof(HasDetailText), nameof(HasChangedFiles), nameof(IsProviderPlan), nameof(CanDraftPlan),
                         nameof(CanAwaitRecordedEdit) })
                OnPropertyChanged(property);
        }
        if (fileChanged)
        {
            OnPropertyChanged(nameof(File));
            OnPropertyChanged(nameof(HasFile));
            if (!itemChanged && hadGroupedEditCaption)
            {
                OnPropertyChanged(nameof(RowLabel));
                OnPropertyChanged(nameof(RowCaption));
            }
        }
        if (couldExpand != CanExpand)
        {
            // A transient empty payload hides the real body but must not erase
            // the user's remembered disclosure state for this activity.
            OnPropertyChanged(nameof(CanExpand));
            NotifyDetailVisibility();
            ToggleExpandCommand.NotifyCanExecuteChanged();
        }
    }
    public bool HasFile => File is not null;
    public bool HasCommandOutput => !string.IsNullOrWhiteSpace(Item.CommandOutput);
    public string? CommandOutputPreview => TimelineToolOutput.RetainTail(Item.CommandOutput);
    public bool HasCommandExitCode => IsCommand && Item.CommandExitCode.HasValue;
    public string CommandExitLabel => HasCommandExitCode
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
            UiText.IsEnglish ? "Exit code: {0}" : "退出码：{0}", Item.CommandExitCode)
        : "";
    public IReadOnlyList<string>? DisplayChangedFiles => TimelineToolOutput.RetainChangedFiles(Item.ChangedFiles);
    public string Title
    {
        get
        {
            if (!IsReasoning) return UiText.T(Item.Title);
            // A stored reasoning Title can be an application-generated legacy
            // label. The collapsed row previews the real provider text; the
            // expanded row uses a short status without a second body heading.
            var status = UiText.T(Item.Lifecycle == TurnActivityLifecycle.Running ? "思考中" : "思考");
            return IsExpanded ? status : ReasoningActivityProjection.Preview(Item.Detail, status);
        }
    }
    public string Timestamp => TimelineWorkText.Timestamp(Item.Timestamp);
    // Normalize only the native row's presentation, never the tool identity.
    internal bool IsPreviewBrowserClickCaption => Item.Kind == ActivityKind.Tool &&
        Item.Title is "mcp__t3-code__preview_click" or "T3-code.preview_click";
    public string Icon => IsPreviewBrowserClickCaption ? "GlobeIcon" : IconFor(Item.Kind);

    internal static string IconFor(ActivityKind kind) => kind switch
    {
        ActivityKind.Reasoning => "WorkBrainIcon",
        ActivityKind.ReadOrSearch => "WorkEyeIcon",
        ActivityKind.FileEdit => "WorkSquarePenIcon",
        ActivityKind.Command => "WorkTerminalIcon",
        ActivityKind.Search => "WorkSearchIcon",
        _ => "WorkWrenchIcon"
    };
    private bool _isStandalone;
    internal bool IsStandalone
    {
        get => _isStandalone;
        set
        {
            if (_isStandalone == value) return;
            _isStandalone = value;
            OnPropertyChanged(nameof(RowLabel));
            OnPropertyChanged(nameof(RowCaption));
        }
    }
    // Positive existing group membership, not the default !IsStandalone.
    // Only the current settled work projection may admit this passive label.
    private TurnActivityItem? _groupedSettledEditCaptionOwner;
    internal bool HasExactGroupedSettledEditCaption => ReferenceEquals(_groupedSettledEditCaptionOwner, Item);

    internal void SetGroupedSettledEditCaption(TurnActivityItem? owner)
    {
        if (owner is not null && !ReferenceEquals(owner, Item)) owner = null;
        if (ReferenceEquals(_groupedSettledEditCaptionOwner, owner)) return;
        _groupedSettledEditCaptionOwner = owner;
        OnPropertyChanged(nameof(RowLabel));
        OnPropertyChanged(nameof(RowCaption));
    }

    private void NotifyGroupedSettledEditCaption()
    {
        if (!HasExactGroupedSettledEditCaption) return;
        OnPropertyChanged(nameof(RowLabel));
        OnPropertyChanged(nameof(RowCaption));
    }

    private string? GroupedSettledEditCaption()
    {
        if (!HasExactGroupedSettledEditCaption || IsStandalone || File is not null || HasDiff || HasTruncatedRecordedEdit ||
            HasAdmittedTruncatedRecordedEdit || CanReviewRecordedEdit || PendingRecordedOffer is not null ||
            Item is not { Kind: ActivityKind.FileEdit, Lifecycle: TurnActivityLifecycle.Completed,
                CommandOutput: null, ChangedFiles: { Count: >= 2 and <= 16 } paths,
                Plan: null, GeneratedImage: null, GeneratedImageSourceKey: null, SearchDisplay: null, CommandExitCode: null } ||
            !string.Equals(Item.Title, paths[0], StringComparison.Ordinal) ||
            paths.Any(path => !OrdinaryRelativeDisplayLabel(path)) ||
            DisplayChangedFiles is not { } retained || !retained.SequenceEqual(paths, StringComparer.Ordinal) ||
            Item.Detail != "" && !string.Equals(Item.Detail, string.Join('\n', paths), StringComparison.Ordinal))
            return null;
        // All labels are already present as inert work-log text. Never
        // normalize, resolve, read or create a path/file reference here.
        var more = paths.Count - 1;
        return UiText.IsEnglish ? $"{Item.Title} +{more} more" : $"{Item.Title} +{more} 个文件";
    }

    private static bool OrdinaryRelativeDisplayLabel(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 128 || !path.Contains('/')) return false;
        foreach (var part in path.Split('/'))
            if (part.Length is 0 or > 64 || part is "." or ".." ||
                part.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-' or '.')))
                return false;
        return true;
    }

    private bool _ownedCommandlessStart;
    private bool IsOwnedCommandlessRunning => _ownedCommandlessStart &&
        Item is { Kind: ActivityKind.Command, Lifecycle: TurnActivityLifecycle.Running, Title: "shell" };

    internal void SetOwnedCommandlessStart(bool value)
    {
        if (_ownedCommandlessStart == value) return;
        var couldExpand = CanExpand;
        _ownedCommandlessStart = value;
        OnPropertyChanged(nameof(RowLabel));
        OnPropertyChanged(nameof(RowCaption));
        OnPropertyChanged(nameof(RunningProgram));
        OnPropertyChanged(nameof(HasRunningProgram));
        OnPropertyChanged(nameof(HasCommandText));
        OnPropertyChanged(nameof(CommandDisplayText));
        if (couldExpand == CanExpand) return;
        OnPropertyChanged(nameof(CanExpand));
        NotifyDetailVisibility();
        ToggleExpandCommand.NotifyCanExecuteChanged();
    }

    public string? RunningProgram => IsCommand && Item.Lifecycle == TurnActivityLifecycle.Running &&
        !IsOwnedCommandlessRunning ? CommandActivityProgram.FromCommand(Item.Title) : null;
    public bool HasRunningProgram => RunningProgram is not null;
    private string? _compactionLabel;
    internal void SetCompactionLabel(string key)
    {
        if (_compactionLabel == key) return;
        _compactionLabel = key;
        OnPropertyChanged(nameof(RowLabel));
        OnPropertyChanged(nameof(RowCaption));
    }

    public string RowLabel => RowCaption.Text;
    public ReasoningActivityProjection.Caption RowCaption => IsReasoning && !IsExpanded && _compactionLabel is null
        ? ReasoningActivityProjection.Decorate(Item.Detail, Title)
        : new(PlainRowLabel);
    private string PlainRowLabel => _compactionLabel is { } key ? UiText.T(key)
        : IsCommand && Item.Lifecycle == TurnActivityLifecycle.Running
        ? RunningProgram is { } program ? TimelineWorkText.Format("正在运行 {0}", program) : UiText.T("正在运行命令")
        : IsStandalone && IsEdit ? TimelineWorkText.Summary([this])
        : GroupedSettledEditCaption() is { } groupedEdit ? groupedEdit
        : IsPreviewBrowserClickCaption ? UiText.T("正在预览浏览器中点击") : Title;
    public string Detail => IsReasoning ? Item.Detail : UiText.T(Item.Detail);
    public bool HasDiff => HasRecordedEdit || Item.AddedLines is not null || Item.RemovedLines is not null;
    public string Added => $"+{_recordedEdit?.Added ?? Item.AddedLines ?? 0}";
    public string Removed => $"-{_recordedEdit?.Removed ?? Item.RemovedLines ?? 0}";
    public bool IsCommand => Item.Kind == ActivityKind.Command;
    public bool IsReasoning => Item.Kind == ActivityKind.Reasoning;
    public bool IsProviderPlan => Item.Kind == ActivityKind.Plan;
    public bool CanDraftPlan => Item.Plan?.HasProposal == true;
    public bool IsEdit => Item.Kind == ActivityKind.FileEdit;
    public bool IsToolFailed => Item.Lifecycle == TurnActivityLifecycle.Failed;
    public bool HasCommandText => IsCommand && !IsOwnedCommandlessRunning && !string.IsNullOrWhiteSpace(Item.Title);
    public string CommandDisplayText => IsOwnedCommandlessRunning ? "" : ShellCommandDisplay.ForWorkLog(Item.Title);
    public bool HasDetailText => !string.IsNullOrWhiteSpace(Item.Detail);
    public bool HasChangedFiles => IsEdit && DisplayChangedFiles is { Count: > 0 };
    public bool CanExpand => !IsProviderPlan && (HasCommandText || HasDetailText || HasFile || HasChangedFiles || HasCommandOutput || HasCommandExitCode);
    public bool ShowActivityDetails => CanExpand && IsExpanded;
    public bool ShowCollapsedActivityChevron => CanExpand && !IsExpanded;

    private bool _hasOpenedDetails;
    public TurnActivityViewModel? DetailPresentation => _hasOpenedDetails ? this : null;

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(RowLabel));
        OnPropertyChanged(nameof(RowCaption));
        NotifyDetailVisibility();
        if (!value || _hasOpenedDetails) return;
        _hasOpenedDetails = true;
        OnPropertyChanged(nameof(DetailPresentation));
    }

    private void NotifyDetailVisibility()
    {
        OnPropertyChanged(nameof(ShowActivityDetails));
        OnPropertyChanged(nameof(ShowCollapsedActivityChevron));
    }

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isOutputExpanded = !HasValidGrepDisplay(item);

    [RelayCommand(CanExecute = nameof(CanExpand))]
    private void ToggleExpand()
    {
        if (CanExpand) IsExpanded = !IsExpanded;
    }

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(RowLabel));
        OnPropertyChanged(nameof(RowCaption));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(RecordedEditLabel));
    }

    [RelayCommand]
    private void ToggleOutput() => IsOutputExpanded = !IsOutputExpanded;
}

public sealed record TimelineNotice(TurnNotice Notice, int? DurableOrdinal = null)
{
    public bool CanDismissFailure => Notice.Kind == TurnNoticeKind.Failed && DurableOrdinal is not null;
    public string Label => UiText.T(Notice.Kind switch
    {
        TurnNoticeKind.ContextCompaction => "上下文已压缩",
        TurnNoticeKind.ContextHandoff => "已交接会话上下文",
        TurnNoticeKind.Interrupted => "本轮已中断",
        TurnNoticeKind.ClaudeUnreadGuide => "停止前 Claude 未确认已读这条引导，可能未送达。如有需要，请重新发送。",
        _ => "本轮执行失败"
    });
    public string? Detail => Notice.Kind == TurnNoticeKind.Failed
        ? TurnErrorNoticeText.Display(Notice.Detail) : Notice.Detail;
}

public sealed partial class ChatTurnViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUserMessageDisclosureOpen), nameof(ShowUserMessageContent), nameof(ShowUserTextBody))]
    private bool _isUserMessageExpanded;

    [ObservableProperty]
    private bool _showEarlierHistory;

    [ObservableProperty]
    private object? _skippedHistoryBefore;

    [ObservableProperty]
    private bool _isUserSearchMatch;

    [ObservableProperty]
    private bool _isAssistantSearchMatch;

    public ChatTurnRecord Record { get; private set; }
    private readonly string? _attachmentSnapshotRoot;
    private IReadOnlyList<HistoricalAgentCard> _historicalAgents = [];
    public IReadOnlyList<HistoricalAgentCard> HistoricalAgents
    {
        get => _historicalAgents;
        internal set
        {
            if (ReferenceEquals(_historicalAgents, value)) return;
            var previousProgressFold = ShowSubstantiveProgressWithoutWorkFold;
            var wasHistoricalFolded = _ownedHistoricalCardsFolded;
            // A replacement publishes the new collection only after the
            // previous hidden receipt has been retired.
            _historicalAgentFoldOwner = null;
            _ownedHistoricalCardsFolded = false;
            var retiredToolVisibility = ClearOwnedSettledToolVisibility();
            if (SetProperty(ref _historicalAgents, value))
            {
                if (retiredToolVisibility) NotifyOwnedSettledToolVisibility();
                OnPropertyChanged(nameof(HasHistoricalAgents));
                OnPropertyChanged(nameof(ShowHistoricalAgentCards));
                NotifySubstantiveProgressFoldChanged(previousProgressFold);
            }
            else
            {
                if (retiredToolVisibility) NotifyOwnedSettledToolVisibility();
                if (wasHistoricalFolded) OnPropertyChanged(nameof(ShowHistoricalAgentCards));
            }
        }
    }
    public bool HasHistoricalAgents => HistoricalAgents.Count > 0;
    private string? ResumeRefusalDetail => Record.Execution?.ResumeRefusal switch
    {
        ProviderResumeRefusal.EmptyClaudeTranscript => UiText.T("原 Claude 会话只有元数据，没有可恢复的消息。未发送消息；如需继续，请明确开启新上下文。"),
        ProviderResumeRefusal.MissingImportedClaudeTranscript => UiText.T("无法确认导入的原 Claude 会话有可恢复的历史。未发送消息；如需继续，请明确开启新上下文。"),
        _ => null
    };
    private string? UnreadClaudeGuide => Record.Execution is
        { Selection.Driver: ProviderDriverKind.Claude, Status: ThreadStatus.Interrupted } execution
        ? execution.ClaudeUnreadGuideAtStop : null;
    private bool IsOversizedProviderRequest => Record.Execution is { Status: ThreadStatus.Failed, ProviderRequestTooLarge: true };
    private static string ProviderSizeGuidance => UiText.IsEnglish
        ? "This request is too large for the provider (HTTP 413). Retrying unchanged will fail. Use /clear when available, or continue in a new thread."
        : "本次请求超出提供方大小限制（HTTP 413）。原样重试仍会失败；在支持的本机会话中可用 /clear 开启新上下文，或在新会话继续。";
    private IReadOnlyList<TimelineNotice> BaseTimelineNotices => ResumeRefusalDetail is { } refusal
        ? [new TimelineNotice(new(TurnNoticeKind.Failed, refusal))]
        : IsOversizedProviderRequest ? [new TimelineNotice(new(TurnNoticeKind.Failed, ProviderSizeGuidance))]
        : Record.Notices?.Select((notice, ordinal) => new TimelineNotice(notice, ordinal))
            .Where(item => ShowLegacyNotice(item.Notice)).ToArray() ?? [];
    public IReadOnlyList<TimelineNotice> TimelineNotices => UnreadClaudeGuide is { Length: > 0 } guide
        ? [.. BaseTimelineNotices, new TimelineNotice(new(TurnNoticeKind.ClaudeUnreadGuide, guide))]
        : BaseTimelineNotices;
    public bool HasTimelineNotices => UnreadClaudeGuide is { Length: > 0 } ||
        ResumeRefusalDetail is not null || IsOversizedProviderRequest || Record.Notices?.Any(ShowLegacyNotice) == true;
    private bool ShowLegacyNotice(TurnNotice notice) =>
        (!(IsUsageLimitFailure || ShowProviderRetry) || notice.Kind != TurnNoticeKind.Failed) &&
        // The run divider is the sole projection of a stop result, including
        // old imports; the generic notice row must never duplicate or override it.
        notice.Kind != TurnNoticeKind.Interrupted;
    public IReadOnlyList<string> NativeSteerInputs => Record.Execution?.SteerTexts() ?? [];
    internal IReadOnlyList<TurnSteerMessage> OrderedSteers => Record.Execution?.NativeSteerMessages ??
        (Record.Execution?.NativeFollowUps?.Select(text => new TurnSteerMessage(text, 0, 0, "")).ToArray() ?? []);
    private TurnSteerMessage? _pendingFollowUp;
    private IReadOnlyList<TurnSteerMessage> DisplaySteers => _pendingFollowUp is { } pending
        ? [.. OrderedSteers, pending] : OrderedSteers;
    public IReadOnlyList<TurnSteerMessage> CollapsedSteers => DisplaySteers;
    public bool ShowCollapsedSteers => !ShowWorkDetails && DisplaySteers.Count != 0;

    internal void ShowPendingNativeFollowUp(string text)
    {
        if (Record.Execution is null) return;
        _pendingFollowUp = new(text, VisibleActivities.Count, _liveProgress.Count,
            DateTimeOffset.Now.ToString("O")) { Pending = true };
        RefreshFollowUpPresentation();
    }

    internal void ClearPendingNativeFollowUp()
    {
        if (_pendingFollowUp is null) return;
        _pendingFollowUp = null;
        RefreshFollowUpPresentation();
    }

    private void RefreshFollowUpPresentation()
    {
        OnPropertyChanged(nameof(CollapsedSteers));
        OnPropertyChanged(nameof(ShowCollapsedSteers));
        RebuildWorkRows(_liveProgress);
    }

    internal TurnSteerMessage CaptureNativeFollowUpBoundary()
    {
        _nativeAssistantProgress = null;
        _pendingAssistantContinuation = null;
        if (_keyedReply.SealForUserInput())
            SyncReplyProjection(null, true, rebuild: false, announce: false);
        var boundary = new TurnSteerMessage("", VisibleActivities.Count, _liveProgress.Count,
            DateTimeOffset.Now.ToString("O"), SessionOnly: true);
        if (_pendingFollowUp is { } pending)
        {
            _pendingFollowUp = boundary with { Text = pending.Text, Pending = true };
            RefreshFollowUpPresentation();
        }
        return boundary;
    }

    internal void RecordNativeSteer(string text) => RecordNativeFollowUp(text, sessionOnly: false);
    internal void RecordNativeFollowUp(string text, bool sessionOnly, TurnSteerMessage? observedBoundary = null)
    {
        if (Record.Execution is not { } execution) return;
        var captured = observedBoundary ?? CaptureNativeFollowUpBoundary();
        var marker = captured with { Text = text, SessionOnly = sessionOnly };
        _pendingFollowUp = null;
        SetExecution(execution with { NativeSteerMessages = [.. OrderedSteers, marker] });
        RebuildWorkRows(_liveProgress);
    }
    public bool HasNativeSteerInputs => NativeSteerInputs.Count > 0;
    public bool HasUserBubble => !IsAgentWake && (UserMessage.Length > 0 || HasMessageAttachments);
    internal bool HasMinimapPrompt => !IsAgentWake &&
        (!string.IsNullOrWhiteSpace(Record.UserMessage) || HasMessageAttachments || ExpectsAttachments);
    internal bool ExpectsAttachments { get; init; }
    private IReadOnlyList<TurnActivityViewModel> Activities { get; set; }
    public string Summary
    {
        get
        {
            var text = AssistantMessage;
            var paragraphEnd = text.AsSpan(0, Math.Min(161, text.Length)).IndexOf("\n\n", StringComparison.Ordinal);
            var length = paragraphEnd < 0 ? Math.Min(text.Length, 160) : paragraphEnd;
            return text[..length].Replace('\n', ' ').Trim() + (paragraphEnd < 0 && text.Length > length ? "…" : "");
        }
    }
    public string MinimapPrompt
    {
        get
        {
            var text = UserMessage;
            if (string.IsNullOrWhiteSpace(text)) return UiText.T("用户消息");
            return UserMessagePresentation.MinimapText(text);
        }
    }
    public IReadOnlyList<SentAttachmentViewModel> MessageAttachments { get; private set; } = [];
    public bool HasMessageAttachments => MessageAttachments.Count > 0;

    internal IReadOnlyList<MessageAttachment> SentAttachmentRecords { get; private set; } = [];
    private int? _foundAttachmentIndex;

    internal void MarkAttachmentFindHit(int? index)
    {
        if (_foundAttachmentIndex is { } previous && previous < MessageAttachments.Count)
            MessageAttachments[previous].IsActiveFindMatch = false;
        _foundAttachmentIndex = index;
        if (index is { } active && active < MessageAttachments.Count)
            MessageAttachments[active].IsActiveFindMatch = true;
    }

    internal void SetMessageAttachments(IReadOnlyList<MessageAttachment>? attachments)
    {
        var records = SentAttachmentPresentation.DisplayedRecords(attachments);
        if (_viewed is { Count: > 0 })
        {
            // Settlement keeps the same sent snapshots. Do not discard and
            // re-decode the cards already shared with this turn's work strip.
            if (SentAttachmentRecords.SequenceEqual(records)) return;
            _viewed.Clear();
            RefreshViewedImages();
        }
        SentAttachmentRecords = records;
        MessageAttachments = SentAttachmentRecords.Select(attachment => new SentAttachmentViewModel(attachment, _attachmentSnapshotRoot)).ToArray();
        MarkAttachmentFindHit(_foundAttachmentIndex);
        OnPropertyChanged(nameof(MessageAttachments));
        OnPropertyChanged(nameof(HasMessageAttachments));
        OnPropertyChanged(nameof(HasUserBubble));
        RefreshUserDelivery();
    }

    public bool IsReadOnlyConversation { get; init; }
    public bool CanRefillPrompt => !IsReadOnlyConversation && !IsLive && ComposerPromptHistory.CanRecall(Record);
    public bool CanEditPrompt => !Record.IsInherited && CanRefillPrompt;
    public string UserMessage => UiText.T(Record.UserMessage);
    public string UserMessageDisplayText => UserMessagePresentation.WithoutTrailingBlankLines(UserMessage);
    public bool HasUserMessageDisplayText => !string.IsNullOrWhiteSpace(UserMessageDisplayText);
    public bool HasThreadSender => !string.IsNullOrWhiteSpace(Record.Execution?.SenderThreadId);
    public string ThreadSenderLabel
    {
        get
        {
            if (!HasThreadSender) return "";
            var sender = UserMessagePresentation.FirstLinePreview(Record.Execution?.SenderTitle ?? "");
            var preview = UserMessagePresentation.FirstLinePreview(UserMessage);
            return string.Join(" · ", new[] { UiText.T("来自会话"), sender, preview }.Where(part => part.Length != 0));
        }
    }
    public bool IsAgentWake => Record.Execution?.IsAgentWake == true;
    public string ExecutionChange
    {
        get
        {
            if (Record.Execution is not { Started: true, PreviousSelection: { } previous } execution) return "";
            var current = execution.Selection;
            if (execution.FreshContext || CommittedHandoff is not null) return "";
            return TimelineModelChange.Resolve(previous, current, ConversationProviders, execution.SharedContinuation) is { } change
                ? $"{change.FromLabel} → {change.ToLabel}" : "";
        }
    }

    public IReadOnlyList<CodexAsyncQuestionCard> CodexAsyncQuestionCards =>
        !IsLive && !Record.IsInherited && Record.Execution is { Status: ThreadStatus.Completed,
            Selection.Driver: ProviderDriverKind.Codex, NativeSessionConfirmed: true, SessionId: { } nativeSession,
            SessionScope: { Length: > 0 }, CodexAsyncQuestions: { } questions }
            ? questions.Where(source => source.NativeThreadId == nativeSession)
                .SelectMany(source => source.Questions.Select(item => new CodexAsyncQuestionCard(this, source, item))).ToArray()
            : [];
    public bool HasCodexAsyncQuestionCards => CodexAsyncQuestionCards.Count > 0;

    internal bool? LocalQueuedTimelineRunStarted =>
        !Record.IsInherited && Record.Execution is
            { ComposerQueueId: not null, IsAgentWake: false, DeliveryRunId: null,
              ScheduledPrompt: null, UsageLimitRecoveryOf: null } queued ? queued.Started : null;

    internal void SetExecution(TurnExecutionInfo execution)
    {
        var previousProgressFold = ShowSubstantiveProgressWithoutWorkFold;
        var wasProviderTurnEnded = ProviderTurnEnded;
        var previousQueueStart = LocalQueuedTimelineRunStarted;
        var previousSuccessor = StartedSuccessorRunId;
        RetireOwnedHistoricalAgentFold();
        RetireOwnedSettledToolVisibility();
        Record = Record with { Execution = execution };
        if (previousSuccessor != StartedSuccessorRunId) OnPropertyChanged(nameof(StartedSuccessorRunId));
        if (previousQueueStart != LocalQueuedTimelineRunStarted)
            OnPropertyChanged(nameof(LocalQueuedTimelineRunStarted));
        RefreshScheduledPrompt();
        OnPropertyChanged(nameof(CodexAsyncQuestionCards));
        OnPropertyChanged(nameof(HasCodexAsyncQuestionCards));
        if (wasProviderTurnEnded != ProviderTurnEnded) RefreshLiveActivityLabels();
        RefreshUserDelivery();
        OnPropertyChanged(nameof(HasGitCheckpoint));
        OnPropertyChanged(nameof(ExecutionChange));
        OnPropertyChanged(nameof(CommittedHandoff));
        OnPropertyChanged(nameof(ShowFreshSession));
        OnPropertyChanged(nameof(NativeSteerInputs));
        OnPropertyChanged(nameof(HasNativeSteerInputs));
        OnPropertyChanged(nameof(CollapsedSteers));
        OnPropertyChanged(nameof(ShowCollapsedSteers));
        NotifyUsageLimitPresentation();
        NotifyTerminalStatus();
        // Passive caption retirement follows the existing lifecycle
        // publication; it never cancels that publication.
        RetireDetachedGroupedSettledEditCaptions();
        NotifySubstantiveProgressFoldChanged(previousProgressFold);
    }

    public string AssistantMessage => DemoConversation.TranslateMarkdown(Record.WorkLog?.FinalMarkdown ?? Record.AssistantMarkdown);
    public bool HasAssistantText => !string.IsNullOrWhiteSpace(AssistantMessage);
    public bool HasFinalReply => !IsLive && (HasGeneratedImages || HasAssistantText);
    public bool HasGeneratedImages => GeneratedImages.Count > 0;
    public IReadOnlyList<SentAttachmentViewModel> GeneratedImages { get; private set; } = [];
    public bool HasGitCheckpoint => !IsReadOnlyConversation && Record.Execution?.GitCheckpoint is not null;
    public bool CanForkResponse => !IsReadOnlyConversation && HasFinalReply && Record.Execution is not { Status: not ThreadStatus.Completed };
    private string AssistantTimestampSource => Record.WorkLog?.AssistantUpdatedAt ?? Record.Timestamp;
    public string AssistantTimestamp => ChatMessageTime.Format(AssistantTimestampSource);
    public string AssistantTimestampTooltip => TimelineWorkText.TimestampTooltip(AssistantTimestampSource);
    private long? ReplyContextTokens => Record.IsInherited ? null : ContextWindowTokens.Measured(Record.Execution);
    public string AssistantMetadata => ReplyContextTokens is { } count
        ? $"{AssistantTimestamp} · {UiText.T("上下文窗口")} {ContextWindowTokens.Format(count, UiText.UsageNumberCulture)} tokens"
        : AssistantTimestamp;
    public string AssistantMetadataTooltip => ReplyContextTokens is { } count
        ? $"{AssistantTimestampTooltip} · {UiText.T("上下文窗口")} {count.ToString("N0", UiText.UsageNumberCulture)} tokens"
        : AssistantTimestampTooltip;
    public TurnReplyReference? ReplyTo => Record.ReplyTo;
    public string WorkTimestamp => TimelineWorkText.Timestamp(Record.WorkLog?.StartedAt ?? Record.Timestamp);
    public string WorkedDuration
    {
        get
        {
            var continuation = Record.WorkLog?.IsContinuation == true;
            // Legacy display labels were not measurement data. Only a
            // structured, nonnegative duration (including zero) is measured.
            if ((Record.WorkLog?.ActivityDurationMilliseconds ?? Record.WorkLog?.DurationMilliseconds) is long duration && duration >= 0)
                return TimelineWorkText.Format(continuation ? "继续工作了 {0}" : "工作了 {0}", TimelineWorkText.Duration(duration));
            return UiText.T(continuation ? "继续工作" : "已工作");
        }
    }
    public ProviderDriverKind? Driver => Enum.TryParse<ProviderDriverKind>(Record.ProviderLabel, out var kind) ? kind : null;
    public bool ShowWorkHeader => HasWorkRows && !IsLive && !ShowSubstantiveProgressWithoutWorkFold &&
        (HasInterruptedWorkFold || _hasFailedCommandTail || IsUsageLimitFailure || Record.Execution?.Status is not (ThreadStatus.Interrupted or ThreadStatus.Cancelled or ThreadStatus.Failed));
    public bool ShowWorkDetails => HasWorkRows && (HasInterruptedWorkFold || !ShowWorkHeader || IsWorkDisclosureOpen);
    public bool HasFailedCommandTail => _hasFailedCommandTail;
    public bool ShowWorkRowsDisclosure => ShowWorkDetails || (_hasFailedCommandTail && _collapsedFailedCommandTail.Count != 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWorkHeader), nameof(ShowWorkDetails), nameof(ShowWorkRowsDisclosure), nameof(PresentedWorkRows), nameof(ShowWorkImages), nameof(ShowCollapsedSteers), nameof(HasFinalReply), nameof(CanForkResponse))]
    [NotifyPropertyChangedFor(nameof(CanRefillPrompt), nameof(CanEditPrompt), nameof(ShowTerminalStatus), nameof(RunInterruption), nameof(ShowUsageLimitWarning), nameof(ShowProviderRetry),
        nameof(ProviderRetryLabel), nameof(ProviderRetryFailed), nameof(ProviderRetryDetail),
        nameof(HasProviderRetryDetail))]
    private bool _isLive;

    [ObservableProperty]
    private string _streamingText = "";

    partial void OnStreamingTextChanged(string? oldValue, string newValue)
    {
        UpdatePresentedStreamingText(oldValue ?? "", newValue);
        if (_liveActivityKey == "正在思考…" &&
            string.IsNullOrWhiteSpace(oldValue) != string.IsNullOrWhiteSpace(newValue))
            RefreshLiveActivityLabels();
    }

    private IReadOnlyList<TurnActivityViewModel> _visibleActivities;
    private readonly Dictionary<TurnActivityViewModel, TurnActivityGroupViewModel> _workGroups = [];
    private readonly ObservableCollection<object> _workRows = [];
    private bool _hasPresentedWork;
    private bool _hasFailedCommandTail;
    private IReadOnlyList<object> _collapsedFailedCommandTail = [];
    private bool HasWorkRows => _workRows.Count > 0;
    public IReadOnlyList<object> PresentedWorkRows => IsPreparingWorkRows ? []
        : IsLive && !IsLiveWorkDisclosureOpen ? _unfoldedLiveRows
        : IsInterruptedWorkFoldClosed ? _workRowsOutsideInterruptedFold
        : _hasFailedCommandTail && !ShowWorkDetails ? _collapsedFailedCommandTail
        : _hasPresentedWork || ShowWorkDetails ? PresentedSettledToolRows : [];
    public IReadOnlyList<TurnActivityViewModel> VisibleActivities => _visibleActivities;
    public void ShowLiveStage(int count) => SetLiveActivities(Activities.Take(count).Select(activity => activity.Item).ToArray());

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWorkDetails), nameof(ShowWorkRowsDisclosure), nameof(PresentedWorkRows), nameof(ShowWorkImages), nameof(ShowCollapsedSteers))]
    private bool _isWorkExpanded;

    partial void OnIsWorkExpandedChanged(bool value)
    {
        if (!value) ClearOwnedSettledToolCitation();
        if (!value && _revealedActivityId is not null)
        {
            _revealedActivityId = null;
            RebuildWorkRows(ProgressMessages);
        }
        if (!value && IsPreparingWorkRows)
            CancelWorkPreparation();
        else if (value && !IsPreparingWorkRows)
            _hasPresentedWork = true;
        ReleaseOwnedHistoricalAgentFoldIfShown();
        OnPropertyChanged(nameof(IsWorkDisclosureOpen));
        if (_watchReply is not null) OnPropertyChanged(nameof(CollapsedWatchReply));
        NotifyCollapsedLatestCompaction();
    }
    partial void OnIsLiveChanged(bool value)
    {
        if (!value) FinishPresentedStreamingText();
        if (value)
        {
            RetireOwnedHistoricalAgentFold();
            RetireOwnedSettledToolVisibility();
            _hasPresentedWork = true;
            CancelWorkPreparation();
        }
        if (!value)
        {
            _liveWorkCollapsed = false;
            _unfoldedLiveRows.Clear();
            if (_commandlessStarts is not null)
            {
                _commandlessStarts = null;
                foreach (var activity in VisibleActivities) activity.SetOwnedCommandlessStart(false);
            }
        }
        RefreshUserDelivery();
        RefreshLiveWorkTail();
        NotifyCollapsedLatestCompaction();
        if (IsLive) RetireDetachedGroupedSettledEditCaptions();
    }

    private TurnActivityGroupViewModel? _liveTail;
    public bool ShowLiveStatusRow => HasLiveActivity && !_compactionOwnsSlot &&
        (!IsLiveWorkDisclosureOpen || _liveTail?.HasLiveHeader != true);

    private void RefreshLiveWorkTail()
    {
        RefreshCompactionLabels();
        var tail = IsLive && _workRows.Count > 0 ? _workRows[^1] as TurnActivityGroupViewModel : null;
        if (!ReferenceEquals(_liveTail, tail))
        {
            _liveTail?.SetLiveTail(false);
            _liveTail?.SetLiveHeader(null);
            _liveTail = tail;
            _liveTail?.SetLiveTail(true);
        }

        if (tail is not null)
        {
            var entry = tail.Entries.LastOrDefault();
            // Only promote a real observed entry matching the current phase. Ready, reply,
            // approvals, workspace setup and completion retain their status presentation.
            var matchesPhase = !_compactionOwnsSlot && !ProviderTurnEnded && _livePauseKey is null && _liveActivityState == LiveActivityState.Working &&
                entry is not null && !string.IsNullOrWhiteSpace(entry.Title) &&
                (entry.IsReasoning
                    ? EffectiveLiveActivityKey == "正在思考…"
                    : EffectiveLiveActivityKey == "正在执行工具…" &&
                      entry.Item.Lifecycle != TurnActivityLifecycle.Unknown);
            tail.SetLiveHeader(matchesPhase ? entry : null);
        }
        OnPropertyChanged(nameof(ShowLiveStatusRow));
    }



    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApprovePlan))]
    private string _planStatus = "待确认";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanResolveApproval))]
    private string _approvalStatus = "需要审批";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitSecret))]
    private string _secretText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitSecret), nameof(IsSecretPending))]
    private string _secretStatus = "";

    public bool CanApprovePlan => PlanStatus == "待确认";
    public bool CanResolveApproval => ApprovalStatus == "需要审批";
    public bool IsSecretPending => SecretStatus.Length == 0;
    public bool CanSubmitSecret => IsSecretPending && !string.IsNullOrWhiteSpace(SecretText);

    public ChatTurnViewModel(ChatTurnRecord record, string? attachmentSnapshotRoot = null)
    {
        _attachmentSnapshotRoot = attachmentSnapshotRoot;
        Record = record;
        RefreshScheduledPrompt();
        SetMessageAttachments(record.Attachments);
        SetGeneratedImages(record.Activities);
        Activities = ReconcileActivities([], record.Activities, record.ReferencedFiles);
        _visibleActivities = Activities;
        RebuildWorkRows(Record.WorkLog?.ProgressMessages ?? []);
    }

    private static TurnActivityViewModel[] ReconcileActivities(IReadOnlyList<TurnActivityViewModel> previous,
        IReadOnlyList<TurnActivityItem> incoming, IReadOnlyList<InlineFileReference> files)
    {
        // A restarted/reordered or malformed stream must not inherit the state of
        // an unrelated row by array index. Only unambiguous IDs can be updated.
        var existing = new Dictionary<(string Id, ActivityKind Kind), TurnActivityViewModel>();
        var ambiguous = new HashSet<(string Id, ActivityKind Kind)>();
        foreach (var vm in previous)
        {
            var key = (vm.Item.Id, vm.Item.Kind);
            if (!existing.TryAdd(key, vm)) ambiguous.Add(key);
        }
        var encountered = new HashSet<(string Id, ActivityKind Kind)>();
        foreach (var item in incoming)
        {
            var key = (item.Id, item.Kind);
            if (!encountered.Add(key)) ambiguous.Add(key);
        }

        var result = new TurnActivityViewModel[incoming.Count];
        for (var index = 0; index < incoming.Count; index++)
        {
            var item = incoming[index];
            var key = (item.Id, item.Kind);
            var file = TimelineToolOutput.MatchReferencedFile(item, files);
            if (!string.IsNullOrEmpty(item.Id) && !ambiguous.Contains(key) && existing.TryGetValue(key, out var vm))
            {
                vm.UpdateItem(item, file);
                result[index] = vm;
            }
            else if (index < previous.Count && previous[index].Item == item && previous[index].File == file)
                result[index] = previous[index];
            else result[index] = new(item, file);
        }
        return result;
    }

    private readonly HashSet<TurnActivityViewModel> _groupedSettledEditCaptionOwners = new(ReferenceEqualityComparer.Instance);
    private long _groupedSettledEditCaptionEpoch;

    private bool CanOwnGroupedSettledEditCaptions() => !IsLive && !Record.IsInherited && Record.ReferencedFiles.Count == 0 &&
        Record.Execution is { Status: ThreadStatus.Completed, IsAgentWake: false, DeliveryRunId: null,
            SenderThreadId: null, ScheduledPrompt: null, DeliveredTaskIds: null or { Count: 0 } };

    private void RetireDetachedGroupedSettledEditCaptions()
    {
        // A newer ineligible owner retires even a temporarily empty applied
        // set; a same-source no-op cannot interrupt unrelated lifecycle work.
        if (!CanOwnGroupedSettledEditCaptions())
        {
            ++_groupedSettledEditCaptionEpoch;
            if (_groupedSettledEditCaptionOwners.Count != 0)
                ReconcileGroupedSettledEditCaptions(new(ReferenceEqualityComparer.Instance));
            return;
        }
        if (_groupedSettledEditCaptionOwners.Count == 0) return;
        var current = new HashSet<TurnActivityViewModel>(VisibleActivities, ReferenceEqualityComparer.Instance);
        var durable = Record.Activities.ToLookup(item => item.Id, StringComparer.Ordinal);
        var staleRows = _groupedSettledEditCaptionOwners.Where(row => !current.Contains(row) ||
            !row.HasExactGroupedSettledEditCaption || HideTool(row.Item) ||
            durable[row.Item.Id].Take(2).ToArray() is not [var stored] || stored != row.Item).ToArray();
        if (staleRows.Length == 0) return;
        var epoch = ++_groupedSettledEditCaptionEpoch;
        foreach (var stale in staleRows)
        {
            if (epoch != _groupedSettledEditCaptionEpoch) return;
            _groupedSettledEditCaptionOwners.Remove(stale);
            stale.SetGroupedSettledEditCaption(null);
        }
    }

    private void ReconcileGroupedSettledEditCaptions(Dictionary<TurnActivityViewModel, TurnActivityItem> desired)
    {
        var epoch = ++_groupedSettledEditCaptionEpoch;
        if (_groupedSettledEditCaptionOwners.SetEquals(desired.Keys) &&
            desired.All(pair => pair.Key.HasExactGroupedSettledEditCaption &&
                ReferenceEquals(pair.Key.Item, pair.Value))) return;
        // The exact applied set includes owners detached by this rebuild.
        // A synchronous label observer can reenter: the newer reconciliation
        // retires this epoch and owns any remaining retirement/admission.
        foreach (var stale in _groupedSettledEditCaptionOwners.Where(row => !desired.ContainsKey(row)).ToArray())
        {
            if (epoch != _groupedSettledEditCaptionEpoch) return;
            _groupedSettledEditCaptionOwners.Remove(stale);
            stale.SetGroupedSettledEditCaption(null);
        }
        foreach (var (entry, source) in desired)
        {
            if (epoch != _groupedSettledEditCaptionEpoch) return;
            if (!ReferenceEquals(entry.Item, source))
            {
                _groupedSettledEditCaptionOwners.Remove(entry);
                entry.SetGroupedSettledEditCaption(null);
                continue;
            }
            _groupedSettledEditCaptionOwners.Add(entry);
            entry.SetGroupedSettledEditCaption(source);
        }
    }

    private void RebuildWorkRows(IReadOnlyList<TurnProgressMessage> progress)
    {
        RetireDetachedGroupedSettledEditCaptions();
        var captionActivities = Record.Activities;
        var captionVisible = VisibleActivities;
        var captionEpoch = _groupedSettledEditCaptionEpoch;
        var rows = new List<object>();
        var groupsSeen = new HashSet<TurnActivityViewModel>();
        // A grouped settled display receipt must name one exact durable
        // activity; ambiguous/replayed IDs remain ordinary captions.
        var settledEditOwners = CanOwnGroupedSettledEditCaptions() &&
            Record.Activities.Any(item => item.Kind == ActivityKind.FileEdit && item.ChangedFiles is { Count: >= 2 })
            ? Record.Activities.Where(item => !string.IsNullOrWhiteSpace(item.Id) && item.Id.Length <= 512 &&
                    !item.Id.Any(char.IsControl))
                .GroupBy(item => item.Id, StringComparer.Ordinal).Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal)
            : null;
        var groupedSettledEdits = settledEditOwners is null ? null :
            new Dictionary<TurnActivityViewModel, TurnActivityItem>(ReferenceEqualityComparer.Instance);
        // Progress keeps its original stream timestamp when a keyed reply is
        // amended. The queue handles repeated timestamps without aliasing rows.
        var oldProgress = _workRows.OfType<TurnProgressViewModel>()
            .GroupBy(item => (item.Message.AfterActivityCount, item.Message.Timestamp))
            .ToDictionary(group => group.Key, group => new Queue<TurnProgressViewModel>(group));
        var activities = new List<TurnActivityViewModel>();
        TurnActivityViewModel? groupAnchor = null;
        var activityIndex = 0;
        var steerIndex = 0;
        var steers = DisplaySteers;
        var finalReplyCheckpoint = progress.LastOrDefault(note => !string.IsNullOrWhiteSpace(note.Markdown));
        var tailStart = finalReplyCheckpoint?.AfterActivityCount ?? -1;
        // This is presentation of observed, durable command states in the
        // final reply's tail, not inferred provider state or a replay of tools.
        _hasFailedCommandTail = !IsLive && !IsUsageLimitFailure && Record.Execution?.Status == ThreadStatus.Failed &&
            steers.Count == 0 && tailStart > 0 && tailStart < VisibleActivities.Count &&
            VisibleActivities.Skip(tailStart).All(entry =>
                entry.IsCommand && entry.Item.Lifecycle is
                    TurnActivityLifecycle.Running or TurnActivityLifecycle.Completed or TurnActivityLifecycle.Failed &&
                !(_compactionIds?.ContainsKey(entry.Item.Id) ?? false));
        List<object> collapsedTail = [];
        for (var noteIndex = 0; noteIndex < progress.Count; noteIndex++)
        {
            AddSteers(noteIndex);
            var note = progress[noteIndex];
            if (string.IsNullOrWhiteSpace(note.Markdown)) continue;
            AddActivities(Math.Clamp(note.AfterActivityCount, activityIndex, VisibleActivities.Count));
            if (oldProgress.TryGetValue((note.AfterActivityCount, note.Timestamp), out var previous) &&
                previous.TryDequeue(out var existing))
            {
                existing.Update(note, noteIndex);
                rows.Add(existing);
            }
            else rows.Add(new TurnProgressViewModel(this, note, noteIndex));
        }
        AddSteers(int.MaxValue);
        AddActivities(VisibleActivities.Count);
        foreach (var stale in _workGroups.Keys.Where(key => !groupsSeen.Contains(key)).ToArray())
            _workGroups.Remove(stale);
        _collapsedFailedCommandTail = collapsedTail;
        TimelineWorkCollections.Reconcile(_workRows, rows);
        ReleaseOwnedHistoricalAgentFoldIfShown();
        RefreshOwnedSettledToolProjection();
        RefreshUnfoldedLiveRows();
        RefreshInterruptedWorkRows();
        OnPropertyChanged(nameof(WorkDisclosureLabel));
        RefreshViewedImages();
        RefreshLiveWorkTail();
        OnPropertyChanged(nameof(ShowWorkHeader));
        OnPropertyChanged(nameof(ShowWorkDetails));
        OnPropertyChanged(nameof(ShowWorkImages));
        OnPropertyChanged(nameof(HasFailedCommandTail));
        OnPropertyChanged(nameof(ShowWorkRowsDisclosure));
        OnPropertyChanged(nameof(PresentedWorkRows));
        NotifyCollapsedLatestCompaction();

        // Admit only after the existing generic work projection is published.
        // The new caption epoch never cancels old lifecycle or row updates.
        if (captionEpoch == _groupedSettledEditCaptionEpoch &&
            ReferenceEquals(Record.Activities, captionActivities) && ReferenceEquals(VisibleActivities, captionVisible) &&
            CanOwnGroupedSettledEditCaptions())
        {
            if (groupedSettledEdits is not null) ReconcileGroupedSettledEditCaptions(groupedSettledEdits);
            else if (_groupedSettledEditCaptionOwners.Count != 0)
                ReconcileGroupedSettledEditCaptions(new(ReferenceEqualityComparer.Instance));
        }

        void AddSteers(int upToProgress)
        {
            while (steerIndex < steers.Count && steers[steerIndex].AfterProgressCount <= upToProgress)
            {
                var steer = steers[steerIndex++];
                AddActivities(Math.Clamp(steer.AfterActivityCount, activityIndex, VisibleActivities.Count));
                rows.Add(steer);
            }
        }

        void AddActivities(int end)
        {
            for (; activityIndex < end; activityIndex++)
            {
                var activity = VisibleActivities[activityIndex];
                // A compaction is a timeline boundary, not part of the adjacent
                // collapsible tool group. Its own activity row carries the live label.
                if (_compactionIds?.ContainsKey(activity.Item.Id) == true)
                {
                    CommitWorkGroup();
                    activity.IsStandalone = true;
                    rows.Add(activity);
                    continue;
                }
                if (activity.IsProviderPlan)
                {
                    CommitWorkGroup();
                    if (activity.Item.Plan is { } plan && (plan.HasSteps || plan.HasProposal))
                    {
                        activity.IsStandalone = true;
                        rows.Add(activity);
                    }
                    continue;
                }
                if (activity.IsReasoning && string.IsNullOrWhiteSpace(activity.Item.Detail)) continue;
                if (_hasFailedCommandTail && activityIndex >= tailStart &&
                    activity.Item.Lifecycle is TurnActivityLifecycle.Running or TurnActivityLifecycle.Failed)
                {
                    CommitWorkGroup(tail: true);
                    if (!HideTool(activity.Item))
                    {
                        activity.IsStandalone = true;
                        rows.Add(activity);
                        collapsedTail.Add(activity);
                    }
                    continue;
                }
                // Keep progress and steer offsets in the original activity space.
                // Anchor before filtering so an open group keeps its disclosure
                // even when the first activity is the one that disappears.
                groupAnchor ??= activity;
                if (!HideTool(activity.Item)) activities.Add(activity);
            }
            CommitWorkGroup(tail: _hasFailedCommandTail && end > tailStart);
        }

        void CommitWorkGroup(bool tail = false)
        {
            var anchor = groupAnchor;
            groupAnchor = null;
            if (anchor is null || activities.Count == 0) return;
            if (activities.Count == 1 && !activities[0].IsReasoning && (tail || !_workGroups.ContainsKey(anchor)))
            {
                activities[0].IsStandalone = true;
                rows.Add(activities[0]);
            }
            else
            {
                if (!_workGroups.TryGetValue(anchor, out var group)) _workGroups[anchor] = group = new();
                groupsSeen.Add(anchor);
                foreach (var entry in activities)
                {
                    entry.IsStandalone = false;
                    if (entry.IsEdit && entry.Item.Lifecycle == TurnActivityLifecycle.Completed &&
                        groupedSettledEdits is not null && settledEditOwners is not null && entry.Item.Id is { Length: > 0 } &&
                        settledEditOwners.TryGetValue(entry.Item.Id, out var stored) &&
                        stored == entry.Item)
                        groupedSettledEdits[entry] = entry.Item;
                }
                group.Update(activities);
                rows.Add(group);
            }
            activities.Clear();
        }
    }

    private readonly List<TurnProgressMessage> _liveProgress = [];
    private string? _lastAssistantUpdate;
    internal IReadOnlyList<TurnProgressMessage> ProgressMessages => IsLive ? _liveProgress : Record.WorkLog?.ProgressMessages ?? [];
    private KeyedReplyProjection _keyedReply = new();
    internal IReadOnlyList<int> LiveAssistantProgressOrdinals => _keyedReply.ProgressOrdinals;
    internal int StartedAssistantReplyCount => _keyedReply.StartedCount;
    internal int? CurrentAssistantReplyOrdinal => _keyedReply.FinalOrdinal;
    internal event Action<ChatTurnViewModel, bool>? LiveAssistantProgressChanged;
    private sealed record NativeAssistantProgress(string TurnId, string ItemId, int Ordinal, bool Completed);
    private NativeAssistantProgress? _nativeAssistantProgress;
    private sealed record PendingAssistantContinuation(string TurnId, string NextItemId, int CompletedOrdinal);
    private PendingAssistantContinuation? _pendingAssistantContinuation;

    internal void AppendOwnedAssistantReply(string text, bool startsMessage, string turnId, string itemId)
    {
        var before = _keyedReply.FinalOrdinal;
        var prior = _nativeAssistantProgress;
        var pending = _pendingAssistantContinuation;
        var continued = startsMessage && prior is { Completed: true } && prior.TurnId == turnId &&
            prior.ItemId != itemId && prior.Ordinal == before ||
            !startsMessage && pending is not null && pending.TurnId == turnId &&
            pending.NextItemId == itemId && pending.CompletedOrdinal == before;
        AppendReplyCore(text, startsMessage, announce: continued);
        if (_keyedReply.FinalOrdinal is { } after &&
            (after != before || prior is not null && prior.TurnId == turnId && prior.ItemId == itemId && prior.Ordinal == after))
            _nativeAssistantProgress = new(turnId, itemId, after, false);
        else if (continued && before is { } completed && string.IsNullOrWhiteSpace(text))
        {
            // Leading whitespace is not a new visible block yet. Keep the
            // receipt only for the exact next item until it projects text.
            _pendingAssistantContinuation = new(turnId, itemId, completed);
        }
    }

    internal void CompleteOwnedAssistantReply(string turnId, string itemId)
    {
        if (_nativeAssistantProgress is { } prior && prior.TurnId == turnId && prior.ItemId == itemId &&
            prior.Ordinal == _keyedReply.FinalOrdinal)
            _nativeAssistantProgress = prior with { Completed = true };
    }

    internal void AppendReply(string text, bool startsMessage = false) =>
        AppendReplyCore(text, startsMessage, announce: false);

    private void AppendReplyCore(string text, bool startsMessage, bool announce)
    {
        _nativeAssistantProgress = null;
        _pendingAssistantContinuation = null;
        var timestamp = DateTimeOffset.Now.ToString("O");
        if (_keyedReply.AppendUnkeyed(text, startsMessage, VisibleActivities.Count, timestamp, out var progressChanged))
            SyncReplyProjection(timestamp, progressChanged, announce: announce);
    }

    internal void ApplyKeyedReply(string messageId, string text, bool replace)
    {
        var timestamp = DateTimeOffset.Now.ToString("O");
        _nativeAssistantProgress = null;
        _pendingAssistantContinuation = null;
        if (_keyedReply.Apply(messageId, text, replace, VisibleActivities.Count, timestamp, out var progressChanged))
            SyncReplyProjection(timestamp, progressChanged, announce: false);
    }

    private void SyncReplyProjection(string? timestamp, bool progressChanged, bool rebuild = true, bool announce = false)
    {
        if (timestamp is not null) _lastAssistantUpdate = timestamp;
        StreamingText = _keyedReply.FinalText;
        if (!progressChanged) return;
        _liveProgress.Clear();
        _liveProgress.AddRange(_keyedReply.Progress);
        if (rebuild) RebuildWorkRows(_liveProgress);
        LiveAssistantProgressChanged?.Invoke(this, announce);
    }

    internal void SetLiveActivities(IReadOnlyList<TurnActivityItem> items) =>
        SetLiveActivitiesWithOwnedContinuation(items, null);

    internal void SetLiveActivitiesWithOwnedContinuation(IReadOnlyList<TurnActivityItem> items, string? ownedAssistantContinuationTurn)
    {
        var completed = _nativeAssistantProgress is { Completed: true } prior &&
            prior.TurnId == ownedAssistantContinuationTurn && prior.Ordinal == _keyedReply.FinalOrdinal;
        if (items.Count > VisibleActivities.Count && _keyedReply.SealUnkeyedMessage())
        {
            _nativeAssistantProgress = null;
            _pendingAssistantContinuation = null;
            SyncReplyProjection(null, true, rebuild: false, announce: completed);
        }
        var previousActivities = VisibleActivities;
        _visibleActivities = ReconcileActivities(previousActivities, items, Record.ReferencedFiles);
        if (_commandlessStarts is not null)
        {
            var retained = new HashSet<TurnActivityViewModel>(_visibleActivities, ReferenceEqualityComparer.Instance);
            foreach (var retired in previousActivities)
                if (!retained.Contains(retired)) retired.SetOwnedCommandlessStart(false);
            foreach (var activity in _visibleActivities)
                activity.SetOwnedCommandlessStart(HasLiveCommandlessStart(activity.Item));
        }
        SetGeneratedImages(items);
        RebuildWorkRows(_liveProgress);
    }

    internal TurnWorkLog FinishWorkLog(DateTimeOffset start, long? measuredDurationMilliseconds)
    {
        var final = StreamingText.Trim();
        var progress = _liveProgress.ToArray();
        // A tool can finish after the last assistant message. Keep that terminal message outside the fold.
        if (final.Length == 0 && progress.Length > 0 && OrderedSteers.Count == 0)
        {
            final = progress[^1].Markdown;
            progress = progress[..^1];
        }
        return new(start.ToString("O"), measuredDurationMilliseconds, progress, final,
            AssistantUpdatedAt: _lastAssistantUpdate, ActivityDurationMilliseconds: ActivityDurationMilliseconds);
    }

    internal void Complete(ChatTurnRecord record)
    {
        RetireOwnedHistoricalAgentFold();
        RetireOwnedSettledToolVisibility();
        if (!VisibleActivities.Select(activity => activity.Item).SequenceEqual(record.Activities) ||
            !Record.ReferencedFiles.SequenceEqual(record.ReferencedFiles))
            _visibleActivities = ReconcileActivities(VisibleActivities, record.Activities, record.ReferencedFiles);
        Activities = VisibleActivities;
        Record = record;
        RefreshScheduledPrompt();
        SetMessageAttachments(record.Attachments);
        SetGeneratedImages(record.Activities);
        // Completed work is folded by default, but an explicitly opened row or
        // output retains its disclosure state when the user returns to the work log.
        IsLive = false;
        OnPropertyChanged(nameof(CodexAsyncQuestionCards));
        OnPropertyChanged(nameof(HasCodexAsyncQuestionCards));
        RebuildWorkRows(record.WorkLog?.ProgressMessages ?? []);
        SettleWatchReply(record);
        _liveProgress.Clear();
        _keyedReply = new();
        OnPropertyChanged(nameof(Record));
        OnPropertyChanged(nameof(CanEditPrompt));
        OnPropertyChanged(nameof(UserMessage));
        OnPropertyChanged(nameof(UserMessageDisplayText));
        OnPropertyChanged(nameof(HasUserMessageDisplayText));
        OnPropertyChanged(nameof(UserMessageTimestamp));
        OnPropertyChanged(nameof(UserMessageTimestampTooltip));
        OnPropertyChanged(nameof(CanCopyUserMessage));
        OnPropertyChanged(nameof(CanCopyUserPromptLink));
        OnPropertyChanged(nameof(AssistantMessage));
        OnPropertyChanged(nameof(AssistantDisplayMarkdown));
        OnPropertyChanged(nameof(HasAssistantText));
        OnPropertyChanged(nameof(HasFinalReply));
        OnPropertyChanged(nameof(CanForkResponse));
        OnPropertyChanged(nameof(AssistantTimestamp));
        OnPropertyChanged(nameof(AssistantTimestampTooltip));
        OnPropertyChanged(nameof(AssistantMetadata));
        OnPropertyChanged(nameof(AssistantMetadataTooltip));
        OnPropertyChanged(nameof(ReplyTo));
        OnPropertyChanged(nameof(WorkTimestamp));
        OnPropertyChanged(nameof(WorkedDuration));
        OnPropertyChanged(nameof(WorkDisclosureLabel));
        NotifyTerminalStatus();
        NotifyUsageLimitPresentation();
        NotifyLiveElapsed();
        OnPropertyChanged(nameof(HasGitCheckpoint));
        OnPropertyChanged(nameof(ExecutionChange));
        OnPropertyChanged(nameof(CommittedHandoff));
        OnPropertyChanged(nameof(ShowFreshSession));
        OnPropertyChanged(nameof(NativeSteerInputs));
        OnPropertyChanged(nameof(HasNativeSteerInputs));
        OnPropertyChanged(nameof(CollapsedSteers));
        OnPropertyChanged(nameof(ShowCollapsedSteers));
        OnPropertyChanged(nameof(IsAgentWake));
        OnPropertyChanged(nameof(HasUserBubble));
        OnPropertyChanged(nameof(TimelineNotices));
        OnPropertyChanged(nameof(HasTimelineNotices));
        OnPropertyChanged(nameof(HasThreadSender));
        OnPropertyChanged(nameof(ThreadSenderLabel));
        OnPropertyChanged(nameof(Driver));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(MinimapPrompt));
    }

    internal void RefreshLanguage()
    {
        if (!IsLive) SetGeneratedImages(Record.Activities);
        RefreshUserDelivery();
        RefreshLiveActivityLabels();
        foreach (var group in _workGroups.Values) group.RefreshLanguage();
        RebuildWorkRows(ProgressMessages);
        OnPropertyChanged(nameof(UserMessage));
        OnPropertyChanged(nameof(UserMessageDisplayText));
        OnPropertyChanged(nameof(HasUserMessageDisplayText));
        OnPropertyChanged(nameof(UserMessageTimestamp));
        OnPropertyChanged(nameof(UserMessageTimestampTooltip));
        OnPropertyChanged(nameof(AssistantTimestamp));
        OnPropertyChanged(nameof(AssistantTimestampTooltip));
        OnPropertyChanged(nameof(AssistantMetadata));
        OnPropertyChanged(nameof(AssistantMetadataTooltip));
        OnPropertyChanged(nameof(AssistantMessage));
        OnPropertyChanged(nameof(AssistantDisplayMarkdown));
        OnPropertyChanged(nameof(HasAssistantText));
        OnPropertyChanged(nameof(WorkedDuration));
        OnPropertyChanged(nameof(WorkDisclosureLabel));
        NotifyTerminalStatus();
        NotifyUsageLimitPresentation();
        NotifyLiveElapsed();
        OnPropertyChanged(nameof(HasGitCheckpoint));
        OnPropertyChanged(nameof(ExecutionChange));
        OnPropertyChanged(nameof(CommittedHandoff));
        OnPropertyChanged(nameof(ShowFreshSession));
        OnPropertyChanged(nameof(NativeSteerInputs));
        OnPropertyChanged(nameof(HasNativeSteerInputs));
        OnPropertyChanged(nameof(CollapsedSteers));
        OnPropertyChanged(nameof(ShowCollapsedSteers));
        OnPropertyChanged(nameof(IsAgentWake));
        OnPropertyChanged(nameof(HasUserBubble));
        OnPropertyChanged(nameof(TimelineNotices));
        OnPropertyChanged(nameof(HasTimelineNotices));
        OnPropertyChanged(nameof(HasThreadSender));
        OnPropertyChanged(nameof(ThreadSenderLabel));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(MinimapPrompt));
        foreach (var activity in VisibleActivities)
            activity.RefreshLanguage();
    }

    [RelayCommand]
    private void ToggleWork()
    {
        if (_findWorkRevealed)
        {
            SetFindWorkRevealed(false);
            IsWorkExpanded = false;
        }
        else IsWorkExpanded = !IsWorkExpanded;
    }

    [RelayCommand]
    private void ApprovePlan() => PlanStatus = "计划已接受";

    [RelayCommand]
    private void ResolveApproval(string status) => ApprovalStatus = status;

    [RelayCommand]
    private void SubmitSecret()
    {
        if (CanSubmitSecret)
        {
            SecretText = "";
            SecretStatus = "已确认密文输入";
        }
    }
}
