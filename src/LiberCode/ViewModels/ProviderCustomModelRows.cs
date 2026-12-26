using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

/// <summary>A single, identity-bearing model ID in the currently open provider editor.</summary>
public sealed class ProviderCustomModelDraftRow : ObservableObject
{
    private readonly Action<ProviderCustomModelDraftRow> _changed;
    private string _value;

    internal ProviderCustomModelDraftRow(string value, Action<ProviderCustomModelDraftRow> changed)
    {
        _value = value;
        _changed = changed;
    }

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? "")) _changed(this);
        }
    }
}

public sealed partial class SettingsViewModel
{
    private const int MaximumProviderModelRows = 256;
    private const int MaximumInitialModelListLength = 32_768;
    private SettingsProvider? _customModelRowsOwner;
    private ObservableCollection<ProviderCustomModelDraftRow> _providerCustomModelRows = [];
    private sealed record ProviderModelPublication(SettingsProvider Owner,
        ObservableCollection<ProviderCustomModelDraftRow> Rows, string[] Values, string Backing);

    private ProviderModelPublication? _customModelPublication;
    private bool _providerCustomModelLiteral;
    private string _providerCustomModelRowsError = "";

    public ObservableCollection<ProviderCustomModelDraftRow> ProviderCustomModelRows => _providerCustomModelRows;
    public bool ProviderCustomModelLiteral => _providerCustomModelLiteral;
    public bool CanAddProviderCustomModel => OwnsCustomModelRows() && !_providerCustomModelLiteral &&
        _providerCustomModelRows.Count < MaximumProviderModelRows;
    public string ProviderCustomModelRowsError => _providerCustomModelRowsError;
    public bool HasProviderCustomModelRowsError => _providerCustomModelRowsError.Length > 0;

    private bool OwnsCustomModelRows() => IsProviderInstanceOpen && _customModelRowsOwner is not null &&
        ReferenceEquals(SelectedProvider, _customModelRowsOwner);

    private void OpenProviderCustomModelRows(SettingsProvider owner, string value)
    {
        _customModelRowsOwner = owner;
        ReseedProviderCustomModelRows(value);
    }

    // ProviderSetup.ConfiguredModels accepts comma, CR and LF separators.
    // Preserve the original saved string until an actual row edit; empty,
    // whitespace and duplicate legacy entries remain compatible with that parser.
    private static string[]? ReadProviderCustomModelRows(string value)
    {
        if (value.Length > MaximumInitialModelListLength) return null;
        if (value.Length == 0) return [];
        var rows = value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split([',', '\r', '\n'], StringSplitOptions.None);
        return rows.Length > MaximumProviderModelRows ? null : rows;
    }

    private ProviderCustomModelDraftRow NewProviderCustomModelRow(string value) =>
        new(value, OnProviderCustomModelRowEdited);

    private void ReseedProviderCustomModelRows(string value)
    {
        var values = ReadProviderCustomModelRows(value);
        _providerCustomModelLiteral = values is null;
        // Replace the collection atomically: the previous editor's visual
        // rows and delayed commands must not become owners of the new draft.
        _providerCustomModelRows = values is null
            ? []
            : new ObservableCollection<ProviderCustomModelDraftRow>(values.Select(NewProviderCustomModelRow));
        _providerCustomModelRowsError = "";
        NotifyProviderCustomModelRows(replaced: true);
    }

    private void ReconcileProviderCustomModelRows(string value)
    {
        // Invalidation and generated property notifications can synchronously
        // observe a newer backing value before this older callback continues.
        // Never reseed from an observation which is no longer the backing.
        if (_loadingProvider || !OwnsCustomModelRows() ||
            _providerCustomModelLiteral || value != ProviderCustomModels) return;

        // Suppress only this exact editor collection's own publication, while
        // its exact row values still match. In particular one live blank row
        // publishes the empty string but must not disappear. A nested distinct
        // observation is not our echo and follows ordinary reconciliation.
        if (_customModelPublication is { } publication &&
            ReferenceEquals(publication.Owner, _customModelRowsOwner) &&
            ReferenceEquals(publication.Rows, _providerCustomModelRows) &&
            publication.Backing == value &&
            publication.Values.SequenceEqual(_providerCustomModelRows.Select(row => row.Value), StringComparer.Ordinal))
            return;

        // An echo with the same elements does not replace row identity,
        // focus or an intentionally empty row; a different value reseeds.
        // Oversized legacy literal editing stays literal until the next open:
        // never silently migrate the user's existing raw text as they edit it.
        var next = ReadProviderCustomModelRows(value);
        if (next is not null && next.SequenceEqual(_providerCustomModelRows.Select(row => row.Value), StringComparer.Ordinal))
            return;
        ReseedProviderCustomModelRows(value);
    }

