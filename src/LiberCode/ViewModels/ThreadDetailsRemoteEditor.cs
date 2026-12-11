using System.Diagnostics;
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
            "IntelliJ IDEA" => $"jetbrains://gateway/ssh/environment?h={Uri.EscapeDataString(host)}&launchIde=true&ideHint=IU&projectHint={Uri.EscapeDataString(path).Replace("%20", "+", StringComparison.Ordinal)}",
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
}
