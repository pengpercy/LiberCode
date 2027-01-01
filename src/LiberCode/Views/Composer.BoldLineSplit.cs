using Avalonia.Input;
using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private bool TrySplitSimpleBoldLine(MainWindowViewModel workspace, KeyEventArgs args, bool bullet = false)
    {
        if (bullet && (workspace.Settings.ReadComposerPreferences().SendShortcut != ComposerSendShortcut.ModifierAlways ||
                !workspace.Settings.ContinueMarkdownLists))
            return false;
        if (args.Handled || !ReferenceEquals(args.Source, MessageInput) || !ReferenceEquals(DataContext, workspace) ||
            !MessageInput.IsFocused || !MessageInput.IsEffectivelyVisible || !MessageInput.IsEffectivelyEnabled ||
            !workspace.CanWriteMainConversation || workspace.IsScheduledWorker || workspace.IsPlanMode ||
            workspace.IsViewingNativeAgent || workspace.HasParentAgent ||
            workspace.IsBrowsingComposerHistory || workspace.IsComposerMenuOpen || workspace.IsModelPickerOpen ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.HasProviderQuestion ||
            workspace.IsEditingQueuedPrompt || workspace.IsCitationCommentOpen || workspace.HasPendingPreviewAction ||
            workspace.ComposerContextId is not { } context || !ReferenceEquals(_undoWorkspace, workspace) ||
            _undoOwnerId != context || !CanApplyStructuredEdit() ||
            MessageInput.Text is not { } text || text != workspace.ComposerText ||
            MessageInput.SelectionStart != MessageInput.CaretIndex || MessageInput.SelectionEnd != MessageInput.CaretIndex)
            return false;

        // Only the current ordinary local draft. The fallback remains Avalonia's
        // native newline (or the existing list continuation) on any uncertainty.
        var projectId = workspace.ActiveThread?.ProjectId ?? workspace.DraftProject?.Id;
        if (projectId is null) return false;
        if (workspace.ActiveThread is { } owner)
        {
            if (owner.DeviceLabel != Environment.MachineName || owner.InteractionMode != InteractionMode.Default ||
                owner.ImportedConversation is not null || owner.LocalSideChatParentId is not null ||
                owner.ForkedFrom is not null || owner.IsBorrowedWorktree)
                return false;
        }
        var projects = workspace.Projects.Where(project => project.Id == projectId).Take(2).ToArray();
        if (projects.Length != 1 || projects[0].IsRemote || projects[0].IsArchived ||
            workspace.ActiveThread is null && !ReferenceEquals(workspace.DraftProject, projects[0]))
            return false;

        var split = bullet
            ? MarkdownBoldLineSplit.CreateBullet(text, MessageInput.SelectionStart, MessageInput.SelectionEnd, MessageInput.NewLine)
            : MarkdownBoldLineSplit.Create(text, MessageInput.SelectionStart, MessageInput.SelectionEnd, MessageInput.NewLine);
        if (split is not { } edit)
            return false;

        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.ContentStart, edit.ContentEnd);
        return true;
    }
}
