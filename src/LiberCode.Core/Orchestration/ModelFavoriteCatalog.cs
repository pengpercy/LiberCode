using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Projects durable favorites onto the current catalog without migrating them.</summary>
public static class ModelFavoriteCatalog
{
    public static bool IsFavorite(IReadOnlySet<ModelFavorite> favorites, ProviderInstanceInfo provider, ModelDescriptor model) =>
        favorites.Contains(new(provider.InstanceId, model.Id));

    /// <summary>Edits only an exact model still present on this provider instance.</summary>
    public static bool TryToggle(ISet<ModelFavorite> favorites, ProviderInstanceInfo currentProvider, string modelId)
    {
        if (!currentProvider.Models.Any(model => model.Id == modelId)) return false;
        var key = new ModelFavorite(currentProvider.InstanceId, modelId);
        if (!favorites.Remove(key)) favorites.Add(key);
        return true;
    }
}
