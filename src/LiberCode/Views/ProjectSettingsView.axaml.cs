using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ProjectSettingsView : UserControl
{
    private SettingsViewModel? _deleteReviewSettings;
    private object? _mountedDeleteClaim;
    private bool _isAttached;

    public ProjectSettingsView()
    {
        InitializeComponent();
        ProjectShortcutField.AddHandler(KeyDownEvent, RecordActionShortcut, RoutingStrategies.Tunnel);
    }

    private void ProjectImportChoiceClicked(object? sender, RoutedEventArgs args)
    {
        if (DataContext is SettingsViewModel settings &&
            sender is CheckBox { DataContext: ImportedProjectChoice row, IsEffectivelyVisible: true,
                IsEffectivelyEnabled: true, IsChecked: bool selected } check &&
            ReferenceEquals(args.Source, check))
            settings.RememberLocalProjectImportChoice(row, selected);
    }

    internal static bool OwnsShortcutKey(KeyEventArgs args) =>
        args.Source is TextBox { Name: nameof(ProjectShortcutField), IsFocused: true, IsEffectivelyVisible: true,
            DataContext: SettingsViewModel { IsProjectActionEditorOpen: true, IsProjectActionDeleteReviewOpen: false } };

    private void RecordActionShortcut(object? sender, KeyEventArgs args)
    {
        if (!OwnsShortcutKey(args) || DataContext is not SettingsViewModel settings ||
            args.Key is Key.None or Key.ImeProcessed or Key.DeadCharProcessed or Key.LeftCtrl or Key.RightCtrl or
                Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin ||
            WorkspaceShortcutKeys.IsAltGraphText(args) ||
            ProjectShortcutField.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
            return;

        if (args.KeyModifiers == KeyModifiers.None)
        {
            if (args.Key == Key.Escape) settings.CancelProjectActionCommand.Execute(null);
            else if (args.Key is Key.Back or Key.Delete) settings.ActionShortcut = "";
            else return; // Preserve normal focus traversal.
        }
        else
        {
            if (args.Key == Key.Tab && args.KeyModifiers == KeyModifiers.Shift) return;
            // Capture only a draft. SaveProjectAction still validates reserved and conflicting chords.
            settings.ActionShortcut = SettingsViewModel.FormatProjectGesture(new KeyGesture(args.Key, args.KeyModifiers));
        }
        args.Handled = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_isAttached) FollowDeleteReview(DataContext as SettingsViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        FollowDeleteReview(DataContext as SettingsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        FollowDeleteReview(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void FollowDeleteReview(SettingsViewModel? settings)
    {
        if (!ReferenceEquals(_deleteReviewSettings, settings))
        {
            if (_deleteReviewSettings is not null)
                _deleteReviewSettings.PropertyChanged -= OnDeleteReviewChanged;
            _deleteReviewSettings = settings;
            if (settings is not null)
                settings.PropertyChanged += OnDeleteReviewChanged;
        }
        MountDeleteReview();
    }

    private void OnDeleteReviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ProjectActionDeleteClaim))
            MountDeleteReview();
    }

    private void MountDeleteReview()
    {
        var settings = _deleteReviewSettings;
        var claim = settings?.ProjectActionDeleteClaim;
        if (ReferenceEquals(_mountedDeleteClaim, claim)) return;
        _mountedDeleteClaim = claim;
        if (settings is null || claim is null)
        {
            ProjectActionDeleteReviewHost.Content = null;
            ProjectActionDeleteReviewHost.IsVisible = false;
            return;
        }

        // Avalonia may recycle a DataTemplate visual for new data. Mount a fresh
        // native card instead, so even a still-queued event can only carry its
        // own immutable claim, never the next confirmation's parameter.
        var message = new TextBlock { Text = settings.ProjectActionDeleteReviewText, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var cancel = new Button
        {
            Name = "CancelProjectActionDeletionButton", Classes = { "soft" }, Content = UiText.T("取消"),
            Command = settings.CancelProjectActionDeletionCommand, CommandParameter = claim
        };
        var confirm = new Button
        {
            Name = "ConfirmProjectActionDeletionButton", Classes = { "soft" }, Content = UiText.T("删除操作"),
            Command = settings.ConfirmProjectActionDeletionCommand, CommandParameter = claim
        };
        ProjectActionDeleteReviewHost.Content = new Border
        {
            Classes = { "projectCard" },
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    message, new StackPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6,
                        Children = { cancel, confirm }
                    }
                }
            }
        };
        ProjectActionDeleteReviewHost.IsVisible = true;
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel { SelectedProject: { } project } settings ||
            TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage) return;
        try
        {
            using var start = Path.IsPathFullyQualified(project.Location) && Directory.Exists(project.Location)
                ? await storage.TryGetFolderFromPathAsync(project.Location) : null;
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = UiText.T("添加文件夹"), AllowMultiple = false, SuggestedStartLocation = start
            });
            using var folder = folders.FirstOrDefault();
            if (settings.SelectedProject == project && folder?.TryGetLocalPath() is { } path)
            {
                settings.ProjectFolderInput = path;
                settings.AddProjectFolderCommand.Execute(null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            if (settings.SelectedProject == project) settings.ProjectSettingsFeedback = ex.Message;
        }
    }
}
