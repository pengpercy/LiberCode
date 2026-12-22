using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Core.Git;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ImportedProjectChoice(string location, IReadOnlyList<NativeSessionCandidate> sessions) : ObservableObject
{
    [ObservableProperty] private bool _isSelected;
    public string Location { get; } = location;
    public IReadOnlyList<NativeSessionCandidate> Sessions { get; } = sessions;
    public string Label => Location.TrimEnd('/', '\\').Split('/', '\\')[^1];
    public string SessionCount => string.Format(UiText.T("{0} 个会话"), Sessions.Count);
    internal GitImportOrigin? Origin { get; set; }
    internal bool IsOtherFolder { get; set; }
}

public sealed class ImportedProjectGroup(string name, IReadOnlyList<ImportedProjectChoice> choices, bool other = false)
{
    public string Header => name + " · " + string.Format(UiText.T("{0} 个会话"), Choices.Sum(row => row.Sessions.Count));
    public IReadOnlyList<ImportedProjectChoice> Choices { get; } = choices;
    public bool IsOther { get; } = other;
    public bool IsExpanded { get; set; } = !other;
}

public sealed partial class SettingsViewModel
{
    internal Func<ProviderDevice, CancellationToken, Task<(IReadOnlyList<ImportedProjectChoice> Projects, string? Error)>>? ProjectImportScan { get; set; }
    internal Func<ProviderDevice, IReadOnlyList<ImportedProjectChoice>, bool, CancellationToken, Task<string>>? ProjectImportApply { get; set; }
    private CancellationTokenSource? _projectImportOperation;
    private readonly Dictionary<string, bool> _localProjectImportPicks = new(ProjectWorkspace.PathComparer);
    public bool SupportsProjectImport => ProjectImportScan is not null;

