using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private async void CopyCanceledQuestionDraftRecovery(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button ||
            !ReferenceEquals(button, CopyCanceledQuestionAnswersButton) ||
            DataContext is not MainWindowViewModel workspace ||
            workspace.CaptureCanceledQuestionDraftRecovery() is not { } receipt ||
            TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner ||
            !ReferenceEquals(TopLevel.GetTopLevel(button), owner) || owner.Clipboard is not { } clipboard)
            return;
        var visit = workspace.ComposerDraftVisit;
        if (!OwnsCopy()) return;
        var copied = await WindowClipboardWrites.TryCopyTextAsync(owner, clipboard, receipt.Text);
        if (!OwnsCopy()) return;
        if (copied) workspace.CompleteCanceledQuestionDraftRecovery(receipt);
        else workspace.AttachmentFeedback = UiText.T("无法复制回答，文本仍保留在此窗口。");

        bool OwnsCopy() => owner.IsVisible && ReferenceEquals(DataContext, workspace) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner) && workspace.ComposerDraftVisit == visit &&
            ReferenceEquals(workspace.CaptureCanceledQuestionDraftRecovery(), receipt);
    }
}
