using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed record InspectorSqliteChoice(WorkspaceSqliteTablePreview Table)
{
    public override string ToString() =>
        $"{Table.Name} ({(Table.RowCountCapped ? "≥" : "")}{Table.RowCount} {UiText.T(Table.RowCount == 1 ? "行（单数）" : "行（复数）")})";
}

public sealed partial class MainWindowViewModel
{
    private static async Task<ExtendedInspectorContent> LoadWorkspaceSqliteSnapshotAsync(string full, string root)
    {
        var failure = new ExtendedInspectorContent(UiText.T("无法预览此 SQLite 快照。仅支持没有日志或 WAL 附属文件的完整本地数据库。"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var token = timeout.Token;
        try
        {
            // Restrict this new database surface to the current ordinary
            // local checkout. The existing reader takes one bounded snapshot.
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, [root], token) is not { } identity)
                return failure;
            var info = new FileInfo(full);
            var version = new InspectorFileVersion(full, identity, info.Length, info.LastWriteTimeUtc);
            if (!await WorkspaceSqliteSnapshotPreview.HasNoAdjacentStateFilesAsync(full, root, identity, token))
                return failure;
            var bytes = await ReadVerifiedPreviewBytesAsync(full, root, [root],
                OwnedSqliteAttachmentPreview.MaximumFileBytes, version, token);
            if (bytes is null || !await WorkspaceSqliteSnapshotPreview.HasNoAdjacentStateFilesAsync(full, root, identity, token) ||
                File.GetLastWriteTimeUtc(full) != version.Modified || new FileInfo(full).Length != version.Length)
                return failure;
            var tables = WorkspaceSqliteSnapshotPreview.Read(bytes, token);
            return tables is null ? failure : new(tables.Count == 0 ? UiText.T("无可预览的数据表") : "", Sqlite: tables);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { return failure; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return failure;
        }
    }

    private sealed record InspectorSqliteOwner(IReadOnlyList<InspectorSqliteChoice> Tables,
        InlineFileReference File, string Project, string Root, int Request, long Visit);
    private InspectorSqliteOwner? _inspectorSqliteOwner;
    private InspectorSqliteChoice? _selectedInspectorSqliteChoice;

    private bool OwnsInspectorSqlite(InspectorSqliteOwner owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.Project &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root;

    private bool IsMountedInspectorSqlite(InspectorSqliteOwner owner) =>
        ReferenceEquals(_inspectorSqliteOwner, owner) && OwnsInspectorSqlite(owner) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing;

    public bool HasInspectorSqlitePreview => _inspectorSqliteOwner is { } owner && IsMountedInspectorSqlite(owner);
    public bool HasInspectorSqliteTables => HasInspectorSqlitePreview && _inspectorSqliteOwner!.Tables.Count != 0;
    public IReadOnlyList<InspectorSqliteChoice> InspectorSqliteChoices =>
        HasInspectorSqlitePreview ? _inspectorSqliteOwner!.Tables : [];
    public InspectorSqliteChoice? SelectedInspectorSqliteChoice
    {
        get => HasInspectorSqliteTables ? _selectedInspectorSqliteChoice : null;
        set
        {
            if (_inspectorSqliteOwner is not { } owner || !IsMountedInspectorSqlite(owner) ||
                value is null || !owner.Tables.Any(choice => ReferenceEquals(choice, value)) ||
                ReferenceEquals(_selectedInspectorSqliteChoice, value)) return;
            _selectedInspectorSqliteChoice = value;
            NotifyInspectorSqlite();
        }
    }
    public XlsxSheetPreview? InspectorSqliteGridSheet => SelectedInspectorSqliteChoice?.Table.Grid is { Rows.Count: > 1 } grid ? grid : null;
    public bool HasInspectorSqliteDataRows => InspectorSqliteGridSheet is not null;
    public bool IsInspectorSqliteEmptyTable => SelectedInspectorSqliteChoice?.Table.Grid.Rows.Count == 1;
    public string InspectorSqliteEmptyHeaders => IsInspectorSqliteEmptyTable
        ? string.Join(" · ", SelectedInspectorSqliteChoice!.Table.Grid.Rows[0]) : "";

    private void InstallInspectorSqlite(IReadOnlyList<WorkspaceSqliteTablePreview> tables, InlineFileReference file,
        string project, string root, int request, long visit)
    {
        var owner = new InspectorSqliteOwner(tables.Select(table => new InspectorSqliteChoice(table)).ToArray(),
            file, project, root, request, visit);
        if (!OwnsInspectorSqlite(owner)) return;
        _inspectorSqliteOwner = owner;
        _selectedInspectorSqliteChoice = owner.Tables.FirstOrDefault();
        NotifyInspectorSqlite();
    }

    private void ResetInspectorSqlite()
    {
        if (_inspectorSqliteOwner is null) return;
        _inspectorSqliteOwner = null;
        _selectedInspectorSqliteChoice = null;
        NotifyInspectorSqlite();
    }

    private void RefreshInspectorSqliteScope()
    {
        if (_inspectorSqliteOwner is not { } owner) return;
        if (!OwnsInspectorSqlite(owner)) { ResetInspectorSqlite(); return; }
        if (!IsMountedInspectorSqlite(owner)) _selectedInspectorSqliteChoice = owner.Tables.FirstOrDefault();
        NotifyInspectorSqlite();
    }

    private void NotifyInspectorSqlite()
    {
        OnPropertyChanged(nameof(HasInspectorSqlitePreview));
        OnPropertyChanged(nameof(HasInspectorSqliteTables));
        OnPropertyChanged(nameof(InspectorSqliteChoices));
        OnPropertyChanged(nameof(SelectedInspectorSqliteChoice));
        OnPropertyChanged(nameof(InspectorSqliteGridSheet));
        OnPropertyChanged(nameof(HasInspectorSqliteDataRows));
        OnPropertyChanged(nameof(IsInspectorSqliteEmptyTable));
        OnPropertyChanged(nameof(InspectorSqliteEmptyHeaders));
    }
}
