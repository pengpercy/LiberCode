using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderModelManifestTests
{
    private static byte[] Feed(string label, string updatedAt = "2026-12-03T09:00:00Z", string profile = "") =>
        Encoding.UTF8.GetBytes("""
            {"version":1,"updatedAt":"__DATE__","currentModels":{},"providers":{
              "claudeAgent":{"profiles":{},"models":[{"slug":"claude-sonnet-upcoming","name":"__LABEL__",
                  "status":"current","releasedAt":"2026-12-03","adapter":{"claudeCode":{"minVersion":"2.1.300","maxVersionExclusive":"2.2.0"}}__PROFILE__}]},
              "codex":{"profiles":{},"models":[{"slug":"gpt-preview","name":"GPT Preview","status":"current",
                  "adapter":{"codex":{"minVersion":"0.160.0"}}}]}}}
            """.Replace("__DATE__", updatedAt).Replace("__LABEL__", label).Replace("__PROFILE__", profile));

    [Fact]
    public async Task RefreshIsThrottledSingleFlightOfflineAndNeverReplacesNewerLastGoodData()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-manifest-");
        try
        {
            var file = Path.Combine(directory.FullName, "model-manifest.json");
            var clock = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            var handler = new FeedHandler { Body = Feed("Original") };
            using var client = new HttpClient(handler);
            var store = new ProviderModelManifestStore(file, client, clock);
            Assert.False(await store.RefreshAsync(false, true));
            Assert.Equal(0, handler.Calls);
            Assert.Same(ProviderManifestSnapshot.Bundled, store.Current);
            var calls = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.RefreshAsync(true, true)));
            Assert.Equal(1, calls.Count(changed => changed));
            Assert.Equal(1, handler.Calls);

            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Body = Feed("Corrected label"); // same upstream timestamp, different content
            Assert.False(await store.RefreshAsync(true, false));
            Assert.True(await store.RefreshAsync(true, true));
            Assert.Equal(2, store.Revision);
            var reopened = new ProviderModelManifestStore(file, client, clock);
            Assert.Equal("Corrected label", Assert.Single(reopened.Current.Catalog(ProviderDriverKind.Claude)!).Label);

            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Body = Feed("Stale", "2026-12-03T00:00:00Z");
            Assert.False(await store.RefreshAsync(true, true));
            Assert.False(await store.RefreshAsync(true, true)); // retry backoff
            Assert.Equal(3, handler.Calls);
            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Body = "{bad-json"u8.ToArray();
            Assert.False(await store.RefreshAsync(true, true));
            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Body = new byte[ProviderModelManifestStore.MaxBytes + 1];
            Assert.False(await store.RefreshAsync(true, true));
            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Fail = true;
            Assert.False(await store.RefreshAsync(true, true));
            Assert.Equal(2, store.Revision);
            Assert.Equal("Corrected label", Assert.Single(new ProviderModelManifestStore(file, client, clock)
                .Current.Catalog(ProviderDriverKind.Claude)!).Label);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task StatusDistinguishesBundledFallbackStaleLastGoodAndAnIdenticalSuccessfulRetry()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-manifest-status-");
        try
        {
            var file = Path.Combine(directory.FullName, "model-manifest.json");
            var clock = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            var handler = new FeedHandler { Body = Feed("Last good"), Fail = true };
            using var client = new HttpClient(handler);
            var store = new ProviderModelManifestStore(file, client, clock);
            Assert.Equal(new ProviderModelManifestStatus(null, false, false), store.Status);
            Assert.False(await store.RefreshAsync(true, true));
            Assert.Equal(new ProviderModelManifestStatus(null, false, true), store.Status);
            Assert.Same(ProviderManifestSnapshot.Bundled, store.Current);

            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Fail = false;
            Assert.True(await store.RefreshAsync(true, true));
            var saved = clock.GetUtcNow();
            Assert.Equal(new ProviderModelManifestStatus(saved, false, false), store.Status);

            clock.Advance(TimeSpan.FromHours(1));
            Assert.Equal(new ProviderModelManifestStatus(saved, true, false), store.Status);
            handler.Body = "{invalid"u8.ToArray();
            Assert.False(await store.RefreshAsync(true, true));
            Assert.False(await store.RefreshAsync(false, true)); // disabled is not another attempt
            Assert.False(await store.RefreshAsync(true, true)); // retry throttle preserves last outcome
            Assert.Equal(new ProviderModelManifestStatus(saved, true, true), store.Status);
            Assert.Equal("Last good", Assert.Single(store.Current.Catalog(ProviderDriverKind.Claude)!).Label);

            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Body = Feed("Last good");
            Assert.False(await store.RefreshAsync(true, true)); // successful identical response does not change revision
            Assert.Equal(1, store.Revision);
            Assert.Equal(new ProviderModelManifestStatus(clock.GetUtcNow(), false, false), store.Status);
            var reopened = new ProviderModelManifestStore(file, client, clock);
            Assert.Equal(new ProviderModelManifestStatus(null, false, false), reopened.Status); // no hidden disk read
            Assert.Equal("Last good", Assert.Single(reopened.Current.Catalog(ProviderDriverKind.Claude)!).Label);
            Assert.Equal(store.Status, reopened.Status);
            clock.Advance(TimeSpan.FromMinutes(-1));
            Assert.True(reopened.Status.IsStale); // a clock rollback cannot pin the cache as fresh
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("malformed")]
    [InlineData("empty")]
    public async Task NewerIncompleteProviderCatalogDoesNotReplaceLastGoodSnapshotOrCache(string shape)
    {
        var directory = Directory.CreateTempSubdirectory("libercode-partial-manifest-");
        try
        {
            var file = Path.Combine(directory.FullName, "model-manifest.json");
            var clock = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            var handler = new FeedHandler { Body = Feed("Last good") };
            using var client = new HttpClient(handler);
            var store = new ProviderModelManifestStore(file, client, clock);
            Assert.True(await store.RefreshAsync(true, true));
            var lastGood = store.Current;
            var savedAt = clock.GetUtcNow();
            var savedBytes = await File.ReadAllBytesAsync(file);

            clock.Advance(TimeSpan.FromHours(1));
            var response = JsonNode.Parse(Feed("Incomplete response", "2026-12-03T10:00:00Z"))!.AsObject();
            var providers = response["providers"]!.AsObject();
            switch (shape)
            {
                case "missing": providers.Remove("codex"); break;
                case "null": providers["codex"] = null; break;
                case "malformed": providers["codex"] = new JsonArray(); break;
                case "empty": providers["codex"]!.AsObject()["models"] = new JsonArray(); break;
                default: throw new ArgumentOutOfRangeException(nameof(shape));
            }
            handler.Body = Encoding.UTF8.GetBytes(response.ToJsonString());

            Assert.False(await store.RefreshAsync(true, true));
            Assert.Same(lastGood, store.Current);
            Assert.Equal(1, store.Revision);
            Assert.Equal(new ProviderModelManifestStatus(savedAt, true, true), store.Status);
            Assert.Equal(savedBytes, await File.ReadAllBytesAsync(file));
            var reopened = new ProviderModelManifestStore(file, client, clock);
            Assert.Equal("Last good", Assert.Single(reopened.Current.Catalog(ProviderDriverKind.Claude)!).Label);
            Assert.Equal("GPT Preview", Assert.Single(reopened.Current.Catalog(ProviderDriverKind.Codex)!).Label);
            Assert.Equal(new ProviderModelManifestStatus(savedAt, true, false), reopened.Status);

            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Body = Feed("Complete retry", "2026-12-03T10:00:00Z");
            Assert.True(await store.RefreshAsync(true, true));
            Assert.Equal(2, store.Revision);
            Assert.Equal(new ProviderModelManifestStatus(clock.GetUtcNow(), false, false), store.Status);
            Assert.Equal("Complete retry", Assert.Single(store.Current.Catalog(ProviderDriverKind.Claude)!).Label);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void OverlayAppliesOnlyCompatibleClaudeModelsAndDoesNotInventCodexModelsOrCapabilities()
    {
        var snapshot = ProviderManifestSnapshot.Parse(Feed("Upcoming Sonnet"))!;
        Assert.Null(ProviderManifestSnapshot.Parse(Feed("Invalid profile", profile: ",\"profile\":\"missing\"")));
        var claude = new ProviderInstanceInfo("claude", ProviderDriverKind.Claude, "Claude", "", true, true, []);
        var catalog = snapshot.Catalog(ProviderDriverKind.Claude);
        Assert.Empty(ProviderSetup.ApplyProviderModelManifest(claude, new(2, 1, 299), [], catalog));
        Assert.Empty(ProviderSetup.ApplyProviderModelManifest(claude, new(2, 2, 0), [], catalog));
        Assert.Empty(ProviderSetup.ApplyProviderModelManifest(claude, new(2, 1, 300), [], catalog)); // raw-feed-only
        var reportedClaude = new ModelDescriptor("claude-sonnet-upcoming", "CLI name", ProviderDriverKind.Claude, [], "");
        Assert.Empty(ProviderSetup.ApplyProviderModelManifest(claude, new(2, 1, 299), [reportedClaude], catalog));
        var released = Assert.Single(ProviderSetup.ApplyProviderModelManifest(claude, new(2, 1, 300), [reportedClaude], catalog));
        Assert.Equal("Upcoming Sonnet", released.Label);
        Assert.Empty(released.EffortLevels);
        Assert.False(released.SupportsFastMode);
        Assert.Empty(ProviderSetup.ApplyProviderModelManifest(claude with
        {
            Configuration = new(ServerUrl: "https://gateway.example")
        }, new(2, 1, 300), [], catalog));
        Assert.Equal("2.1.300", Assert.Single(ProviderSetup.GetProviderModelUpdateRequirements(ProviderDriverKind.Claude,
            new(2, 1, 299), [], catalog)).MinimumVersion);
        Assert.Single(ProviderSetup.NewProviderModelIds(ProviderDriverKind.Claude, [released], catalog,
            new(2026, 12, 9, 23, 59, 0, TimeSpan.Zero)));
        Assert.Empty(ProviderSetup.NewProviderModelIds(ProviderDriverKind.Claude, [released], catalog,
            new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero)));

        var codex = claude with { Driver = ProviderDriverKind.Codex };
        var codexCatalog = snapshot.Catalog(ProviderDriverKind.Codex);
        Assert.Empty(ProviderSetup.ApplyProviderModelManifest(codex, new(0, 160, 0), [], codexCatalog));
        var model = new ModelDescriptor("openai.gpt-preview", "Live CLI model", ProviderDriverKind.Codex, ["high"], "high");
        Assert.Single(ProviderSetup.ApplyProviderModelManifest(codex, new(0, 159, 0), [model], codexCatalog));
        Assert.Empty(ProviderSetup.GetProviderModelUpdateRequirements(ProviderDriverKind.Codex, new(0, 159, 0), [model], codexCatalog));
    }

    [Fact]
    public void ClaudeVersionGateShowsUpgradeHintAndKeepsSavedPreferencesThroughVisibleReorder()
    {
        var provider = new ProviderInstanceInfo("work", ProviderDriverKind.Claude, "Claude", "", true, true, []);
        var driver = provider.Driver;
        var gated = new ModelDescriptor("claude-sonnet-upcoming", "CLI name", driver, ["low", "high"], "low");
        var first = gated with { Id = "other-first" };
        var second = gated with { Id = "other-second" };
        ModelDescriptor[] reported = [first, gated, second];
        var catalog = ProviderManifestSnapshot.Parse(Feed("Upcoming Sonnet"))!.Catalog(driver);
        var below = new Version(2, 1, 299);
        var supported = new Version(2, 1, 300);
        var favorite = new ModelFavorite(provider.InstanceId, gated.Id);
        var selection = new ModelSelection(provider.InstanceId, driver, gated.Id, "high");
        var directory = Directory.CreateTempSubdirectory("libercode-version-gated-prefs-");
        try
        {
            var database = Path.Combine(directory.FullName, "orchestration.db");
            string threadId;
            using (var store = new SqliteOrchestrationEngine(database))
            {
                threadId = store.CreateThread("project", "Project", "Example", selection).ThreadId;
                store.WriteModelFavorites([favorite]);
                store.WriteModelOrder(provider.InstanceId, [first.Id, gated.Id, second.Id]);

                var filtered = ProviderSetup.ApplyProviderModelManifest(provider, below, reported, catalog);
                Assert.Equal([first.Id, second.Id], filtered.Select(model => model.Id));
                var requirements = ProviderSetup.GetProviderModelUpdateRequirements(driver, below, reported, catalog);
                var hint = ProviderModelUpdateNotice.Match(requirements, "sonnet");
                Assert.Equal("Upcoming Sonnet", Assert.Single(hint!.ModelNames));
                Assert.Equal("2.1.300", hint.MinimumVersion);

                var saved = store.ReadModelOrder(provider.InstanceId);
                store.WriteModelOrder(provider.InstanceId,
                    ProviderModelOrdering.PreserveHiddenSlots(saved, filtered.Reverse().Select(model => model.Id).ToArray()));
            }

            using var reopened = new SqliteOrchestrationEngine(database);
            Assert.Equal(favorite, Assert.Single(reopened.ReadModelFavorites()!));
            Assert.Equal(selection, reopened.GetThread(threadId)!.Selection);
            var restored = ProviderSetup.ApplyProviderModelManifest(provider, supported, reported, catalog);
            var ordered = ProviderModelOrdering.Sort(restored, model => model.Id, reopened.ReadModelOrder(provider.InstanceId));
            Assert.Equal([second.Id, gated.Id, first.Id], ordered.Select(model => model.Id));
            Assert.Contains(selection.Effort, ordered[1].EffortLevels);
            Assert.Empty(ProviderSetup.GetProviderModelUpdateRequirements(driver, supported, reported, catalog));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void HomebrewVersionMustBelongToTheResolvedPackageNotToAnotherReleaseChannel()
    {
        Assert.Equal(("/opt/homebrew", "claude-code"), ProviderSetup.ResolveHomebrewModelChannel(ProviderDriverKind.Claude,
            "/opt/homebrew/Caskroom/claude-code/2.1.300/claude")!.Value);
        Assert.Equal(("/opt/homebrew", "claude-code@latest"), ProviderSetup.ResolveHomebrewModelChannel(ProviderDriverKind.Claude,
            "/opt/homebrew/Caskroom/claude-code@latest/2.1.321/claude")!.Value);
        Assert.Null(ProviderSetup.ResolveHomebrewModelChannel(ProviderDriverKind.Claude, "/usr/local/bin/claude"));
        Assert.Null(ProviderSetup.ResolveHomebrewModelChannel(ProviderDriverKind.Claude, "/opt/homebrew/Cellar/other/1.0.0/bin/claude"));
        Assert.Null(ProviderSetup.ResolveHomebrewModelChannel(ProviderDriverKind.Claude, "/tmp/wrapper/Caskroom/claude-code/2.1.321/claude"));
        var json = """{"casks":[{"token":"claude-code@latest","version":"2.1.321"},{"token":"claude-code","version":"2.1.300,build"}]}""";
        Assert.Equal(new Version(2, 1, 300), ProviderSetup.ParseHomebrewChannelVersion(json, "claude-code", true));
        Assert.Null(ProviderSetup.ParseHomebrewChannelVersion(
            """{"casks":[{"token":"claude-code","version":"latest"}]}""", "claude-code", true));
        Assert.Equal(new Version(0, 162, 0), ProviderSetup.ParseHomebrewChannelVersion(
            """{"formulae":[{"name":"codex","versions":{"stable":"0.162.0"}}]}""", "codex", false));
    }

    [Fact]
    public async Task AtomicCacheSavePreservesBoundedMultibyteContentAndLeavesNoSibling()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-t3-atomic-unicode-");
        try
        {
            var cache = Path.Combine(directory.FullName, "model-manifest.json");
            var clock = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            var chunks = new[] { new string('é', 270_000), string.Concat(Enumerable.Repeat("🙂", 120_000)), "end" };
            var expected = string.Concat(chunks);
            var original = Encoding.UTF8.GetString(Feed("Large first snapshot")).TrimEnd();
            var handler = new FeedHandler { Body = Encoding.UTF8.GetBytes(original[..^1] + ",\"fixturePayload\":\"" + expected + "\"}") };
            Assert.InRange(handler.Body.Length, 1_000_000, ProviderModelManifestStore.MaxBytes);

            using var client = new HttpClient(handler);
            var store = new ProviderModelManifestStore(cache, client, clock);
            Assert.True(await store.RefreshAsync(true, true));
            using (var captured = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(cache)))
                Assert.Equal(expected, captured.RootElement.GetProperty("manifest").GetProperty("fixturePayload").GetString());

            clock.Advance(TimeSpan.FromMinutes(5));
            handler.Body = Feed("Short replacement");
            Assert.True(await store.RefreshAsync(true, true));
            Assert.True(new FileInfo(cache).Length < 4096);
            var reopened = new ProviderModelManifestStore(cache, client, clock);
            Assert.Equal("Short replacement", Assert.Single(reopened.Current.Catalog(ProviderDriverKind.Claude)!).Label);
            Assert.Equal(cache, Assert.Single(Directory.GetFileSystemEntries(directory.FullName)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(0x1a4)] // 0644
    [InlineData(0x124)] // 0444
    [InlineData(0)] // 0000
    public async Task AtomicCacheSavePreservesExistingUnixPermissions(int mode)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-t3-atomic-mode-");
        var cache = Path.Combine(directory.FullName, "model-manifest.json");
        try
        {
            await File.WriteAllTextAsync(cache, "previous bytes");
            File.SetUnixFileMode(cache, (UnixFileMode)mode);
            var clock = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            using var client = new HttpClient(new FeedHandler { Body = Feed("New contents") });
            var store = new ProviderModelManifestStore(cache, client, clock);
            Assert.True(await store.RefreshAsync(true, true));
            Assert.Equal((UnixFileMode)mode, File.GetUnixFileMode(cache));
            File.SetUnixFileMode(cache, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Contains("New contents", await File.ReadAllTextAsync(cache));
            Assert.Equal(cache, Assert.Single(Directory.GetFileSystemEntries(directory.FullName)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task T3AtomicCacheDurableOrderCreatesPrivateFileInTheOriginalDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-t3-atomic-durable-");
        try
        {
            var cache = Path.Combine(directory.FullName, "model-manifest.json");
            var clock = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            using var client = new HttpClient(new FeedHandler { Body = Feed("Durable first cache") });
            var store = new ProviderModelManifestStore(cache, client, clock);
            Assert.True(await store.RefreshAsync(true, true));
            Assert.Equal(cache, Assert.Single(Directory.GetFileSystemEntries(directory.FullName)));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(cache));
            Assert.Contains("Durable first cache", await File.ReadAllTextAsync(cache));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AtomicCacheSaveRefusesLinkedLeafOrParentWithoutTouchingTheDestination(bool linkParent)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-t3-atomic-links-");
        try
        {
            var outside = Directory.CreateDirectory(Path.Combine(directory.FullName, "unapproved"));
            var realFile = Path.Combine(outside.FullName, "model-manifest.json");
            await File.WriteAllTextAsync(realFile, "unapproved bytes");
            var link = Path.Combine(directory.FullName, "link");
            var cache = linkParent ? Path.Combine(link, "model-manifest.json") : link;
            if (linkParent) Directory.CreateSymbolicLink(link, outside.FullName);
            else File.CreateSymbolicLink(link, realFile);
            var clock = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            using var client = new HttpClient(new FeedHandler { Body = Feed("Memory only") });
            var store = new ProviderModelManifestStore(cache, client, clock);
            Assert.Same(ProviderManifestSnapshot.Bundled, store.Current);
            Assert.True(await store.RefreshAsync(true, true));
            Assert.Equal("unapproved bytes", await File.ReadAllTextAsync(realFile));
            Assert.Equal(realFile, Assert.Single(Directory.GetFileSystemEntries(outside.FullName)));
            Assert.Equal(linkParent ? outside.FullName : realFile,
                linkParent ? new DirectoryInfo(link).LinkTarget : new FileInfo(link).LinkTarget);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ADelayedOldCacheRefreshDoesNotOverwriteAConcurrentSaveOnDisk()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-t3-atomic-concurrent-");
        try
        {
            var cache = Path.Combine(directory.FullName, "model-manifest.json");
            var initial = new Clock(new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
            var earlierHandler = new FeedHandler { Body = Feed("Before") };
            using var beforeClient = new HttpClient(earlierHandler);
            var before = new ProviderModelManifestStore(cache, beforeClient, initial);
            Assert.True(await before.RefreshAsync(true, true));

            var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            initial.Advance(TimeSpan.FromMinutes(5));
            earlierHandler.Body = Feed("Older delayed refresh");
            earlierHandler.BeforeResponse = async token =>
            {
                wait.TrySetResult();
                await release.Task.WaitAsync(token);
            };
            var oldRefresh = before.RefreshAsync(true, true);
            await wait.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var later = new Clock(initial.GetUtcNow().AddMinutes(5));
            using var newerClient = new HttpClient(new FeedHandler { Body = Feed("Newer committed save", "2026-12-03T10:00:00Z") });
            var newest = new ProviderModelManifestStore(cache, newerClient, later);
            Assert.True(await newest.RefreshAsync(true, true));
            var completeNewer = await File.ReadAllBytesAsync(cache);
            release.SetResult();
            await oldRefresh.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(completeNewer, await File.ReadAllBytesAsync(cache));
            Assert.Equal(cache, Assert.Single(Directory.GetFileSystemEntries(directory.FullName)));
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class FeedHandler : HttpMessageHandler
    {
        public int Calls;
        public byte[] Body = [];
        public bool Fail;
        public Func<CancellationToken, Task>? BeforeResponse;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Assert.Equal(ProviderModelManifestStore.Feed, request.RequestUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            await Task.Yield();
            if (BeforeResponse is { } wait) await wait(ct);
            if (Fail) throw new HttpRequestException("offline");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) };
        }
    }
}
