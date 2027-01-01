using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer : UserControl
{
    private bool _editorSyncPosted;
    private bool _enterHeld;
    private bool _suppressEnterRepeat;
    private bool _focusEffortOnOpen;
    private Key? _heldComposerActionKey;

    private (MainWindowViewModel Owner, Window Window, long Visit, long Scope, string Text, int Caret)? _citationCaretBookmark;

    internal void FocusCitationCommentEditor(MainWindowViewModel owner)
    {
        var bookmark = _citationCaretBookmark;
        _citationCaretBookmark = null;
        if (bookmark is { } insertion && ReferenceEquals(insertion.Owner, owner) &&
            ReferenceEquals(DataContext, owner) && TopLevel.GetTopLevel(this) == insertion.Window &&
            owner.ComposerDraftVisit == insertion.Visit && insertion.Scope == _draftUndoScopeRevision &&
            MessageInput.Text == insertion.Text)
            owner.CaptureCitationCommentInsertion(insertion.Text, insertion.Caret);
        var visit = _draftUndoScopeRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (visit == _draftUndoScopeRevision && ReferenceEquals(DataContext, owner) && owner.IsCitationCommentOpen &&
                CitationCommentInput.IsEffectivelyVisible && CitationCommentInput.IsEffectivelyEnabled)
                CitationCommentInput.Focus();
        }, DispatcherPriority.Loaded);
    }

    public Composer()
    {
        InitializeComponent();
        ObserveDraftUndoScope();
        ObserveNativeStashPopup();
        ObserveComposerTyping();
        ObserveClosingFence();
        ObserveDictationCaret();
        ObserveVoiceHold();
        ConfigureCodeFenceMenu();
        ConfigureQueueEditor();
        DataContextChanged += (_, _) => DismissInlinePrompt();
        DetachedFromVisualTree += (_, _) => DismissInlinePrompt();
        MessageInput.PropertyChanged += OnEditorPropertyChanged;
        MessageInput.AddHandler(KeyDownEvent, HandleInputKey, RoutingStrategies.Tunnel);
        CitationCommentInput.AddHandler(KeyDownEvent, HandleCitationCommentKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, args) =>
        {
            if (args.Key == Key.Enter || args.Key == Key.LeftCtrl || args.Key == Key.RightCtrl)
                _citationSendChordHeld = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        CitationCommentInput.LostFocus += (_, _) => _citationSendChordHeld = false;
        MessageInput.AddHandler(KeyUpEvent, (_, args) =>
        {
            if (args.Key == Key.Enter) _enterHeld = _suppressEnterRepeat = false;
            if (args.Key == _heldComposerActionKey) _heldComposerActionKey = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        MessageInput.LostFocus += (_, _) =>
        {
            _citationCaretBookmark = DataContext is MainWindowViewModel { IsCitationCommentOpen: false } owner &&
                ReferenceEquals(MessageInput.DataContext, owner) && TopLevel.GetTopLevel(this) is Window window &&
                MessageInput.Text is { Length: > 0 } text && owner.ComposerText == text &&
                MessageInput.SelectionStart == MessageInput.SelectionEnd && !ImeOwnsEditorKey(Key.None)
                ? (owner, window, owner.ComposerDraftVisit, _draftUndoScopeRevision, text, MessageInput.CaretIndex) : null;
            _enterHeld = _suppressEnterRepeat = false;
            _heldComposerActionKey = null;
            DismissInlinePrompt();
            (DataContext as MainWindowViewModel)?.DismissComposerSuggestions();
        };
        MessageInput.PastingFromClipboard += PasteIntoComposer;
        MessageInput.CopyingToClipboard += CopyComposerContext;
        InputCard.AddHandler(PointerPressedEvent, HandleCitationCommentOutsidePress, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(InputCard, true);
        InputCard.AddHandler(DragDrop.DragEnterEvent, DragOverComposer, handledEventsToo: true);
        InputCard.AddHandler(DragDrop.DragOverEvent, DragOverComposer, handledEventsToo: true);
        InputCard.AddHandler(DragDrop.DragLeaveEvent, (_, _) =>
        {
            _textDragVisit = null;
            InputCard.Classes.Set("attachmentDrop", false);
        }, handledEventsToo: true);
        InputCard.AddHandler(DragDrop.DropEvent, DropIntoComposer, handledEventsToo: true);
    }

    private bool _citationSendChordHeld;

    private bool CitationCommentEditorOwnsKey(KeyEventArgs args) =>
        CitationCommentInput.IsFocused && CitationCommentInput.IsEffectivelyVisible &&
        CitationCommentInput.IsEffectivelyEnabled &&
        DataContext is MainWindowViewModel { IsCitationCommentOpen: true } &&
        (args.Key is Key.Enter or Key.ImeProcessed or Key.DeadCharProcessed ||
            CitationCommentInput.GetVisualDescendants().OfType<TextPresenter>()
                .Any(presenter => presenter.PreeditText is { Length: > 0 }));

    private void HandleCitationCommentKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.Key != Key.Enter ||
            (args.KeyModifiers != KeyModifiers.None && args.KeyModifiers != KeyModifiers.Control) ||
            !ReferenceEquals(sender, CitationCommentInput) ||
            DataContext is not MainWindowViewModel owner ||
            !ReferenceEquals(CitationCommentInput.DataContext, owner) ||
            !CitationCommentEditorOwnsKey(args) ||
            CitationCommentInput.GetVisualDescendants().OfType<TextPresenter>()
                .Any(presenter => presenter.PreeditText is { Length: > 0 }))
            return;
        args.Handled = true;
        if (args.KeyModifiers == KeyModifiers.Control)
        {
            if (_citationSendChordHeld) return;
            _citationSendChordHeld = true;
            if (CitationCommentInput.Text is { Length: > 0 } || TopLevel.GetTopLevel(this) is not Window window)
                return;
            var visit = owner.ComposerDraftVisit;
            var threadId = owner.ActiveThread?.ThreadId;
            _ = owner.SendFromEmptyCitationCommentAsync(() => Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(DataContext, owner) || !ReferenceEquals(TopLevel.GetTopLevel(this), window) ||
                    !window.IsActive || owner.ComposerDraftVisit != visit || owner.ActiveThread?.ThreadId != threadId ||
                    owner.IsCitationCommentOpen || owner.IsOverlayOpen || owner.IsModelPickerOpen ||
                    owner.ComposerText.Length != 0 || (MessageInput.Text?.Length ?? 0) != 0 ||
                    !MessageInput.IsEffectivelyVisible || !MessageInput.IsEffectivelyEnabled ||
                    ImeOwnsEditorKey(Key.None)) return;
                var focused = window.FocusManager?.GetFocusedElement();
                if (focused is not null && !ReferenceEquals(focused, window) &&
                    !ReferenceEquals(focused, CitationCommentInput) && !ReferenceEquals(focused, MessageInput))
                    return;
                FocusEditorAtEnd();
            }, DispatcherPriority.Loaded));
            return;
        }
        var ownedWindow = TopLevel.GetTopLevel(this) as Window;
        var ownedVisit = owner.ComposerDraftVisit;
        var ownedThread = owner.ActiveThread?.ThreadId;
        var scope = _draftUndoScopeRevision;
        if (owner.SaveOwnedCitationComment() is not int caret || ownedWindow is null) return;
        var savedText = owner.ComposerText;
        // This is the same input event that committed the annotation. Never
        // reclaim focus later, after the user has had a chance to move it.
        if (!ReferenceEquals(DataContext, owner) || TopLevel.GetTopLevel(this) != ownedWindow ||
            !ownedWindow.IsActive || _draftUndoScopeRevision != scope || owner.ComposerDraftVisit != ownedVisit ||
            owner.ActiveThread?.ThreadId != ownedThread || owner.IsCitationCommentOpen ||
            owner.IsOverlayOpen || owner.IsSettingsOpen || owner.IsModelPickerOpen || MessageInput.Text != savedText ||
            !MessageInput.IsEffectivelyVisible || !MessageInput.IsEffectivelyEnabled || ImeOwnsEditorKey(Key.None))
            return;
        var currentFocus = ownedWindow.FocusManager?.GetFocusedElement();
        if (currentFocus is not null && !ReferenceEquals(currentFocus, ownedWindow) &&
            !ReferenceEquals(currentFocus, CitationCommentInput) && !ReferenceEquals(currentFocus, MessageInput))
            return;
        if (!MessageInput.IsFocused && !MessageInput.Focus()) return;
        MessageInput.SelectionStart = MessageInput.SelectionEnd = caret;
        MessageInput.CaretIndex = caret;
        // The save key is still down when focus changes.
        _enterHeld = _suppressEnterRepeat = true;
    }

    private void HandleCitationCommentOutsidePress(object? sender, PointerPressedEventArgs args)
    {
        // A plain press on the composer background dismisses the annotation.
        // Pointer events on child controls (including Send) remain untouched.
        if (args.Handled || !ReferenceEquals(sender, InputCard) || !ReferenceEquals(args.Source, InputCard) ||
            args.Pointer.Type != PointerType.Mouse || args.ClickCount != 1 || args.KeyModifiers != KeyModifiers.None ||
            args.GetCurrentPoint(InputCard).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            DataContext is not MainWindowViewModel { IsCitationCommentOpen: true } owner ||
            !ReferenceEquals(CitationCommentInput.DataContext, owner) ||
            !CitationCommentPanel.IsEffectivelyVisible || !CitationCommentInput.IsEffectivelyEnabled ||
            !CitationCommentInput.IsFocused ||
            CitationCommentInput.GetVisualDescendants().OfType<TextPresenter>()
                .Any(presenter => presenter.PreeditText is { Length: > 0 }))
            return;
        // Reuse the exact quote and draft ownership checks of explicit Save.
        var save = owner.SaveCitationCommentCommand;
        if (save.CanExecute(null)) save.Execute(null);
    }

    internal Func<Key, bool>? NavigateTimelinePage { get; set; }

    internal void FocusEditor() => MessageInput.Focus();

    internal bool OwnsThreadNavigationFocus =>
        MessageInput.IsFocused && MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled &&
        !ImeOwnsEditorKey(Key.None);

    internal bool OwnsNewConversationShortcutFocus(MainWindowViewModel workspace, KeyEventArgs args) =>
        ReferenceEquals(DataContext, workspace) && OwnsThreadNavigationFocus &&
        args.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(MessageInput) &&
        !workspace.IsComposerMenuOpen && !workspace.IsEditingQueuedPrompt &&
        !workspace.IsBrowsingComposerHistory && !workspace.IsCitationCommentOpen;

    internal bool HasCollapsedMessageCaret =>
        MessageInput.IsKeyboardFocusWithin && MessageInput.SelectionStart == MessageInput.SelectionEnd;

    internal bool TryFocusEditorPreservingSelection() =>
        MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled && MessageInput.Focus();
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

    private bool OwnsUsageOpenShortcut(KeyEventArgs args) =>
        MessageInput.IsFocused && MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled &&
        args.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(MessageInput) &&
        TopLevel.GetTopLevel(this) is MainWindow { IsActive: true } owner &&
        DataContext is MainWindowViewModel workspace && ReferenceEquals(owner.DataContext, workspace) &&
        !workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
        !workspace.IsComposerMenuOpen && !workspace.IsEditingQueuedPrompt && !workspace.IsBrowsingComposerHistory &&
        !workspace.IsCitationCommentOpen && !ImeOwnsEditorKey(args.Key) &&
        workspace.Settings.MatchesUsageOpenShortcut(args) && !workspace.HasConfiguredProjectShortcut(args) &&
        workspace.ShowToolCommand.CanExecute("用量");

    internal bool DeferWorkspaceKeyToEditor(KeyEventArgs args) =>
        OwnsUsageOpenShortcut(args) || DeferQueuedEditKey(args) || QueueActionOwnsKey(args) || CitationCommentEditorOwnsKey(args) ||
        MessageInput.IsKeyboardFocusWithin && (args.Key == Key.Enter || ImeOwnsEditorKey(args.Key) ||
            DataContext is MainWindowViewModel workspace && OwnsVoiceHoldChord(workspace, args));

    private bool ImeOwnsEditorKey(Key key) =>
        key is Key.ImeProcessed or Key.DeadCharProcessed ||
        MessageInput.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => presenter.PreeditText is { Length: > 0 });

    internal bool TryHandleModelPickerShortcut(KeyEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace) return false;
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (IsModelSearchComposing || (MessageInput.IsKeyboardFocusWithin && ImeOwnsEditorKey(args.Key))) return false;

        var action = workspace.Settings.ResolvePickerShortcut(args, workspace.IsModelPickerOpen);
        if (action == ModelPickerShortcuts.Toggle && !workspace.IsModelPickerOpen &&
            workspace.IsEditingQueuedPrompt && QueueEditPanel.IsKeyboardFocusWithin)
        {
            // This editor owns a separate, unsaved selection. Never route its
            // shortcut through the conversation's model persistence path.
            if (QueuedEditRoutePicker.IsDropDownOpen) QueuedEditRoutePicker.IsDropDownOpen = false;
            else if (QueuedEditRoutePicker.IsEffectivelyVisible && QueuedEditRoutePicker.IsEffectivelyEnabled &&
                QueuedEditRoutePicker.Focus())
                QueuedEditRoutePicker.IsDropDownOpen = true;
            return true;
        }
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

    internal void FocusEditorAtEnd() => FocusEditorAtEndCore();

    internal bool TryFocusEditorForTimelineTyping() =>
        MessageInput.IsEffectivelyVisible && !ImeOwnsEditorKey(Key.None) && FocusEditorAtEndCore();

    private bool FocusEditorAtEndCore()
    {
        if (!MessageInput.Focus()) return false;
        var end = MessageInput.Text?.Length ?? 0;
        MessageInput.CaretIndex = end;
        MessageInput.SelectionStart = end;
        MessageInput.SelectionEnd = end;
        return true;
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == TextBox.TextProperty)
        {
            _capturedContext = null;
            if (MessageInput.Text is { Length: > 0 }) DismissInlinePrompt();
        }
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
        if (TryHandleInlinePromptKey(sender, args)) return;
        if (!args.Handled && ReferenceEquals(sender, MessageInput) && OwnsUsageOpenShortcut(args))
        {
            args.Handled = true;
            // Opening Settings updates IsSettingsOpen synchronously before any
            // subsequent repeat can be routed from the editor.
            workspace.ShowToolCommand.Execute("用量");
            return;
        }
        if (OwnsVoiceHoldChord(workspace, args))
        {
            args.Handled = true;
            StartVoiceHold(workspace);
            return;
        }
        if (ReferenceEquals(sender, MessageInput) && TryPasteAsText(workspace, args)) return;

        if (!workspace.IsComposerMenuOpen && args.Key == Key.Back &&
            (args.KeyModifiers == KeyModifiers.None && TryExitCodeFence() ||
             (args.KeyModifiers == KeyModifiers.None ||
              args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) &&
             TryJoinOrderedParagraph()))
        {
            args.Handled = true;
            return;
        }
        if (TryToggleItalicTyping(workspace, args))
        {
            args.Handled = true;
            return;
        }

        if (!workspace.IsComposerMenuOpen && args.KeyModifiers == KeyModifiers.None &&
            args.Key is Key.PageUp or Key.PageDown && NavigateTimelinePage is { } navigate)
        {
            var scroll = MessageInput.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (scroll is not null)
            {
                var remaining = args.Key == Key.PageUp ? scroll.Offset.Y : scroll.ScrollBarMaximum.Y - scroll.Offset.Y;
                if (remaining <= 1 && navigate(args.Key))
                {
                    args.Handled = true;
                    return;
                }
            }
        }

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
                workspace.DismissComposerSuggestionsOnEscape(MessageInput.Text ?? "", MessageInput.CaretIndex);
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
                        if (workspace.ActiveComposerSuggestion is { } selected)
                            SuggestionRows.ScrollIntoView(selected);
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
        if (args.Key == Key.Tab && args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
            !workspace.IsComposerMenuOpen && !workspace.IsBrowsingComposerHistory &&
            (TryShiftCodeIndent(args.KeyModifiers == KeyModifiers.Shift) ||
             TryShiftComposerListChild(args.KeyModifiers == KeyModifiers.Shift)))
        {
            args.Handled = true;
            return;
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

    internal bool TryHandleComposerActionRemap(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (args.Handled || !ReferenceEquals(DataContext, workspace) || ImeOwnsEditorKey(args.Key) ||
            !MessageInput.IsFocused || !ReferenceEquals(args.Source, MessageInput) ||
            args.KeyModifiers != KeyModifiers.Alt || WorkspaceShortcutKeys.IsAltGraphText(args) ||
            !MessageInput.IsEffectivelyVisible || !MessageInput.IsEffectivelyEnabled ||
            workspace.IsComposerMenuOpen || workspace.IsModelPickerOpen || workspace.IsOverlayOpen ||
            workspace.IsSettingsOpen || workspace.HasProviderQuestion || !workspace.CanWriteMainConversation)
            return false;

        if (_heldComposerActionKey == args.Key)
        {
            args.Handled = true;
            return true;
        }
        if (workspace.IsQueueOnlyFollowUp && workspace.Settings.MatchesComposerAlternate(args))
        {
            _heldComposerActionKey = args.Key;
            args.Handled = true;
            return true;
        }
        var action = workspace.Settings.MatchesComposerAlternate(args) && workspace.CanSendActiveFollowUp &&
                     ComposerSendRowPolicy.HasContent(workspace.ComposerText, workspace.Attachments.Count)
            ? workspace.Settings.ReadComposerPreferences().FollowUp == ComposerFollowUp.Steer ? "queue" : "steer"
            : workspace.Settings.MatchesComposerBackground(args) && workspace.CanSendRemappedProjectDraftInBackground
                ? "background-remapped" : null;
        if (action is null) return false;
        _heldComposerActionKey = args.Key;
        args.Handled = true;
        workspace.SendPromptCommand.Execute(action);
        return true;
    }

    private void HandleEditorEnter(MainWindowViewModel workspace, KeyEventArgs args, bool imeOwnsKey)
    {
        var typedFence = _typedFence;
        _typedFence = null;
        var repeated = _enterHeld;
        _enterHeld = true;
        if (!imeOwnsKey && _suppressEnterRepeat)
        {
            args.Handled = true;
            return;
        }
        var sendModifiers = workspace.Settings.RequiresComposerSendModifier(MessageInput.Text)
            ? (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
            : KeyModifiers.None;
        if (!repeated && !imeOwnsKey && args.KeyModifiers == KeyModifiers.None && sendModifiers == KeyModifiers.None &&
            MessageInput.IsFocused && string.IsNullOrEmpty(MessageInput.Text) &&
            ContinueNativeCodexButton.IsEffectivelyVisible && ContinueNativeCodexButton.IsEffectivelyEnabled &&
            workspace.TryResumeInterruptedCodexFromEditor())
        {
            _suppressEnterRepeat = true;
            args.Handled = true;
            return;
        }
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (!imeOwnsKey && args.KeyModifiers == (modifier | KeyModifiers.Alt) &&
            !workspace.IsComposerMenuOpen && workspace.CanSendPlainProjectDraftInBackground)
        {
            if (!repeated) workspace.SendPromptCommand.Execute("background");
            args.Handled = true;
            return;
        }
        if (!imeOwnsKey && sendModifiers == KeyModifiers.None && args.KeyModifiers == modifier &&
            workspace.CanSendActiveFollowUp && !workspace.IsComposerMenuOpen &&
            ComposerSendRowPolicy.HasContent(workspace.ComposerText, workspace.Attachments.Count))
        {
            // Once the alternate action is remapped, the ordinary primary
            // chord keeps its normal send semantics instead of reversing it.
            if (!repeated && !workspace.IsQueueOnlyFollowUp)
                workspace.SendPromptCommand.Execute(workspace.Settings.HasComposerAlternateRemap ? null :
                    workspace.Settings.ReadComposerPreferences().FollowUp == ComposerFollowUp.Steer ? "queue" : "steer");
            args.Handled = true;
            return;
        }
        var suggestion = workspace.IsComposerMenuOpen ? workspace.ActiveComposerSuggestion : null;
        var action = ComposerEnterPolicy.Decide(imeOwnsKey, args.KeyModifiers == KeyModifiers.None,
            args.KeyModifiers == sendModifiers, workspace.IsComposerMenuOpen, suggestion is not null,
            ComposerSendRowPolicy.HasContent(workspace.ComposerText, workspace.Attachments.Count));
        switch (action)
        {
            case ComposerEnterAction.NativeEditor when !imeOwnsKey && args.KeyModifiers == KeyModifiers.None &&
                !workspace.IsComposerMenuOpen && (TryIndentCodeNewline() ||
                    !repeated && TrySplitSimpleBoldLine(workspace, args, bullet: true) || TryContinueMarkdownBulletNewline()):
            case ComposerEnterAction.NativeEditor when !imeOwnsKey && args.KeyModifiers == KeyModifiers.Shift &&
                !workspace.IsComposerMenuOpen && (!repeated && TrySplitSimpleBoldLine(workspace, args) || TryContinueMarkdownBulletNewline(onlyNonTaskLists: true)):
                args.Handled = true;
                break;
            case ComposerEnterAction.AcceptSuggestion when suggestion is not null:
                AcceptSuggestion(workspace, suggestion);
                args.Handled = true;
                break;
            case ComposerEnterAction.Suppress:
                args.Handled = true;
                break;
            case ComposerEnterAction.Send when !repeated && args.KeyModifiers == KeyModifiers.None &&
                typedFence is { } run && TryEnterAfterTypedCloser(workspace, run):
                _suppressEnterRepeat = true;
                args.Handled = true;
                break;
            case ComposerEnterAction.Send:
                // A held Enter can outlast the draft it first submitted. Never
                // let its repeats send/queue later content under the same press.
                if (!repeated && ComposerSendRowPolicy.CanSubmit(workspace.ComposerText, workspace.Attachments.Count,
                    workspace.CanWriteMainConversation, workspace.HasProviderQuestion,
                    workspace.IsActiveThreadStopping && !workspace.CanQueueOrdinarySendWhileStopping, routeEnabled: true))
                    workspace.SendPromptCommand.Execute(workspace.IsQueueOnlyFollowUp
                        ? MainWindowViewModel.ConfirmedQueueOnlyAction : null);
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

    private void FocusAfterDismiss(object? sender, RoutedEventArgs args) => MessageInput.Focus();

    private void HighlightSuggestion(object? sender, PointerEventArgs args)
    {
        if (sender is Button { DataContext: ComposerSuggestion item } && DataContext is MainWindowViewModel workspace)
            workspace.HighlightComposerSuggestion(item);
    }

    private void ApplySuggestion(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ComposerSuggestion item } && DataContext is MainWindowViewModel workspace)
            AcceptSuggestion(workspace, item);
    }

    private void AcceptSuggestion(MainWindowViewModel workspace, ComposerSuggestion item)
    {
        if (item.IsReferenceSuggestion)
        {
            if (!HasCollapsedMessageCaret || !CanApplyStructuredEdit() || workspace.IsBrowsingComposerHistory ||
                !workspace.ComposerSuggestions.Any(row => ReferenceEquals(row, item))) return;
            var range = workspace.ReferenceSuggestionRange(item, MessageInput.Text, MessageInput.CaretIndex);
            workspace.DismissComposerSuggestions();
            if (range is not { } target) return;
            var replacement = item.InsertText + " ";
            var end = target.Start + replacement.Length;
            ApplyMarkdownEdit(target.Start, target.End, replacement, end, end);
            return;
        }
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

    private void InitializeDraftImage(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: ComposerAttachment attachment } button || !attachment.IsImage || button.ContextMenu is not null)
            return;
        ChatImageInteraction.Attach(button,
            () => attachment.TryOpenImageStream(out var stream) ? stream : null,
            () => attachment.LocalPath,
            () => attachment.Name);
        if (button.ContextMenu is { } menu) AddDraftImageGalleryAction(button, menu);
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
                using (var image = NativeRasterPreview.Decode(stream, int.MaxValue))
                    await OpenDraftRasterPreviewAsync(owner, workspace, attachment, image, stream);
            }
            catch (Exception ex) when (IsAttachmentError(ex)) { ReportAttachmentError(workspace, threadId, ex); }
        }
    }
}
