using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string ModelFavoritesKey = "composer.modelFavorites";

    // Null means this workspace has never saved favorites, not an empty list.
    public IReadOnlyList<ModelFavorite>? ReadModelFavorites()
    {
        return ReadSetting(ModelFavoritesKey) is { } raw ? DecodeFavorites(raw) : null;
    }

    private static ModelFavorite[]? DecodeFavorites(string raw)
    {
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

    /// <summary>Commits exactly one favorite preference without replacing changes from other local views.</summary>
    public IReadOnlyList<ModelFavorite> SetModelFavorite(ModelFavorite favorite, bool enabled,
        IEnumerable<ModelFavorite> defaults)
    {
        if (string.IsNullOrWhiteSpace(favorite.ProviderInstanceId) || string.IsNullOrWhiteSpace(favorite.ModelId))
            throw new ArgumentException("A provider and model ID are required.", nameof(favorite));
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        using var read = conn.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        read.Parameters.AddWithValue("$key", ModelFavoritesKey);
        var entries = read.ExecuteScalar() is string raw
            ? (DecodeFavorites(raw) ?? throw new InvalidDataException("The saved favorites could not be read.")).ToHashSet()
            : defaults.ToHashSet();
        if (enabled) entries.Add(favorite);
        else entries.Remove(favorite);
        var ordered = OrderFavorites(entries);

        using var write = conn.CreateCommand();
        write.Transaction = tx;
        write.CommandText = """
            INSERT INTO app_settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        write.Parameters.AddWithValue("$key", ModelFavoritesKey);
        write.Parameters.AddWithValue("$value", JsonSerializer.Serialize(ordered, LiberCodeJsonContext.Default.ModelFavoriteArray));
        write.ExecuteNonQuery();
        tx.Commit();
        return ordered;
    }

    public void WriteModelFavorites(IEnumerable<ModelFavorite> favorites) =>
        WriteSetting(ModelFavoritesKey, JsonSerializer.Serialize(OrderFavorites(favorites), LiberCodeJsonContext.Default.ModelFavoriteArray));

    private static ModelFavorite[] OrderFavorites(IEnumerable<ModelFavorite> favorites) => favorites.Distinct()
        .OrderBy(favorite => favorite.ProviderInstanceId, StringComparer.Ordinal)
        .ThenBy(favorite => favorite.ModelId, StringComparer.Ordinal)
        .ToArray();
}
