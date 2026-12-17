using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceFlyout
{
    private CancellationTokenSource? _managedFolderCreation;

    private void OpenManagedFolderForm(object? sender, RoutedEventArgs args)
    {
        if (_pickingFolder || Workspace is not { IsAddProjectOpen: true, ManagedLocalProjectDatabasePath: not null } ||
            !ProjectSources.IsEffectivelyVisible)
            return;

        _projectClone?.Cancel();
        ClearProjectFolders();
        ProjectSources.IsVisible = ProjectClone.IsVisible = ProjectFolders.IsVisible = false;
        ProjectManagedFolder.IsVisible = ProjectBackButton.IsVisible = true;
        ManagedFolderFeedback.Text = "";
        ManagedFolderNameInput.Text = "";
        ManagedFolderNameInput.IsEnabled = true;
        RefreshManagedFolderPreview(this, null);
        FocusProjectInput(ManagedFolderNameInput);
    }

    private void CloseManagedFolderForm()
    {
        _managedFolderCreation?.Cancel();
        ProjectManagedFolder.IsVisible = false;
        ManagedFolderNameInput.Text = "";
        ManagedFolderFeedback.Text = "";
    }

    private bool TryReadManagedFolder(out string database, out string slug)
    {
        database = "";
        slug = "";
        if (Workspace?.ManagedLocalProjectDatabasePath is not { } path ||
            string.IsNullOrWhiteSpace(ManagedFolderNameInput.Text) ||
            !NewProjectFolderSlug.TryCreate(ManagedFolderNameInput.Text, out slug))
            return false;
        database = path;
        return true;
    }

    private void RefreshManagedFolderPreview(object? sender, TextChangedEventArgs? args)
    {
        // Avalonia can raise TextChanged while loading the XAML namescope.
        if (ManagedFolderPreview is null || CreateManagedFolderButton is null)
            return;
        var ready = TryReadManagedFolder(out var database, out var slug);
        ManagedFolderPreview.Text = ready
            ? Path.Combine(Path.GetDirectoryName(database)!, LinuxManagedProjectFolder.RootDirectoryName, slug) : "";
        CreateManagedFolderButton.IsEnabled = ready && _managedFolderCreation is null;
        if (_managedFolderCreation is null && ManagedFolderFeedback is not null)
            ManagedFolderFeedback.Text = "";
    }

    private async void CreateManagedFolder(object? sender, RoutedEventArgs args)
    {
        if (_managedFolderCreation is not null || _pickingFolder ||
            Workspace is not { IsAddProjectOpen: true } workspace || !ProjectManagedFolder.IsEffectivelyVisible ||
            !TryReadManagedFolder(out var database, out var slug) ||
            workspace.CaptureManagedFolderAdmission(database) is not { IsOpen: true } admission)
            return;

        var session = _projectSession;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(admission.Shutdown);
        _managedFolderCreation = operation;
        ManagedFolderNameInput.IsEnabled = CreateManagedFolderButton.IsEnabled = false;
        ManagedFolderFeedback.Text = "";
        bool IsCurrent() => admission.IsOpen && !operation.IsCancellationRequested && ReferenceEquals(Workspace, workspace) &&
            workspace.IsAddProjectOpen && session == _projectSession && ProjectManagedFolder.IsEffectivelyVisible &&
            workspace.ManagedLocalProjectDatabasePath == database;
        try
        {
            using var created = await Task.Run(() =>
            {
                operation.Token.ThrowIfCancellationRequested();
                return admission.IsOpen ? LinuxManagedProjectFolder.TryCreate(admission.Database, slug) : null;
            }, operation.Token);
            if (!IsCurrent()) return;
            if (created is null || !created.StillCurrent())
            {
                ManagedFolderFeedback.Text = UiText.T("无法创建文件夹。请换一个名称，或检查本机目录权限。");
                return;
            }

            // This is only a proposed path. Registration still requires the
            // ordinary explicit Add action and performs all its own checks.
            if (!IsCurrent()) return;
            _managedFolderCreation = null;
            OpenFolderBrowser(this, args);
            SetProjectPath(created.Path);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (IsCurrent()) ManagedFolderFeedback.Text = UiText.T("无法创建文件夹。请检查本机目录权限。");
        }
        finally
        {
            if (ReferenceEquals(_managedFolderCreation, operation))
            {
                _managedFolderCreation = null;
                ManagedFolderNameInput.IsEnabled = true;
                CreateManagedFolderButton.IsEnabled = TryReadManagedFolder(out _, out _);
            }
        }
    }
}
