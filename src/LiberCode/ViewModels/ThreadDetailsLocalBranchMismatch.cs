using System.Globalization;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    public string DetailsLocalBranchMismatch
    {
        get
        {
            if (!IsDetailsGitAvailable || IsStaticPreview ||
                ActiveThread is not { IsBorrowedWorktree: false, LocalSideChatParentId: null, ImportedConversation: null } thread ||
                _delegations.FindByChild(thread.ThreadId) is not null ||
                CurrentProject is not { IsRemote: false, Location.Length: > 0 } project ||
                !ProjectWorkspace.PathComparer.Equals(project.Location, _detailsGitFeedbackCheckout) ||
                _threadUiStates.GetValueOrDefault(thread.ThreadId) is not { WorktreePath: null, Branch: { Length: > 0 } expected } ||
                string.IsNullOrWhiteSpace(expected) || expected == "HEAD" || DetailsBranchName is "HEAD" or "" ||
                string.Equals(expected, DetailsBranchName, StringComparison.Ordinal))
                return "";

            return string.Format(CultureInfo.CurrentCulture,
                GitPublicationText("会话分支：{0} · 当前检出：{1}", "Conversation branch: {0} · Checked out: {1}"),
                expected, DetailsBranchName);
        }
    }

    public bool HasDetailsLocalBranchMismatch => DetailsLocalBranchMismatch.Length != 0;

    private void NotifyDetailsLocalBranchMismatch()
    {
        OnPropertyChanged(nameof(DetailsLocalBranchMismatch));
        OnPropertyChanged(nameof(HasDetailsLocalBranchMismatch));
    }
}
