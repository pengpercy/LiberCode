using System.ComponentModel;
using LiberCode.Core.Terminal;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record LocalPtyTerminalScope(ProjectOption Project, string Location, string Conversation, string Checkout);
    private bool _openingLocalPtyTerminal;

    internal async Task<string?> OpenLocalLinuxPtyTerminalAsync(Func<bool> viewIsCurrent,
        Func<string, CancellationToken, Task<LocalLinuxPtyLaunchResult>>? probe = null)
    {
        if (_openingLocalPtyTerminal || !viewIsCurrent()) return null;
        if (CaptureLocalPtyTerminalScope() is not { } source)
            return UiText.T("Linux PTY 仅支持当前本机项目，未开启终端。");

        _openingLocalPtyTerminal = true;
        using var cancellation = new CancellationTokenSource();
        void InvalidateOnContextSwitch(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ActiveThread) or nameof(DraftProject) &&
                CaptureLocalPtyTerminalScope() != source)
                cancellation.Cancel();
        }
        PropertyChanged += InvalidateOnContextSwitch;
        try
        {
            var result = probe is null
                ? await new LocalLinuxPtyLauncher().PrepareAsync(source.Checkout, optedIn: true, token: cancellation.Token)
                : await probe(source.Checkout, cancellation.Token);
            // Never borrow another conversation's current checkout after the
            // probe, even when it happens to share this project's path.
            if (!viewIsCurrent()) return null;
            if (cancellation.IsCancellationRequested || CaptureLocalPtyTerminalScope() != source)
                return UiText.T("工作区已切换或不可用，未开启 Linux PTY 终端。");
            if (result is not { Status: LocalLinuxPtyLaunchStatus.Ready, Plan: { } plan } ||
                plan.WorkingDirectory != source.Checkout)
                return UiText.T("本机 Linux PTY 不可用，未开启终端。");

            var number = NextTerminalDisplayNumber();
            var title = UiText.T("Linux PTY 终端");
            var terminal = new TerminalTab($"terminal-{_nextTerminal++}", $"{title} {number}", $"{title} · {source.Checkout}", plan)
            {
                DisplayNumber = number,
                InteractiveRoute = CurrentInteractiveTerminalRoute()
            };
            Terminals.Add(terminal);
            ActiveTerminal = terminal;
            if (!IsInspectorTerminal) IsTerminalOpen = true;
            return null;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return viewIsCurrent() ? UiText.T("工作区已切换或不可用，未开启 Linux PTY 终端。") : null;
        }
        finally
        {
            PropertyChanged -= InvalidateOnContextSwitch;
            _openingLocalPtyTerminal = false;
        }
    }

    private LocalPtyTerminalScope? CaptureLocalPtyTerminalScope()
    {
        if (IsStaticPreview || IsImportedPreview || _worktreeMaintenance.CurrentCount == 0 ||
            CurrentProject is not { IsArchived: false, IsRemote: false, Location.Length: > 0 } project ||
            ComposerContextId is not { } context ||
            ActiveThread is { } thread && (_archivedThreads.Contains(thread.ThreadId) ||
                _delegations.FindByChild(thread.ThreadId) is not null))
            return null;

        // CurrentProject has an explicit location, so ComposerDirectory cannot
        // resolve this route to an unrelated process working directory.
        var checkout = ComposerDirectory(ActiveThread);
        return Path.IsPathFullyQualified(checkout) && Directory.Exists(checkout)
            ? new(project, project.Location, context, checkout) : null;
    }
}
