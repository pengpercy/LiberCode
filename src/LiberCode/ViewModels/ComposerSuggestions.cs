using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Sync;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ComposerSuggestion(string label, string detail, string insertText, string iconKey) : ObservableObject
{
    public string Label { get; } = label;
    public string Detail { get; } = detail;
    public string InsertText { get; } = insertText;
    public string IconKey { get; } = iconKey;
    public bool IsSlashItem { get; init; }
    public bool ShowIcon => !IsSlashItem;
    public bool IsSlashSkill => IsSlashItem && SelectedSkill is not null;
    public string SourceLabel => UiText.T(SelectedSkill?.Scope?.ToLowerInvariant() switch
    {
        "user" or "personal" or "global" => "个人技能",
        "project" or "workspace" or "repo" or "local" => "项目技能",
        "system" or "builtin" => "内置技能",
        "plugin" => "插件技能",
        _ => "技能"
    });
    public string DisplayDetail => UiText.T(Detail);
    [ObservableProperty] private bool _isSelected;
    internal string? SelectedFilePath { get; init; }
    internal (ProviderInstanceInfo Provider, ModelDescriptor Model)? ModelMention { get; init; }
    internal (ProjectOption Owner, ComposerProjectItem Item)? ProjectMention { get; init; }
    internal bool IsReferenceSuggestion => ModelMention is not null || ProjectMention is not null;
    internal ProviderComposerAction? SelectedSkill { get; init; }
}

public sealed record ComposerSubmission(string Text, IReadOnlyList<ComposerAttachment> Attachments,
    string ProviderId, IReadOnlyList<ProviderComposerAction> Actions, bool IsAgentWake = false,
    LiberCode.Core.Orchestration.ThreadDelivery? ThreadDelivery = null, TurnReplyReference? ReplyTo = null,
    RuntimeMode? RuntimeCeiling = null, InteractionMode? InteractionCeiling = null, Guid? ComposerQueueId = null)
{
    internal IReadOnlyList<MessageAttachment>? PreparedAttachments { get; init; }
    internal ReviewSubmissionSnapshot? ReviewSnapshot { get; init; }
    internal CodexGoalCommand? CodexGoal { get; init; }
    internal bool FreshContextRequested { get; init; }
    // Ephemeral presentation provenance only. Never an execution capability.
    internal bool DirectComposerViewportOrigin { get; init; }
    internal ComposerCodexManualResume? ManualCodexResume { get; init; }
    internal ClaudeResumeContextOffer? ExplicitClaudeCompactionOffer { get; init; }
    internal bool SuppressAutomaticContinuation { get; init; }
    internal bool SuppressAutomaticWorkspaceRestore { get; init; }
    internal string? RequiredLocalCheckout { get; init; }
    internal ScheduledPromptOrigin? ScheduledPrompt { get; init; }
    internal ParkedQueuedEditRecovery? ParkedQueueEdit { get; init; }
    internal AcpCompactComposerIntent? AcpCompactIntent { get; init; }
    internal AcpManualBusyRetryIntent? AcpBusyRetryIntent { get; init; }
    internal bool AuthorizesClaudeTitleSync { get; init; }
    internal bool IsUnattendedSchedule { get; init; }
    internal bool IsWebhookSchedule { get; init; }
    internal UsageLimitRecoveryCandidate? UsageLimitRecovery { get; init; }
    internal Func<bool>? ConfirmUnattendedAdmission { get; init; }
}

internal sealed class ComposerAttachmentPreparationException(AttachmentSnapshotStatus status)
    : IOException("A local attachment copy could not be prepared.")
{
    public AttachmentSnapshotStatus Status { get; } = status;
}

public sealed partial class MainWindowViewModel
{
    private sealed record LocalPathLookup(ProjectOption Project, string Context, long Visit,
        Task<IReadOnlyList<string>> Inventory, ComposerPathSearch Search);
    private LocalPathLookup? _localPathLookup;
    private ComposerTrigger? _composerTrigger;
    private (string Context, long Visit, char Prefix, int Start)? _escapeDismissedComposerTrigger;
    private string? _suggestionText;
    private CancellationTokenSource? _suggestionRequest;
    private int _composerCaret;
    private int _highlightedSuggestion;
    private string? _explicitSuggestion;
    private (ProviderInstanceInfo Provider, string Directory, DateTimeOffset Expires, Task<ProviderComposerCapabilities> Result)? _composerInventory;
    private sealed record ComposerFileInventory(string Directory, string Host, DateTimeOffset Expires,
        Task<IReadOnlyList<string>> Result, ProjectOption? Owner, TrackedProjectFolder[] Folders)
    {
        // Match exactly the bounded set (in order) consumed by ListFolders.
        public static ReadOnlySpan<TrackedProjectFolder> Tracked(ProjectOption? project)
        {
            var folders = project?.Configuration.Folders ?? [];
            return folders.AsSpan(0, Math.Min(folders.Length, ProjectWorkspace.MaximumTrackedFolders));
        }

        public bool Matches(string directory, string host, ProjectOption? project) =>
            Expires > DateTimeOffset.UtcNow && MatchesScope(directory, host, project);

        public bool MatchesScope(string directory, string host, ProjectOption? project) =>
            Host == host && Directory == directory &&
            (host.Length > 0 || ReferenceEquals(Owner, project) &&
                Folders.AsSpan().SequenceEqual(Tracked(project)));
    }
    private ComposerFileInventory? _composerFiles;
    private ProviderComposerCapabilities _activeComposerCapabilities = ProviderComposerCapabilities.Empty;
    private (string Context, string Directory, string Provider, long Visit)? _composerSkillPreviewScope;

