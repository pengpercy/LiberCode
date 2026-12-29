using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    internal const string ImportedEditorThemesKey = "desktop.appearance.imported-editor-themes";
    private const int MaximumImportedThemes = 12;
    private static readonly ConditionalWeakTable<SqliteOrchestrationEngine, ImportedThemeListeners> ThemeListeners = new();
    private SqliteOrchestrationEngine? _importedEditorThemeStore;
    private ImportedEditorThemeRegistry _importedEditorThemesState = new([], null);
    private long _importedThemeChoiceVisit;

    internal sealed record ImportedThemeRemoval(SqliteOrchestrationEngine Store, ImportedEditorThemeRegistry Registry,
        ImportedEditorTheme Entry, long ChoiceVisit, string Raw);

    internal sealed record ImportedThemeEdit(SqliteOrchestrationEngine Store, ImportedEditorThemeRegistry Registry,
        ImportedEditorTheme Entry, long ChoiceVisit, string Raw);

    // ObservableProperty intentionally keeps a value-equal old record. Resolve
    // the complete value against the current, uniquely named owning registry;
    // a matching name alone must never grant edit authority.
    private ImportedEditorTheme? CanonicalImportedThemeChoice =>
        ChosenImportedEditorTheme is { } choice ? _importedEditorThemesState.Themes.SingleOrDefault(theme => theme == choice) : null;

    public bool CanEditImportedEditorTheme => CanImportEditorThemes &&
        _importedEditorThemesState.Revision is not null && CanonicalImportedThemeChoice is not null;

    internal ImportedThemeEdit? CaptureImportedThemeEdit()
    {
        if (_importedEditorThemeStore is not { } store || !CanEditImportedEditorTheme ||
            CanonicalImportedThemeChoice is not { } entry) return null;
        var registry = _importedEditorThemesState;
        try
        {
            // An edit replaces a record in a registry serialized by this app.
            // Refuse stale or forward-version/unknown metadata instead of
            // silently normalizing or dropping fields from a peer's payload.
            var raw = store.ReadSetting(ImportedEditorThemesKey);
            if (raw is null || raw != JsonSerializer.Serialize(registry, ImportedEditorThemeJsonContext.Default.ImportedEditorThemeRegistry))
                return null;
            if (!ReferenceEquals(_importedEditorThemeStore, store) ||
                !ReferenceEquals(_importedEditorThemesState, registry) ||
                !ReferenceEquals(CanonicalImportedThemeChoice, entry)) return null;
            return new(store, registry, entry, _importedThemeChoiceVisit, raw);
        }
        catch (Exception error) when (IsImportedThemeStoreError(error)) { return null; }
    }

    internal bool OwnsImportedThemeEdit(ImportedThemeEdit edit) =>
        ReferenceEquals(_importedEditorThemeStore, edit.Store) &&
        ReferenceEquals(_importedEditorThemesState, edit.Registry) &&
        ReferenceEquals(CanonicalImportedThemeChoice, edit.Entry) &&
        _importedThemeChoiceVisit == edit.ChoiceVisit && CanEditImportedEditorTheme;

    internal bool TryEditImportedEditorTheme(ImportedThemeEdit edit, ImportedEditorTheme replacement)
    {
        if (!OwnsImportedThemeEdit(edit) || !IsValidImportedTheme(replacement)) return false;
        if (replacement == edit.Entry)
        {
            // A validated semantic no-op is a successful dismissal only for
            // this exact current receipt. Read the durable bytes without a
            // transform, new revision, listener notification or canvas write.
            try
            {
                return string.Equals(edit.Store.ReadSetting(ImportedEditorThemesKey), edit.Raw, StringComparison.Ordinal) &&
                    OwnsImportedThemeEdit(edit);
            }
            catch (Exception error) when (IsImportedThemeStoreError(error)) { return false; }
        }
        return ChangeImportedEditorThemes(current =>
        {
            if (current.Revision is null || current.Revision != edit.Registry.Revision ||
                current.SelectedName != edit.Registry.SelectedName || !current.Themes.SequenceEqual(edit.Registry.Themes) ||
                current.Themes.Any(entry => entry != edit.Entry &&
                    string.Equals(entry.Name, replacement.Name, StringComparison.OrdinalIgnoreCase)))
                return null;
            return current with
            {
                Themes = current.Themes.Select(entry => entry == edit.Entry ? replacement : entry).ToArray(),
                SelectedName = current.SelectedName == edit.Entry.Name ? replacement.Name : current.SelectedName
            };
        }, edit.Raw);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemoveImportedEditorTheme))]
    [NotifyPropertyChangedFor(nameof(CanEditImportedEditorTheme))]
    private ImportedEditorTheme? _chosenImportedEditorTheme;

    partial void OnChosenImportedEditorThemeChanged(ImportedEditorTheme? value) => ++_importedThemeChoiceVisit;

    public bool CanRemoveImportedEditorTheme =>
        CanImportEditorThemes && CanonicalImportedThemeChoice is { } entry &&
        _importedEditorThemesState.SelectedName != entry.Name;

    internal ImportedThemeRemoval? CaptureImportedThemeRemoval()
    {
        if (_importedEditorThemeStore is not { } store || !CanRemoveImportedEditorTheme ||
            CanonicalImportedThemeChoice is not { } entry) return null;
        var registry = _importedEditorThemesState;
        var visit = _importedThemeChoiceVisit;
        try
        {
            // Removing one entry must not rewrite peer metadata elsewhere in
            // the registry. Only a complete, known canonical raw snapshot can
            // authorize this destructive confirmation; the revision alone is
            // not a receipt for the bytes of untouched entries.
            var raw = store.ReadSetting(ImportedEditorThemesKey);
            if (raw is null || raw != JsonSerializer.Serialize(registry, ImportedEditorThemeJsonContext.Default.ImportedEditorThemeRegistry))
                return null;
            if (!ReferenceEquals(_importedEditorThemeStore, store) ||
                !ReferenceEquals(_importedEditorThemesState, registry) ||
                !ReferenceEquals(CanonicalImportedThemeChoice, entry) || _importedThemeChoiceVisit != visit ||
                !CanRemoveImportedEditorTheme) return null;
            return new(store, registry, entry, visit, raw);
        }
        catch (Exception error) when (IsImportedThemeStoreError(error)) { return null; }
    }

    internal bool OwnsImportedThemeRemoval(ImportedThemeRemoval removal) =>
        ReferenceEquals(_importedEditorThemeStore, removal.Store) &&
        ReferenceEquals(_importedEditorThemesState, removal.Registry) &&
        ReferenceEquals(CanonicalImportedThemeChoice, removal.Entry) && _importedThemeChoiceVisit == removal.ChoiceVisit &&
        CanRemoveImportedEditorTheme;

    internal bool TryRemoveImportedEditorTheme(ImportedThemeRemoval removal)
    {
        if (!OwnsImportedThemeRemoval(removal)) return false;
        return ChangeImportedEditorThemes(current =>
        {
            if (current.Revision != removal.Registry.Revision ||
                current.SelectedName != removal.Registry.SelectedName || current.SelectedName == removal.Entry.Name ||
                !current.Themes.SequenceEqual(removal.Registry.Themes) || !current.Themes.Contains(removal.Entry))
                return null;
            return current with { Themes = current.Themes.Where(entry => entry != removal.Entry).ToArray() };
        }, removal.Raw);
    }

    public bool CanImportEditorThemes => _importedEditorThemeStore is not null;
    public IReadOnlyList<ImportedEditorTheme> ImportedEditorThemes => _importedEditorThemesState.Themes;
    public ImportedEditorTheme? ActiveImportedEditorTheme =>
        _importedEditorThemesState.Themes.FirstOrDefault(theme => theme.Name == _importedEditorThemesState.SelectedName);

    internal void InitializeImportedEditorThemes(SqliteOrchestrationEngine? store)
    {
        _importedEditorThemeStore = store;
        if (store is null) return;
        var listeners = ThemeListeners.GetValue(store, _ => new());
        listeners.Owners.Add(new(this));
        try
        {
            if (ReadImportedEditorThemes(store.ReadSetting(ImportedEditorThemesKey)) is { } loaded)
                UseImportedEditorThemes(loaded);
        }
        catch (Exception error) when (IsImportedThemeStoreError(error)) { }
    }

    internal bool TryAddImportedEditorTheme(ImportedEditorTheme theme) =>
        TryAddImportedEditorThemeCore(theme, null);

    internal bool TryAddImportedEditorThemeFromFile(ImportedEditorTheme theme, string sourceName) =>
        TryAddImportedEditorThemeCore(theme, ImportedEditorTheme.FileVariantName(theme, sourceName));

    private bool TryAddImportedEditorThemeCore(ImportedEditorTheme theme, string? variantName)
    {
        if (!IsValidImportedTheme(theme)) return false;
        var added = theme;
        if (!ChangeImportedEditorThemes(current =>
            {
                if (current.Themes.Length >= MaximumImportedThemes) return null;
                var collision = current.Themes.SingleOrDefault(item =>
                    string.Equals(item.Name, theme.Name, StringComparison.OrdinalIgnoreCase));
                added = theme;
                if (collision is not null)
                {
                    // The unchanged file variant may add a distinct canvas,
                    // never replace an existing label or duplicate its color.
                    if (variantName is null || collision.CanvasRgb == theme.CanvasRgb ||
                        current.Themes.Any(item => string.Equals(item.Name, variantName, StringComparison.OrdinalIgnoreCase)))
                        return null;
                    added = theme with { Name = variantName };
                    if (!IsValidImportedTheme(added)) return null;
                }
                return current with { Themes = [.. current.Themes, added] };
            }, requireCanonical: current => variantName is not null && current.Themes.Any(item =>
                string.Equals(item.Name, theme.Name, StringComparison.OrdinalIgnoreCase))))
            return false;
        ChosenImportedEditorTheme = ImportedEditorThemes.FirstOrDefault(item => item.Name == added.Name);
        return true;
    }

    [RelayCommand]
    private void ApplyImportedEditorTheme()
    {
        if (ChosenImportedEditorTheme is not { } selected) return;
        ChangeImportedEditorThemes(current => current.SelectedName != selected.Name && current.Themes.Contains(selected)
            ? current with { SelectedName = selected.Name } : null);
    }

    [RelayCommand]
    private void ResetImportedEditorTheme() =>
        ChangeImportedEditorThemes(current => current.SelectedName is null ? null : current with { SelectedName = null });

    private bool ChangeImportedEditorThemes(Func<ImportedEditorThemeRegistry, ImportedEditorThemeRegistry?> transform,
        string? expectedRaw = null, Func<ImportedEditorThemeRegistry, bool>? requireCanonical = null)
    {
        if (_importedEditorThemeStore is not { } store) return false;
        ImportedEditorThemeRegistry? committed = null;
        try
        {
            if (!store.TryTransformSetting(ImportedEditorThemesKey, value =>
                {
                    if ((expectedRaw is not null && !string.Equals(value, expectedRaw, StringComparison.Ordinal)) ||
                        ReadImportedEditorThemes(value) is not { } current ||
                        // The new file-collision branch must not drop fields
                        // from a newer writer when reserializing the registry.
                        (requireCanonical?.Invoke(current) == true && !string.Equals(value,
                            JsonSerializer.Serialize(current, ImportedEditorThemeJsonContext.Default.ImportedEditorThemeRegistry),
                            StringComparison.Ordinal)) ||
                        transform(current) is not { } next) return null;
                    // Every actual mutation retires older confirmations, even
                    // when later operations recreate identical visible values.
                    var revised = next with { Revision = Guid.NewGuid() };
                    committed = revised;
                    return JsonSerializer.Serialize(revised, ImportedEditorThemeJsonContext.Default.ImportedEditorThemeRegistry);
                }, timeoutSeconds: 1) ||
                committed is not { } accepted || !ReferenceEquals(_importedEditorThemeStore, store)) return false;

            var listeners = ThemeListeners.GetValue(store, _ => new());
            for (var i = listeners.Owners.Count - 1; i >= 0; i--)
            {
                if (!listeners.Owners[i].TryGetTarget(out var model) ||
                    !ReferenceEquals(model._importedEditorThemeStore, store))
                    listeners.Owners.RemoveAt(i);
                else model.UseImportedEditorThemes(accepted);
            }
            return true;
        }
        catch (Exception error) when (IsImportedThemeStoreError(error)) { return false; }
    }

    private void UseImportedEditorThemes(ImportedEditorThemeRegistry state)
    {
        var selection = ChosenImportedEditorTheme?.Name;
        _importedEditorThemesState = state;
        OnPropertyChanged(nameof(ImportedEditorThemes));
        OnPropertyChanged(nameof(ActiveImportedEditorTheme));
        ChosenImportedEditorTheme = state.Themes.FirstOrDefault(theme => theme.Name == selection) ?? ActiveImportedEditorTheme;
        OnPropertyChanged(nameof(CanRemoveImportedEditorTheme));
        OnPropertyChanged(nameof(CanEditImportedEditorTheme));
    }

    private static ImportedEditorThemeRegistry? ReadImportedEditorThemes(string? value)
    {
        if (value is null) return new([], null);
        if (value.Length > 8192) return null;
        try
        {
            var result = JsonSerializer.Deserialize(value, ImportedEditorThemeJsonContext.Default.ImportedEditorThemeRegistry);
            if (result?.Themes is not { Length: <= MaximumImportedThemes } themes ||
                result.Revision == Guid.Empty || themes.Any(theme => !IsValidImportedTheme(theme)) ||
                themes.Select(theme => theme.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != themes.Length ||
                (result.SelectedName is not null && !themes.Any(theme => theme.Name == result.SelectedName)))
                return null;
            return result;
        }
        catch (JsonException) { return null; }
    }

    private static bool IsValidImportedTheme(ImportedEditorTheme? theme) =>
        theme is { CanvasRgb: <= 0xFFFFFF } && ImportedEditorTheme.TryNormalizeName(theme.Name, out var name) &&
        string.Equals(theme.Name, name, StringComparison.Ordinal);

    private static bool IsImportedThemeStoreError(Exception error) =>
        error is DbException or IOException or UnauthorizedAccessException or ObjectDisposedException;

    private sealed class ImportedThemeListeners
    {
        internal List<WeakReference<SettingsViewModel>> Owners { get; } = [];
    }
}

internal sealed record ImportedEditorThemeRegistry(ImportedEditorTheme[] Themes, string? SelectedName)
{
    public Guid? Revision { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ImportedEditorThemeRegistry))]
internal sealed partial class ImportedEditorThemeJsonContext : JsonSerializerContext;