    [RelayCommand]
    private void AddProviderCustomModel(ObservableCollection<ProviderCustomModelDraftRow>? rows)
    {
        if (!CanAddProviderCustomModel || !ReferenceEquals(rows, _providerCustomModelRows)) return;
        var owner = _customModelRowsOwner;
        rows!.Add(NewProviderCustomModelRow(""));
        PublishProviderCustomModelRows(owner, rows);
    }

    [RelayCommand]
    private void RemoveProviderCustomModel(ProviderCustomModelDraftRow? row)
    {
        if (!OwnsCustomModelRows() || _providerCustomModelLiteral || row is null || !_providerCustomModelRows.Contains(row)) return;
        var owner = _customModelRowsOwner;
        var rows = _providerCustomModelRows;
        rows.Remove(row);
        PublishProviderCustomModelRows(owner, rows);
    }

    private void OnProviderCustomModelRowEdited(ProviderCustomModelDraftRow row)
    {
        if (!OwnsCustomModelRows() || _providerCustomModelLiteral || !_providerCustomModelRows.Contains(row)) return;
        PublishProviderCustomModelRows(_customModelRowsOwner, _providerCustomModelRows);
    }

    private void PublishProviderCustomModelRows(SettingsProvider? owner, ObservableCollection<ProviderCustomModelDraftRow> rows)
    {
        if (owner is null || !OwnsCustomModelRows() || !ReferenceEquals(owner, _customModelRowsOwner) ||
            !ReferenceEquals(rows, _providerCustomModelRows) || _providerCustomModelLiteral) return;

        // A delimiter typed inside a row is ambiguous. Keep the draft for
        // correction, revoke an outdated detection, and refuse Save/Detect;
        // don't silently reinterpret it as permission to add other model IDs.
        if (rows.Any(row => row.Value.IndexOfAny([',', '\r', '\n']) >= 0))
        {
            _providerCustomModelRowsError = UiText.T("单个模型 ID 不能包含逗号或换行。");
            InvalidateProviderCheck();
        }
        else
        {
            _providerCustomModelRowsError = "";
            var values = rows.Select(row => row.Value).ToArray();
            var value = string.Join(",", values);
            var previous = _customModelPublication;
            var publication = new ProviderModelPublication(owner, rows, values, value);
            _customModelPublication = publication;
            try { ProviderCustomModels = value; }
            finally
            {
                // Nested publications restore their own prior receipt; an
                // unrelated editor/collection is never entitled to this one.
                if (ReferenceEquals(_customModelPublication, publication))
                    _customModelPublication = previous;
            }
        }

        // A synchronous binding notification may have switched the editor.
        // Any remaining notification describes only the current owner.
        NotifyProviderCustomModelRows(replaced: false);
    }

    private bool CanReadProviderCustomModelDraft()
    {
        if (!OwnsCustomModelRows()) return false;
        if (_providerCustomModelLiteral) return true;
        var rows = _providerCustomModelRows.Select(row => row.Value).ToArray();
        if (rows.Any(value => value.IndexOfAny([',', '\r', '\n']) >= 0))
        {
            ProviderFeedback = UiText.T("单个模型 ID 不能包含逗号或换行。");
            return false;
        }
        // Even if a synchronous collection/property observer reenters Save
        // before the edit callback finishes, it cannot save stale backing text.
        if (string.Join(",", rows) == ProviderCustomModels ||
            ReadProviderCustomModelRows(ProviderCustomModels)?.SequenceEqual(rows, StringComparer.Ordinal) == true)
            return true;
        ProviderFeedback = UiText.T("模型列表正在更新，请稍后重试。");
        return false;
    }

    private void NotifyProviderCustomModelRows(bool replaced)
    {
        // CollectionChanged already describes Add/Remove on the same owner.
        // Do not reassign the ItemsSource on a mere edit or self echo.
        if (replaced) OnPropertyChanged(nameof(ProviderCustomModelRows));
        OnPropertyChanged(nameof(ProviderCustomModelLiteral));
        OnPropertyChanged(nameof(CanAddProviderCustomModel));
        OnPropertyChanged(nameof(ProviderCustomModelRowsError));
        OnPropertyChanged(nameof(HasProviderCustomModelRowsError));
    }
}
