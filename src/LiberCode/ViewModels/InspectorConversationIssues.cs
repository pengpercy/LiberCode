using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record IssuePanelScope(string Thread, string Project, string Checkout, long Visit);
    private IssuePanelScope? _conversationIssueScope;
    private int _conversationIssueRequest;
    [ObservableProperty] private ConversationIssueLink? _conversationIssueTarget;
    [ObservableProperty] private string _conversationIssueTitle = "";
    [ObservableProperty] private string _conversationIssueState = "";
    [ObservableProperty] private string _conversationIssueBody = "";
    [ObservableProperty] private string _conversationIssueStatus = "";
    public bool IsConversationIssueTab => ActiveRightPanelTab == "Issue";

    internal async Task<bool> TryOpenConversationIssueAsync(Uri url, ChatTurnViewModel? turn)
    {
        if (IsStaticPreview || IsImportedPreview || turn is null || !ActiveTurns.Contains(turn) ||
            !ConversationIssueLink.TryParse(url, out var target) || CaptureIssuePanelScope() is not { } scope)
            return false;
        var request = ++_conversationIssueRequest;
        bool Current() => request == _conversationIssueRequest && MatchesIssuePanelScope(scope) &&
            !_hostLifetime.IsCancellationRequested;
        try
        {
            var bound = await _inspectorGitHub.IsBoundConversationIssueAsync(scope.Checkout, target, _hostLifetime.Token);
            if (!Current()) return true;
            if (!bound) return false;

            await SelectInspectorTabFromUserAsync("Issue");
            if (!Current() || !IsConversationIssueTab || !IsRightPanelOpen) return true;
            _conversationIssueScope = scope;
            ConversationIssueTarget = target;
            ConversationIssueTitle = $"#{target.Key}";
            ConversationIssueState = "";
            ConversationIssueBody = "";
            ConversationIssueStatus = UiText.T("正在读取 GitHub…");

            var (detail, error) = await _inspectorGitHub.ReadBoundConversationIssueAsync(scope.Checkout, target, _hostLifetime.Token);
            if (!Current() || !IsConversationIssueTab || !IsRightPanelOpen || ConversationIssueTarget != target) return true;
            ConversationIssueStatus = error is null ? "" : UiText.T(error);
            if (detail is not null)
            {
                ConversationIssueTitle = detail.Title;
                ConversationIssueState = detail.State;
                ConversationIssueBody = detail.Body;
            }
            return true;
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            if (!Current()) return true;
            if (ConversationIssueTarget != target) return false;
            ConversationIssueStatus = UiText.T("无法读取议题详情。");
            return true;
        }
    }

    private IssuePanelScope? CaptureIssuePanelScope() =>
        ActiveThread is { } thread && CurrentProject is { IsRemote: false, IsArchived: false } project &&
        thread.ProjectId == project.Id && Path.IsPathFullyQualified(InspectorWorkingDirectory)
            ? new(thread.ThreadId, project.Id, InspectorWorkingDirectory, _composerDraftVisit) : null;

    private bool MatchesIssuePanelScope(IssuePanelScope scope) =>
        CaptureIssuePanelScope() is { } current && current.Thread == scope.Thread &&
        current.Project == scope.Project && current.Visit == scope.Visit &&
        ProjectWorkspace.PathComparer.Equals(current.Checkout, scope.Checkout);

    private void RefreshConversationIssueScope()
    {
        if (_conversationIssueScope is not { } scope || MatchesIssuePanelScope(scope)) return;
        _conversationIssueScope = null;
        ConversationIssueTarget = null;
        ConversationIssueTitle = "";
        ConversationIssueState = "";
        ConversationIssueBody = "";
        ConversationIssueStatus = "";
    }
}
