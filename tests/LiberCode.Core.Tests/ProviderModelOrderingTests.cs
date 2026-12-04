using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderModelOrderingTests
{
    [Fact]
    public void CustomOrderIsStableAndFavoritesKeepTheirOwnGroup()
    {
        string[] inventory = ["one", "two", "three", "four", "five", "six"];
        string[] order = ["disconnected", "five", "three", "four", "two"];
        bool IsFavorite(string model) => model is "four" or "two";
        var sorted = ProviderModelOrdering.Sort(inventory, model => model, order);
        Assert.Equal(["five", "three", "four", "two", "one", "six"], sorted);

        var grouped = ProviderModelOrdering.Sort(inventory, model => model, order, IsFavorite);
        Assert.Equal(["four", "two", "five", "three", "one", "six"], grouped);
        Assert.Equal(0, ProviderModelOrdering.AdjacentInGroup(grouped, 1, -1, IsFavorite));
        Assert.Equal(-1, ProviderModelOrdering.AdjacentInGroup(grouped, 1, 1, IsFavorite));
        Assert.Equal(-1, ProviderModelOrdering.AdjacentInGroup(grouped, 2, -1, IsFavorite));

        // Search still scores against the correct fields, using configured order only for ties.
        Assert.Equal(sorted, ModelPickerSearch.Rank(sorted, "family",
            item => new ModelPickerSearch.Fields("family", "codex", "Codex", item)));
    }

    [Fact]
    public void FavoritesFollowSidebarOrderAcrossCatalogRefreshAndRetainPerInstanceModelOrder()
    {
        string[] sidebar = ["grok", "cursor-work", "cursor-home"];
        var stars = new[] { new ModelFavorite("cursor-work", "one"), new("cursor-home", "one"),
            new("grok", "one"), new("cursor-work", "two") }.ToHashSet();
        var grok = Fixture("grok", ProviderDriverKind.Grok, ["one"]);
        var cursorWork = Fixture("cursor-work", ProviderDriverKind.Cursor, ["one", "two", "other"]);
        var cursorHome = Fixture("cursor-home", ProviderDriverKind.Cursor, ["one"]);
        string[] expected = ["grok/one", "cursor-work/two", "cursor-work/one", "cursor-home/one"];

        // Discovery order is not the left-hand provider order. Also simulate a
        // partial refresh and then the same providers and models returning in a different order.
        Assert.Equal(expected, VisibleFavorites([cursorWork, cursorHome, grok]));
        Assert.Equal(["grok/one", "cursor-home/one"], VisibleFavorites([cursorWork with { Models = [] }, grok, cursorHome]));
        Assert.Equal(expected, VisibleFavorites([grok, cursorWork with { Models = cursorWork.Models.Reverse().ToArray() }, cursorHome]));
        Assert.Equal(4, stars.Count);

        string[] VisibleFavorites(IReadOnlyList<ProviderInstanceInfo> inventory)
        {
            var models = inventory.SelectMany(provider => ProviderModelOrdering.Sort(provider.Models, model => model.Id,
                provider.InstanceId == "cursor-work" ? ["two", "one"] : null)
                .Where(model => ModelFavoriteCatalog.IsFavorite(stars, provider, model))
                .Select(model => (Provider: provider, Model: model)));
            return ProviderModelOrdering.SortByProviderOrder(models, item => item.Provider.InstanceId, sidebar)
                .Select(item => $"{item.Provider.InstanceId}/{item.Model.Id}").ToArray();
        }

        static ProviderInstanceInfo Fixture(string id, ProviderDriverKind driver, string[] slugs) =>
            new(id, driver, id, "", true, true,
                slugs.Select(slug => new ModelDescriptor(slug, slug, driver, [], "")).ToArray());
    }

    [Fact]
    public void OrderIsPerInstanceAndPersistsWithoutChangingProviderConfiguration()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-picker-order-");
        try
        {
            var database = Path.Combine(directory.FullName, "orchestration.db");
            using (var store = new SqliteOrchestrationEngine(database))
            {
                store.WriteSetting("providers.configured", "unchanged");
                store.WriteModelOrder("work", ["third", "first", "third", ""]);
                store.WriteModelOrder("personal", ["first", "third"]);
            }
            using var reopened = new SqliteOrchestrationEngine(database);
            Assert.Equal(["third", "first"], reopened.ReadModelOrder("work"));
            Assert.Equal(["first", "third"], reopened.ReadModelOrder("personal"));
            Assert.Empty(reopened.ReadModelOrder("unknown"));
            reopened.WriteModelOrder("work", []);
            Assert.Empty(reopened.ReadModelOrder("work"));
            Assert.Equal("unchanged", reopened.ReadSetting("providers.configured"));
            Assert.Equal(["first", "third"], reopened.ReadModelOrder("personal"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void UpgradeNoticeMatchesPinnedManifestAndSearchWithoutInventingMissingModels()
    {
        var installed = ProviderSetup.ParseCliModelCompatibilityVersion(ProviderDriverKind.Codex, "codex-cli 0.152.0\n");
        Assert.Equal(new Version(0, 152, 0), installed);
        var discovered = new ModelDescriptor("openai.gpt-6-astra", "Actual provisioned Astra", ProviderDriverKind.Codex, [], "");
        var codex = ProviderSetup.GetProviderModelUpdateRequirements(ProviderDriverKind.Codex, installed, [discovered]);
        Assert.Equal(["GPT-6.1 Sol", "GPT-6 Luna"], codex.Select(model => model.Label));
        var all = ProviderModelUpdateNotice.Match(codex, "");
        Assert.Equal("0.155.0", all!.MinimumVersion);
        var sol = ProviderModelUpdateNotice.Match(codex, " GPT-6.1-SOL ");
        Assert.Equal("GPT-6.1 Sol", Assert.Single(sol!.ModelNames));
        Assert.Equal("0.153.0", sol.MinimumVersion);
        Assert.Null(ProviderModelUpdateNotice.Match(codex, "Astra"));
        Assert.Null(ProviderModelUpdateNotice.Match(codex, "GPT Luna"));

        var claude = ProviderSetup.GetProviderModelUpdateRequirements(ProviderDriverKind.Claude, new Version(2, 1, 293), []);
        Assert.Equal("Claude Fable 5.2", Assert.Single(claude).Label);
        Assert.Equal("2.1.321", ProviderModelUpdateNotice.Match(claude, "fable")!.MinimumVersion);
        Assert.Empty(ProviderSetup.GetProviderModelUpdateRequirements(ProviderDriverKind.Claude, new Version(2, 1, 321), []));
        Assert.Empty(ProviderSetup.GetProviderModelUpdateRequirements(ProviderDriverKind.Claude, null, []));
        Assert.Null(ProviderSetup.ParseCliModelCompatibilityVersion(ProviderDriverKind.Codex, "codex-cli 0.155.0-alpha.2"));
    }

    [Fact]
    public async Task ClaudeDetectionReturnsUpgradeInformationWithoutMakingTheGatedModelSelectable()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-picker-update-");
        try
        {
            var binary = Path.Combine(directory.FullName, "claude");
            await File.WriteAllTextAsync(binary, """
                #!/bin/sh
                if [ "$1" = '--version' ]; then
                    printf '%s\n' '2.1.293 (Claude Code)'
                elif [ "$1 $2" = 'auth status' ]; then
                    printf '%s\n' '{"loggedIn":true}'
                else
                    read -r request
                    printf '%s\n' '{"type":"control_response","response":{"request_id":"models","response":{"models":[{"value":"claude-sonnet-5-5","displayName":"Sonnet","resolvedModel":"claude-sonnet-5-5"}]}}}'
                fi
                """);
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var provider = new ProviderInstanceInfo("current", ProviderDriverKind.Claude, "Work Claude", "", false, false, [],
                new ProviderConfiguration(BinaryPath: binary));
            var setup = new ProviderSetup(directory.FullName);
            var detected = await setup.DetectAsync(provider, "");
            Assert.Equal(ProviderHealth.Ready, detected.Health);
            Assert.Equal("claude-fable-5-2", Assert.Single(detected.Instance.ModelUpdateRequirements!).Slug);
            Assert.Contains(detected.Instance.Models, model => model.Id == "claude-sonnet-5-5");
            Assert.DoesNotContain(detected.Instance.Models, model => model.Id == "claude-fable-5-2");
        }
        finally { directory.Delete(recursive: true); }
    }
}
