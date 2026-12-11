using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record HandoffPresentation(ProviderDriverKind FromDriver, string FromLabel,
    ProviderDriverKind ToDriver, string ToLabel, string Label, bool IsFailed)
{
    public bool FromAntigravity => FromDriver == ProviderDriverKind.Antigravity;
    public bool ToAntigravity => ToDriver == ProviderDriverKind.Antigravity;
    public bool FromClaude => FromDriver == ProviderDriverKind.Claude;
    public bool ToClaude => ToDriver == ProviderDriverKind.Claude;

    internal static HandoffPresentation Create(ConversationHandoffPresentation handoff,
        IReadOnlyList<ProviderInstanceInfo> providers) => new(
        handoff.From.Driver, Endpoint(handoff.From, providers),
        handoff.To.Driver, Endpoint(handoff.To, providers),
        UiText.T(handoff.State switch
        {
            ConversationHandoffState.Pending => "待交接上下文",
            ConversationHandoffState.InProgress => "上下文交接",
            ConversationHandoffState.Failed => "上下文交接未完成",
            _ => "上下文交接"
        }), handoff.State == ConversationHandoffState.Failed);

    private static string Endpoint(ModelSelection selection, IReadOnlyList<ProviderInstanceInfo> providers)
    {
        var provider = providers.FirstOrDefault(item =>
            item.InstanceId == selection.InstanceId && item.Driver == selection.Driver);
        var model = provider?.Models.FirstOrDefault(item => item.Id == selection.ModelId);
        var label = model is not null
            ? HandoffModelLabel.ShortName(model.Label, selection.Driver, model.ShortName) ?? model.Label
            : string.IsNullOrWhiteSpace(selection.ModelId) ? provider?.DisplayName ?? selection.Driver.ToString() : selection.ModelId;
        if (provider is null || string.Equals(label, provider.DisplayName, StringComparison.OrdinalIgnoreCase)) return label;

        // Customized or duplicate provider instances should remain distinguishable in history.
        // Use the configured display name, never an account token or auth profile.
        var name = provider.DisplayName.Trim();
        var stock = selection.Driver is ProviderDriverKind.Claude ? "Claude Code" : selection.Driver.ToString();
        if (name.Length == 0 || label.EndsWith(" · " + name, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(stock, StringComparison.OrdinalIgnoreCase) &&
            providers.Count(other => other.Driver == selection.Driver) < 2) return label;
        return label + " · " + name;
    }
}

public sealed partial class MainWindowViewModel
{
    private HandoffPresentation? _pendingHandoff;
    private int _handoffPresentationRevision;
    public HandoffPresentation? PendingHandoff => _pendingHandoff;

    private void RefreshPendingHandoffPresentation()
    {
        OnPropertyChanged(nameof(OffersCodexManualResume));
        var revision = ++_handoffPresentationRevision;
        var thread = ActiveThread;
        var target = CurrentSelection();
        var live = ActiveTurns.LastOrDefault(item => item.IsLive)?.Record.Execution;
        var providers = Providers;
        var targetProvider = SelectedProvider;
        var usable = !HasFreshComposerContext && target is not null && targetProvider?.Configuration?.AcpV2Preview != true;
        var pending = thread is null ? null : ConversationContextHandoff.Pending(thread.Turns, target, usable, liveExecution: live);
        var previous = thread?.Turns.LastOrDefault(turn => turn.Execution is { Started: true })?.Execution;
        // For the rare case of two configured instances of the same local harness,
        // resolve the current continuation group without holding up the picker.
        // These are read-only launch descriptors; no provider process is started.
        if (pending is not null && targetProvider is not null && thread is not null && target is not null &&
            previous?.ContinuationScope is { Length: > 0 } && previous.Selection.Driver == target.Driver &&
            target.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude &&
            targetProvider.Configuration is { HomePath.Length: > 0, RemoteHost.Length: 0 } &&
            Projects.FirstOrDefault(project => project.Id == thread.ProjectId) is { Configuration.RemoteHost.Length: 0 })
        {
            SetPending(null);
            var directory = ComposerDirectory(thread);
            _ = VerifyGroupAsync(targetProvider, directory);
            return;
        }
        SetPending(pending);

        async Task VerifyGroupAsync(ProviderInstanceInfo provider, string directory)
        {
            string? scope = null;
            try
            {
                scope = await Task.Run(() =>
                {
                    var credentials = _providerSecrets.Read(provider.InstanceId);
                    var launch = _providerSetup.CreateLaunch(provider, credentials);
                    return launch is null ? null : SharedProviderContinuationScope(provider, launch, directory, credentials);
                });
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException
                or System.Security.Cryptography.CryptographicException)
            { /* Not verified: the safe preview is the portable handoff. */ }

            if (_handoffPresentationRevision == revision && !_hostLifetime.IsCancellationRequested &&
                ActiveThread?.ThreadId == thread!.ThreadId)
                SetPending(ConversationContextHandoff.Pending(thread.Turns, target, usable, scope, live));
        }

        void SetPending(ConversationHandoffPresentation? value)
        {
            var displayed = value is null ? null : HandoffPresentation.Create(value, providers);
            if (_pendingHandoff == displayed) return;
            _pendingHandoff = displayed;
            OnPropertyChanged(nameof(PendingHandoff));
        }
    }
}

public sealed partial class ChatTurnViewModel
{
    private IReadOnlyList<ProviderInstanceInfo> _conversationProviders = [];
    internal IReadOnlyList<ProviderInstanceInfo> ConversationProviders
    {
        get => _conversationProviders;
        set
        {
            if (ReferenceEquals(_conversationProviders, value)) return;
            _conversationProviders = value;
            OnPropertyChanged(nameof(CommittedHandoff));
            OnPropertyChanged(nameof(ExecutionChange));
        }
    }
    public HandoffPresentation? CommittedHandoff =>
        ConversationContextHandoff.Committed(Record.Execution) is { } handoff
            ? HandoffPresentation.Create(handoff, ConversationProviders) : null;
}
