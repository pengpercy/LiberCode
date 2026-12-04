using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ModelFavoritesTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-model-favorites-");
    private SqliteOrchestrationEngine Open() => new(Path.Combine(_directory.FullName, "workspace.db"));

    [Fact]
    public void EmptyFavoritesStayEmptyAcrossRestart()
    {
        using (var engine = Open())
        {
            Assert.Null(engine.ReadModelFavorites());
            engine.WriteModelFavorites([new("codex", "model")]);
            engine.WriteModelFavorites([]);
        }
        using var reopened = Open();
        Assert.Empty(reopened.ReadModelFavorites()!);
    }

    [Fact]
    public void SameModelIdAcrossProviderInstancesRemainsDistinctWithoutAProviderCatalog()
    {
        ModelFavorite first = new("test-primary", "same/model 📌");
        ModelFavorite second = new("test-secondary", first.ModelId);
        using (var engine = Open())
            engine.WriteModelFavorites([second, first, first]);

        using (var reopened = Open())
        {
            Assert.Equal(new[] { first, second }, reopened.ReadModelFavorites());
            reopened.WriteModelFavorites([second]);
        }

        using var final = Open();
        Assert.Equal(second, Assert.Single(final.ReadModelFavorites()!));
    }

    [Fact]
    public void SameNamedFavoritesSurviveAnOmittedInstanceAndAnEmptyModelManifest()
    {
        var model = new ModelDescriptor("shared-model", "Shared", ProviderDriverKind.Codex, [], "");
        var primary = new ProviderInstanceInfo("codex-work", ProviderDriverKind.Codex, "Work", "", true, true, [model]);
        var secondary = primary with { InstanceId = "codex-home", DisplayName = "Home" };
        var otherModel = model with { Driver = ProviderDriverKind.Claude };
        var otherBrand = new ProviderInstanceInfo("claude-work", ProviderDriverKind.Claude, "Claude", "", true, true, [otherModel]);

        using (var engine = Open())
        {
            var favorites = new HashSet<ModelFavorite>();
            Assert.True(ModelFavoriteCatalog.TryToggle(favorites, primary, model.Id));
            Assert.True(ModelFavoriteCatalog.TryToggle(favorites, secondary, model.Id));
            engine.WriteModelFavorites(favorites);
        }

        using (var engine = Open())
        {
            var saved = engine.ReadModelFavorites()!.ToHashSet();
            var staleManifest = secondary with { Models = [] };
            var visible = new[] { staleManifest, otherBrand }.SelectMany(provider => provider.Models
                .Where(candidate => ModelFavoriteCatalog.IsFavorite(saved, provider, candidate)));
            Assert.Empty(visible);
            Assert.False(ModelFavoriteCatalog.TryToggle(saved, staleManifest, model.Id));
            Assert.True(ModelFavoriteCatalog.TryToggle(saved, otherBrand, otherModel.Id));
            Assert.True(ModelFavoriteCatalog.TryToggle(saved, otherBrand, otherModel.Id));
            engine.WriteModelFavorites(saved);
        }

        using var recovered = Open();
        var restored = recovered.ReadModelFavorites()!.ToHashSet();
        Assert.Equal(2, restored.Count);
        Assert.True(ModelFavoriteCatalog.IsFavorite(restored, primary, model));
        Assert.True(ModelFavoriteCatalog.IsFavorite(restored, secondary, model));
        Assert.False(ModelFavoriteCatalog.IsFavorite(restored, otherBrand, otherModel));
    }

    [Fact]
    public void MissingExactFavoriteDoesNotMoveToOrGetRemovedWithALiveAlias()
    {
        var original = new ModelDescriptor("retired-id", "Original", ProviderDriverKind.Claude, [], "");
        var alias = original with { Id = "different-id", Label = "Replacement", Aliases = [original.Id] };
        var provider = new ProviderInstanceInfo("claude", ProviderDriverKind.Claude, "Claude", "", true, true, [original]);
        using var engine = Open();
        engine.WriteModelFavorites([new(provider.InstanceId, original.Id)]);
        var saved = engine.ReadModelFavorites()!.ToHashSet();
        var changed = provider with { Models = [alias] };

        Assert.False(ModelFavoriteCatalog.IsFavorite(saved, changed, alias));
        Assert.False(ModelFavoriteCatalog.TryToggle(saved, changed, original.Id));
        Assert.True(ModelFavoriteCatalog.TryToggle(saved, changed, alias.Id));
        Assert.True(ModelFavoriteCatalog.IsFavorite(saved, changed, alias));
        Assert.True(ModelFavoriteCatalog.TryToggle(saved, changed, alias.Id));
        engine.WriteModelFavorites(saved);

        Assert.True(ModelFavoriteCatalog.IsFavorite(engine.ReadModelFavorites()!.ToHashSet(), provider, original));
    }

    [Fact]
    public void InvalidJsonDoesNotBlockReadingPreferences()
    {
        using var engine = Open();
        engine.WriteSetting("composer.modelFavorites", "{oops");
        Assert.Null(engine.ReadModelFavorites());
        engine.WriteSetting("composer.modelFavorites", """[null,{},{"providerInstanceId":"codex","modelId":"good"}]""");
        Assert.Equal(new ModelFavorite("codex", "good"), Assert.Single(engine.ReadModelFavorites()!));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
