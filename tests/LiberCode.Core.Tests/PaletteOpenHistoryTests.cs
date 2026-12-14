using System.Text.Json.Nodes;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PaletteOpenHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);

    private static List<PaletteThreadPick> Open(IReadOnlyList<PaletteThreadPick> previous, DateTimeOffset at, string raw) =>
        PaletteThreadPick.Record(previous, "target", new ThreadSearchQuery(raw).PalettePickKey, at, titleHit: true);

    [Fact]
    public void QuickReopenAdvancesThePickNotTheDecayClock()
    {
        // T3 paletteSearch.test.ts:566-597; native v1 comparison keys are uppercase.
        var first = Open([], Now, "  Upl ");
        Assert.Equal(new PaletteThreadPick("target", "UPL", Now) { Score = 1 }, Assert.Single(first));
        var quick = Open(first, Now.AddMinutes(1), "uploadthing");
        Assert.Equal(2, quick.Count);
        Assert.Equal(new PaletteThreadPick("target", "UPLOADTHING", Now.AddMinutes(1))
            { Score = 1, ScoredAt = Now }, quick[0]);
        Assert.Equal(new PaletteThreadPick("target", "UPL", Now), quick[1]);

        var query = new ThreadSearchQuery("upload");
        double? Rank(PaletteThreadPick? pick) =>
            query.ScorePaletteTitle("Upload notes", Now.AddDays(-30), Now.AddDays(1), pick);
        // A single full token within a longer title has T3 quality 1, not a
        // whole-name bonus, keyword hit, or our internal integer ordering key.
        Assert.False(query.IsPaletteWholeName("Upload notes"));
        Assert.Equal(14, query.ScorePaletteTerm("Upload notes"));
        var control = 1 + Math.Pow(2, -31d / 14);
        var expected = control + .5 * Math.Log2(1 + Math.Pow(2, -1d / 14));
        Assert.Equal(control, Rank(null)!.Value, 9);
        Assert.Equal(expected, Rank(first[0])!.Value, 9);
        Assert.Equal(Rank(first[0])!.Value, Rank(quick[0])!.Value, 9);
        Assert.Null(query.ScorePaletteTitle("Download notes", Now, Now, first[0]));

        var later = Open(quick, Now.AddDays(14), new string('x', 50));
        Assert.Equal(1.5, later[0].Score);
        Assert.Null(later[0].ScoredAt);
        Assert.Equal([new string('X', 32), "UPLOADTHING", "UPL"], later.Select(item => item.Query));
        var again = Open(later, Now.AddDays(15), "upl");
        Assert.Equal([("UPL", Now.AddDays(15)), (new string('X', 32), Now.AddDays(14)),
            ("UPLOADTHING", Now.AddMinutes(1))], again.Select(item => (item.Query, item.At)));
    }

    [Fact]
    public void CountAgainAtTenMinutesAndExpirePicksOnlyAfterTwentyOneDays()
    {
        var first = Open([], Now, "upl");
        var nine = Open(first, Now.AddMinutes(9), "upload");
        var ten = Open(nine, Now.AddMinutes(10), "uploaded");
        Assert.Null(ten[0].ScoredAt);
        Assert.Equal(1 + Math.Pow(2, -10d / (14 * 24 * 60)), ten[0].Score!.Value, 12);
        var boundary = Open(first, Now.AddDays(21), new string('x', 31) + "📁");
        Assert.Equal([new string('X', 31), "UPL"], boundary.Select(item => item.Query));
        var expired = Open(first, Now.AddDays(21).AddMilliseconds(1), "fresh");
        Assert.Equal(new PaletteThreadPick("target", "FRESH", Now.AddDays(21).AddMilliseconds(1))
            { Score = 1 }, Assert.Single(expired));

        var query = new ThreadSearchQuery("upload");
        Assert.Equal(2.5,
            query.ScorePaletteTitle("Upload notes", Now, Now, first[0] with { Score = 12 }));
        Assert.Null(new ThreadSearchQuery("up").ScorePaletteTitle("Upload notes", Now, Now, first[0]));
    }

    [Fact]
    public void MetadataCannotReplaceRefreshOrEvictAnOpenAnchor()
    {
        var first = Open([], Now, "upl");
        var quick = Open(first, Now.AddMinutes(1), "upl");
        var saved = Assert.Single(quick);
        Assert.Equal(Now, saved.ScoredAt);
        Assert.Equal(Now.AddMinutes(1), saved.At);
        var rows = PaletteThreadPick.Record(quick, "target", "UPL", Now.AddDays(1), titleHit: false);
        Assert.Equal(saved, Assert.Single(rows));
        for (var i = 1; i <= 3; i++)
            rows = PaletteThreadPick.Record(rows, "target", "META" + i, Now.AddDays(i + 1), titleHit: false);
        Assert.Equal(["META3", "META2", "UPL"], rows.Select(row => row.Query));
        Assert.Equal(saved, Assert.Single(rows, row => row.Score is not null));
        var next = Open(rows, Now.AddDays(14), "upl");
        Assert.Equal(1.5, next[0].Score);
        Assert.Null(next[0].ScoredAt);

        var full = Enumerable.Range(0, 191).Select(i => new PaletteThreadPick("other" + i, "META", Now.AddHours(1)))
            .Append(saved).ToArray();
        var declined = PaletteThreadPick.Record(full, "different", "META", Now.AddDays(1), titleHit: false);
        Assert.Equal(full, declined);
        var expired = PaletteThreadPick.Record(rows, "target", "UPL", saved.At.AddDays(21).AddMilliseconds(1), titleHit: false);
        Assert.All(expired, row => Assert.Null(row.Score));
    }

    [Fact]
    public void StaleTitleBranchAndPromotedProjectCannotRewriteTheSameKeyAcrossConnections()
    {
        const string key = "palette.thread-picks.v1";
        const string title = "Uploadthing notes";
        var root = Directory.CreateTempSubdirectory("libercode-open-owner-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            var folder = root.CreateSubdirectory("folder").FullName;
            using var writer = new SqliteOrchestrationEngine(path);
            using var other = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            writer.WriteSetting("project.location:demo", root.FullName);
            // Promotion adopts the title as project name: only the project ID differs afterwards.
            var id = writer.CreateThread("demo", title, title,
                new ModelSelection("test", ProviderDriverKind.Codex, "fixture", "")).ThreadId;
            void Branch(string name) => other.WriteThreadUiStates([KeyValuePair.Create(id,
                new ThreadUiState(false, false, false, null, false, null, "refs/heads/" + name, folder))]);
            Branch("base");
            var origin = new PalettePickOrigin(id, "demo", title, title, "base", true);
            var query = new ThreadSearchQuery("upl");
            writer.RecordPaletteThreadPick(origin, query, Now);
            writer.RecordPaletteThreadPick(origin, query, Now.AddMinutes(1));
            var before = other.ReadSetting(key);
            var saved = Assert.Single(other.ReadPaletteThreadPicks(Now.AddMinutes(1)));
            Assert.Equal(1d, saved.Score);
            Assert.Equal(Now, saved.ScoredAt);

            other.RenameThread(id, "Upload renamed");
            writer.RecordPaletteThreadPick(origin, query, Now.AddDays(1));
            Assert.Equal(before, other.ReadSetting(key));
            other.RenameThread(id, title);
            Branch("upl"); // Now the branch beats the title prefix.
            writer.RecordPaletteThreadPick(origin, query, Now.AddDays(2));
            Assert.Equal(before, other.ReadSetting(key));
            writer.RecordPaletteThreadPick(origin with { Branch = "upl" }, query, Now.AddDays(2));
            Assert.Equal(before, other.ReadSetting(key)); // A stale winning flag alone is insufficient.
            var metadata = origin with { Branch = "upl", TitleWon = false };
            writer.RecordPaletteThreadPick(metadata, query, Now.AddDays(3));
            Assert.Equal(before, other.ReadSetting(key));
            foreach (var term in new[] { "meta1", "meta2", "meta3" })
            {
                Branch(term);
                writer.RecordPaletteThreadPick(metadata with { Branch = term }, new ThreadSearchQuery(term), Now.AddDays(4));
            }
            var history = other.ReadPaletteThreadPicks(Now.AddDays(4));
            Assert.Equal(["META3", "META2", "UPL"], history.Select(row => row.Query));
            Assert.Equal(saved, Assert.Single(history, row => row.Score.HasValue));
            Branch("base");
            writer.RecordPaletteThreadPick(origin, query, Now.AddDays(14));
            var later = other.ReadPaletteThreadPicks(Now.AddDays(14))[0];
            Assert.Equal(1.5, later.Score);
            Assert.Null(later.ScoredAt);

            var prior = writer.ReadSetting(key);
            var promotion = Assert.IsType<ThreadFolderPromotion>(other.PromoteThreadFolder(id, "demo", folder));
            var moved = Assert.Single(promotion.Threads);
            Assert.NotEqual("demo", moved.ProjectId);
            Assert.Equal((id, title, title), (moved.ThreadId, moved.Title, moved.ProjectName));
            writer.RecordPaletteThreadPick(origin, query, Now.AddDays(15));
            Assert.Equal(prior, other.ReadSetting(key));
            writer.RecordPaletteThreadPick(origin with { ProjectId = moved.ProjectId }, query, Now.AddDays(15));
            Assert.Equal(Now.AddDays(15), other.ReadPaletteThreadPicks(Now.AddDays(15))[0].At);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void EscapedLegacyIdsCannotMakeTheUpdatedListUnreadable()
    {
        const string key = "palette.thread-picks.v1";
        var root = Directory.CreateTempSubdirectory("libercode-open-bound-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var id = store.CreateThread("demo", "Demo", "Notes",
                new ModelSelection("test", ProviderDriverKind.Codex, "fixture", "")).ThreadId;
            var rows = new JsonArray();
            for (var i = 0; i < 195; i++)
                rows.Add(new JsonObject { ["ThreadId"] = new string('中', 190) + i,
                    ["Query"] = "OLD", ["At"] = Now.AddMinutes(-i - 1) });
            store.WriteSetting(key, rows.ToJsonString().Replace("\\u4E2D", "中", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(192, store.ReadPaletteThreadPicks(Now).Count);
            store.RecordPaletteThreadPick(new PalettePickOrigin(id, "demo", "Demo", "Notes", "", true),
                new ThreadSearchQuery("notes"), Now);
            Assert.InRange(store.ReadSetting(key)!.Length, 1, 128000);
            var saved = store.ReadPaletteThreadPicks(Now);
            Assert.InRange(saved.Count, 2, 191);
            Assert.Equal(id, saved[0].ThreadId);
            Assert.Equal(1d, saved[0].Score);
            Assert.Equal(Now.AddMinutes(-1), saved[1].At);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void OnlyConfirmedTitlePicksCarryADecayingScoreAcrossConnections()
    {
        const string key = "palette.thread-picks.v1";
        var root = Directory.CreateTempSubdirectory("libercode-open-score-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var seed = new SqliteOrchestrationEngine(path);
            var model = new ModelSelection("test", ProviderDriverKind.Codex, "fixture", "");
            var title = "Uploadthing notes " + new string('x', 50);
            var id = seed.CreateThread("demo", "Demo", title, model).ThreadId;
            var other = seed.CreateThread("demo", "Demo", "Other", model).ThreadId;
            var legacy = new JsonArray(new JsonObject { ["ThreadId"] = other, ["Query"] = "OTHER", ["At"] = Now });
            seed.WriteSetting(key, legacy.ToJsonString());
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            void Choose(string raw, DateTimeOffset at, string? shown = null)
            {
                var query = new ThreadSearchQuery(raw);
                var origin = new PalettePickOrigin(id, "demo", "Demo", shown ?? title, "", true);
                store.RecordPaletteThreadPick(origin, query, at);
            }
            Choose("up", Now); // A short key must not create a frequency boost.
            Choose("demo", Now); // Project, not title.
            Choose("notes", Now, "Stale notes");
            Choose(new string('x', 32) + " unrelated", Now); // The clipped key alone would match.
            Assert.All(seed.ReadPaletteThreadPicks(Now), row => Assert.Null(row.Score));
            Choose("  Upl ", Now);
            Choose("uploadthing", Now.AddMinutes(1));
            var quick = seed.ReadPaletteThreadPicks(Now.AddMinutes(1));
            Assert.Equal(Now, quick[0].ScoredAt);
            Assert.Equal(1d, quick[0].Score);
            Assert.Equal("OTHER", Assert.Single(quick, row => row.ThreadId == other).Query);
            Choose("Demo", Now.AddDays(1));
            Choose(new string('x', 50), Now.AddDays(14));
            var later = seed.ReadPaletteThreadPicks(Now.AddDays(14));
            Assert.Equal(1.5, later[0].Score);
            Assert.Null(later[0].ScoredAt);
            Assert.Equal(new string('X', 32), later[0].Query);
            Assert.All(later.Skip(1), row => Assert.Null(row.Score));
            var saved = JsonNode.Parse(seed.ReadSetting(key)!)!.AsArray();
            saved[0]!["Score"] = "bad";
            seed.WriteSetting(key, saved.ToJsonString());
            var recovered = store.ReadPaletteThreadPicks(Now.AddDays(14));
            Assert.Equal(later.Count, recovered.Count);
            Assert.All(recovered, row => Assert.Null(row.Score));
            Assert.Empty(store.ReadPaletteThreadPicks(Now.AddDays(36)));
        }
        finally { root.Delete(recursive: true); }
    }
}
