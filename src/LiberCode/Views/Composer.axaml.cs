using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer : UserControl
{
    private bool _editorSyncPosted;
    private bool _focusEffortOnOpen;

    public Composer()
    {
        InitializeComponent();
        ObserveDraftUndoScope();
        ConfigureCodeFenceMenu();
        ConfigureQueueEditor();
        MessageInput.PropertyChanged += OnEditorPropertyChanged;
        MessageInput.AddHandler(KeyDownEvent, HandleInputKey, RoutingStrategies.Tunnel);
        MessageInput.LostFocus += (_, _) => (DataContext as MainWindowViewModel)?.DismissComposerSuggestions();
        MessageInput.PastingFromClipboard += PasteIntoComposer;
        DragDrop.SetAllowDrop(InputCard, true);
        InputCard.AddHandler(DragDrop.DragEnterEvent, DragOverComposer, handledEventsToo: true);
        InputCard.AddHandler(DragDrop.DragOverEvent, DragOverComposer, handledEventsToo: true);
        InputCard.AddHandler(DragDrop.DragLeaveEvent, (_, _) => InputCard.Classes.Set("attachmentDrop", false), handledEventsToo: true);
        InputCard.AddHandler(DragDrop.DropEvent, DropIntoComposer, handledEventsToo: true);
    }

    internal void FocusEditor() => MessageInput.Focus();
    internal void FocusModelEffort()
    {
        if (DataContext is not MainWindowViewModel workspace) return;
        if (workspace.IsModelPickerOpen) ModelPicker.FocusEffort();
        else
        {
            _focusEffortOnOpen = true;
            workspace.IsModelPickerOpen = true;
        }
    }
    internal bool IsModelSearchComposing => ModelPicker.IsSearchComposing;

    internal bool DeferWorkspaceKeyToEditor(KeyEventArgs args) =>
        DeferQueuedEditKey(args) ||
        MessageInput.IsKeyboardFocusWithin && (args.Key == Key.Enter || ImeOwnsEditorKey(args.Key));

    private bool ImeOwnsEditorKey(Key key) =>
        key is Key.ImeProcessed or Key.DeadCharProcessed ||
        MessageInput.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => presenter.PreeditText is { Length: > 0 });

    internal bool TryHandleModelPickerShortcut(KeyEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace) return false;
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (IsModelSearchComposing || (MessageInput.IsKeyboardFocusWithin && ImeOwnsEditorKey(args.Key))) return false;

        var action = workspace.Settings.ResolvePickerShortcut(args, workspace.IsModelPickerOpen);
        if (action == ModelPickerShortcuts.Toggle) workspace.ToggleModelPickerCommand.Execute(null);
        else if (action == ModelPickerShortcuts.Effort) FocusModelEffort();
        else if (args.Key == Key.A && args.KeyModifiers == (modifier | KeyModifiers.Shift))
        {
            workspace.IsModelPickerOpen = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (workspace.IsModelPickerOpen) ModelPicker.OpenPermissions();
            }, DispatcherPriority.Loaded);
        }
        else return false;
        return true;
    }

    internal void FocusEditorAtEnd()
    {
        if (!MessageInput.Focus()) return;
        var end = MessageInput.Text?.Length ?? 0;
        MessageInput.CaretIndex = end;
        MessageInput.SelectionStart = end;
        MessageInput.SelectionEnd = end;
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property != TextBox.CaretIndexProperty && args.Property != TextBox.TextProperty) return;
        if (_editorSyncPosted) return;
        // The text binding and the native editor set their caret on separate notifications.
        _editorSyncPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _editorSyncPosted = false;
            if (MessageInput.IsFocused && DataContext is MainWindowViewModel { IsBrowsingComposerHistory: false } workspace)
                workspace.RefreshComposerSuggestions(MessageInput.Text ?? "", MessageInput.CaretIndex);
        });
    }

    private void HandleInputKey(object? sender, KeyEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace) return;
        var imeOwnsKey = ImeOwnsEditorKey(args.Key);
        if (args.Key == Key.Enter)
        {
            HandleEditorEnter(workspace, args, imeOwnsKey);
            return;
        }
        // Avalonia's native IME forwards processed keys to the platform only
        // if the routed event is unhandled. Leave every composition key alone.
        if (imeOwnsKey) return;

        if (args.Key == Key.S && args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            workspace.ToggleComposerStashCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (workspace.IsComposerMenuOpen && args.KeyModifiers == KeyModifiers.None)
        {
            if (args.Key == Key.Escape)
            {
                workspace.DismissComposerSuggestions();
                args.Handled = true;
                return;
            }
            if (workspace.ActiveComposerSuggestion is { } suggestion)
            {
                if (args.Key is Key.Up or Key.Down)
                {
                    workspace.MoveComposerSuggestion(args.Key == Key.Up ? -1 : 1);
                    Dispatcher.UIThread.Post(() =>
                    {
                        var selected = workspace.ActiveComposerSuggestion;
                        foreach (var container in SuggestionRows.GetRealizedContainers())
                            if (ReferenceEquals(container.DataContext, selected)) container.BringIntoView();
                    }, DispatcherPriority.Loaded);
                    args.Handled = true;
                    return;
                }
                if (args.Key == Key.Tab)
                {
                    AcceptSuggestion(workspace, suggestion);
                    args.Handled = true;
                    return;
                }
            }
        }
        if (args.Key is Key.Up or Key.Down && args.KeyModifiers == KeyModifiers.None &&
            workspace.CanBrowseComposerHistory)
        {
            var backward = args.Key == Key.Up;
            if (IsHistoryCaretAtEdge(backward) && workspace.TryRecallComposerPrompt(backward))
            {
                var end = workspace.ComposerText.Length;
                MessageInput.CaretIndex = end;
                MessageInput.SelectionStart = end;
                MessageInput.SelectionEnd = end;
                args.Handled = true;
                return;
            }
        }
    }

    private void SendFollowUpAsSteer(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel { CanSendActiveFollowUp: true } workspace)
            workspace.SendPromptCommand.Execute("steer");
    }

    private void SendFollowUpAsQueue(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel { CanSendActiveFollowUp: true } workspace)
            workspace.SendPromptCommand.Execute("queue");
    }

    private void HandleEditorEnter(MainWindowViewModel workspace, KeyEventArgs args, bool imeOwnsKey)
    {
        var sendModifiers = workspace.Settings.RequiresComposerSendModifier(MessageInput.Text)
            ? (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
            : KeyModifiers.None;
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (!imeOwnsKey && sendModifiers == KeyModifiers.None && args.KeyModifiers == modifier &&
            workspace.CanSendActiveFollowUp && !workspace.IsComposerMenuOpen &&
            ComposerSendRowPolicy.HasContent(workspace.ComposerText, workspace.Attachments.Count))
        {
            workspace.SendPromptCommand.Execute(workspace.Settings.ReadComposerPreferences().FollowUp == ComposerFollowUp.Steer ? "queue" : "steer");
            args.Handled = true;
            return;
        }
        var suggestion = workspace.IsComposerMenuOpen ? workspace.ActiveComposerSuggestion : null;
        var action = ComposerEnterPolicy.Decide(imeOwnsKey, args.KeyModifiers == KeyModifiers.None,
            args.KeyModifiers == sendModifiers, workspace.IsComposerMenuOpen, suggestion is not null,
            ComposerSendRowPolicy.HasContent(workspace.ComposerText, workspace.Attachments.Count));
        switch (action)
        {
            case ComposerEnterAction.AcceptSuggestion when suggestion is not null:
                AcceptSuggestion(workspace, suggestion);
                args.Handled = true;
                break;
            case ComposerEnterAction.Suppress:
                args.Handled = true;
                break;
            case ComposerEnterAction.Send:
                if (ComposerSendRowPolicy.CanSubmit(workspace.ComposerText, workspace.Attachments.Count,
                    workspace.CanWriteMainConversation, workspace.HasProviderQuestion, workspace.IsActiveThreadStopping, routeEnabled: true))
                    workspace.SendPromptCommand.Execute(null);
                args.Handled = true;
                break;
        }
    }

    private bool IsHistoryCaretAtEdge(bool backward)
    {
        if (MessageInput.SelectionStart != MessageInput.SelectionEnd ||
            MessageInput.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter ||
            !string.IsNullOrEmpty(presenter.PreeditText))
            return false;

        var layout = presenter.TextLayout;
        var edge = backward ? 0 : MessageInput.Text?.Length ?? 0;
        // Compare visual rows, not newlines: a wrapped paragraph should keep
        // its ordinary vertical caret navigation until it reaches an edge.
        return layout.HitTestTextPosition(MessageInput.CaretIndex).Y == layout.HitTestTextPosition(edge).Y;
    }

    private void ApplySuggestion(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ComposerSuggestion item } && DataContext is MainWindowViewModel workspace)
            AcceptSuggestion(workspace, item);
    }

    private void AcceptSuggestion(MainWindowViewModel workspace, ComposerSuggestion item)
    {
        var caret = workspace.ApplyComposerSuggestion(item);
        if (!workspace.IsModelPickerOpen) MessageInput.Focus();
        MessageInput.CaretIndex = caret;
    }

    private void OpenModelPopup(object? sender, EventArgs args)
    {
        // Capture the trigger position once per opening so a longer label cannot move the popup.
        ModelPopup.PlacementRect = ModelPickerButton.TranslatePoint(default, ComposerToolbar) is { } origin
            ? new Rect(origin, ModelPickerButton.Bounds.Size)
            : null;
        if (DataContext is MainWindowViewModel workspace) workspace.DismissComposerSuggestions();
        if (_focusEffortOnOpen)
        {
            _focusEffortOnOpen = false;
            ModelPicker.FocusEffort();
        }
        else ModelPicker.FocusSearch();
    }

    private async void AttachFile(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
            return;
        var threadId = workspace.ComposerContextId;
        workspace.AttachmentFeedback = "";
        workspace.BeginComposerImport();
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = UiText.T("添加附件"), AllowMultiple = true });
            await AttachFilesAsync(workspace, threadId, files);
        }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, threadId, ex); }
        finally { workspace.EndComposerImport(); }
    }

    private async void PasteIntoComposer(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || args is not PastingFromClipboardEventArgs { Clipboard: { } clipboard }) return;
        args.Handled = true;
        var threadId = workspace.ComposerContextId;
        workspace.AttachmentFeedback = "";
        workspace.BeginComposerImport();
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data is not null) await PasteDataAsync(workspace, threadId, data);
        }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, threadId, ex); }
        finally { workspace.EndComposerImport(); }
    }

    private async Task PasteDataAsync(MainWindowViewModel workspace, string? threadId, IAsyncDataTransfer data)
    {
        var files = await data.TryGetFilesAsync();
        if (files?.OfType<IStorageFile>().Any() == true)
        {
            await AttachFilesAsync(workspace, threadId, files);
            return;
        }
        var text = await data.TryGetTextAsync();
        using var image = await data.TryGetBitmapAsync();
        if (image is not null && (string.IsNullOrWhiteSpace(text) || Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) && url.Scheme is "http" or "https"))
            await AttachBitmapAsync(workspace, threadId, image, "粘贴的图片.png");
        else if (text is not null && threadId == workspace.ComposerContextId && MessageInput.IsFocused)
        {
            MessageInput.SelectedText = text;
        }
    }

    private static async Task AttachBitmapAsync(MainWindowViewModel workspace, string? threadId, Bitmap bitmap, string name)
    {
        using var buffer = new MemoryStream();
        bitmap.Save(buffer, PngBitmapEncoderOptions.Default);
        buffer.Position = 0;
        await workspace.AddComposerAttachmentAsync(threadId, await ComposerAttachment.ReadAsync(UiText.T(name), buffer));
    }

    private static bool HasDropAttachment(IDataTransfer data) => data.Formats.Contains(DataFormat.File) || data.Formats.Contains(DataFormat.Bitmap);

    private void DragOverComposer(object? sender, DragEventArgs args)
    {
        var acceptsDrop = HasDropAttachment(args.DataTransfer);
        InputCard.Classes.Set("attachmentDrop", acceptsDrop);
        if (!acceptsDrop) return;
        args.DragEffects = DragDropEffects.Copy;
        args.Handled = true;
    }

    private async void DropIntoComposer(object? sender, DragEventArgs args)
    {
        InputCard.Classes.Set("attachmentDrop", false);
        if (DataContext is not MainWindowViewModel workspace || !HasDropAttachment(args.DataTransfer))
            return;
        args.Handled = true;
        workspace.AttachmentFeedback = "";
        var threadId = workspace.ComposerContextId;
        workspace.BeginComposerImport();
        try { await DropDataAsync(workspace, threadId, args.DataTransfer); }
        catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, threadId, ex); }
        finally { workspace.EndComposerImport(); }
        if (threadId == workspace.ComposerContextId) MessageInput.Focus();
    }

    private static async Task DropDataAsync(MainWindowViewModel workspace, string? threadId, IDataTransfer data)
    {
        // A native drag can advertise both formats for one file. Prefer its original bytes and name.
        var files = data.TryGetFiles();
        if (files?.OfType<IStorageFile>().Any() == true)
        {
            await AttachFilesAsync(workspace, threadId, files);
            return;
        }
        if (files is not null)
            foreach (var item in files) item.Dispose();
        using var image = data.TryGetBitmap();
        if (image is not null)
            await AttachBitmapAsync(workspace, threadId, image, "拖入的图片.png");
    }

    private static async Task AttachFilesAsync(MainWindowViewModel workspace, string? threadId, IEnumerable<IStorageItem> files)
    {
        foreach (var item in files)
        {
            using (item)
            {
                if (item is not IStorageFile file) continue;
                if (threadId == workspace.ComposerContextId && workspace.Attachments.Count >= ComposerAttachment.MaxCount)
                {
                    workspace.AttachmentFeedback = UiText.T("每条消息最多添加 100 个附件。");
                    continue;
                }
                try
                {
                    await using var stream = await file.OpenReadAsync();
                    await workspace.AddComposerAttachmentAsync(threadId, await ComposerAttachment.ReadAsync(file.Name, stream));
                }
                catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, threadId, ex); }
            }
        }
    }

    private static bool IsAttachmentError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException;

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

    private void InitializeDraftImage(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ComposerAttachment attachment } button || !attachment.IsImage || button.ContextMenu is not null)
            return;
        ChatImageInteraction.Attach(button,
            () => attachment.TryOpenImageStream(out var stream) ? stream : null,
            () => attachment.LocalPath,
            () => attachment.Name);
    }

    private async void PreviewDraftImage(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace && sender is Button { DataContext: ComposerAttachment attachment } && attachment.IsImage &&
            TopLevel.GetTopLevel(this) is Window owner)
        {
            var threadId = workspace.ComposerContextId;
            try
            {
                if (!attachment.TryOpenImageStream(out var stream))
                    throw new FileNotFoundException("draft", attachment.Name);
                using (stream)
                using (var image = new Bitmap(stream))
                    await ImagePreviewWindow.ShowAsync(owner, image, attachment.Name,
                        () => attachment.TryOpenImageStream(out var s) ? s : null,
                        () => attachment.LocalPath);
            }
            catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, threadId, ex); }
        }
    }
}