    [ObservableProperty] private bool _isProjectImportOpen;
    [ObservableProperty] private bool _isProjectImportBusy;
    [ObservableProperty] private bool _includeProjectSessions = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProjectImportStatus))] private string _projectImportStatus = "";
    public bool HasProjectImportStatus => !string.IsNullOrWhiteSpace(ProjectImportStatus);
    [ObservableProperty] private ProviderDevice? _projectImportDevice;
    [ObservableProperty] private IReadOnlyList<ImportedProjectChoice> _importProjectChoices = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGroupedImportProjects))]
    private IReadOnlyList<ImportedProjectGroup> _importProjectGroups = [];
    public bool HasGroupedImportProjects => ImportProjectGroups.Count != 0;
    public bool ExplainsLocalImportGrouping => ProjectImportDevice is { Host.Length: 0 } && GitImportOriginReader.IsSupported;
    public string ProjectImportScanLabel => ExplainsLocalImportGrouping
        ? UiText.T("扫描会话和本机仓库来源") : UiText.T("扫描会话");

    partial void OnImportProjectChoicesChanged(IReadOnlyList<ImportedProjectChoice> value)
    {
        if (!ExplainsLocalImportGrouping || value.Count == 0 || value.All(row => row.IsOtherFolder))
        { ImportProjectGroups = []; return; }
        var groups = value.Where(row => !row.IsOtherFolder).GroupBy(row =>
            row.Origin is { } origin ? "origin:" + origin.ExactKey : "path:" + row.Location,
            StringComparer.Ordinal).Select(rows =>
            {
                var leaves = rows.ToArray();
                return new ImportedProjectGroup(leaves[0].Origin?.Label ?? leaves[0].Label, leaves);
            }).ToList();
        var other = value.Where(row => row.IsOtherFolder).ToArray();
        if (other.Length > 0) groups.Add(new(UiText.T("其他文件夹"), other, other: true));
        ImportProjectGroups = groups;
    }

    internal bool OwnsLocalProjectImportRoute(ProviderDevice device) =>
        device.Host.Length == 0 && IsProjectImportOpen && ReferenceEquals(ProjectImportDevice, device);

    // The checkbox Click route records explicit input only. Binding writes,
    // scanner defaults and programmatic resets never become user preferences.
    internal void RememberLocalProjectImportChoice(ImportedProjectChoice row, bool selected)
    {
        if (IsProjectImportBusy || ProjectImportDevice is not { } device || !OwnsLocalProjectImportRoute(device) ||
            !ImportProjectChoices.Any(current => ReferenceEquals(current, row))) return;
        row.IsSelected = selected;
        _localProjectImportPicks[row.Location] = selected;
    }

    [RelayCommand]
    private void OpenProjectImport()
    {
        ProjectImportDevice ??= ProviderDevices.FirstOrDefault();
        IsProjectImportOpen = true;
    }

    partial void OnProjectImportDeviceChanged(ProviderDevice? value)
    {
        _projectImportOperation?.Cancel();
        _localProjectImportPicks.Clear();
        OnPropertyChanged(nameof(ExplainsLocalImportGrouping));
        OnPropertyChanged(nameof(ProjectImportScanLabel));
        ImportProjectChoices = [];
        ProjectImportStatus = "";
    }

    [RelayCommand]
    private void CloseProjectImport()
    {
        _projectImportOperation?.Cancel();
        _localProjectImportPicks.Clear();
        IsProjectImportOpen = false;
    }

    [RelayCommand]
    private async Task ScanImportProjects()
    {
        if (IsProjectImportBusy || ProjectImportDevice is not { } device || ProjectImportScan is not { } scan) return;
        await RunProjectImportOperationAsync(async token =>
        {
            var local = device.Host.Length == 0;
            ImportProjectChoices = [];
            var result = await scan(device, token);
            token.ThrowIfCancellationRequested();
            if (local && !OwnsLocalProjectImportRoute(device)) return;
            if (local)
            {
                foreach (var row in result.Projects)
                    if (_localProjectImportPicks.TryGetValue(row.Location, out var selected))
                        row.IsSelected = selected;
                // A successful rescan, including a genuinely empty result,
                // retires choices for vanished roots. An error is not absence.
                if (result.Error is null && _localProjectImportPicks.Count > 0)
                {
                    var available = result.Projects.Select(row => row.Location).ToHashSet(ProjectWorkspace.PathComparer);
                    foreach (var path in _localProjectImportPicks.Keys.Where(path => !available.Contains(path)).ToArray())
                        _localProjectImportPicks.Remove(path);
                }
            }
            ImportProjectChoices = result.Projects;
            ProjectImportStatus = result.Error ?? (ImportProjectChoices.Count == 0
                ? UiText.T("此设备没有找到可导入的会话。") : "");
        }, UiText.T("正在扫描设备上的会话…"));
    }

    [RelayCommand]
    private async Task ImportSelectedProjects()
    {
        if (IsProjectImportBusy || ProjectImportDevice is not { } device || ProjectImportApply is not { } import) return;
        var selected = ImportProjectChoices.Where(project => project.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            ProjectImportStatus = UiText.T("请先选择要导入的项目。");
            return;
        }
        await RunProjectImportOperationAsync(async token =>
        {
            var result = await import(device, selected, IncludeProjectSessions, token);
            token.ThrowIfCancellationRequested();
            if (device.Host.Length == 0 && !OwnsLocalProjectImportRoute(device)) return;
            foreach (var project in selected)
            {
                project.IsSelected = false;
                if (device.Host.Length == 0) _localProjectImportPicks.Remove(project.Location);
            }
            ProjectImportStatus = result;
        }, UiText.T("正在导入项目…"));
    }

    private async Task RunProjectImportOperationAsync(Func<CancellationToken, Task> operation, string status)
    {
        using var cancel = new CancellationTokenSource();
        _projectImportOperation = cancel;
        IsProjectImportBusy = true;
        ProjectImportStatus = status;
        try { await operation(cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or System.Data.Common.DbException or OperationCanceledException)
        {
            ProjectImportStatus = ex.Message;
        }
        finally
        {
            _projectImportOperation = null;
            IsProjectImportBusy = false;
        }
    }
}
