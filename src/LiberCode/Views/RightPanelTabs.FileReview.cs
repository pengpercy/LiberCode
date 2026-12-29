using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private long _reviewViewGeneration;

    private void WireFileReviewCopy()
    {
        if (InspectorFileTitle.ContextMenu is not { } menu) return;
        var action = new MenuItem { Name = "CopyFileReview" };
        menu.Items.Add(action);
        MainWindowViewModel.ReviewCopySource? offered = null;
        long visit = 0;
        DetachedFromVisualTree += (_, _) => { ++_reviewViewGeneration; offered = null; };
        DataContextChanged += (_, _) => { ++_reviewViewGeneration; offered = null; };
        menu.Opening += (_, _) =>
        {
            action.Header = UiText.IsEnglish ? "Copy file review…" : "复制代码评审备注…";
            visit = _reviewViewGeneration;
            offered = FileLines.IsEffectivelyVisible ? _workspace?.CaptureFileReview() : null;
            action.IsEnabled = offered is not null;
        };
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!menu.IsOpen) offered = null;
        });
        action.Click += async (_, _) =>
        {
            if (offered is not { } source || TopLevel.GetTopLevel(this) is not Window owner) return;
            offered = null;
            await ShowFileReviewAsync(owner, source, visit);
        };
    }

    private sealed record ReviewCopyDialogSource(
        MainWindowViewModel Workspace, string RelativePath, int Rows, int? FixedLine, Func<bool> Current,
        Func<CancellationToken, Task<bool>> Revalidate, Func<int, int, string, FileReviewComment?> Create,
        int? RangeFirst = null, int? RangeLast = null, int InitialLine = 1, string? FixedLabel = null, bool GuardedHandoff = false);

    private Task ShowFileReviewAsync(Window owner, MainWindowViewModel.ReviewCopySource source, long visit) =>
        ShowReviewCopyDialogAsync(owner, new(source.Workspace, source.RelativePath, source.Rows, null,
            () => FileLines.IsEffectivelyVisible && InspectorFileTitle.IsEffectivelyVisible && source.Current(),
            source.Revalidate, (first, last, note) =>
                FileReviewComment.Create(source.RelativePath, source.Source, first, last, note)), visit);

    private async Task ShowReviewCopyDialogAsync(Window owner, ReviewCopyDialogSource source, long visit)
    {
        var workspace = source.Workspace;
        bool OwnsSource() => ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            visit == _reviewViewGeneration &&
            owner.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            source.Current();
        if (!OwnsSource() || workspace.CopyingInspectorContents) return;

        var initial = source.InitialLine.ToString(CultureInfo.InvariantCulture);
        var first = new TextBox { Name = "ReviewStartLine", Width = 64, MaxLength = 10, Text = initial };
        var last = new TextBox { Name = "ReviewEndLine", Width = 64, MaxLength = 10, Text = initial };
        var note = new TextBox
        {
            Name = "FileReviewNote", PlaceholderText = UiText.T("撰写审查备注"), MaxLength = 4000,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 100
        };
        AutomationProperties.SetName(first, UiText.IsEnglish ? "First line" : "起始行");
        AutomationProperties.SetName(last, UiText.IsEnglish ? "Last line" : "结束行");
        AutomationProperties.SetName(note, UiText.T("撰写审查备注"));
        var status = new TextBlock { Name = "FileReviewStatus", TextWrapping = TextWrapping.Wrap };
        var copy = new Button { Name = "ConfirmFileReviewCopy", Content = UiText.T("复制"), Classes = { "primary" } };
        var cancel = new Button { Content = UiText.T("取消") };
        var dialog = new Window
        {
            Title = UiText.IsEnglish ? "Copy file review" : "复制代码评审备注", Width = 470,
            SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 10, Children =
                {
                    new TextBlock { Text = source.RelativePath, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock
                    {
                        Name = "DiffReviewLineLabel",
                        IsVisible = source.FixedLine is not null,
                        Text = source.FixedLabel ?? (source.FixedLine is { } number ? FormattableString.Invariant($"L{number}") : ""),
                    },
                    new StackPanel
                    {
                        IsVisible = source.FixedLine is null,
                        Orientation = Orientation.Horizontal, Spacing = 8, Children =
                        {
                            new TextBlock { Text = UiText.IsEnglish ? "Lines" : "行号", VerticalAlignment = VerticalAlignment.Center },
                            first, new TextBlock { Text = "–", VerticalAlignment = VerticalAlignment.Center }, last,
                            new TextBlock
                            {
                                Text = source.RangeFirst is { } low && source.RangeLast is { } high
                                    ? FormattableString.Invariant($"L{low}–L{high}") : $"/ {source.Rows}",
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    },
                    new TextBlock
                    {
                        IsVisible = source.FixedLine is null && source.Rows > FileReviewComment.MaximumSelectedLines,
                        Text = UiText.IsEnglish
                            ? $"Select up to {FileReviewComment.MaximumSelectedLines} lines from the full file."
                            : $"可从完整文件中选取最多 {FileReviewComment.MaximumSelectedLines} 行。"
                    },
                    new TextBlock
                    {
                        IsVisible = source.RangeFirst is not null,
                        TextWrapping = TextWrapping.Wrap,
                        Text = UiText.IsEnglish
                            ? $"Include the clicked line and select 2–{FileReviewComment.MaximumSelectedLines} lines in this hunk."
                            : $"请选择此差异块中包含所点行的 2–{FileReviewComment.MaximumSelectedLines} 行。"
                    },
                    note, status,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { cancel, copy } }
                }
            }
        };
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        bool DialogOpen() => dialog.IsVisible && !token.IsCancellationRequested;
        bool MaySubmit()
        {
            if (!DialogOpen()) return false;
            if (OwnsSource()) return true;
            status.Text = UiText.IsEnglish ? "File changed. Reopen the source to copy." : "文件已变更，请重新打开后再复制。";
            return false;
        }
        void ReportFailure(bool submitted)
        {
            var message = UiText.T("无法复制文件内容。");
            if (DialogOpen()) status.Text = message;
            // Escape dismisses the dialog, not an outstanding platform write.
            else if (submitted && OwnsSource()) workspace.InspectorCopyFeedback = message;
        }
        dialog.Closed += (_, _) => lifetime.Cancel();
        cancel.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            // The focused review note owns candidate cancellation. Do not
            // discard the entire authored note while composition is active.
            if (note.IsFocused && args.Source is Visual origin &&
                (ReferenceEquals(origin, note) || note.IsVisualAncestorOf(origin)) &&
                note.GetVisualDescendants().OfType<TextPresenter>()
                    .Any(presenter => presenter.PreeditText is { Length: > 0 })) return;
            args.Handled = true;
            dialog.Close();
        };
        dialog.Opened += (_, _) => note.Focus();
        copy.Click += async (_, _) =>
        {
            if (!copy.IsEnabled || !MaySubmit()) return;
            var comment = source.FixedLine is { } line
                ? source.Create(line, line, note.Text ?? "")
                : int.TryParse(first.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var start) &&
                  int.TryParse(last.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var end)
                    ? source.Create(start, end, note.Text ?? "")
                    : null;
            if (comment is null)
            {
                status.Text = source.FixedLine is not null ? UiText.T("撰写审查备注") :
                    UiText.IsEnglish ? "Enter a valid line range and a note." : "请输入有效行号范围和备注。";
                return;
            }
            if (!workspace.TryBeginInspectorCopy())
            {
                status.Text = UiText.IsEnglish ? "Another copy is in progress." : "正在复制其他内容。";
                return;
            }
            var submitted = false;
            try
            {
                if (!MaySubmit()) return;
                cancel.Focus();
                copy.IsEnabled = false;
                first.IsReadOnly = last.IsReadOnly = note.IsReadOnly = true;
                status.Text = "";
                if (!MaySubmit()) return;
                workspace.InspectorCopyFeedback = "";
                if (!await source.Revalidate(token))
                {
                    if (DialogOpen())
                        status.Text = UiText.IsEnglish ? "File changed. Reopen the source to copy." : "文件已变更，请重新打开后再复制。";
                    return;
                }
                // Closing after handoff only dismisses the dialog, not the write.
                cancel.Content = UiText.T("关闭");
                status.Text = UiText.IsEnglish ? "Copying…" : "正在复制…";
                var markdown = comment.ToMarkdown();
                if (!MaySubmit()) return;
                bool completed;
                if (source.RangeFirst is not null || source.GuardedHandoff)
                {
                    // A synchronous Starting observer can retire this exact
                    // displayed hunk, modal or clipboard route. Range and
                    // replacement receipts check again inside guarded handoff.
                    var writer = InspectorClipboardWriter;
                    var clipboard = owner.Clipboard;
                    completed = (writer is not null || clipboard is not null) &&
                        await WindowClipboardWrites.For(owner).TryCopyTextAsync(markdown, async literal =>
                        {
                            if (!DialogOpen() || !OwnsSource() ||
                                !ReferenceEquals(InspectorClipboardWriter, writer) ||
                                !ReferenceEquals(owner.Clipboard, clipboard))
                                throw new OperationCanceledException();
                            submitted = true;
                            if (writer is not null)
                            {
                                if (!await writer(literal)) throw new InvalidOperationException();
                            }
                            else await clipboard!.SetTextAsync(literal);
                        });
                }
                else
                {
                    submitted = true;
                    completed = await WriteInspectorClipboardAsync(owner, markdown);
                }
                if (completed)
                {
                    if (dialog.IsVisible) dialog.Close();
                }
                else ReportFailure(submitted);
            }
            catch (Exception) { ReportFailure(submitted); }
            finally
            {
                workspace.CopyingInspectorContents = false;
                if (dialog.IsVisible)
                {
                    cancel.Content = UiText.T("取消");
                    first.IsReadOnly = last.IsReadOnly = note.IsReadOnly = false;
                    copy.IsEnabled = true;
                }
            }
        };
        await dialog.ShowDialog(owner);
    }
}
