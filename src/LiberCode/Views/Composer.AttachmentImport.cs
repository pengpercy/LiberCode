using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private async void AttachFile(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage ||
            workspace.BeginComposerImport() is not { } import) return;
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = UiText.T("添加附件"), AllowMultiple = true });
            await AttachFilesAsync(workspace, import, files);
        }
        catch (OperationCanceledException) when (import.Token.IsCancellationRequested) { }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, import.Context, ex); }
        finally { workspace.EndComposerImport(import); }
    }

    private async void PasteIntoComposer(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || args is not PastingFromClipboardEventArgs { Clipboard: { } clipboard } ||
            workspace.BeginComposerImport() is not { } import) return;
        args.Handled = true;
        var visit = _draftUndoScopeRevision;
        var revision = _structuredEditRevision;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data is not null) await PasteDataAsync(workspace, import, data, visit, revision);
        }
        catch (OperationCanceledException) when (import.Token.IsCancellationRequested) { }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, import.Context, ex); }
        finally { workspace.EndComposerImport(import); }
    }

    private async Task PasteDataAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        IAsyncDataTransfer data, long visit, long revision)
    {
        var files = await data.TryGetFilesAsync();
        if (files?.OfType<IStorageFile>().Any() == true)
        {
            await AttachFilesAsync(workspace, import, files);
            return;
        }
        if (files is not null)
            foreach (var item in files) item.Dispose();
        import.Token.ThrowIfCancellationRequested();
        var text = await data.TryGetTextAsync();
        using var image = await data.TryGetBitmapAsync();
        import.Token.ThrowIfCancellationRequested();
        if (image is not null && (string.IsNullOrWhiteSpace(text) ||
            Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) && url.Scheme is "http" or "https"))
            await AttachBitmapAsync(workspace, import, image, "粘贴的图片.png");
        else if (text is not null)
        {
            // Normalize only CRLF and CR, not other Unicode separators or
            // ordinary whitespace. Clipboard metadata is bound to the exact
            // literal source; it never follows a rewritten byte range.
            var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var context = normalized == text ? await ReadClipboardContextAsync(data, text) : null;
            import.Token.ThrowIfCancellationRequested();
            if (DataContext != workspace || import.Context != workspace.ComposerContextId || !MessageInput.IsFocused ||
                visit != _draftUndoScopeRevision || revision != _structuredEditRevision) return;
            var start = Math.Min(MessageInput.SelectionStart, MessageInput.SelectionEnd);
            MessageInput.SelectedText = normalized;
            if (context is not null && MessageInput.Text is { } updated && start <= updated.Length &&
                updated.AsSpan(start).StartsWith(text, StringComparison.Ordinal))
                _capturedContext = new(visit, start, text, context);
        }
    }

    private static async Task AttachBitmapAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        Bitmap bitmap, string name)
    {
        import.Token.ThrowIfCancellationRequested();
        workspace.ShowAttachmentPreparation(import);
        using var buffer = new MemoryStream();
        bitmap.Save(buffer, PngBitmapEncoderOptions.Default);
        buffer.Position = 0;
        await workspace.PrepareComposerAttachmentAsync(import, UiText.T(name), buffer);
    }

    private static bool HasFileMentionDrag(IDataTransfer data) => data.Formats.Contains(RightPanelTabs.FileMentionTransferFormat);

    private static MainWindowViewModel.FileMentionDrag? MatchFileMentionDrop(MainWindowViewModel workspace, IDataTransfer data)
    {
        if (!workspace.IsFileMentionDragActive) return null;
        return workspace.MatchFileMentionDrag(data.TryGetValue(RightPanelTabs.FileMentionGrantFormat),
            data.TryGetValue(RightPanelTabs.FileMentionTransferFormat));
    }

    private async Task InsertFileMentionDropAsync(MainWindowViewModel workspace, MainWindowViewModel.FileMentionDrag drag)
    {
        // Receipt is consumed even if this draft changes before file verification completes.
        if (!workspace.TryReceiveFileMentionDrop(drag)) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            if (!CanApplyStructuredEdit() ||
                await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(drag.Path, drag.Root, [drag.Root], deadline.Token) is null ||
                !this.IsAttachedToVisualTree() || !ReferenceEquals(DataContext, workspace) ||
                !workspace.OwnsFileMentionDrag(drag) || !CanApplyStructuredEdit()) return;
            var text = MessageInput.Text ?? "";
            var separator = text.Length == 0 || char.IsWhiteSpace(text[^1]) ? "" : " ";
            var insertion = separator + drag.Markdown + " ";
            if ((long)text.Length + insertion.Length > ComposerSubmissionValidator.ProviderTurnLimit) return;
            var end = text.Length + insertion.Length;
            ApplyMarkdownEdit(text.Length, text.Length, insertion, end, end);
        }
        catch (OperationCanceledException) { }
    }

    private static bool HasDropAttachment(IDataTransfer data) => data.Formats.Contains(DataFormat.File) || data.Formats.Contains(DataFormat.Bitmap);

    private void DragOverComposer(object? sender, DragEventArgs args)
    {
        if (HandleThreadReferenceDrag(args, dropping: false)) return;
        if (HasFileMentionDrag(args.DataTransfer))
        {
            var owns = DataContext is MainWindowViewModel owner && MatchFileMentionDrop(owner, args.DataTransfer) is not null &&
                CanApplyStructuredEdit();
            InputCard.Classes.Set("attachmentDrop", owns);
            args.DragEffects = owns ? DragDropEffects.Move : DragDropEffects.None;
            args.Handled = true;
            return;
        }
        var acceptsDrop = HasDropAttachment(args.DataTransfer) &&
            DataContext is MainWindowViewModel { IsAttachmentImporting: false };
        InputCard.Classes.Set("attachmentDrop", acceptsDrop);
        if (!acceptsDrop)
        {
            HandlePlainTextDrag(args, dropping: false);
            return;
        }
        args.DragEffects = DragDropEffects.Copy;
        args.Handled = true;
    }

    private async void DropIntoComposer(object? sender, DragEventArgs args)
    {
        InputCard.Classes.Set("attachmentDrop", false);
        if (HandleThreadReferenceDrag(args, dropping: true)) return;
        if (HasFileMentionDrag(args.DataTransfer))
        {
            args.Handled = true;
            if (DataContext is MainWindowViewModel owner && MatchFileMentionDrop(owner, args.DataTransfer) is { } drag &&
                CanApplyStructuredEdit())
            {
                args.DragEffects = DragDropEffects.Move;
                await InsertFileMentionDropAsync(owner, drag);
            }
            else args.DragEffects = DragDropEffects.None;
            return;
        }
        if (!HasDropAttachment(args.DataTransfer))
        {
            HandlePlainTextDrag(args, dropping: true);
            return;
        }
        if (DataContext is not MainWindowViewModel workspace || workspace.BeginComposerImport() is not { } import) return;
        args.Handled = true;
        try { await DropDataAsync(workspace, import, args.DataTransfer); }
        catch (OperationCanceledException) when (import.Token.IsCancellationRequested) { }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, import.Context, ex); }
        finally { workspace.EndComposerImport(import); }
        if (import.Context == workspace.ComposerContextId) MessageInput.Focus();
    }

    private static async Task DropDataAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import, IDataTransfer data)
    {
        // A native drag can advertise both formats for one file. Prefer its original bytes and name.
        var files = data.TryGetFiles();
        if (files?.OfType<IStorageFile>().Any() == true)
        {
            await AttachFilesAsync(workspace, import, files);
            return;
        }
        if (files is not null)
            foreach (var item in files) item.Dispose();
        import.Token.ThrowIfCancellationRequested();
        using var image = data.TryGetBitmap();
        if (image is not null)
            await AttachBitmapAsync(workspace, import, image, "拖入的图片.png");
    }

    private static async Task AttachFilesAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        IEnumerable<IStorageItem> files)
    {
        var items = files.ToArray();
        try
        {
            foreach (var file in items.OfType<IStorageFile>())
            {
                import.Token.ThrowIfCancellationRequested();
                if (import.Context == workspace.ComposerContextId && workspace.Attachments.Count >= ComposerAttachment.MaxCount)
                {
                    workspace.AttachmentFeedback = UiText.T("每条消息最多添加 100 个附件。");
                    break;
                }
                try
                {
                    workspace.ShowAttachmentPreparation(import);
                    await using var stream = await file.OpenReadAsync();
                    await workspace.PrepareComposerAttachmentAsync(import, file.Name, stream);
                }
                catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, import.Context, ex); }
            }
        }
        finally
        {
            foreach (var item in items) item.Dispose();
        }
    }

    private static bool IsAttachmentError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException;

    private static void ReportAttachmentError(MainWindowViewModel workspace, string? threadId, Exception ex)
    {
        if (threadId != workspace.ComposerContextId) return;
        workspace.AttachmentFeedback = UiText.T(ex is InvalidDataException ? ex.Message switch
        {
            "file-size" => "文件附件大小不能超过 50 MB。",
            "image-size" => "图片大小不能超过 10 MB。",
            "image-type" => "文件扩展名与可读取的图片格式不符。请检查文件后重试。",
            _ => "无法读取附件或图片。"
        } : "无法读取附件或图片。");
    }
}
