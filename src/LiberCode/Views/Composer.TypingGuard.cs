using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private sealed record RequestIdentity(string Value);

    private readonly ComposerTypingGuard _typingGuard = new();
    private readonly ConditionalWeakTable<object, RequestIdentity> _typingRequestIds = new();
    private CancellationTokenSource? _typingIdle;
    private MainWindowViewModel? _typingWorkspace;
    private TextPresenter? _typingPresenter;
    private string? _typingScope;
    private string? _typingQuestionId;
    private string? _typingActionId;

    private void ObserveComposerTyping()
    {
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) BindTypingWorkspace(DataContext as MainWindowViewModel);
        };
        AttachedToVisualTree += (_, _) => BindTypingWorkspace(DataContext as MainWindowViewModel);
        DetachedFromVisualTree += (_, _) =>
        {
            BindTypingWorkspace(null);
            BindTypingPresenter(null);
        };

        MessageInput.TemplateApplied += (_, _) => RefreshTypingPresenter();
        MessageInput.TextChanged += (_, _) => RefreshRtlProseAlignment();
        MessageInput.GotFocus += (_, _) =>
        {
            RefreshTypingPresenter();
            _typingGuard.Focus();
        };
        MessageInput.LostFocus += (_, _) =>
        {
            _italicTypingRun = null;
            _typingGuard.Blur();
            RenderTypingRequests();
        };
        MessageInput.AddHandler(TextInputEvent, (_, args) =>
        {
            if (!string.IsNullOrEmpty(args.Text)) TrackComposerTyping();
            if (TryTypeItalicText(args) || TryWrapInlineEmphasis(args)) args.Handled = true;
        }, RoutingStrategies.Tunnel);
        MessageInput.AddHandler(KeyDownEvent, (_, args) =>
        {
            // Ordinary editor deletions count as typing. Native IME edits are
            // observed from preedit/commit, never by consuming composition keys.
            if (!args.Handled && args.Key is Key.Back or Key.Delete && !ImeOwnsEditorKey(args.Key))
                TrackComposerTyping();
        }, RoutingStrategies.Tunnel);
        MessageInput.PastingFromClipboard += (_, _) => TrackComposerTyping();
    }

    private void BindTypingWorkspace(MainWindowViewModel? workspace)
    {
        if (ReferenceEquals(_typingWorkspace, workspace)) return;
        if (_typingWorkspace is not null)
        {
            _typingWorkspace.PropertyChanged -= OnTypingWorkspaceChanged;
            _typingWorkspace.ComposerDispatchAccepted -= ReleaseComposerTypingAfterSend;
        }
        _typingWorkspace = workspace;
        _typingScope = workspace?.ComposerContextId;
        _typingGuard.ResetScope();
        if (MessageInput.IsKeyboardFocusWithin) _typingGuard.Focus();
        else _typingGuard.Blur();

        if (workspace is not null)
        {
            workspace.PropertyChanged += OnTypingWorkspaceChanged;
            workspace.ComposerDispatchAccepted += ReleaseComposerTypingAfterSend;
        }
        RefreshTypingPresenter();
        RefreshTypingRequests();
    }

    private void OnTypingWorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)
            or nameof(MainWindowViewModel.ProviderQuestion) or nameof(MainWindowViewModel.PendingAction))
            RefreshTypingRequests();
    }

    private void RefreshTypingPresenter() =>
        BindTypingPresenter(MessageInput.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault());

    private void BindTypingPresenter(TextPresenter? presenter)
    {
        if (ReferenceEquals(_typingPresenter, presenter)) return;
        if (_typingPresenter is not null) _typingPresenter.PropertyChanged -= OnTypingPreeditChanged;
        _typingPresenter = presenter;
        if (presenter is not null) presenter.PropertyChanged += OnTypingPreeditChanged;
        RefreshRtlProseAlignment();
    }

    private void OnTypingPreeditChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property != TextPresenter.PreeditTextProperty) return;
        if (_typingPresenter?.PreeditText is { Length: > 0 }) TrackComposerTyping();
        else RefreshRtlProseAlignment();
    }

    private void RefreshRtlProseAlignment()
    {
        // Let the native input method finish composing before changing caret geometry.
        if (_typingPresenter?.PreeditText is { Length: > 0 }) return;
        MessageInput.Classes.Set("rtlProse", IsRtlProse(MessageInput.Text));
    }

    private static bool IsRtlProse(string? text)
    {
        // TextBox aligns the entire document, not separate paragraphs. Only opt
        // in for unambiguous short RTL prose. In particular no code, mixed scripts,
        // directional controls, empty documents, or expensive scans of large pastes.
        if (text is not { Length: > 0 and <= 4096 }) return false;
        var hasLetter = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is ' ' or '\r' or '\n' or '،' or '؛' or '؟') continue;
            if (rune.Value is not (>= 0x0590 and <= 0x08ff or >= 0xfb1d and <= 0xfdff or
                >= 0xfe70 and <= 0xfefc or >= 0x10800 and <= 0x10fff or >= 0x1e800 and <= 0x1efff)) return false;
            if (Rune.IsLetter(rune)) hasLetter = true;
            else if (Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.NonSpacingMark) return false;
        }
        return hasLetter;
    }

    private void TrackComposerTyping()
    {
        if (_typingWorkspace is null || !MessageInput.IsKeyboardFocusWithin) return;
        EnsureTypingScope();
        _typingGuard.Type(Environment.TickCount64);
        RenderTypingRequests();
    }

    private void ReleaseComposerTypingAfterSend()
    {
        _typingGuard.Send();
        RenderTypingRequests();
    }

    private void EnsureTypingScope()
    {
        var current = _typingWorkspace?.ComposerContextId;
        if (_typingScope == current) return;
        _typingScope = current;
        _typingGuard.ResetScope();
    }

    private string? TypingIdentity(object? request) => request is null ? null :
        _typingRequestIds.GetValue(request, static _ => new(Guid.NewGuid().ToString("N"))).Value;

    private void RefreshTypingRequests()
    {
        EnsureTypingScope();
        // Use app request identity, not a provider wire ID that can be reused
        // by another run or approval/question channel.
        _typingQuestionId = TypingIdentity(_typingWorkspace?.ProviderQuestion?.Request);
        _typingActionId = TypingIdentity(_typingWorkspace?.PendingAction);
        var ids = new[] { _typingQuestionId, _typingActionId }.OfType<string>().ToArray();
        _typingGuard.TrackRequests(ids, Environment.TickCount64);
        RenderTypingRequests();
    }

    private void RenderTypingRequests()
    {
        ProviderQuestionSurface.IsVisible = _typingQuestionId is { } question && !_typingGuard.Held.Contains(question);
        ProviderActionSurface.IsVisible = _typingActionId is { } action && !_typingGuard.Held.Contains(action);
        if (_typingGuard.Held.Count == 0 || _typingWorkspace is null)
        {
            CancelTypingIdle();
            return;
        }

        // A later keystroke can extend the deadline without creating a task
        // for every character. Recheck elapsed time on the UI dispatcher.
        if (_typingIdle is not null) return;
        var remaining = _typingGuard.RemainingMilliseconds(Environment.TickCount64);
        _typingIdle = new CancellationTokenSource();
        _ = WaitForTypingIdleAsync(_typingIdle, Math.Max(1, remaining), _typingIdle.Token);
    }

    private void CancelTypingIdle()
    {
        if (_typingIdle is not { } waiting) return;
        _typingIdle = null;
        waiting.Cancel();
        waiting.Dispose();
    }

    private async Task WaitForTypingIdleAsync(CancellationTokenSource waiting, int remaining, CancellationToken ct)
    {
        try { await Task.Delay(remaining, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_typingIdle, waiting)) return;
            _typingIdle = null;
            waiting.Dispose();
            if (_typingGuard.RemainingMilliseconds(Environment.TickCount64) == 0)
                _typingGuard.Idle();
            RenderTypingRequests();
        });
    }
}
