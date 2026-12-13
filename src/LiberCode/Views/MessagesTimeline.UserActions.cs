using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private void CopyUserMessage(object? sender, RoutedEventArgs args) => CopyUserMessageValue(sender, args, link: false);
    private void CopyUserPromptLink(object? sender, RoutedEventArgs args) => CopyUserMessageValue(sender, args, link: true);

    private async void CopyUserMessageValue(object? sender, RoutedEventArgs args, bool link)
    {
        if (sender is not Button { DataContext: ChatTurnViewModel { CanCopyUserMessage: true } turn, Content: SymbolIcon icon } button ||
            _workspace is not { } workspace || workspace.ActiveThread is not { } thread || !workspace.ActiveTurns.Contains(turn))
            return;
        // Match the assistant action: the copied check also suppresses another
        // write, while keeping keyboard focus (and thus the rail) in place.
        args.Handled = true;
        if (icon.IconKey == "CheckIcon") return;
        var value = link ? turn.GetUserPromptLink() : turn.Record.UserMessage;
        if (value is null || !_copyingResponses.Add(button)) return;
        var top = TopLevel.GetTopLevel(this);
        try
        {
            if (!StillCurrent()) return;
            if (top?.Clipboard is not { } clipboard)
            {
                if (StillCurrent()) workspace.ReportResponseCopyResult(successful: false);
                return;
            }
            // Clipboard only. In particular, do not navigate to or fetch the URL.
            var copied = await WindowClipboardWrites.TryCopyTextAsync(top, clipboard, value);
            if (!StillCurrent()) return;
            workspace.ReportResponseCopyResult(successful: copied);
            if (!copied) return;
            icon.IconKey = "CheckIcon";
            DispatcherTimer.RunOnce(() => icon.IconKey = link ? "LinkIcon" : "CopyMessageIcon", TimeSpan.FromSeconds(1.2));
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or
            System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            Trace.TraceWarning("Unable to copy a user message: {0}", error.GetType().Name);
            if (StillCurrent()) workspace.ReportResponseCopyResult(successful: false);
        }
        finally
        {
            _copyingResponses.Remove(button);
        }

        bool StillCurrent() => ReferenceEquals(workspace, _workspace) &&
            workspace.ActiveThread?.ThreadId == thread.ThreadId && workspace.ActiveTurns.Contains(turn) &&
            ReferenceEquals(button.DataContext, turn) && button.IsEffectivelyVisible &&
            top is not null && ReferenceEquals(TopLevel.GetTopLevel(button), top);
    }
}
