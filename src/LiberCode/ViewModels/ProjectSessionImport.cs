using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ImportedProjectChoice(string location, IReadOnlyList<NativeSessionCandidate> sessions) : ObservableObject
{
    [ObservableProperty] private bool _isSelected;
    public string Location { get; } = location;
    public IReadOnlyList<NativeSessionCandidate> Sessions { get; } = sessions;
    public string Label => Location.TrimEnd('/', '\\').Split('/', '\\')[^1];
    public string SessionCount => string.Format(UiText.T("{0} 个会话"), Sessions.Count);
}

public sealed partial class SettingsViewModel
{
    internal Func<ProviderDevice, CancellationToken, Task<(IReadOnlyList<ImportedProjectChoice> Projects, string? Error)>>? ProjectImportScan { get; set; }
    internal Func<ProviderDevice, IReadOnlyList<ImportedProjectChoice>, bool, CancellationToken, Task<string>>? ProjectImportApply { get; set; }
    private CancellationTokenSource? _projectImportOperation;
    public bool SupportsProjectImport => ProjectImportScan is not null;

    [ObservableProperty] private bool _isProjectImportOpen;
    [ObservableProperty] private bool _isProjectImportBusy;
    [ObservableProperty] private bool _includeProjectSessions = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProjectImportStatus))] private string _projectImportStatus = "";
    public bool HasProjectImportStatus => !string.IsNullOrWhiteSpace(ProjectImportStatus);
    [ObservableProperty] private ProviderDevice? _projectImportDevice;
    [ObservableProperty] private IReadOnlyList<ImportedProjectChoice> _importProjectChoices = [];

    internal bool OwnsLocalProjectImportRoute(ProviderDevice device) =>
        device.Host.Length == 0 && IsProjectImportOpen && ReferenceEquals(ProjectImportDevice, device);

    [RelayCommand]
    private void OpenProjectImport()
    {
        ProjectImportDevice ??= ProviderDevices.FirstOrDefault();
        IsProjectImportOpen = true;
    }

    partial void OnProjectImportDeviceChanged(ProviderDevice? value)
    {
        _projectImportOperation?.Cancel();
        ImportProjectChoices = [];
        ProjectImportStatus = "";
    }

    [RelayCommand]
    private void CloseProjectImport()
    {
        _projectImportOperation?.Cancel();
        IsProjectImportOpen = false;
    }

    [RelayCommand]
    private async Task ScanImportProjects()
    {
        if (IsProjectImportBusy || ProjectImportDevice is not { } device || ProjectImportScan is not { } scan) return;
        await RunProjectImportOperationAsync(async token =>
        {
            ImportProjectChoices = [];
            var result = await scan(device, token);
            token.ThrowIfCancellationRequested();
            if (device.Host.Length == 0 && !OwnsLocalProjectImportRoute(device)) return;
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
            foreach (var project in selected) project.IsSelected = false;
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
