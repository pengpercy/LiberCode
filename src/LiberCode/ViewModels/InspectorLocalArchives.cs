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
        if (row.FolderKey is { } key) SetInspectorArchiveFolder(key);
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
        InspectorArchiveRows = InspectorArchive is { } archive ? LocalArchiveNavigation.ReadChildren(archive, key) : [];
        OnPropertyChanged(nameof(CanBrowseInspectorArchiveParent));
    }


    private void SetInspectorArchive(LocalArchivePreview? value)
    {
        SelectedInspectorArchiveEntry = null;
        InspectorArchiveEntryText = InspectorArchiveEntryStatus = "";
        InspectorArchive = value;
        SetInspectorArchiveFolder("");
    }

    partial void OnSelectedInspectorArchiveEntryChanged(LocalArchiveEntry? value)
    {
        InspectorArchiveEntryText = InspectorArchiveEntryStatus = "";
        if (InspectorArchive is not { } archive || value is null
            || !archive.Entries.Any(entry => ReferenceEquals(entry, value))) return;

        var outcome = archive.ReadEntry(value.Path, out var data);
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