    [ObservableProperty]
    private IReadOnlyList<ComposerSuggestion> _composerSuggestions = [];

    [ObservableProperty]
    private bool _isComposerMenuOpen;

    [ObservableProperty]
    private string _composerSuggestionStatus = "";

    private InteractionMode _draftInteractionMode;
    public bool IsPlanMode => (ActiveThread?.InteractionMode ?? _draftInteractionMode) == InteractionMode.Plan;

    internal string ComposerDirectory(ThreadRecord? thread) =>
        thread is not null && _delegations.FindByChild(thread.ThreadId)?.WorkingDirectory is { } childDirectory ? childDirectory :
        thread is not null &&
        _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is { Length: > 0 } worktree
        ? worktree
        : (thread is null ? DraftProject : Projects.FirstOrDefault(project => project.Id == thread.ProjectId))
            ?.Location is { Length: > 0 } location
            ? location : Environment.CurrentDirectory;

    partial void OnSelectedProviderChanged(ProviderInstanceInfo? value)
    {
        RefreshComposerProviderStatus();
        DismissComposerUsage();
        OnPropertyChanged(nameof(PermissionDescription));
        OnPropertyChanged(nameof(CanSelectApprovalMode));
        OnPropertyChanged(nameof(CanSelectAutoMode));
        _activeComposerCapabilities = ProviderComposerCapabilities.Empty;
        if (IsComposerMenuOpen)
            RefreshComposerSuggestions(ComposerText, _composerCaret, force: true);
    }

    internal void RefreshComposerSuggestions(string text, int caret, bool force = false)
    {
        _composerCaret = Math.Clamp(caret, 0, text.Length);
        var detected = ComposerTriggerDetection.Detect(text, _composerCaret);
        if (_escapeDismissedComposerTrigger is { } dismissed)
        {
            if (dismissed.Context == ComposerContextId && dismissed.Visit == _composerDraftVisit &&
                detected is { } current && current.Prefix == dismissed.Prefix && current.Start == dismissed.Start)
                return;

            // Leaving the token (or its exact draft visit) retires this Escape.
            _escapeDismissedComposerTrigger = null;
            force = true;
        }
        if (!force && text == _suggestionText && detected == _composerTrigger)
            return;
        CancelSuggestionLookup();
        _explicitSuggestion = null;
        _suggestionText = text;
        _composerTrigger = detected;
        if (_composerTrigger is not { } trigger)
        {
            ChangeSuggestions([]);
            IsComposerMenuOpen = false;
            return;
        }
        if (trigger.Prefix == '#')
        {
            ShowComposerPullRequestSuggestions(trigger);
            return;
        }
        _suggestionRequest = new CancellationTokenSource();
        _ = FindSuggestionsAsync(trigger, _suggestionRequest);
    }

