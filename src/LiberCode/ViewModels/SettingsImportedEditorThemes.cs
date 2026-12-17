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

    [ObservableProperty]
    private ImportedEditorTheme? _chosenImportedEditorTheme;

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

    internal bool TryAddImportedEditorTheme(ImportedEditorTheme theme)
    {
        if (!IsValidImportedTheme(theme)) return false;
        if (!ChangeImportedEditorThemes(current =>
            current.Themes.Length < MaximumImportedThemes && !current.Themes.Any(t =>
                string.Equals(t.Name, theme.Name, StringComparison.OrdinalIgnoreCase))
                ? current with { Themes = [.. current.Themes, theme] } : null))
            return false;
        ChosenImportedEditorTheme = ImportedEditorThemes.FirstOrDefault(item => item.Name == theme.Name);
        return true;
    }

    [RelayCommand]
    private void ApplyImportedEditorTheme()
    {
        if (ChosenImportedEditorTheme is not { } selected) return;
        ChangeImportedEditorThemes(current => current.Themes.Contains(selected)
            ? current with { SelectedName = selected.Name } : null);
    }

    [RelayCommand]
    private void ResetImportedEditorTheme() =>
        ChangeImportedEditorThemes(current => current.SelectedName is null ? null : current with { SelectedName = null });

    private bool ChangeImportedEditorThemes(Func<ImportedEditorThemeRegistry, ImportedEditorThemeRegistry?> transform)
    {
        if (_importedEditorThemeStore is not { } store) return false;
        ImportedEditorThemeRegistry? committed = null;
        try
        {
            if (!store.TryTransformSetting(ImportedEditorThemesKey, value =>
                {
                    if (ReadImportedEditorThemes(value) is not { } current ||
                        transform(current) is not { } next) return null;
                    committed = next;
                    return JsonSerializer.Serialize(next, ImportedEditorThemeJsonContext.Default.ImportedEditorThemeRegistry);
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
    }

    private static ImportedEditorThemeRegistry? ReadImportedEditorThemes(string? value)
    {
        if (value is null) return new([], null);
        if (value.Length > 8192) return null;
        try
        {
            var result = JsonSerializer.Deserialize(value, ImportedEditorThemeJsonContext.Default.ImportedEditorThemeRegistry);
            if (result?.Themes is not { Length: <= MaximumImportedThemes } themes ||
                themes.Any(theme => !IsValidImportedTheme(theme)) ||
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

internal sealed record ImportedEditorThemeRegistry(ImportedEditorTheme[] Themes, string? SelectedName);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ImportedEditorThemeRegistry))]
internal sealed partial class ImportedEditorThemeJsonContext : JsonSerializerContext;
