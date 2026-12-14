using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string _remoteDetailsEditor = "VS Code";
    internal Action<string>? RemoteEditorLaunchForFixture { get; set; }
    public bool IsDetailsRemoteEditor => CurrentProject?.IsRemote == true;
    public bool CanChooseDetailsZed => IsDetailsRemoteEditor || CanChooseLinuxZed;
    private string DetailsEffectiveEditor => IsDetailsRemoteEditor ? _remoteDetailsEditor : DetailsEditor;

    internal void SelectDetailsEditor(string editor)
    {
        if (!IsDetailsRemoteEditor)
        {
            if (editor == "WebStorm")
            {
                if (!CanChooseWebStorm) return;
                _selectedWebStorm = _webStorm;
            }
            if (editor != "IntelliJ IDEA") DetailsEditor = editor;
            return;
        }
        if (editor is not ("VS Code" or "Zed" or "IntelliJ IDEA")) return;
        _remoteDetailsEditor = editor;
        OnPropertyChanged(nameof(DetailsEditorLabel));
    }

    private void NotifyDetailsEditorScopeChanged()
    {
        OnPropertyChanged(nameof(IsDetailsRemoteEditor));
        OnPropertyChanged(nameof(CanChooseDetailsZed));
        OnPropertyChanged(nameof(CanChooseWebStorm));
        OnPropertyChanged(nameof(DetailsEditorLabel));
    }

    private void OpenBoundRemoteWorkspaceInEditor()
    {
        if (ActiveThread is not { ImportedConversation: null } thread ||
            _delegations.FindByChild(thread.ThreadId) is not null || _archivedThreads.Contains(thread.ThreadId) ||
            CurrentProject is not { IsRemote: true, IsArchived: false, Location.Length: > 0 } project ||
            project.Id != thread.ProjectId || project.Configuration.RemoteHost is not { Length: > 0 } host ||
            !ProviderSetup.IsValidSshHost(host) || Settings.ProviderDevices.Count(row => row.Host == host) != 1) return;

        // This workspace action may only use the selected, bound project's
        // registered directory. A transcript cannot supply a destination.
        var path = project.Location;
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Any(char.IsControl)) return;
        var parts = path.TrimEnd('/').Split('/').Skip(1).ToArray();
        if (parts.Length == 0 || parts.Any(part => part.Length == 0 || part is "." or ".." || part.Contains('\\'))) return;
        var escapedPath = "/" + string.Join("/", parts.Select(Uri.EscapeDataString));
        var uri = _remoteDetailsEditor switch
        {
            "VS Code" => $"vscode://vscode-remote/ssh-remote+{Uri.EscapeDataString(host)}{escapedPath}?windowId=_blank",
            "Zed" => $"zed://ssh/{host}{escapedPath}",
            "IntelliJ IDEA" => BuildIntelliJWorkspaceUrl(host, path),
            _ => null
        };
        if (uri is null) return;
        try
        {
            if (RemoteEditorLaunchForFixture is { } capture) capture(uri);
            else using (Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })) { }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }

    internal sealed record RemoteEditorAuthority(string ThreadId, ProjectOption Project, string Host, string Root,
        ProviderDevice Device, long Visit);

    private int _remoteFileEditorRequest;
    internal Func<string, ProjectMachine>? RemoteEditorMachineForFixture { get; set; }

    internal RemoteEditorAuthority? CaptureRemoteFileEditor()
    {
        if (ActiveThread is not { ImportedConversation: null } thread || _delegations.FindByChild(thread.ThreadId) is not null ||
            _archivedThreads.Contains(thread.ThreadId) ||
            CurrentProject is not { IsRemote: true, IsArchived: false, Location.Length: > 0 } project || project.Id != thread.ProjectId ||
            project.Configuration.RemoteHost is not { Length: > 0 } host || !ProviderSetup.IsValidSshHost(host) ||
            !project.Location.StartsWith('/')) return null;
        var root = project.Location.TrimEnd('/');
        if (root.Length < 2 || !RemoteFileEditorLocation.TryRelativePath(root[1..], out _)) return null;
        var devices = Settings.ProviderDevices.Where(device => device.Host == host).Take(2).ToArray();
        return devices is [var bound] ? new(thread.ThreadId, project, host, root, bound, _composerDraftVisit) : null;
    }

    internal bool OwnsRemoteFileEditor(RemoteEditorAuthority? authority) =>
        authority is not null && !_hostLifetime.IsCancellationRequested &&
        CaptureRemoteFileEditor() is { } current && current.ThreadId == authority.ThreadId && current.Visit == authority.Visit &&
        ReferenceEquals(current.Project, authority.Project) && current.Host == authority.Host && current.Root == authority.Root &&
        ReferenceEquals(current.Device, authority.Device);

    internal async Task<bool> TryOpenBoundRemoteEditorPathAsync(RemoteEditorAuthority? authority,
        string editor, string relative, Func<bool> stillOwnsView)
    {
        // The path belongs to the project that opened the form. Never probe a
        // newly selected project with the previous project's relative path.
        if (IsStaticPreview || authority is null || !OwnsRemoteFileEditor(authority) ||
            !RemoteFileEditorLocation.TryRelativePath(relative, out _) || !stillOwnsView()) return false;
        var request = ++_remoteFileEditorRequest;
        bool OwnsRequest() => request == _remoteFileEditorRequest && stillOwnsView() && OwnsRemoteFileEditor(authority);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            var machine = RemoteEditorMachineForFixture?.Invoke(authority.Host) ?? ProviderSetup.ProjectMachineFor(authority.Host);
            if (machine.Host != authority.Host || !OwnsRequest()) return false;
            var path = machine.Resolve(relative, authority.Root);
            if (!machine.Contains(authority.Root, path) || path == authority.Root ||
                RemoteFileEditorLocation.Build(editor, authority.Host, path, null) is null) return false;
            // A single metadata-only call checks the exact registered root and
            // each component. The shell source is constant; both paths are data.
            var kind = await machine.ShellAsync("""
                root=$1 path=$2 cursor=$2
                cd -P "$root" && [ "$(pwd -P)" = "$root" ] || exit 1
                while :; do
                    [ ! -L "$cursor" ] || exit 1
                    [ "$cursor" != "$root" ] || break
                    cursor=${cursor%/*}
                done
                if [ -f "$path" ]; then printf 'file'
                elif [ -d "$path" ]; then printf 'directory'
                fi
                """, [authority.Root, path], deadline.Token);
            if (kind is not ("file" or "directory") || !OwnsRequest() ||
                RemoteFileEditorLocation.Build(editor, authority.Host, path, kind == "file") is not { } uri) return false;
            if (RemoteEditorLaunchForFixture is { } capture) capture(uri);
            else using (Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })) { }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException
            or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
    }

    private static string BuildIntelliJWorkspaceUrl(string sshTarget, string path)
    {
        // The registered and validated desktop SSH target has at most one login prefix.
        // Gateway requires the alias and the optional username as distinct query fields.
        var separator = sshTarget.IndexOf('@');
        var alias = separator < 0 ? sshTarget : sshTarget[(separator + 1)..];
        var login = separator < 0 ? "" : "&u=" + Uri.EscapeDataString(sshTarget[..separator]);
        var project = Uri.EscapeDataString(path).Replace("%20", "+", StringComparison.Ordinal);
        return $"jetbrains://gateway/ssh/environment?h={Uri.EscapeDataString(alias)}&launchIde=true&ideHint=IU&projectHint={project}{login}";
    }
}