    private async Task FindSuggestionsAsync(ComposerTrigger trigger, CancellationTokenSource lookup)
    {
        var ct = lookup.Token;
        var directory = ComposerDirectory(ActiveThread);
        ChangeSuggestions(trigger.Prefix == '/' ? FilterSlashSuggestions(LocalComposerCommands(trigger), trigger) : []);
        ComposerSuggestionStatus = UiText.T("正在查找…");
        IsComposerMenuOpen = true;
        try
        {
            IEnumerable<ComposerSuggestion> candidates;
            var provider = SelectedProvider is { } selected ? ProjectProvider(selected, CurrentProject, directory) : null;
            if (trigger.Prefix == '@')
            {
                var remote = provider?.Configuration;
                if (CurrentProject?.IsRemote == true && remote is null) throw new InvalidOperationException();
                IReadOnlyList<string> paths;
                if (remote?.RemoteHost is not { Length: > 0 } &&
                    CurrentProject is { IsRemote: false, IsArchived: false } project && ComposerContextId is { } context)
                {
                    var visit = _composerDraftVisit;
                    var target = new ComposerPathSearch.Target(ReadOnlyDevicePairing.LocalEnvironmentId, directory, trigger.Query);
                    var inventory = ComposerFilesAsync(target.Cwd, remote);
                    var search = new ComposerPathSearch(target,
                        async request =>
                        {
                            var snapshot = await inventory.WaitAsync(ct).ConfigureAwait(false);
                            return await Task.Run(() => ComposerPathSearch.Match(request.Input, snapshot, ct), ct).ConfigureAwait(false);
                        });
                    paths = await search.Results;
                    ct.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(_suggestionRequest, lookup)) return;
                    var scope = new LocalPathLookup(project, context, visit, inventory, search);
                    if (!OwnsPathLookup(scope, trigger))
                    {
                        DismissComposerSuggestions();
                        return;
                    }
                    _localPathLookup = scope;
                }
                else paths = await ComposerFilesAsync(directory, remote).WaitAsync(ct);
                candidates = paths.Select(path => new ComposerSuggestion("@" + path.Split('/')[^1], path,
                    "@" + (path.Any(ch => char.IsWhiteSpace(ch) || ch == '"') ? QuoteComposerPath(path) : path), "FileIcon")
                    { SelectedFilePath = path });
            }
            else
            {
                var capabilities = await ComposerInventoryAsync(provider, directory).WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                _activeComposerCapabilities = capabilities;
                _composerSkillPreviewScope = provider is not null && CurrentProject?.IsRemote != true &&
                    provider.Configuration?.RemoteHost is not { Length: > 0 } && ComposerContextId is { } context
                    ? (context, directory, provider.InstanceId, _composerDraftVisit) : null;
                var knownSkills = capabilities.Actions.Where(action => action.IsSkill &&
                    ComposerInlineSkills.IsSuggestibleName(action.Name)).DistinctBy(action => action.Name, StringComparer.Ordinal);
                var skillNames = capabilities.Actions.Where(action => action.IsSkill).Select(action => action.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var actions = trigger.Prefix == '/'
                    ? capabilities.Actions.Where(action => !action.IsSkill &&
                        !ComposerSlashCommands.IsReservedProviderCommand(action.Name) &&
                        !(provider?.Driver == ProviderDriverKind.Codex && action.Name.Equals("goal", StringComparison.OrdinalIgnoreCase)) &&
                        !skillNames.Contains(action.Name))
                        .Concat(Settings.ShowSkillsInSlashMenu ? knownSkills : [])
                    : knownSkills;
                var providerItems = actions.Select(action => new ComposerSuggestion(
                    action.IsSkill ? ComposerInlineSkills.DisplayName(action.Name, action.DisplayName) : "/" + action.Name,
                    action.IsSkill && action.ShortDescription is { Length: > 0 } shortDescription ? shortDescription :
                        action.Description.Length > 0 ? action.Description : action.IsSkill ? "运行技能" : "运行智能体命令",
                    (action.IsSkill ? "$" : "/") + action.Name, action.IsSkill ? "BoltIcon" : "TerminalIcon")
                    { SelectedSkill = action.IsSkill ? action : null, IsSlashItem = trigger.Prefix == '/' });
                candidates = trigger.Prefix == '/' ? LocalComposerCommands(trigger).Concat(providerItems) : providerItems;
            }
            ct.ThrowIfCancellationRequested();
            ChangeSuggestions(trigger.Prefix switch
            {
                '/' => FilterSlashSuggestions(candidates, trigger),
                '$' => FilterSkillSuggestions(candidates, trigger.Query),
                '@' when _localPathLookup is not null =>
                    [.. LocalModelMentions(trigger.Query), .. LocalProjectMentions(trigger.Query), .. candidates],
                _ => FilterSuggestions(candidates, trigger.Query.Replace('\\', '/'))
            });
            ComposerSuggestionStatus = UiText.T(trigger.Prefix switch
            {
                '@' => "未找到匹配的项目文件", '$' => "当前智能体没有匹配的技能", _ => "未找到匹配的命令"
            });
        }
        catch (OperationCanceledException)
        {
            if (!ct.IsCancellationRequested) ComposerSuggestionStatus = UiText.T("无法读取当前项目文件");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (!ct.IsCancellationRequested)
                ComposerSuggestionStatus = UiText.T(trigger.Prefix == '@' ? "无法读取当前项目文件" : "无法读取智能体能力");
        }
        finally
        {
            if (_suggestionRequest == lookup) _suggestionRequest = null;
            lookup.Dispose();
        }
    }

    // Use only the session's already loaded, visible catalogue. A mention is
    // inert prompt text, never permission to start a probe or change models.
    private IEnumerable<(ProviderInstanceInfo Provider, ModelDescriptor Model)> MentionableModels()
    {
        foreach (var provider in SessionProviders)
        {
            var id = provider.InstanceId;
            if (!provider.IsAvailable || provider.Configuration?.RemoteHost is { Length: > 0 } ||
                id.Length is 0 or > 128 || !char.IsAsciiLetter(id[0]) ||
                id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
                !HasUsablePickerModels(provider)) continue;
            foreach (var model in OrderedPickerModels(provider))
            {
                // Restrict generated tokens to the grammar the native chat
                // renderer can resolve. Never insert free-form provider text.
                if (model.IsLegacy || !ComposerModelReference.CanFormat(id, model.Id)) continue;
                yield return (provider, model);
            }
        }
    }

    private IEnumerable<ComposerSuggestion> LocalModelMentions(string query)
    {
        var candidates = MentionableModels().DistinctBy(row => (row.Provider.InstanceId, row.Model.Id));
        foreach (var row in ModelPickerSearch.RankMentions(candidates, query, row => new(
            PickerDisplayName(row.Provider, row.Model), ModelPickerSearch.DriverId(row.Provider.Driver),
            row.Provider.DisplayName, ShortName: row.Model.ShortName, SubProvider: row.Model.SubProvider)))
        {
            var detail = row.Model.SubProvider is { Length: > 0 } sub
                ? $"{sub} · {row.Provider.DisplayName}" : row.Provider.DisplayName;
            yield return new(PickerDisplayName(row.Provider, row.Model), detail,
                ComposerModelReference.Format(row.Provider.InstanceId, row.Model.Id)!, "BotIcon") { ModelMention = row };
        }
    }

    private IEnumerable<(ProjectOption Owner, ComposerProjectItem Item)> MatchingProjectFolders(string query) =>
        ThreadSearchQuery.MatchComposerProjects(Projects, ReadOnlyDevicePairing.LocalEnvironmentId, query,
            project => new(project.Id, project.IsRemote || !Path.IsPathFullyQualified(project.Location)
                    ? null : ReadOnlyDevicePairing.LocalEnvironmentId,
                project.Name, project.Location, project.IsArchived, project.Id == ScratchProjectId));

    private IEnumerable<ComposerSuggestion> LocalProjectMentions(string query)
    {
        foreach (var row in MatchingProjectFolders(query))
            yield return new(row.Item.Label, row.Item.Description, row.Item.Markdown, "FolderIcon") { ProjectMention = row };
    }

