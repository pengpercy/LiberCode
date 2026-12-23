using Avalonia.Media.Imaging;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspectorArchive))]
    private LocalArchivePreview? _inspectorArchive;
    [ObservableProperty] private LocalArchiveEntry? _selectedInspectorArchiveEntry;
    [ObservableProperty] private string _inspectorArchiveEntryText = "";
    [ObservableProperty] private string _inspectorArchiveEntryStatus = "";
    public bool HasInspectorArchive => InspectorArchive is not null;
    private string _inspectorArchiveFolder = "";
    private LocalZipTree? _zipTree;
    private CancellationTokenSource? _zipEntryRead;
    private long _archiveEntrySelectionEpoch;
    private readonly SemaphoreSlim _zipEntryReadSlot = new(1, 1);
    private readonly HashSet<string> _collapsedZipFolders = new(StringComparer.Ordinal);
    [ObservableProperty] private string _inspectorArchiveFilter = "";
    public bool IsInspectorCompactZip => _zipTree is not null;

    partial void OnInspectorArchiveFilterChanged(string value)
    {
        if (_zipTree is not null) SetInspectorArchiveFolder("");
    }
    [ObservableProperty] private IReadOnlyList<LocalArchiveBrowserRow> _inspectorArchiveRows = [];
    [ObservableProperty] private LocalArchiveBrowserRow? _selectedInspectorArchiveRow;
    public bool CanBrowseInspectorArchiveParent => _inspectorArchiveFolder.Length > 0;

    partial void OnSelectedInspectorArchiveRowChanged(LocalArchiveBrowserRow? value)
    {
        if (value is null || InspectorArchiveRows.Any(row => ReferenceEquals(row, value)))
            SelectedInspectorArchiveEntry = value?.Entry;
    }

    [RelayCommand]
    private void OpenInspectorArchiveRow(LocalArchiveBrowserRow? row)
    {
        if (row is null || !InspectorArchiveRows.Any(candidate => ReferenceEquals(candidate, row))) return;
        if (row.FolderKey is { } key)
        {
            if (_zipTree is null) SetInspectorArchiveFolder(key);
            else if (string.IsNullOrWhiteSpace(InspectorArchiveFilter))
            {
                if (!_collapsedZipFolders.Add(key)) _collapsedZipFolders.Remove(key);
                SetInspectorArchiveFolder("");
            }
        }
        else SelectedInspectorArchiveRow = row;
    }

    [RelayCommand]
    private void BrowseInspectorArchiveParent()
    {
        if (!CanBrowseInspectorArchiveParent) return;
        var slash = _inspectorArchiveFolder.LastIndexOf('/');
        SetInspectorArchiveFolder(slash < 0 ? "" : _inspectorArchiveFolder[..slash]);
    }

    [RelayCommand]
    private void BackToInspectorArchive() => SelectedInspectorArchiveRow = null;

    private void SetInspectorArchiveFolder(string key)
    {
        SelectedInspectorArchiveRow = null;
        SelectedInspectorArchiveEntry = null;
        _inspectorArchiveFolder = key;
        InspectorArchiveRows = _zipTree is not null ? _zipTree.Rows(_collapsedZipFolders, InspectorArchiveFilter)
            : InspectorArchive is { } archive ? LocalArchiveNavigation.ReadChildren(archive, key) : [];
        OnPropertyChanged(nameof(CanBrowseInspectorArchiveParent));
    }


    private void SetInspectorArchive(LocalArchivePreview? value, ArchiveRasterScope? rasterScope = null)
    {
        ResetInspectorArchiveRasterScope();
        SelectedInspectorArchiveEntry = null;
        InspectorArchiveEntryText = InspectorArchiveEntryStatus = "";
        _zipTree = null;
        _collapsedZipFolders.Clear();
        InspectorArchiveFilter = "";
        InspectorArchive = value;
        if (rasterScope is not null && OwnsArchiveRasterScope(rasterScope)) _archiveRasterScope = rasterScope;
        if (value is { IsZip: true }) _zipTree = new(value);
        OnPropertyChanged(nameof(IsInspectorCompactZip));
        SetInspectorArchiveFolder("");
    }

    partial void OnSelectedInspectorArchiveEntryChanged(LocalArchiveEntry? value)
    {
        var epoch = ++_archiveEntrySelectionEpoch;
        var previous = _zipEntryRead;
        _zipEntryRead = null;
        previous?.Cancel();
        RetireInspectorArchiveImage();
        bool CurrentSelection() => epoch == _archiveEntrySelectionEpoch && ReferenceEquals(SelectedInspectorArchiveEntry, value);
        if (!CurrentSelection()) return;
        InspectorArchiveEntryStatus = "";
        if (!CurrentSelection()) return;
        InspectorArchiveEntryText = "";
        if (!CurrentSelection()) return;
        if (InspectorArchive is not { } archive || value is null
            || !archive.Entries.Any(entry => ReferenceEquals(entry, value))) return;

        if (archive.IsZip)
        {
            _ = LoadSelectedZipMemberAsync(archive, value);
            return;
        }
        var outcome = archive.ReadEntry(value.Path, out var data);
        ShowInspectorArchiveEntry(outcome, data);
    }

    private async Task LoadSelectedZipMemberAsync(LocalArchivePreview archive, LocalArchiveEntry entry)
    {
        var rasterScope = _archiveRasterScope is { } scope && IsMountedArchiveRasterScope(scope) &&
            ArchiveMemberPngPreview.IsPngMember(entry) && entry.Size is > 0 and <= ArchiveMemberPngPreview.MaximumBytes ? scope : null;
        Bitmap? image = null;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _zipEntryRead = work;
        var ct = work.Token;
        work.CancelAfter(TimeSpan.FromSeconds(4));
        bool Current() => ReferenceEquals(work, _zipEntryRead) && !_hostLifetime.IsCancellationRequested &&
            ReferenceEquals(InspectorArchive, archive) && ReferenceEquals(SelectedInspectorArchiveEntry, entry);
        try
        {
            await _zipEntryReadSlot.WaitAsync(ct);
            (LocalArchiveEntryResult Result, ReadOnlyMemory<byte> Data) preview;
            try
            {
                preview = await Task.Run(() =>
                {
                    var result = archive.ReadEntry(entry.Path, out var data, ct);
                    if (rasterScope is not null && result == LocalArchiveEntryResult.Available)
                    {
                        ct.ThrowIfCancellationRequested();
                        image = DecodeArchiveMemberPng(entry, data, ct);
                    }
                    return (result, data);
                }, ct);
            }
            finally { _zipEntryReadSlot.Release(); }
            if (!Current()) return;
            ct.ThrowIfCancellationRequested();
            if (image is not null && rasterScope is not null && IsMountedArchiveRasterScope(rasterScope))
            {
                _archiveRasterImage = new(rasterScope, entry, image);
                image = null; // Installed owner now owns retirement, including synchronous reentry.
                NotifyInspectorArchiveImage();
                return;
            }
            ShowInspectorArchiveEntry(preview.Result, preview.Data);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (Current()) InspectorArchiveEntryStatus = UiText.T("归档条目无法预览。");
        }
        finally
        {
            image?.Dispose();
            if (ReferenceEquals(work, _zipEntryRead)) _zipEntryRead = null;
        }
    }

    private void ShowInspectorArchiveEntry(LocalArchiveEntryResult outcome, ReadOnlyMemory<byte> data)
    {
        if (outcome != LocalArchiveEntryResult.Available)
        {
            InspectorArchiveEntryStatus = UiText.T(outcome == LocalArchiveEntryResult.TooLarge
                ? "归档条目过大，无法预览。" : "归档条目无法预览。");
            return;
        }
        if (data.IsEmpty)
        {
            InspectorArchiveEntryStatus = UiText.T("空归档条目。");
            return;
        }
        const int displayBudget = 32 * 1024;
        var span = data.Span;
        var length = Math.Min(span.Length, displayBudget);
        while (length < span.Length && length > 0 && (span[length] & 0xc0) == 0x80) length--;
        try
        {
            if (span[..length].IndexOf((byte)0) >= 0) throw new DecoderFallbackException();
            InspectorArchiveEntryText = new UTF8Encoding(false, true).GetString(span[..length]);
            if (length < span.Length) InspectorArchiveEntryText += "…";
        }
        catch (DecoderFallbackException) { InspectorArchiveEntryStatus = UiText.T("此归档条目不是 UTF-8 文本。"); }
    }
}
