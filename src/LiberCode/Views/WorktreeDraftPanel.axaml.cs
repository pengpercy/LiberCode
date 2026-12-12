using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorktreeDraftPanel : UserControl
{
    private WorktreeDraftOptions? _searchOwner;
    private CancellationTokenSource? _activeQuery;
    private IReadOnlyList<GitDiffBaseReference> _retainedRefs = [];
    private string _query = "";

    public WorktreeDraftPanel()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, HandlePickerKey, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_searchOwner is not null) CloseBasePicker();
        base.OnDataContextChanged(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_searchOwner is not null) CloseBasePicker();
        base.OnDetachedFromVisualTree(e);
    }

    private void OpenBasePicker(object? sender, RoutedEventArgs e)
    {
        if (_searchOwner is not null)
        {
            CloseBasePicker();
            return;
        }
        if (DataContext is not WorktreeDraftOptions { CanBrowseBaseReferences: true, UsesWorktree: true } options) return;
        WorktreeBaseSearch.Text = "";
        _searchOwner = options;
        options.PropertyChanged += BasePickerOwnerChanged;
        WorktreeBasePicker.IsVisible = true;
        WorktreeBaseSearch.Focus();
        StartBaseQuery("");
    }

    private void CloseBasePicker()
    {
        if (_searchOwner is { } owner) owner.PropertyChanged -= BasePickerOwnerChanged;
        _searchOwner = null;
        var pending = _activeQuery;
        _activeQuery = null;
        pending?.Cancel();
        _query = "";
        _retainedRefs = [];
        WorktreeBaseChoices.ItemsSource = null;
        WorktreeBasePicker.IsVisible = false;
    }

    private void BasePickerOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_searchOwner is { } owner && (!owner.UsesWorktree || !owner.CanBrowseBaseReferences))
            CloseBasePicker();
    }

    private string LiveQuery => WorktreeBaseSearch.Text?.Trim() ?? "";

    private void FilterBaseReferences(object? sender, TextChangedEventArgs e)
    {
        // TextChanged may also occur while XAML constructs or closes the picker.
        if (_searchOwner is null) return;
        var next = LiveQuery;
        if (next != _query) StartBaseQuery(next);
    }

    private void StartBaseQuery(string query)
    {
        if (_searchOwner is not { } options) return;
        _query = query;
        // While Git refreshes, never let a stale visible row remain selectable
        // or move the highlight to a case-insensitive/remote alternative to the exact name.
        RenderBaseChoices();
        var prior = _activeQuery;
        var current = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _activeQuery = current;
        prior?.Cancel();
        _ = RefreshBaseChoicesAsync(options, current, query.Length > 0);
    }

    private async Task RefreshBaseChoicesAsync(WorktreeDraftOptions options, CancellationTokenSource request, bool debounce)
    {
        try
        {
            if (debounce) await Task.Delay(120, request.Token);
            var result = await options.ReadBaseReferencesAsync(request.Token);
            if (!ReferenceEquals(_activeQuery, request) || !ReferenceEquals(DataContext, options) ||
                !ReferenceEquals(_searchOwner, options) || !options.UsesWorktree ||
                !options.CanBrowseBaseReferences || request.IsCancellationRequested) return;
            _retainedRefs = result;
            RenderBaseChoices(keepSelection: true);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally
        {
            if (ReferenceEquals(_activeQuery, request)) _activeQuery = null;
            request.Dispose();
        }
    }

    private void RenderBaseChoices(bool keepSelection = false)
    {
        var selectedRef = keepSelection ? (WorktreeBaseChoices.SelectedItem as GitDiffBaseReference)?.FullName : null;
        var ordered = _retainedRefs.Where(item => item.Label.Contains(_query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => _query.Length == 0 ? (item.IsDefault ? 0 : 1) : item.Label == _query ? 0 : 1)
            .ThenBy(item => item.FullName?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? 0 : 1)
            .ThenBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Label, StringComparer.Ordinal).Take(80).ToArray();
        WorktreeBaseChoices.ItemsSource = ordered;
        var priorIndex = selectedRef is null ? -1 : Array.FindIndex(ordered, item => item.FullName == selectedRef);
        WorktreeBaseChoices.SelectedIndex = ordered.Length == 0 ? -1 : Math.Max(priorIndex, 0);
    }

    private void ChooseBaseReference(object? sender, RoutedEventArgs e) => ApplyBaseReference();

    private void ApplyBaseReference()
    {
        if (_searchOwner is not { UsesWorktree: true, CanBrowseBaseReferences: true } options ||
            !ReferenceEquals(options, DataContext)) return;
        // The input can have changed before its deferred text event is delivered.
        if (LiveQuery != _query) StartBaseQuery(LiveQuery);
        if (WorktreeBaseChoices.SelectedItem is not GitDiffBaseReference { FullName: not null } choice ||
            !choice.Label.Contains(_query, StringComparison.OrdinalIgnoreCase)) return;
        options.RestoreBaseBranch(choice.Label, choice.FullName);
        CloseBasePicker();
        WorktreeBaseManual.Focus();
    }

    private void HandlePickerKey(object? sender, KeyEventArgs e)
    {
        if (_searchOwner is null || !WorktreeBasePicker.IsEffectivelyVisible || e.KeyModifiers != KeyModifiers.None ||
            e.Source is not Avalonia.Visual origin || !(ReferenceEquals(origin, WorktreeBaseSearch) ||
                WorktreeBaseSearch.IsVisualAncestorOf(origin) || ReferenceEquals(origin, WorktreeBaseChoices) ||
                WorktreeBaseChoices.IsVisualAncestorOf(origin))) return;
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                ApplyBaseReference();
                break;
            case Key.Escape:
                e.Handled = true;
                CloseBasePicker();
                WorktreeBaseManual.Focus();
                break;
            case Key.Up or Key.Down when ReferenceEquals(origin, WorktreeBaseSearch) || WorktreeBaseSearch.IsVisualAncestorOf(origin):
                e.Handled = true;
                var count = WorktreeBaseChoices.Items.Count;
                if (count > 0)
                    WorktreeBaseChoices.SelectedIndex = Math.Clamp(WorktreeBaseChoices.SelectedIndex +
                        (e.Key == Key.Up ? -1 : 1), 0, count - 1);
                break;
        }
    }
}