    private IEnumerable<ComposerSuggestion> LocalComposerCommands(ComposerTrigger trigger)
    {
        static ComposerSuggestion Slash(string token, string detail) => new(token, detail, token, "") { IsSlashItem = true };
        yield return Slash("/model", "切换此会话的回复模型");
        if (CanStartComposerSideChat)
        {
            yield return Slash("/side", "在新侧聊中提问");
            yield return Slash("/btw", "与 /side 相同");
        }
        if (CanArmFreshComposerContext)
            yield return Slash("/clear", "以全新上下文开始，保留之前的消息");
        if (CanSuggestCompact && ComposerText.AsSpan(trigger.End).Trim().IsEmpty)
            yield return Slash("/compact", "总结对话，减少上下文用量");
        if (CanUseCodexGoal)
            yield return Slash("/goal", "设置 Codex 持续推进的目标，或查看、暂停、恢复、清除目标");
        if (CanReadComposerUsage)
            yield return Slash("/usage-limits", "查看当前提供方的用量限制");
    }

    private bool CanStartComposerSideChat => PersistentEngine is null ? IsSideReplyAvailable :
        ConfirmComposerSideChat is not null && CanWriteMainConversation && !IsEditingQueuedPrompt &&
        ActiveThread is { LocalSideChatParentId: null } thread && !_archivedThreads.Contains(thread.ThreadId) &&
        CurrentProject is { IsRemote: false, IsArchived: false } && _delegations.FindByChild(thread.ThreadId) is null &&
        SelectedProvider?.Configuration?.RemoteHost is not { Length: > 0 } && CurrentSelection() is not null;

    private bool CanUseCodexGoal => !IsStaticPreview && !IsScheduledWorker && CanWriteMainConversation &&
        !IsEditingQueuedPrompt && !HasPendingPreviewAction && !HasProviderQuestion && !IsMultiModel && !IsPlanMode &&
        !HasFreshComposerContext && !IsActiveThreadRunning && !IsActiveThreadSettling && !IsActiveThreadStopping &&
        Attachments.Count == 0 && ReplyDraft is null && CurrentProject is { IsRemote: false, IsArchived: false } &&
        SelectedProvider is { Driver: ProviderDriverKind.Codex } provider &&
        string.IsNullOrEmpty(provider.Configuration?.RemoteHost) && string.IsNullOrEmpty(provider.Configuration?.LaunchArguments) &&
        (ActiveThread is not { } owner || !_archivedThreads.Contains(owner.ThreadId) && _delegations.FindByChild(owner.ThreadId) is null);

    private bool CanSuggestCompact => !IsStaticPreview && !HasFreshComposerContext && !HasProviderQuestion &&
        !HasPendingPreviewAction && !IsEditingQueuedPrompt && !IsMultiModel && Attachments.Count == 0 && ReplyDraft is null &&
        CurrentProject is { IsRemote: false, IsArchived: false } && ActiveThread is { } thread &&
        !_archivedThreads.Contains(thread.ThreadId) && _delegations.FindByChild(thread.ThreadId) is null &&
        SelectedProvider is { } provider && provider.Configuration?.RemoteHost is not { Length: > 0 } &&
        thread.Turns.LastOrDefault(turn => turn.Execution?.Started == true)?.Execution is
            { NativeSessionConfirmed: true, SessionId.Length: > 0 } last && last.Selection.InstanceId == provider.InstanceId &&
        last.Selection.Driver == provider.Driver && provider.Driver switch
        {
            ProviderDriverKind.Codex => !IsPlanMode && string.IsNullOrEmpty(provider.Configuration?.LaunchArguments),
            ProviderDriverKind.Pi or ProviderDriverKind.Claude => true,
            ProviderDriverKind.AcpRegistry => provider.Configuration?.AcpV2Preview == true && !IsActiveThreadRunning &&
                ActiveRuntimeMode == RuntimeMode.FullAccess && !IsPlanMode && !HasQueuedPrompts,
            _ => false
        };

    private static IReadOnlyList<ComposerSuggestion> FilterSlashSuggestions(IEnumerable<ComposerSuggestion> candidates, ComposerTrigger trigger) =>
        ComposerSlashCommands.Rank(candidates, item => new(item.InsertText[1..], item.DisplayDetail,
            item.SelectedSkill is not null ? ComposerSlashCandidateKind.Skill
                : item.InsertText is "/model" or "/side" or "/btw" or "/clear"
                    ? ComposerSlashCandidateKind.Local : ComposerSlashCandidateKind.Provider,
            LeadingOnly: item.InsertText is "/clear" or "/side" or "/btw",
            Skill: item.SelectedSkill is { } skill
                ? new(skill.Name, item.Label, skill.ShortDescription, skill.Description, skill.Scope) : null),
            trigger.Query, atPromptStart: trigger.Start == 0, limit: int.MaxValue);

    private static IReadOnlyList<ComposerSuggestion> FilterSkillSuggestions(IEnumerable<ComposerSuggestion> candidates, string query) =>
        ProviderSkillSearch.Rank(candidates.Where(item => item.SelectedSkill is not null), item =>
        {
            var skill = item.SelectedSkill!;
            return new(skill.Name, item.Label, skill.ShortDescription, skill.Description, skill.Scope);
        }, query, limit: 25);

