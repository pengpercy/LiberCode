using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private sealed record VoiceHoldOwner(MainWindowViewModel Workspace, Window Window,
        MainWindowViewModel.VoiceHold Hold);

    private VoiceHoldOwner? _voiceHold;
    // Keep the physical latch through watchdog completion. A repeated keydown
    // cannot launch a new recorder until the chord was actually released.
    private bool _voiceHoldKeyDown;

    private void ObserveVoiceHold()
    {
        MessageInput.AddHandler(KeyUpEvent, (_, args) =>
        {
            if (!_voiceHoldKeyDown ||
                (args.PhysicalKey != PhysicalKey.D &&
                 args.Key is not (Key.D or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift))) return;
            _voiceHoldKeyDown = false;
            if (_voiceHold is { } owner) owner.Workspace.ReleaseVoiceHold(owner.Hold);
            args.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        MessageInput.LostFocus += (_, _) => ResetVoiceHold();
        DataContextChanged += (_, _) => ResetVoiceHold();
        DetachedFromVisualTree += (_, _) => ResetVoiceHold();
    }

    private bool OwnsVoiceHoldChord(MainWindowViewModel workspace, KeyEventArgs args) =>
        (args.Key == Key.D || args.PhysicalKey == PhysicalKey.D) && args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) &&
        ReferenceEquals(args.Source, MessageInput) && CanUseVoiceHold(workspace) &&
        (_voiceHoldKeyDown || _voiceHold is not null || workspace.CanStartVoiceHold);

    private bool CanUseVoiceHold(MainWindowViewModel workspace) =>
        OperatingSystem.IsLinux() && workspace.Settings.HoldLocalDictation &&
        ReferenceEquals(DataContext, workspace) && MessageInput.IsFocused && !MessageInput.IsReadOnly &&
        MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled &&
        TopLevel.GetTopLevel(this) is Window { IsActive: true, IsVisible: true } &&
        CanReturnFromDictation(workspace) && !workspace.IsTerminalOpen && !workspace.IsComposerMenuOpen &&
        MessageInput.SelectionStart == MessageInput.SelectionEnd && workspace.ComposerText == (MessageInput.Text ?? "") &&
        !ImeOwnsEditorKey(Key.None);

    private async void StartVoiceHold(MainWindowViewModel workspace)
    {
        if (_voiceHoldKeyDown) return;
        _voiceHoldKeyDown = true;
        // A second press while the first start is pending is consumed without
        // rearming the original release or launching another recorder.
        if (_voiceHold is not null || TopLevel.GetTopLevel(this) is not Window window) return;
        var owner = new VoiceHoldOwner(workspace, window, new());
        _voiceHold = owner;
        window.Deactivated += VoiceHoldDeactivated;
        workspace.PropertyChanged += VoiceHoldScopeChanged;
        workspace.Settings.PropertyChanged += VoiceHoldScopeChanged;
        try { await workspace.StartVoiceHoldAsync(owner.Hold, MessageInput.CaretIndex); }
        finally { ClearVoiceHold(owner, cancel: false); }
    }

    private void VoiceHoldDeactivated(object? sender, EventArgs args) => ResetVoiceHold();

    private void VoiceHoldScopeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_voiceHold is not { } owner) return;
        // Draft text commits and recording-state notifications are not scope
        // changes. In particular, don't cancel after applying our transcript.
        if (args.PropertyName == nameof(MainWindowViewModel.ComposerDraftVisit))
            ResetVoiceHold();
        else if (args.PropertyName is nameof(SettingsViewModel.HoldLocalDictation) or
                 nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsOverlayOpen) or
                 nameof(MainWindowViewModel.IsRightPanelMaximized) or nameof(MainWindowViewModel.IsModelPickerOpen) or
                 nameof(MainWindowViewModel.IsEditingQueuedPrompt) or nameof(MainWindowViewModel.HasProviderQuestion) or
                 nameof(MainWindowViewModel.HasPendingPreviewAction) or nameof(MainWindowViewModel.IsTerminalOpen) or
                 nameof(MainWindowViewModel.IsComposerMenuOpen) or nameof(MainWindowViewModel.CanWriteMainConversation))
        {
            if (!CanUseVoiceHold(owner.Workspace)) ResetVoiceHold();
        }
    }

    private void ResetVoiceHold()
    {
        _voiceHoldKeyDown = false;
        if (_voiceHold is { } owner) ClearVoiceHold(owner, cancel: true);
    }

    private void ClearVoiceHold(VoiceHoldOwner owner, bool cancel)
    {
        if (!ReferenceEquals(_voiceHold, owner)) return;
        _voiceHold = null;
        owner.Window.Deactivated -= VoiceHoldDeactivated;
        owner.Workspace.PropertyChanged -= VoiceHoldScopeChanged;
        owner.Workspace.Settings.PropertyChanged -= VoiceHoldScopeChanged;
        if (cancel) owner.Workspace.CancelVoiceHold(owner.Hold);
    }
}
