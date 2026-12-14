using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class TerminalDrawer
{
    private Visual[] _commandAncestors = [];
    private MainWindowViewModel? _commandWorkspace;
    private CancellationTokenSource? _commandSubscription;
    private TerminalTab? _commandTab;
    private long _commandVisit;

    private void BindForegroundHint()
    {
        AttachedToVisualTree += (_, _) =>
        {
            _commandAncestors = this.GetSelfAndVisualAncestors().ToArray();
            foreach (var ancestor in _commandAncestors) ancestor.PropertyChanged += AncestorChanged;
            BindWorkspace();
        };
        DataContextChanged += (_, _) => BindWorkspace();
        DetachedFromVisualTree += (_, _) =>
        {
            foreach (var ancestor in _commandAncestors) ancestor.PropertyChanged -= AncestorChanged;
            _commandAncestors = [];
            BindWorkspace();
        };

        void AncestorChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == IsVisibleProperty || args.Property == Window.WindowStateProperty) SyncHint();
        }

        void BindWorkspace()
        {
            if (_commandWorkspace is not null) _commandWorkspace.PropertyChanged -= ScopeChanged;
            StopHint();
            _commandWorkspace = _commandAncestors.Length == 0 ? null : DataContext as MainWindowViewModel;
            if (_commandWorkspace is not null) _commandWorkspace.PropertyChanged += ScopeChanged;
            SyncHint();
        }

        void ScopeChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainWindowViewModel.ActiveTerminal) or nameof(MainWindowViewModel.ActiveThread)
                or nameof(MainWindowViewModel.IsTerminalSinglePane) or nameof(MainWindowViewModel.ComposerDraftVisit)
                or nameof(MainWindowViewModel.IsTerminalOpen) or nameof(MainWindowViewModel.IsRightPanelMaximized)
                or nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.IsInspectorTerminal)
                or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsOverlayOpen)
                or nameof(MainWindowViewModel.IsModelPickerOpen) or nameof(MainWindowViewModel.HasProviderQuestion)
                or nameof(MainWindowViewModel.HasPendingPreviewAction) or nameof(MainWindowViewModel.IsThreadFindOpen)
                or nameof(MainWindowViewModel.AvailableProjects)) SyncHint();
        }
    }

    private bool Eligible(MainWindowViewModel workspace, TerminalTab tab, long visit) =>
        ReferenceEquals(_commandWorkspace, workspace) && workspace.ComposerDraftVisit == visit &&
        workspace.IsTerminalSinglePane && tab.WorkingDirectory is not null && !tab.NaturalExit.IsCompleted &&
        workspace.CanEnterLocalDrawer(tab) && _commandAncestors.Length != 0 &&
        _commandAncestors.All(a => a.IsVisible && a is not Window { WindowState: WindowState.Minimized });

    private void SyncHint()
    {
        if (_commandWorkspace is not { ActiveTerminal: { } tab } workspace ||
            !Eligible(workspace, tab, workspace.ComposerDraftVisit))
        {
            StopHint();
            return;
        }
        if (ReferenceEquals(tab, _commandTab) && workspace.ComposerDraftVisit == _commandVisit) return;
        StopHint();
        _commandTab = tab;
        _commandVisit = workspace.ComposerDraftVisit;
        _commandSubscription = new();
        _ = ObserveHintAsync(workspace, tab, _commandVisit, _commandSubscription);
    }

    private void StopHint()
    {
        var old = _commandSubscription;
        _commandSubscription = null;
        _commandTab = null;
        ForegroundCommandHint.IsVisible = false;
        ForegroundCommandHint.Text = null;
        old?.Cancel();
    }

    private async Task ObserveHintAsync(MainWindowViewModel workspace, TerminalTab tab, long visit,
        CancellationTokenSource subscription)
    {
        try
        {
            await tab.WatchForegroundCommandAsync(name => Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_commandSubscription, subscription)) return;
                if (!Eligible(workspace, tab, visit)) { StopHint(); return; }
                ForegroundCommandHint.Text = name;
                ForegroundCommandHint.IsVisible = name is not null;
            }), subscription.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException
            or InvalidOperationException or UnauthorizedAccessException or Win32Exception) { }
        finally
        {
            if (ReferenceEquals(_commandSubscription, subscription)) StopHint();
            subscription.Dispose();
        }
    }
}