    private static IReadOnlyList<ComposerSuggestion> FilterSuggestions(IEnumerable<ComposerSuggestion> candidates, string query) => candidates
        .Where(item => item.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Detail.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.SelectedSkill?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
        .OrderBy(item => (item.SelectedSkill?.Name ?? item.Label[1..]).StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(item => item.Label.Length).Take(25).ToArray();

    private static string QuoteComposerPath(string path) => '"' + System.Text.Json.JsonEncodedText.Encode(path,
        System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + '"';

    private Task<ProviderComposerCapabilities> ComposerInventoryAsync(ProviderInstanceInfo? provider, string directory)
    {
        if (provider is null || IsStaticPreview) return Task.FromResult(ProviderComposerCapabilities.Empty);
        if (_composerInventory is { } cache && cache.Provider == provider && cache.Directory == directory && cache.Expires > DateTimeOffset.UtcNow)
            return cache.Result;
        var result = _providerSetup.ReadComposerCapabilitiesAsync(provider, directory, _providerSecrets.Read(provider.InstanceId), CancellationToken.None);
        _composerInventory = (provider, directory, DateTimeOffset.UtcNow.AddSeconds(30), result);
        return result;
    }

    private Task<IReadOnlyList<string>> ComposerFilesAsync(string directory, ProviderConfiguration? config)
    {
        var host = config?.RemoteHost ?? "";
        directory = host.Length > 0 ? config!.RemoteWorkingDirectory : directory;
        // Other projects can be edited in Settings while this inventory
        // stays warm. The path alone is not a grant to reuse tracked names.
        var owner = host.Length == 0 ? CurrentProject : null;
        if (_composerFiles is { } cache && cache.Matches(directory, host, owner))
            return cache.Result;
        var workspace = PersistentEngine?.ReadManagedWorktree(directory);
        if (workspace?.Host != (host.Length > 0 ? host : null)) workspace = null;
        var settings = host.Length > 0 && CurrentProject is { } project &&
            project.Configuration.RemoteHost == host && project.Location == directory ? project.Configuration : LocalCheckoutSettings(directory);
        var folders = ComposerFileInventory.Tracked(owner).ToArray();
        if (owner is not null && settings is not null) settings = settings with { Folders = folders };
        var result = ReadComposerFilesAsync(directory, host, settings, workspace);
        _composerFiles = new(directory, host, DateTimeOffset.UtcNow.AddSeconds(12), result, owner, folders);
        return result;
    }

    private static async Task<IReadOnlyList<string>> ReadComposerFilesAsync(string directory, string host, ProjectConfiguration? settings, ManagedProjectWorktree? workspace)
    {
        if (host.Length > 0)
        {
            var machine = ProviderSetup.ProjectMachineFor(host);
            using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            directory = await ProjectWorkspace.ResolveFolderAsync(machine, directory, directory, lookup.Token) ?? directory;
            IEnumerable<string> roots = workspace?.Checkouts.Select(checkout => checkout.Path).Prepend(directory) ?? [directory];
            if (settings is not null)
            {
                var file = await ProjectFileResult.ReadAsync(machine, directory, lookup.Token);
                var folders = await ProjectWorkspace.ListFoldersAsync(machine, directory, settings, file.File, lookup.Token);
                roots = roots.Concat(folders.Where(folder => folder.Exists && folder.Source != "workspace").Select(folder => folder.Path));
            }
            var filesOnHost = new HashSet<string>(StringComparer.Ordinal);
            foreach (var root in roots.Distinct(StringComparer.Ordinal))
            {
                var names = await ProviderSetup.ListRemoteComposerFilesAsync(host, root);
                if (names.Count == 0)
                {
                    var output = await machine.ShellAsync("""
                        if [ -d "$1" ]; then
                            cd "$1" && find . -maxdepth 5 \( -name .git -o -name node_modules \) -prune -o -type f -print0
                        fi
                        """, [root], lookup.Token);
                    names = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                }
                foreach (var name in names.Take(20000 - filesOnHost.Count))
                {
                    var fullPath = machine.Resolve(name, root);
                    filesOnHost.Add(machine.Contains(directory, fullPath) ? machine.Relative(directory, fullPath) : fullPath);
                }
                if (filesOnHost.Count >= 20000) break;
            }
            return filesOnHost.Order(StringComparer.Ordinal).ToArray();
        }
        if (!Directory.Exists(directory)) return [];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var files = await Task.Run(() => workspace is null ? ProjectWorkspace.ListFilesAsync(directory, settings, timeout.Token)
            : ProjectWorkspace.ListManagedFilesAsync(workspace, timeout.Token));
        return files.Select(path =>
        {
            var relative = Path.GetRelativePath(directory, path);
            return (relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path : relative)
                .Replace(Path.DirectorySeparatorChar, '/');
        }).ToArray();
    }

    private void ChangeSuggestions(IReadOnlyList<ComposerSuggestion> items)
    {
        _highlightedSuggestion = 0;
        // A late provider inventory must not undo a user's arrow/pointer selection.
        if (_explicitSuggestion is { } selected)
            for (var i = 0; i < items.Count; i++)
                if (items[i].InsertText == selected) { _highlightedSuggestion = i; break; }
        if (items.Count > 0) items[_highlightedSuggestion].IsSelected = true;
        ComposerSuggestions = items;
    }

    internal void MoveComposerSuggestion(int direction)
    {
        if (ComposerSuggestions.Count == 0) return;
        var next = (_highlightedSuggestion + direction + ComposerSuggestions.Count) % ComposerSuggestions.Count;
        HighlightComposerSuggestion(ComposerSuggestions[next]);
    }

    internal void HighlightComposerSuggestion(ComposerSuggestion item)
    {
        if (item.IsSelected) return;
        for (var i = 0; i < ComposerSuggestions.Count; i++)
        {
            if (!ReferenceEquals(item, ComposerSuggestions[i])) continue;
            ComposerSuggestions[_highlightedSuggestion].IsSelected = false;
            _highlightedSuggestion = i;
            _explicitSuggestion = item.InsertText;
            item.IsSelected = true;
            return;
        }
    }

    internal ComposerSuggestion? ActiveComposerSuggestion => ComposerSuggestions.ElementAtOrDefault(_highlightedSuggestion);

    internal void DismissComposerSuggestionsOnEscape(string text, int caret)
    {
        if (IsComposerMenuOpen && ComposerContextId is { } context &&
            _composerTrigger is { } open && ComposerTriggerDetection.Detect(text, caret) is { } current &&
            current.Prefix == open.Prefix && current.Start == open.Start)
            _escapeDismissedComposerTrigger = (context, _composerDraftVisit, current.Prefix, current.Start);

        DismissComposerSuggestions();
    }

    internal void DismissComposerSuggestions()
    {
        CancelSuggestionLookup();
        IsComposerMenuOpen = false;
        ChangeSuggestions([]);
    }

    private bool OwnsPathLookup(LocalPathLookup scope, ComposerTrigger trigger) =>
        _composerFiles is { } files && files.Expires > DateTimeOffset.UtcNow && OwnsLocalMenu(scope, trigger);

    // File rows expire with the inventory. Inert model and project references need the
    // same live menu and checkout, but are not derived from file contents.
    private bool OwnsLocalMenu(LocalPathLookup scope, ComposerTrigger trigger) =>
        !scope.Search.IsPending && scope.Search.SearchedQuery == trigger.Query.Trim() &&
        _suggestionText == ComposerText && trigger == _composerTrigger &&
        _composerDraftVisit == scope.Visit && ComposerContextId == scope.Context &&
        ReferenceEquals(scope.Project, CurrentProject) && !scope.Project.IsRemote && !scope.Project.IsArchived &&
        _composerFiles is { } cache && ReferenceEquals(cache.Result, scope.Inventory) &&
        cache.MatchesScope(scope.Search.SearchedTarget.Cwd, "", scope.Project) &&
        scope.Search.SearchedTarget.Cwd == ComposerDirectory(ActiveThread);

    private void CancelSuggestionLookup()
    {
        _localPathLookup = null;
        var lookup = _suggestionRequest;
        _suggestionRequest = null;
        lookup?.Cancel();
    }

    internal (int Start, int End)? ReferenceSuggestionRange(ComposerSuggestion item, string? text, int caret)
    {
        if (!IsComposerMenuOpen || text != ComposerText ||
            _composerTrigger is not { Prefix: '@' } trigger || trigger.End != caret ||
            _localPathLookup is not { } scope || !OwnsLocalMenu(scope, trigger) ||
            !ComposerSuggestions.Any(candidate => ReferenceEquals(candidate, item))) return null;
        var current = item.ModelMention is { } mention
            ? MentionableModels().Any(row => ReferenceEquals(row.Provider, mention.Provider) &&
                ReferenceEquals(row.Model, mention.Model))
            : item.ProjectMention is { } project && MatchingProjectFolders(trigger.Query).Any(row =>
                ReferenceEquals(row.Owner, project.Owner) && row.Item == project.Item);
        if (!current) return null;

        // Consume at most one ASCII space; preserve tabs, newlines and later text.
        var end = trigger.End;
        if (end < ComposerText.Length && ComposerText[end] == ' ') end++;
        return (long)ComposerText.Length - (end - trigger.Start) + item.InsertText.Length + 1 <=
            ComposerSubmissionValidator.ProviderTurnLimit ? (trigger.Start, end) : null;
    }

    internal int ApplyComposerSuggestion(ComposerSuggestion item)
    {
        if (item.IsReferenceSuggestion || !IsComposerMenuOpen || _composerTrigger is not { } trigger || _suggestionText != ComposerText)
            return _composerCaret;
        if (trigger.Prefix == '#') return ApplyComposerPullRequestSuggestion(item, trigger);
        if (!ComposerSuggestions.Any(candidate => ReferenceEquals(candidate, item)))
            return _composerCaret;
        if (trigger.Prefix == '@' && _localPathLookup is { } scope && !OwnsPathLookup(scope, trigger))
        {
            DismissComposerSuggestions();
            return _composerCaret;
        }
        var before = ComposerText[..trigger.Start];
        var after = ComposerText[trigger.End..];
        if (item.InsertText == "/clear")
        {
            if (!CanArmFreshComposerContext || ActiveThread is not { } thread) return _composerCaret;
            ArmFreshComposerContext(thread.ThreadId, before + after);
            return before.Length;
        }
        if (item.InsertText == "/usage-limits")
        {
            if (!CanReadComposerUsage) return _composerCaret;
            OpenComposerUsage(before + after);
            return before.Length;
        }
        if (item.InsertText is "/side" or "/btw" && !CanStartComposerSideChat ||
            item.InsertText == "/compact" && !CanSuggestCompact) return _composerCaret;
        DismissComposerSuggestions();
        if (item.InsertText == "/model")
        {
            ComposerText = before + after;
            IsModelPickerOpen = true;
            return before.Length;
        }
        if (trigger.Prefix == '@' && item.SelectedFilePath is { } path &&
            ComposerFileLink.SerializeReadableSelection(path) is { } fileLink)
        {
            // Like T3, replace only the trigger and at most one following
            // ASCII space. Leave all other whitespace and author text intact.
            var trailing = after.StartsWith(' ') ? after[1..] : after;
            ComposerText = before + fileLink + " " + trailing;
            return before.Length + fileLink.Length + 1;
        }

        // A literal @path fallback keeps its existing delimiter and caret contract.
        if (trigger.Prefix == '@')
        {
            var literal = item.InsertText + (after.Length == 0 || !char.IsWhiteSpace(after[0]) ? " " : "");
            ComposerText = before + literal + after;
            return before.Length + literal.Length;
        }

        var insertion = item.InsertText + " ";
        ComposerText = before + insertion + (after.StartsWith(' ') ? after[1..] : after);
        return before.Length + insertion.Length;
    }

    private ComposerSubmission? SnapshotComposer(string prompt, ModelSelection selection)
    {
        var review = ResolveReviewDraftReferences(prompt, out var resolved, out var reviews);
        if (review == ReviewDraftResolution.Unavailable)
        {
            AttachmentFeedback = UiText.T("无法读取本机审查备注；草稿未发送。");
            return null;
        }

        if (review == ReviewDraftResolution.Ambiguous)
        {
            AttachmentFeedback = UiText.T("审查备注引用重复或已变更。请检查草稿；未发送。");
            return null;
        }

        // Resolve review first, so terminal output cannot synthesize a review
        // marker. Review payloads are quoted and escape all terminal syntax.
        var text = review == ReviewDraftResolution.Ready ? ResolveTerminalDraftReferences(resolved) : prompt;
        if (review == ReviewDraftResolution.TooLong || resolved != prompt &&
            !ComposerSubmissionValidator.ValidateProviderTurn(text, ReplyDraft).CanDispatch)
        {
            AttachmentFeedback = UiText.T("审查备注使提示词超出长度限制。请缩短引用；草稿未发送。");
            return null;
        }

        return new(text, Attachments.ToArray(), selection.InstanceId,
            _composerSkillPreviewScope is { } scope && scope.Context == ComposerContextId && scope.Visit == _composerDraftVisit &&
                scope.Provider == selection.InstanceId && scope.Directory == ComposerDirectory(ActiveThread)
                ? _activeComposerCapabilities.Actions : [], ReplyTo: ReplyDraft,
            RuntimeCeiling: ActiveRuntimeMode, InteractionCeiling: IsPlanMode ? InteractionMode.Plan : InteractionMode.Default)
        {
            ReviewSnapshot = reviews.Count > 0 && ActiveThread is { } owner
                ? new(owner.ThreadId, owner.ProjectId, text, reviews) : null
        };
    }

    private async Task<IReadOnlyList<MessageAttachment>> PersistComposerAttachmentsAsync(ComposerSubmission submission, CancellationToken ct)
    {
        if (submission.PreparedAttachments is { } prepared) return prepared;
        if (submission.Attachments.Count == 0) return [];
        return await PersistComposerAttachmentCopiesAsync(submission.Attachments, ComposerAttachmentRoot, ct);
    }

    internal string? ComposerAttachmentRootOverride { get; set; }
    private string ComposerAttachmentRoot => ComposerAttachmentRootOverride ?? (IsStaticPreview
        ? Path.Combine(Path.GetTempPath(), $"libercode-preview-{Environment.ProcessId}", "attachments")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "attachments"));

    private static async Task<IReadOnlyList<MessageAttachment>> PersistComposerAttachmentCopiesAsync(
        IReadOnlyList<ComposerAttachment> files, string root, CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
            else Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ComposerAttachmentPreparationException(AttachmentSnapshotStatus.Unavailable);
        }

        var attachments = new List<MessageAttachment>(files.Count);
        foreach (var attachment in files)
        {
            var status = attachment.SnapshotStatus;
            if (status != AttachmentSnapshotStatus.Available) throw new ComposerAttachmentPreparationException(status);
            try { attachments.Add(await attachment.PersistAsync(root, ct)); }
            catch (InvalidDataException)
            {
                // A previously readable cache entry may disappear while the
                // checked copy is being made. Distinguish that from bad bytes.
                var current = attachment.SnapshotStatus;
                throw new ComposerAttachmentPreparationException(current == AttachmentSnapshotStatus.Unavailable
                    ? current : AttachmentSnapshotStatus.Corrupt);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ComposerAttachmentPreparationException(AttachmentSnapshotStatus.Unavailable);
            }
        }
        return attachments;
    }

    private async Task<(string Prompt, string? Command, string? Arguments, string? TrailingCommandText, bool ClaudeSkillAttachmentContext)> ResolveComposerDispatchAsync(
        ComposerSubmission submission, ProviderInstanceInfo provider, string directory, CancellationToken ct, bool expandPiSkills, bool localClaudeSkills)
    {
        var prompt = submission.Text;
        if (!submission.IsAgentWake && submission.ProviderId == provider.InstanceId &&
            provider.Driver == ProviderDriverKind.Pi && provider.Configuration?.RemoteHost is not { Length: > 0 } &&
            ProviderSetup.TryParsePiCompact(prompt, out var instructions))
            return (prompt, "compact", instructions, null, false);
        var hasCommand = ComposerSlashCommands.TryParseLeading(prompt, out var slash) &&
            !ComposerSlashCommands.IsReservedProviderCommand(slash.Name);
        if (expandPiSkills && (!hasCommand || slash.Name.StartsWith("skill:", StringComparison.Ordinal)))
            return (prompt, null, null, null, false);
        if (submission.ProviderId != provider.InstanceId || !hasCommand && !prompt.Any(IsCurrencyPrefix))
            return (prompt, null, null, null, false);
        // Queued drafts retain input, not authority to run a command from an
        // old provider/workspace catalog. Recheck the admitted route at dispatch.
        var actions = (await ComposerInventoryAsync(provider, directory).WaitAsync(ct)).Actions;

        if (hasCommand && actions.Any(action => !action.IsSkill && action.Name == slash.Name) &&
            !actions.Any(action => action.IsSkill && action.Name.Equals(slash.Name, StringComparison.OrdinalIgnoreCase)))
            return (prompt, slash.Name, slash.Arguments, null, false);
        if (expandPiSkills) return (prompt, null, null, null, false);

        var separator = prompt.AsSpan().IndexOfAny(" \t\n\r");
        var first = separator < 0 ? prompt : prompt[..separator];

        if (provider.Driver == ProviderDriverKind.Claude)
        {
            var mentions = actions.Where(action => action.IsSkill).SelectMany(skill =>
                SkillTokenOffsets(prompt, skill.Name).Select(offset => (Skill: skill, Offset: offset)))
                .OrderBy(mention => mention.Offset).ToArray();
            if (mentions.Length > 0)
            {
                if (localClaudeSkills)
                {
                    // At one offset a registered name may prefix another name.
                    // Prefer the longest explicit match; only the authored text
                    // reaches this resolver, never portable history added later.
                    mentions = mentions.GroupBy(mention => mention.Offset)
                        .Select(group => group.OrderByDescending(mention => mention.Skill.Name.Length).First()).ToArray();
                    var final = mentions[^1];
                    var trailing = "/" + final.Skill.Name + prompt[(final.Offset + final.Skill.Name.Length + 1)..];
                    if (mentions.Length == 1)
                        return (final.Offset == 0 ? "" : prompt, null, null, trailing, true);

                    var composed = new System.Text.StringBuilder(prompt.Length);
                    var annotated = new HashSet<string>(StringComparer.Ordinal);
                    var previousEnd = 0;
                    for (var i = 0; i < mentions.Length; i++)
                    {
                        var (skill, offset) = mentions[i];
                        composed.Append(prompt.AsSpan(previousEnd, offset - previousEnd));
                        composed.Append('/').Append(skill.Name);
                        if (i < mentions.Length - 1 && skill.ClaudeExplicitInvocationOnly &&
                            skill.FilePath is { Length: > 0 } file && !file.Any(char.IsControl) && annotated.Add(skill.Name))
                            composed.Append(" [The user invoked this skill. Follow the instructions at: ").Append(file).Append(']');
                        previousEnd = offset + 1 + skill.Name.Length;
                    }
                    composed.Append(prompt.AsSpan(previousEnd));
                    return (composed.ToString(), null, null, trailing, true);
                }

                // Retain existing behavior outside the exact local user route.
                var last = mentions[^1];
                var command = "/" + last.Skill.Name + prompt[(last.Offset + last.Skill.Name.Length + 1)..];
                var preceding = last.Offset == 0 ? "" : prompt;
                foreach (var mention in mentions[..^1].Where(mention => mention.Skill.FilePath is not null).DistinctBy(mention => mention.Skill.Name))
                    preceding += $"\n\nSelected skill ${mention.Skill.Name}: {mention.Skill.FilePath}";
                return (preceding, null, null, command, false);
            }
        }

        // Resolve $tokens against the same provider catalogue used by the picker. In the middle
        // of a prompt, a skill's source path lets the agent load the exact selected instructions.
        foreach (var skill in actions.Where(action => action.IsSkill))
        {
            var token = "$" + skill.Name;
            if (first.Length > 0 && IsCurrencyPrefix(first[0]) && first.AsSpan(1).SequenceEqual(skill.Name) && provider.Driver == ProviderDriverKind.Pi)
            {
                return ("/skill:" + skill.Name + prompt[first.Length..], null, null, null, false);
            }
            if (skill.FilePath is not { Length: > 0 } path || !SkillTokenOffsets(submission.Text, skill.Name).Any())
                continue;
            var quoted = System.Text.Json.JsonSerializer.Serialize(path, LiberCodeJsonContext.Default.String);
            prompt += $"\n\nSelected skill {token}: {quoted}";
        }
        return (prompt, null, null, null, false);
    }

    private static bool IsCurrencyPrefix(char ch) => char.GetUnicodeCategory(ch) == UnicodeCategory.CurrencySymbol;

    private static IEnumerable<int> SkillTokenOffsets(string prompt, string name)
    {
        for (var index = 0; index < prompt.Length; index++)
        {
            var end = index + 1 + name.Length;
            if (end <= prompt.Length && IsCurrencyPrefix(prompt[index]) && (index == 0 || char.IsWhiteSpace(prompt[index - 1])) &&
                prompt.AsSpan(index + 1, name.Length).SequenceEqual(name) &&
                (end == prompt.Length || char.IsWhiteSpace(prompt[end]) || prompt[end] is ',' or '.' or ';' or ':' or '，' or '。'))
                yield return index;
        }
    }

    [RelayCommand]
    private void ToggleInteractionMode()
    {
        var mode = IsPlanMode ? InteractionMode.Default : InteractionMode.Plan;
        if (ActiveThread is { } thread)
        {
            _engine.SetInteractionMode(thread.ThreadId, mode);
            ReplaceSidebarThread(thread with { InteractionMode = mode });
            if (mode == InteractionMode.Plan && _liveRuns.TryGetValue(thread.ThreadId, out var run)) run.Cancel();
        }
        else _draftInteractionMode = mode;
        OnPropertyChanged(nameof(IsPlanMode));
        OnPropertyChanged(nameof(PermissionPreviewLabel));
        OnPropertyChanged(nameof(PermissionDescription));
    }
}
