using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Composer;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private async void AttachFile(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage ||
            workspace.BeginComposerImport() is not { } import) return;
        var pathEdit = CaptureAttachmentPathEdit(workspace, import);
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = UiText.T("添加附件"), AllowMultiple = true });
            await AttachFilesAsync(workspace, import, files, pathEdit);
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
        await PasteFromComposerClipboardAsync(workspace, import, clipboard, asText: false);
    }

    private bool TryPasteAsText(MainWindowViewModel workspace, KeyEventArgs args)
    {
        var isV = args.KeySymbol is [var letter] && char.IsAsciiLetter(letter)
            ? letter is 'v' or 'V'
            : args.Key is >= Key.A and <= Key.Z ? args.Key == Key.V : args.PhysicalKey == PhysicalKey.V;
        if (args.Handled || !isV || !MessageInput.IsFocused || !MessageInput.IsEffectivelyVisible ||
            MessageInput.IsReadOnly || !MessageInput.IsEffectivelyEnabled || workspace.HasConfiguredProjectShortcut(args) ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard ||
            Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.Paste.Any(gesture =>
                gesture.Key == Key.V && (gesture.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) &&
                args.KeyModifiers == (gesture.KeyModifiers | KeyModifiers.Shift)) != true)
            return false;
        if (workspace.BeginComposerImport() is not { } import) return false;
        args.Handled = true;
        _ = PasteFromComposerClipboardAsync(workspace, import, clipboard, asText: true);
        return true;
    }

    private async Task PasteFromComposerClipboardAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        Avalonia.Input.Platform.IClipboard clipboard, bool asText)
    {
        var visit = _draftUndoScopeRevision;
        var revision = _structuredEditRevision;
        var selection = (MessageInput.SelectionStart, MessageInput.SelectionEnd);
        var plainOwner = asText ? TopLevel.GetTopLevel(this) : null;
        var plainSource = asText ? MessageInput.Text : null;
        var ordinaryOwner = !asText ? TopLevel.GetTopLevel(this) : null;
        var ordinarySource = !asText ? MessageInput.Text : null;
        var pathEdit = asText ? null : CaptureAttachmentPathEdit(workspace, import);
        var namedLinksOwner = !asText && OperatingSystem.IsLinux() && CanRestoreNamedLinks()
            ? TopLevel.GetTopLevel(this) : null;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data is null) return;
            if (asText)
            {
                // The explicit plain-text gesture never probes other clipboard
                // formats, even when the clipboard also advertises a file or bitmap.
                var text = await data.TryGetTextAsync();
                import.Token.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(text) || plainOwner is null || !this.IsAttachedToVisualTree() ||
                    !ReferenceEquals(TopLevel.GetTopLevel(this), plainOwner) || !ReferenceEquals(DataContext, workspace) ||
                    import.Context != workspace.ComposerContextId || !MessageInput.IsFocused || !MessageInput.IsEffectivelyVisible ||
                    !MessageInput.IsEffectivelyEnabled || MessageInput.IsReadOnly || ImeOwnsEditorKey(Key.None) ||
                    visit != _draftUndoScopeRevision || revision != _structuredEditRevision ||
                    !string.Equals(plainSource, MessageInput.Text, StringComparison.Ordinal) ||
                    selection != (MessageInput.SelectionStart, MessageInput.SelectionEnd)) return;
                MessageInput.SelectedText = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                return;
            }
            await PasteDataAsync(workspace, import, data, visit, revision, pathEdit, selection, namedLinksOwner,
                ordinaryOwner, ordinarySource);
        }
        catch (OperationCanceledException) when (import.Token.IsCancellationRequested) { }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, import.Context, ex); }
        finally { workspace.EndComposerImport(import); }

        bool CanRestoreNamedLinks() => workspace.CanPasteOwnedNamedLinks(import) &&
            MessageInput.IsFocused && MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled &&
            !MessageInput.IsReadOnly && MessageInput.Text is null or "" && selection == (0, 0) &&
            visit == _draftUndoScopeRevision && revision == _structuredEditRevision && !ImeOwnsEditorKey(Key.None);
    }

    private async Task PasteDataAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        IAsyncDataTransfer data, long visit, long revision, AttachmentPathEdit? pathEdit,
        (int Start, int End) selection, TopLevel? namedLinksOwner, TopLevel? ordinaryOwner, string? ordinarySource)
    {
        string? text = null;
        var readText = false;
        var files = (await data.TryGetFilesAsync())?.ToArray();
        var handedOff = false;
        try
        {
            // Some editors advertise a local PNG along with the copied prose.
            // Only classify the literal file + text shape; rich transfers and
            // all other attachments keep their existing routing.
            if (files is [IStorageFile imageFile] && data.Formats.Count() == 2 &&
                data.Formats.Contains(DataFormat.File) && data.Formats.Contains(DataFormat.Text) &&
                string.Equals(Path.GetExtension(imageFile.Name), ".png", StringComparison.OrdinalIgnoreCase) &&
                imageFile.TryGetLocalPath() is { Length: > 0 })
            {
                if (!OwnsImageProse()) return;
                text = await data.TryGetTextAsync();
                import.Token.ThrowIfCancellationRequested();
                if (!OwnsImageProse()) return;
                if (text is { Length: > 0 and <= 120_000 })
                {
                    var literal = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                    var probe = literal.Trim();
                    if (probe.Length > 0 &&
                        !probe.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .All(name => name.Equals(imageFile.Name, StringComparison.Ordinal)) &&
                        !(Uri.TryCreate(probe, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
                    {
                        MessageInput.SelectedText = literal;
                        return;
                    }
                }
            }

            // Native storage items expose no browser File.type. Scope the
            // feature to a sole local .pdf without an advertised bitmap.
            var pdf = files is [IStorageFile single] && !data.Formats.Contains(DataFormat.Bitmap) &&
                single.TryGetLocalPath() is { Length: > 0 } &&
                string.Equals(Path.GetExtension(single.Name), ".pdf", StringComparison.OrdinalIgnoreCase) ? single : null;
            if (pdf is not null)
            {
                text = await data.TryGetTextAsync();
                readText = true;
            }
            if (files?.OfType<IStorageFile>().Any() == true)
            {
                var attach = true;
                if (pdf is not null && text is { Length: > 0 })
                {
                    var names = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
                        .Where(line => line.Length != 0).ToArray();
                    attach = names.Length > 0 && names.All(name => string.Equals(name, pdf.Name, StringComparison.Ordinal));
                }
                import.Token.ThrowIfCancellationRequested();
                if (attach)
                {
                    handedOff = true;
                    await AttachFilesAsync(workspace, import, files, pathEdit);
                    return;
                }
            }
        }
        finally
        {
            if (!handedOff && files is not null)
                foreach (var item in files) item.Dispose();
        }
        import.Token.ThrowIfCancellationRequested();
        if (!readText) text = await data.TryGetTextAsync();
        using var image = readText ? null : await data.TryGetBitmapAsync();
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
            string? named = null;
            var restoreNamedLinks = context is null && normalized.Length <= ComposerNamedLinksPaste.MaximumPlainLength &&
                image is null && files is null or { Length: 0 } &&
                !data.Formats.Contains(DataFormat.File) && !data.Formats.Contains(DataFormat.Bitmap) &&
                !data.Formats.Contains(ContextFragmentFormat) && data.Formats.Contains(ContextHtmlFormat) &&
                OwnsNamedLinks();
            if (restoreNamedLinks)
            {
                named = await ReadNamedLinksFromClipboardAsync(data, normalized);
                if (!OwnsNamedLinks()) return;
            }
            import.Token.ThrowIfCancellationRequested();
            if (DataContext != workspace || import.Context != workspace.ComposerContextId || !MessageInput.IsFocused ||
                visit != _draftUndoScopeRevision || revision != _structuredEditRevision || MessageInput.IsReadOnly) return;
            var start = Math.Min(MessageInput.SelectionStart, MessageInput.SelectionEnd);
            var inserted = named is not null && OwnsNamedLinks() ? named : normalized;
            if (named is null && context is null && image is null && files is null or { Length: 0 } &&
                data.Formats.Count() == 1 && data.Formats.Contains(DataFormat.Text) &&
                OwnsImageProse() && ordinarySource is { } textBefore &&
                selection.Start == selection.End && selection.End == textBefore.Length &&
                (long)textBefore.Length + normalized.Length + 2 <= ComposerSubmissionValidator.ProviderTurnLimit &&
                IsPlainMultilineProse(normalized) && EndsWithPlainListItem(textBefore, normalized))
                inserted = "\n\n" + normalized;
            MessageInput.SelectedText = inserted;
            if (context is not null && MessageInput.Text is { } updated && start <= updated.Length &&
                updated.AsSpan(start).StartsWith(text, StringComparison.Ordinal))
                _capturedContext = new(visit, start, text, context);
        }

        bool OwnsImageProse() => ordinaryOwner is not null && ReferenceEquals(TopLevel.GetTopLevel(this), ordinaryOwner) &&
            this.IsAttachedToVisualTree() && ReferenceEquals(DataContext, workspace) &&
            import.Context == workspace.ComposerContextId && MessageInput.IsFocused && MessageInput.IsEffectivelyVisible &&
            MessageInput.IsEffectivelyEnabled && !MessageInput.IsReadOnly && !ImeOwnsEditorKey(Key.None) &&
            visit == _draftUndoScopeRevision && revision == _structuredEditRevision &&
            string.Equals(ordinarySource, MessageInput.Text, StringComparison.Ordinal) &&
            selection == (MessageInput.SelectionStart, MessageInput.SelectionEnd);

        bool OwnsNamedLinks() => namedLinksOwner is not null && TopLevel.GetTopLevel(this) == namedLinksOwner &&
            this.IsAttachedToVisualTree() && ReferenceEquals(DataContext, workspace) &&
            workspace.CanPasteOwnedNamedLinks(import) && MessageInput.IsFocused && MessageInput.IsEffectivelyVisible &&
            MessageInput.IsEffectivelyEnabled && !MessageInput.IsReadOnly && MessageInput.Text is null or "" &&
            selection == (0, 0) && MessageInput.SelectionStart == 0 && MessageInput.SelectionEnd == 0 &&
            visit == _draftUndoScopeRevision && revision == _structuredEditRevision && !ImeOwnsEditorKey(Key.None);
    }

    private static bool EndsWithPlainListItem(string value, string clipboardProse)
    {
        var line = value.AsSpan(value.AsSpan().LastIndexOfAny('\r', '\n') + 1);
        if (line.Length > 2 && line[0] is '-' or '*' or '+' && line[1] == ' ' &&
            MarkdownBulletContinuation.NewLine(value, value.Length, "\n", continueTasks: false) is not null)
            return true;
        // Existing bullet admission above is deliberately untouched. Numeric
        // clipboard markers are meaningful structure, not ordinary prose.
        foreach (var row in clipboardProse.AsSpan().Split('\n'))
            if (StartsWithOrderedMarker(clipboardProse.AsSpan(row))) return false;
        return EndsWithPlainOrderedItem(value, line);
    }

    // Admit only a column-zero ordinary numbered item at a proven list
    // boundary. A bounded same-delimiter chain must start after a blank or
    // the start of the draft. Never infer a nested or lazy paragraph.
    private static bool EndsWithPlainOrderedItem(string value, ReadOnlySpan<char> line)
    {
        const int maximumRows = 64;
        // An earlier raw HTML block may extend across a blank line; the
        // native fenced-code check alone cannot prove its literal boundary.
        // Refuse this new route whenever the draft contains a possible tag.
        if (value.Contains('<') || PlainOrderedDelimiter(line) is not { } delimiter ||
            MarkdownOrderedListIndent.ContinueAtCaret(value, value.Length, "\n", continueTasks: false) is null)
            return false;
        var start = value.Length - line.Length;
        for (var row = 1; row < maximumRows && start > 0; row++)
        {
            var end = start - 1;
            if (end > 0 && value[end] == '\n' && value[end - 1] == '\r') end--;
            start = value.AsSpan(0, end).LastIndexOfAny('\r', '\n') + 1;
            var preceding = value.AsSpan(start, end - start);
            if (preceding.IndexOfAnyExcept(' ', '\t') < 0) return true;
            if (PlainOrderedDelimiter(preceding) != delimiter) return false;
        }
        return start == 0;

        static char? PlainOrderedDelimiter(ReadOnlySpan<char> text)
        {
            var at = 0;
            while (at < text.Length && char.IsAsciiDigit(text[at])) at++;
            if (at is < 1 or > 9 || at + 2 >= text.Length || text[at] is not ('.' or ')') ||
                text[at + 1] != ' ' || !char.IsLetterOrDigit(text[at + 2]) ||
                text.IndexOf('\t') >= 0 || StartsWithOrderedMarker(text[(at + 2)..]) ||
                text.EndsWith("  ") || text[^1] == '\\')
                return null;
            return text[at];
        }
    }

    private static bool StartsWithOrderedMarker(ReadOnlySpan<char> text)
    {
        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits])) digits++;
        return digits > 0 && digits + 1 < text.Length && text[digits] is '.' or ')' &&
            text[digits + 1] is ' ' or '\t';
    }

    private static bool IsPlainMultilineProse(string value)
    {
        if (value.Length == 0 || value[^1] == '\n' || !value.Contains('\n')) return false;
        foreach (var line in value.AsSpan().Split('\n'))
        {
            var text = value.AsSpan(line);
            if (text.Length == 0 || !char.IsLetterOrDigit(text[0])) return false;
        }
        return true;
    }

    private static async Task<string?> ReadNamedLinksFromClipboardAsync(IAsyncDataTransfer data, string plain)
    {
        try
        {
            return ComposerNamedLinksPaste.TryRestore(plain, await data.TryGetValueAsync(ContextHtmlFormat));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or
            NotSupportedException or IOException)
        {
            return null;
        }
    }

    private static async Task AttachBitmapAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        Bitmap bitmap, string name)
    {
        import.Token.ThrowIfCancellationRequested();
        if (!workspace.HasComposerAttachmentSlot(import)) return;
        workspace.ShowAttachmentPreparation(import);
        using var buffer = new MemoryStream();
        bitmap.Save(buffer, PngBitmapEncoderOptions.Default);
        buffer.Position = 0;
        await workspace.PrepareComposerAttachmentAsync(import, UiText.T(name), buffer);
    }

    private static bool HasFileMentionDrag(IDataTransfer data) => data.Formats.Contains(RightPanelTabs.FileMentionTransferFormat);

    private MainWindowViewModel.FileMentionDrag? MatchFileMentionDrop(MainWindowViewModel workspace, IDataTransfer data)
    {
        if (!workspace.IsFileMentionDragActive) return null;
        var drag = workspace.MatchFileMentionDrag(data.TryGetValue(RightPanelTabs.FileMentionGrantFormat),
            data.TryGetValue(RightPanelTabs.FileMentionTransferFormat));
        return drag?.Folder is { } folder && (folder.Window is not Window { IsVisible: true, IsActive: true } ||
            !ReferenceEquals(TopLevel.GetTopLevel(this), folder.Window)) ? null : drag;
    }

    private async Task InsertFileMentionDropAsync(MainWindowViewModel workspace, MainWindowViewModel.FileMentionDrag drag)
    {
        // Receipt is consumed even if this draft changes before file verification completes.
        if (!workspace.TryReceiveFileMentionDrop(drag)) return;
        if (drag.Folder is not null)
        {
            await InsertFolderMentionDropAsync(workspace, drag);
            return;
        }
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

    private async Task InsertFolderMentionDropAsync(MainWindowViewModel workspace, MainWindowViewModel.FileMentionDrag drag)
    {
        // The owned directory row is an explicit, passive path-text selection.
        // Reuse the existing local folder metadata admission, never enumerate
        // or open the folder, and never pass the absolute link to the composer.
        var text = MessageInput.Text ?? "";
        var revision = _structuredEditRevision;
        var scope = _draftUndoScopeRevision;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var token = deadline.Token;
        bool Current() => drag.Folder is { Window: Window { IsVisible: true, IsActive: true } window } &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            this.IsAttachedToVisualTree() && ReferenceEquals(DataContext, workspace) &&
            MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled && CanApplyStructuredEdit() &&
            !ImeOwnsEditorKey(Key.None) && !IsModelSearchComposing &&
            workspace.OwnsFolderMentionDrop(drag) && scope == _draftUndoScopeRevision && revision == _structuredEditRevision &&
            (MessageInput.Text ?? "") == text && workspace.ComposerText == text;
        try
        {
            if (!Current()) return;
            var pending = Task.Run(() => LocalComposerFolderDrop.TryReadLink(drag.Root, drag.Path, token), token);
            string? verified;
            try { verified = await pending.WaitAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _ = pending.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return;
            }
            if (verified is null || token.IsCancellationRequested || !Current()) return;
            var insertion = (text.Length == 0 || char.IsWhiteSpace(text[^1]) ? "" : " ") + drag.Markdown + " ";
            if ((long)text.Length + insertion.Length > ComposerSubmissionValidator.ProviderTurnLimit) return;
            // Focus can synchronously change the owner/draft (for example a
            // focus observer switches conversation). Revalidate after it before
            // ApplyMarkdownEdit's native replacement; its own Focus is now inert.
            if ((!MessageInput.IsFocused && !MessageInput.Focus()) || !Current() || token.IsCancellationRequested ||
                !MessageInput.IsFocused || !ReferenceEquals(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement(), MessageInput)) return;
            var end = text.Length + insertion.Length;
            ApplyMarkdownEdit(text.Length, text.Length, insertion, end, end);
        }
        finally { workspace.FinishFolderMentionDrop(drag); }
    }

    private static bool HasDropAttachment(IDataTransfer data) => data.Formats.Contains(DataFormat.File) || data.Formats.Contains(DataFormat.Bitmap);

    private void DragOverComposer(object? sender, DragEventArgs args)
    {
        if (HandlePullRequestComposerDrag(args, dropping: false)) return;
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
        if (HandlePullRequestComposerDrag(args, dropping: true)) return;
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
        var pathEdit = CaptureAttachmentPathEdit(workspace, import);
        try { await DropDataAsync(workspace, import, args, pathEdit); }
        catch (OperationCanceledException) when (import.Token.IsCancellationRequested) { }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, import.Context, ex); }
        finally { workspace.EndComposerImport(import); }
        if (import.Context == workspace.ComposerContextId) MessageInput.Focus();
    }

    private async Task DropDataAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        DragEventArgs args, AttachmentPathEdit? pathEdit)
    {
        var data = args.DataTransfer;
        // A native drag can advertise both formats for one file. Prefer its original bytes and name.
        var files = data.TryGetFiles();
        // Only the sole native folder transfer is new. File+bitmap, bitmap-only,
        // mixed storage items and clipboard transfers keep their existing routes.
        if (files is [IStorageFolder folder] && data.Formats.Count() == 1 && data.Formats.Contains(DataFormat.File))
        {
            // A source may observe the returned effect before asynchronous metadata
            // completes. Never advertise Move for an inert path insertion.
            var canCopy = (args.DragEffects & DragDropEffects.Copy) != 0 && pathEdit is not null &&
                OwnsAttachmentPathEdit(workspace, import, pathEdit) && workspace.OwnsLocalComposerFolderDrop(import, pathEdit.Owner);
            args.DragEffects = canCopy ? DragDropEffects.Copy : DragDropEffects.None;
            try
            {
                if (canCopy && !await InsertExplicitLocalFolderDropAsync(workspace, import, folder, pathEdit))
                    args.DragEffects = DragDropEffects.None;
            }
            finally { folder.Dispose(); }
            return;
        }
        if (files?.OfType<IStorageFile>().Any() == true)
        {
            await AttachFilesAsync(workspace, import, files, pathEdit);
            return;
        }
        if (files is not null)
            foreach (var item in files) item.Dispose();
        import.Token.ThrowIfCancellationRequested();
        using var image = data.TryGetBitmap();
        if (image is not null)
            await AttachBitmapAsync(workspace, import, image, "拖入的图片.png");
    }

    private async Task<bool> InsertExplicitLocalFolderDropAsync(MainWindowViewModel workspace,
        MainWindowViewModel.ComposerImport import, IStorageFolder folder, AttachmentPathEdit? edit)
    {
        // Recheck the exact active ordinary checkout before metadata or editor work.
        if (edit is null || !OwnsAttachmentPathEdit(workspace, import, edit) ||
            !workspace.OwnsLocalComposerFolderDrop(import, edit.Owner) || !folder.Path.IsFile ||
            folder.TryGetLocalPath() is not { Length: > 0 and <= 4096 } path) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(import.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var token = deadline.Token;
        var pending = Task.Run(() => LocalComposerFolderDrop.TryReadLink(edit.Owner.Root, path, token), token);
        string? link;
        try { link = await pending.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A metadata call may finish after a deadline; observe any late fault,
            // and never apply its result to the UI or retain the storage item.
            _ = pending.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return false;
        }
        if (link is null || deadline.IsCancellationRequested || !OwnsAttachmentPathEdit(workspace, import, edit) ||
            !workspace.OwnsLocalComposerFolderDrop(import, edit.Owner)) return false;
        var start = Math.Min(edit.Start, edit.End);
        var end = Math.Max(edit.Start, edit.End);
        if (start < 0 || end > edit.Text.Length) return false;
        if (end < edit.Text.Length && edit.Text[end] == ' ') end++;
        var replacement = (start > 0 && !char.IsWhiteSpace(edit.Text[start - 1]) ? " " : "") + link + " ";
        if ((long)edit.Text.Length - (end - start) + replacement.Length > ComposerSubmissionValidator.ProviderTurnLimit) return false;
        var caret = start + replacement.Length;
        ApplyMarkdownEdit(start, end, replacement, caret, caret);
        return true;
    }

    private sealed record AttachmentPathEdit(MainWindowViewModel.LocalAttachmentPathOwner Owner,
        long Visit, long Revision, string Text, int Start, int End);

    private AttachmentPathEdit? CaptureAttachmentPathEdit(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import) =>
        workspace.CaptureLocalAttachmentPathOwner(import) is { } owner && CanApplyStructuredEdit() &&
        MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled
            ? new(owner, _draftUndoScopeRevision, _structuredEditRevision, MessageInput.Text ?? "",
                MessageInput.SelectionStart, MessageInput.SelectionEnd)
            : null;

    private bool OwnsAttachmentPathEdit(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        AttachmentPathEdit edit) =>
        this.IsAttachedToVisualTree() && ReferenceEquals(DataContext, workspace) &&
        CaptureAttachmentPathEdit(workspace, import) == edit;

    private async Task AttachFilesAsync(MainWindowViewModel workspace, MainWindowViewModel.ComposerImport import,
        IEnumerable<IStorageItem> files, AttachmentPathEdit? pathEdit)
    {
        var items = files.ToArray();
        var fallback = new List<string>();
        var pathProbes = 0;
        // One elapsed budget for the entire import's optional metadata checks,
        // distinct from the original attachment import/cancel token.
        using var pathProbeDeadline = pathEdit is null ? null : CancellationTokenSource.CreateLinkedTokenSource(import.Token);
        var pathProbeToken = pathProbeDeadline?.Token ?? import.Token;
        try
        {
            foreach (var file in items.OfType<IStorageFile>())
            {
                import.Token.ThrowIfCancellationRequested();
                var canProbePath = pathEdit is not null && !pathProbeToken.IsCancellationRequested &&
                    pathProbes < ComposerAttachment.MaxCount && OwnsAttachmentPathEdit(workspace, import, pathEdit);
                if (canProbePath)
                {
                    if (pathProbes++ == 0) pathProbeDeadline!.CancelAfter(TimeSpan.FromSeconds(3));
                    // Even with no upload slot, a live path check is cancellable
                    // from the same banner as ordinary attachment preparation.
                    if (workspace.Attachments.Count >= ComposerAttachment.MaxCount)
                        workspace.ShowAttachmentPreparation(import);
                }
                if (canProbePath && await OversizedAttachmentLinkAsync(file, pathProbeToken, import.Token) is { } link)
                {
                    // An oversized readable local path does not reserve a slot
                    // or enter any native image probing/hash/copy path.
                    fallback.Add(link);
                    continue;
                }
                if (!workspace.HasComposerAttachmentSlot(import))
                {
                    if (!canProbePath || pathProbeToken.IsCancellationRequested ||
                        !OwnsAttachmentPathEdit(workspace, import, pathEdit!)) break;
                    continue; // A later oversized file can still be inserted as a path.
                }
                try
                {
                    workspace.ShowAttachmentPreparation(import);
                    await using var stream = await file.OpenReadAsync();
                    await workspace.PrepareSelectedComposerAttachmentAsync(import, file.Name, stream);
                }
                catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, import.Context, ex); }
            }

            import.Token.ThrowIfCancellationRequested();
            if (fallback.Count > 0 && pathEdit is not null)
            {
                if (!OwnsAttachmentPathEdit(workspace, import, pathEdit))
                {
                    if (import.Context == workspace.ComposerContextId)
                        workspace.AttachmentFeedback = UiText.T("文件附件大小不能超过 50 MB。");
                    return;
                }
                var start = Math.Min(pathEdit.Start, pathEdit.End);
                var end = Math.Max(pathEdit.Start, pathEdit.End);
                if (start < 0 || end > pathEdit.Text.Length) return;
                if (end < pathEdit.Text.Length && pathEdit.Text[end] == ' ') end++;
                var leading = start > 0 && !char.IsWhiteSpace(pathEdit.Text[start - 1]) ? " " : "";
                var replacement = leading + string.Join(" ", fallback) + " ";
                if ((long)pathEdit.Text.Length - (end - start) + replacement.Length > ComposerSubmissionValidator.ProviderTurnLimit)
                {
                    workspace.AttachmentFeedback = UiText.T("文件附件大小不能超过 50 MB。");
                    return;
                }
                var caret = start + replacement.Length;
                ApplyMarkdownEdit(start, end, replacement, caret, caret);
            }
        }
        finally
        {
            foreach (var item in items) item.Dispose();
        }
    }

    private static async Task<string?> OversizedAttachmentLinkAsync(IStorageFile file, CancellationToken probeToken,
        CancellationToken importToken)
    {
        try
        {
            if (!file.Path.IsFile || file.TryGetLocalPath() is not { Length: > 0 and <= 4096 } path ||
                ComposerFileLink.SerializeReadableSelection(path) is not { } link) return null;
            // The native hard 50 MiB boundary is both its file limit and the
            // T3 image source limit. A 10–50 MiB WebP is not a fallback path;
            // it must still observe ordinary attachment/slot handling.
            var oversized = await Task.Run(() =>
                WorkspaceFilePreviewRoute.IsOversizedLocalSelectionAsync(path, ComposerAttachment.MaxFileBytes, probeToken),
                probeToken).WaitAsync(probeToken);
            return oversized ? link : null;
        }
        catch (OperationCanceledException) when (!importToken.IsCancellationRequested) { return null; }
        catch (Exception error) when (IsAttachmentError(error) ||
            error is NotSupportedException or System.ComponentModel.Win32Exception) { return null; }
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
