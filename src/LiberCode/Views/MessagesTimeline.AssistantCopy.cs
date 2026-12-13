using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private async void CopyResponse(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel { HasFinalReply: true } turn, Content: SymbolIcon icon } button ||
            _workspace is not { } workspace || workspace.ActiveThread is not { } thread)
            return;

        args.Handled = true;
        var visit = _follow.Visit;
        var top = TopLevel.GetTopLevel(this);
        bool StillCurrent() => _follow.Visit == visit && ReferenceEquals(workspace, _workspace) &&
            workspace.ActiveThread?.ThreadId == thread.ThreadId && workspace.ActiveTurns.Contains(turn) &&
            ReferenceEquals(button.DataContext, turn) && button.IsEffectivelyVisible &&
            ReferenceEquals(top, TopLevel.GetTopLevel(button)) && turn.HasFinalReply;

        // Like T3, expose only the settled body. Never read a streaming draft,
        // commentary/tool rows, a timestamp, or a recycled button's old owner.
        if (icon.IconKey == "CheckIcon" || !StillCurrent() || !_copyingResponses.Add(button)) return;
        var text = TranscriptMarkdown.RenderCodexDirectivesForCopy(turn.AssistantMessage);
        try
        {
            if (top?.Clipboard is not { } clipboard)
            {
                if (StillCurrent()) workspace.ReportResponseCopyResult(successful: false);
                return;
            }

            // Initiate the user-requested write before the first await. After
            // asynchronous platform completion, only the same live row gets feedback.
            var copied = await WindowClipboardWrites.TryCopyTextAsync(top, clipboard, text);
            if (!StillCurrent()) return;
            workspace.ReportResponseCopyResult(successful: copied);
            if (!copied) return;
            icon.IconKey = "CheckIcon";
            DispatcherTimer.RunOnce(() => icon.IconKey = "CopyMessageIcon", TimeSpan.FromSeconds(1.2));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or
            System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            Trace.TraceWarning("Unable to copy a chat response: {0}", exception.GetType().Name);
            if (StillCurrent()) workspace.ReportResponseCopyResult(successful: false);
        }
        finally
        {
            _copyingResponses.Remove(button);
        }
    }
}
