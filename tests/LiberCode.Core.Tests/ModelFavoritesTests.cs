using LiberCode.Contracts;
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
