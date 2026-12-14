using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private sealed record SidebarReturn(Button Button, ThreadRow Row, MainWindowViewModel Owner, long Visit);
    private SidebarReturn? _sidebarReturn;

    private void WireSidebarWindowReturn()
    {
        // Only the Click synchronously raised by this pressed row's own mouse
        // release can arm a return. Nested actions, canceled releases and
        // keyboard invocation have no such pair.
        Button? releasing = null;
        Sidebar.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            releasing = !e.Handled && e.KeyModifiers == KeyModifiers.None &&
                e.InitialPressMouseButton == MouseButton.Left && e.Pointer.Type == PointerType.Mouse &&
                e.Pointer.Captured is Button { IsPressed: true, IsFocused: true } row &&
                row.Classes.Contains("threadRow") ? row : null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Sidebar.AddHandler(PointerReleasedEvent, (_, _) => releasing = null,
            RoutingStrategies.Bubble, handledEventsToo: true);
        Sidebar.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (releasing is not { DataContext: ThreadRow { IsSelected: true } row } button ||
                !ReferenceEquals(button, e.Source) || _workspace is not { } owner) return;
            releasing = null;
            var click = new SidebarReturn(button, row, owner, owner.ComposerDraftVisit);
            if (OwnsSidebarReturn(click)) _sidebarReturn = click;
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        AddHandler(KeyDownEvent, CancelReturn, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextInputEvent, CancelReturn, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, CancelReturn, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (_sidebarReturn is { } click && (!ReferenceEquals(e.NewFocusedElement, click.Button) ||
                e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)) _sidebarReturn = null;
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        var departed = false;
        Deactivated += (_, _) => departed = _sidebarReturn is not null;
        Activated += (_, _) =>
        {
            if (!departed) return;
            departed = false;
            if (_sidebarReturn is not { } claim) return;
            // WindowBase restores the focus scope after Activated. Do not repair
            // a missing/replaced row or race a later navigation or input.
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_sidebarReturn, claim)) return;
                _sidebarReturn = null;
                if (OwnsSidebarReturn(claim)) ChatComposer.TryFocusEditorPreservingSelection();
            }, DispatcherPriority.Background);
        };
        void CancelReturn(object? sender, RoutedEventArgs e)
        {
            releasing = null;
            _sidebarReturn = null;
        }
    }

    private bool OwnsSidebarReturn(SidebarReturn click)
    {
        var owner = click.Owner;
        if (!IsActive || !IsVisible || !ReferenceEquals(owner, _workspace) ||
            owner.ComposerDraftVisit != click.Visit || owner.ActiveThread?.ThreadId != click.Row.Thread.ThreadId ||
            !ReferenceEquals(click.Button.DataContext, click.Row) || !Sidebar.IsVisualAncestorOf(click.Button) ||
            !click.Button.IsEffectivelyVisible || !click.Button.IsEffectivelyEnabled || !click.Button.IsFocused ||
            !ReferenceEquals(FocusManager?.GetFocusedElement(), click.Button) ||
            !owner.CanWriteMainConversation || owner.IsBatchSelection || owner.IsSearchingThreads ||
            owner.IsThreadFindOpen || owner.IsSettingsOpen || owner.IsAddProjectOpen || owner.IsOverlayOpen ||
            owner.IsModelPickerOpen || owner.IsComposerMenuOpen || owner.IsComposerMediaActive ||
            owner.HasProviderQuestion || owner.HasPendingPreviewAction || owner.IsTerminalOpen ||
            owner.IsRightPanelMaximized || DetailsPopup.IsOpen || DeleteConversationOverlay.IsVisible ||
            _commandPalette is { IsVisible: true } || OwnedWindows.Any(w => w.IsVisible) ||
            !ReferenceEquals(ChatComposer.DataContext, owner) || !ChatComposer.IsEffectivelyVisible)
            return false;

        return !this.GetVisualDescendants().Any(v => v.IsEffectivelyVisible && (v switch
        {
            TextBox text => text.SelectionStart != text.SelectionEnd,
            SelectableTextBlock text => text.SelectionStart != text.SelectionEnd,
            MarkdownBody markdown => markdown.HasBlockSelection,
            TextPresenter presenter => presenter.PreeditText is { Length: > 0 },
            Button button => button.Flyout?.IsOpen == true || button.ContextMenu?.IsOpen == true,
            Control control => control.ContextMenu?.IsOpen == true,
            _ => false
        }));
    }
}
