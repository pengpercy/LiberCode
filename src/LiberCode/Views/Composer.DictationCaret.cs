using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private sealed record DictationCaret(Window Window, MainWindowViewModel Workspace, string Context,
        long Visit, long Edit, int Position, MainWindowViewModel.ComposerVoiceAnchor? VoiceAnchor)
    {
        internal bool Started { get; set; }
    }

    private DictationCaret? _dictationCaret;

    private void ObserveDictationCaret()
    {
        // Capture the actual editor -> mic handoff, not a stale selection from
        // the last time this editor was focused. Do not lock the native editor.
        MessageInput.LosingFocus += (_, e) =>
        {
            if (e.NavigationMethod != NavigationMethod.Pointer || !ReferenceEquals(e.NewFocusedElement, ComposerVoiceButton) ||
                MessageInput.SelectionStart != MessageInput.SelectionEnd || ImeOwnsEditorKey(Key.None) ||
                TopLevel.GetTopLevel(this) is not Window { IsActive: true } window ||
                DataContext is not MainWindowViewModel { IsComposerMediaActive: false, ComposerContextId: { } context } vm ||
                !CanReturnFromDictation(vm) || vm.ComposerText != (MessageInput.Text ?? "")) return;
            ReleaseDictationCaret();
            _dictationCaret = new(window, vm, context, vm.ComposerDraftVisit, _structuredEditRevision,
                MessageInput.CaretIndex, vm.OfferComposerVoiceCaret(MessageInput.CaretIndex));
            window.Deactivated += DictationWindowDeactivated;
            vm.PropertyChanged += DictationSessionChanged;
        };
        ComposerVoiceButton.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            // A cancelled click or unavailable recorder never started a session.
            if (_dictationCaret is not { Started: false } pending) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_dictationCaret, pending) && !pending.Started) ReleaseDictationCaret();
            }, DispatcherPriority.Input);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ComposerVoiceButton.LostFocus += (_, _) => ReleaseDictationCaret();
        DataContextChanged += (_, _) => ReleaseDictationCaret();
        DetachedFromVisualTree += (_, _) => ReleaseDictationCaret();
    }

    private static bool CanReturnFromDictation(MainWindowViewModel vm) =>
        vm.CanWriteMainConversation && !vm.IsSettingsOpen && !vm.IsOverlayOpen && !vm.IsRightPanelMaximized &&
        !vm.IsModelPickerOpen && !vm.IsEditingQueuedPrompt && !vm.HasProviderQuestion && !vm.HasPendingPreviewAction;

    private void DictationWindowDeactivated(object? sender, EventArgs e) => ReleaseDictationCaret();

    private void ReleaseDictationCaret()
    {
        if (_dictationCaret is not { } saved) return;
        _dictationCaret = null;
        saved.Workspace.ReleaseComposerVoiceCaret(saved.VoiceAnchor);
        saved.Window.Deactivated -= DictationWindowDeactivated;
        saved.Workspace.PropertyChanged -= DictationSessionChanged;
    }

    private void DictationSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_dictationCaret is not { Workspace: var vm } saved || !ReferenceEquals(sender, vm)) return;
        if (e.PropertyName is nameof(vm.ComposerText) or nameof(vm.ComposerDraftVisit) || !CanReturnFromDictation(vm))
        {
            ReleaseDictationCaret();
            return;
        }
        if (e.PropertyName != nameof(vm.IsComposerMediaActive)) return;
        if (vm.IsComposerMediaActive)
        {
            // Recording ends before recognition does. Never accept a screenshot
            // or a retained-audio retry as a new recording.
            if (vm.IsRecordingVoice) saved.Started = true;
            else if (!saved.Started) ReleaseDictationCaret();
            return;
        }

        ReleaseDictationCaret();
        if (!saved.Started || !ComposerVoiceButton.IsFocused || !saved.Window.IsActive || !saved.Window.IsVisible ||
            !ReferenceEquals(DataContext, vm) || !ReferenceEquals(TopLevel.GetTopLevel(this), saved.Window) ||
            vm.ComposerContextId != saved.Context || vm.ComposerDraftVisit != saved.Visit ||
            _structuredEditRevision != saved.Edit || vm.ComposerText != (MessageInput.Text ?? "") ||
            ImeOwnsEditorKey(Key.None) || !TryFocusEditorPreservingSelection()) return;
        MessageInput.CaretIndex = MessageInput.SelectionStart = MessageInput.SelectionEnd = saved.Position;
    }
}
