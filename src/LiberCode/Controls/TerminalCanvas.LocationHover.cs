using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LiberCode.Core.Preview;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed partial class TerminalCanvas
{
    private sealed record CompilerHover(Window Window, MainWindowViewModel Workspace, ProjectOption Project, TerminalTab Tab,
        long Visit, string Checkout, (int Row, int Col) Cell, TerminalCompilerLink Link)
    {
        internal CancellationTokenSource? Pending;
        internal bool Confirmed;
    }

    private readonly Cursor _terminalTextCursor = new(StandardCursorType.Ibeam);
    private Cursor? _compilerHand;
    private CompilerHover? _compilerHover;

    private void UpdateCompilerHover(PointerEventArgs e)
    {
        if (e.KeyModifiers != TerminalLocationModifier || e.Pointer.Type != PointerType.Mouse ||
            _boundSession is not { InteractiveRoute: { } owner } tab || DataContext is not MainWindowViewModel workspace ||
            TopLevel.GetTopLevel(this) is not Window window || !IsEffectivelyVisible || Volatile.Read(ref _invalidatePending) != 0)
        {
            ClearCompilerHover();
            return;
        }

        var point = e.GetPosition(this);
        var cell = PointToCell(point);
        if (point.X < PaddingX || point.Y < PaddingY || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ClearCompilerHover();
            return;
        }
        // Keep at most one pending, positive or negative result for this span.
        // Leaving it, or invalidating the rendered screen, discards it entirely.
        if (_compilerHover is { } previous && previous.Cell.Row == cell.Row &&
            previous.Link.Start <= cell.Col && cell.Col < previous.Link.End && StillOwnsHover(previous) &&
            (!previous.Link.IsGrepToken || CompilerLinkAt(previous.Tab, cell) == previous.Link)) return;
        ClearCompilerHover();
        var visit = workspace.ComposerDraftVisit;
        if (CompilerLinkAt(tab, cell) is not { } link || workspace.CompilerHoverProject(tab, visit) is not { } project ||
            Path.IsPathRooted(link.Path)) return;
        var hover = new CompilerHover(window, workspace, project, tab, visit, owner.Checkout, cell, link);
        _compilerHover = hover;
        window.AddHandler(KeyUpEvent, CompilerModifierChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(KeyDownEvent, CompilerModifierChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Deactivated += RetireCompilerHover;
        workspace.PropertyChanged += CompilerOwnerChanged;
        workspace.Terminals.CollectionChanged += TerminalListChanged;
        workspace.Projects.CollectionChanged += TerminalListChanged;
        project.PropertyChanged += CompilerOwnerChanged;
        _ = VerifyCompilerHoverAsync(hover);
    }

    private bool StillOwnsHover(CompilerHover hover) =>
        ReferenceEquals(_compilerHover, hover) && ReferenceEquals(_boundSession, hover.Tab) &&
        ReferenceEquals(DataContext, hover.Workspace) && IsEffectivelyVisible && IsPointerOver &&
        Volatile.Read(ref _invalidatePending) == 0 && hover.Tab.InteractiveRoute?.Checkout == hover.Checkout &&
        ReferenceEquals(hover.Project, hover.Workspace.CompilerHoverProject(hover.Tab, hover.Visit));

    private async Task VerifyCompilerHoverAsync(CompilerHover hover)
    {
        using var pending = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        hover.Pending = pending;
        var token = pending.Token;
        try
        {
            await Task.Delay(150, token);
            if (!StillOwnsHover(hover)) return;
            bool Current() => !token.IsCancellationRequested && StillOwnsHover(hover) &&
                CompilerLinkAt(hover.Tab, hover.Cell) == hover.Link;
            // Verify off the dispatcher, but recheck rendered ownership on it
            // before selecting a shorter hit or changing the cursor.
            var target = await MainWindowViewModel.ResolveTerminalCompilerFileAsync(
                hover.Link, hover.Checkout, Current, token, verifyOffDispatcher: true);
            if (target is null || !Current()) return;
            hover.Confirmed = true;
            Cursor = _compilerHand ??= new Cursor(StandardCursorType.Hand);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or NotSupportedException or Win32Exception) { }
        finally { hover.Pending = null; }
    }

    private void CompilerModifierChanged(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != TerminalLocationModifier ||
            e.RoutedEvent == KeyUpEvent && e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin)
            ClearCompilerHover();
    }

    private void CompilerOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.ActiveThread) or
            nameof(ProjectOption.Configuration) or nameof(MainWindowViewModel.ActiveTerminal) or
            nameof(MainWindowViewModel.SecondaryTerminal) or nameof(MainWindowViewModel.IsTerminalOpen) or
            nameof(MainWindowViewModel.IsTerminalSinglePane)) ClearCompilerHover();
    }

    private void TerminalListChanged(object? sender, NotifyCollectionChangedEventArgs e) => ClearCompilerHover();
    private void RetireCompilerHover(object? sender, EventArgs e) => ClearCompilerHover();

    protected override void OnPointerExited(PointerEventArgs e)
    {
        CancelCompilerPress();
        CancelPrintedWebPress();
        ClearCompilerHover();
        base.OnPointerExited(e);
    }

    private void ClearCompilerHover()
    {
        if (_compilerHover is not { } hover) return;
        _compilerHover = null;
        hover.Window.RemoveHandler(KeyUpEvent, CompilerModifierChanged);
        hover.Window.RemoveHandler(KeyDownEvent, CompilerModifierChanged);
        hover.Window.Deactivated -= RetireCompilerHover;
        hover.Workspace.PropertyChanged -= CompilerOwnerChanged;
        hover.Workspace.Terminals.CollectionChanged -= TerminalListChanged;
        hover.Workspace.Projects.CollectionChanged -= TerminalListChanged;
        hover.Project.PropertyChanged -= CompilerOwnerChanged;
        hover.Pending?.Cancel();
        if (!hover.Confirmed) return;
        Cursor = _terminalTextCursor;
    }
}
