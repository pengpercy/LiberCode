using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string ModelFavoritesKey = "composer.modelFavorites";

    // Null means this workspace has never saved favorites, not an empty list.
    public IReadOnlyList<ModelFavorite>? ReadModelFavorites()
    {
        if (ReadSetting(ModelFavoritesKey) is not { } raw)
            return null;
        try
        {
            var entries = JsonSerializer.Deserialize(raw, LiberCodeJsonContext.Default.ModelFavoriteArray);
            return entries?.Where(favorite => favorite is not null &&
                    !string.IsNullOrWhiteSpace(favorite.ProviderInstanceId) &&
                    !string.IsNullOrWhiteSpace(favorite.ModelId))
                .Distinct().ToArray();
        }
        catch (JsonException) { return null; }
    }

    public void WriteModelFavorites(IEnumerable<ModelFavorite> favorites)
    {
        var entries = favorites.Distinct()
            .OrderBy(favorite => favorite.ProviderInstanceId, StringComparer.Ordinal)
            .ThenBy(favorite => favorite.ModelId, StringComparer.Ordinal)
            .ToArray();
        WriteSetting(ModelFavoritesKey, JsonSerializer.Serialize(entries, LiberCodeJsonContext.Default.ModelFavoriteArray));
    }
}
