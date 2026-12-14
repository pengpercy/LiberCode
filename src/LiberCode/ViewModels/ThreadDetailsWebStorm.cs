using System.Diagnostics;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // In headless tests a simulated Darwin home and a non-launching recorder are supplied together.
    internal (string Home, Action<ProcessStartInfo> Record,
        Func<ProcessStartInfo, CancellationToken, Task>? Prepared)? WebStormHostForFixture { get; set; }
    private MacWebStormBundle? _webStorm, _selectedWebStorm;
    public bool CanChooseWebStorm => _webStorm is not null && CanUseLocalWebStorm();

    private bool CanUseLocalWebStorm() => !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
        !IsStaticPreview && !IsImportedPreview && CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { ImportedConversation: null } thread && thread.ProjectId == project.Id &&
        !_archivedThreads.Contains(thread.ThreadId) && _delegations.FindByChild(thread.ThreadId) is null;

    private async Task RefreshWebStormAsync(int scan)
    {
        if (!CanUseLocalWebStorm()) return;
        var visit = _composerDraftVisit;
        try
        {
            var home = WebStormHostForFixture?.Home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var token = timeout.Token;
            var offer = await Task.Run(() => MacWebStormBundle.DiscoverAsync(home, token), token);
            if (token.IsCancellationRequested || scan != _externalEditorScan || visit != _composerDraftVisit ||
                !CanUseLocalWebStorm()) return;
            _webStorm = offer;
            OnPropertyChanged(nameof(CanChooseWebStorm));
        }
        catch (Exception error) when (IsWebStormFailure(error)) { }
    }

    private async Task OpenWebStormAsync(string path, int? line, int? column, InspectorCopyScope? source)
    {
        if (DetailsEditor != "WebStorm" || _selectedWebStorm is not { } selected || !CanUseLocalWebStorm()) return;
        var root = InspectorWorkingDirectory;
        var project = CurrentProject;
        var visit = _composerDraftVisit;
        var host = WebStormHostForFixture;
        if (host is null && !OperatingSystem.IsMacOS()) return;
        if (source is null ? path != root : source.Path != path || source.Checkout != root) return;

        bool Current() => CanUseLocalWebStorm() && visit == _composerDraftVisit && ReferenceEquals(CurrentProject, project) &&
            DetailsEditor == "WebStorm" && ReferenceEquals(_selectedWebStorm, selected) && InspectorWorkingDirectory == root &&
            (source is null || !IsInspectorTextEditing && OwnsInspectorSource(source));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var token = timeout.Token;
            var start = await Task.Run(() => selected.PrepareAsync(root, source?.Path, line, column, token), token);
            if (start is null) return;
            if (host?.Prepared is { } prepared) await prepared(start, token).WaitAsync(token);
            if (!Current() || token.IsCancellationRequested) return;
            if (host is { } fixture) fixture.Record(start);
            else using (Process.Start(start)) { }
        }
        catch (Exception error) when (IsWebStormFailure(error)) { }
    }

    private static bool IsWebStormFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or OperationCanceledException or ArgumentException or NotSupportedException or InvalidOperationException
        or System.ComponentModel.Win32Exception;
}
