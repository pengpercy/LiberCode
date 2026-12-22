using System.Text.Json;
using Xunit;
using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Tests;

public sealed class ProjectSettingsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("libercode-project-settings-").FullName;

    [Theory]
    [InlineData("{ \"responseStreamingMode\": \"turn\", ")]
    [InlineData("""{"pinned":"wrong type"}""")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    public void UnreadableProjectSettingsRejectTheWholeCheckoutEdit(string broken)
    {
        var path = Path.Combine(_root, "guard.db");
        var a = ProjectConfiguration.SettingKey("a");
        var b = ProjectConfiguration.SettingKey("b");
        var c = ProjectConfiguration.SettingKey("c");
        const string saved = """{ "title":"A", "future":[false,42] }""";
        using var store = new SqliteOrchestrationEngine(path);
        store.WriteSettings([(a, saved), (b, broken)]);
        var edit = new ProjectConfiguration { Pinned = true };
        Assert.False(store.TryWriteProjectConfigurations([("a", edit), ("c", edit), ("b", edit)]));
        using var reopened = new SqliteOrchestrationEngine(path);
        Assert.Equal(saved, reopened.ReadSetting(a));
        Assert.Equal(broken, reopened.ReadSetting(b));
        Assert.Null(reopened.ReadSetting(c));
    }

    [Fact]
    public void MissingProjectSettingsAndSupportedJsonCanBeSavedTogether()
    {
        using var store = new SqliteOrchestrationEngine(Path.Combine(_root, "valid.db"));
        var a = ProjectConfiguration.SettingKey("a");
        var b = ProjectConfiguration.SettingKey("b");
        const string saved = """{ /* accepted by the existing reader */ "title":"A", "future":42, }""";
        store.WriteSetting(a, saved);
        var edit = ProjectConfiguration.Read(saved) with { Pinned = true };
        Assert.True(store.TryWriteProjectConfigurations([("a", edit), ("b", new ProjectConfiguration { Title = "B" })]));
        using var after = JsonDocument.Parse(store.ReadSetting(a)!);
        Assert.True(after.RootElement.GetProperty("pinned").GetBoolean());
        Assert.Equal(42, after.RootElement.GetProperty("future").GetInt32());
        Assert.Equal("A", after.RootElement.GetProperty("title").GetString());
        Assert.Equal("B", ProjectConfiguration.Read(store.ReadSetting(b)).Title);
    }

    [Fact]
    public void ProviderGroupWriteUpdatesOnlyExactCheckoutsAndRetainsEachOpaqueOption()
    {
        using var store = new SqliteOrchestrationEngine(Path.Combine(_root, "providers.db"));
        const string first = """{"title":"First","firstOption":{"retain":true}}""";
        const string sibling = """{"title":"Sibling","newWorktreesStartFromOrigin":true}""";
        const string outside = """{"disabledProviderInstances":["unrelated"],"future":17}""";
        var a = ProjectConfiguration.Read(first);
        var b = ProjectConfiguration.Read(sibling);
        store.WriteSettings([
            ("project.location:project/main", "/checkout/main"),
            ("project.location:project/worktree", "/checkout/worktree"),
            (ProjectConfiguration.SettingKey("project/main"), first),
            (ProjectConfiguration.SettingKey("project/worktree"), sibling),
            (ProjectConfiguration.SettingKey("project/worktree-other"), outside)
        ]);

        Assert.True(store.TryWriteProjectConfigurations(
            [("project/main", a with { DisabledProviderInstances = ["hidden"] }),
                ("project/worktree", b with { DisabledProviderInstances = ["hidden"] })],
            providerGroupBaselines: [("project/main", a), ("project/worktree", b)],
            providerGroupLocations: [("project/main", "/checkout/main"), ("project/worktree", "/checkout/worktree")]));

        var mainJson = store.ReadSetting(ProjectConfiguration.SettingKey("project/main"))!;
        var worktreeJson = store.ReadSetting(ProjectConfiguration.SettingKey("project/worktree"))!;
        Assert.True(ProjectConfiguration.Read(mainJson).IsProviderDisabled("hidden"));
        Assert.True(ProjectConfiguration.Read(worktreeJson).IsProviderDisabled("hidden"));
        Assert.Equal("Sibling", ProjectConfiguration.Read(worktreeJson).Title);
        using var main = JsonDocument.Parse(mainJson);
        using var worktree = JsonDocument.Parse(worktreeJson);
        Assert.True(main.RootElement.GetProperty("firstOption").GetProperty("retain").GetBoolean());
        Assert.True(worktree.RootElement.GetProperty("newWorktreesStartFromOrigin").GetBoolean());
        Assert.False(main.RootElement.TryGetProperty("newWorktreesStartFromOrigin", out _));
        Assert.Equal(outside, store.ReadSetting(ProjectConfiguration.SettingKey("project/worktree-other")));
    }

    [Theory]
    [InlineData("""{"newWorktreesStartFromOrigin":false}""")]
    [InlineData("""{"newWorktreesStartFromOrigin":true,"pinned":"invalid"}""")]
    public void ProviderGroupWriteDoesNotOverwriteAStaleOrCorruptSibling(string changed)
    {
        var path = Path.Combine(_root, "stale-providers.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var peer = new SqliteOrchestrationEngine(path);
        const string first = """{"title":"First","future":true}""";
        const string sibling = """{"newWorktreesStartFromOrigin":true}""";
        var a = ProjectConfiguration.Read(first);
        var b = ProjectConfiguration.Read(sibling);
        store.WriteSettings([("project.location:a", "/checkout/a"), ("project.location:b", "/checkout/b"),
            (ProjectConfiguration.SettingKey("a"), first), (ProjectConfiguration.SettingKey("b"), sibling)]);
        peer.WriteSetting(ProjectConfiguration.SettingKey("b"), changed);

        Assert.False(store.TryWriteProjectConfigurations(
            [("a", a with { DisabledProviderInstances = ["hidden"] }), ("b", b with { DisabledProviderInstances = ["hidden"] })],
            providerGroupBaselines: [("a", a), ("b", b)],
            providerGroupLocations: [("a", "/checkout/a"), ("b", "/checkout/b")]));
        Assert.Equal(first, peer.ReadSetting(ProjectConfiguration.SettingKey("a")));
        Assert.Equal(changed, peer.ReadSetting(ProjectConfiguration.SettingKey("b")));
    }

    [Fact]
    public void IgnoredProviderGroupWriteRollsBackAnEarlierCheckout()
    {
        var path = Path.Combine(_root, "ignored-providers.db");
        using var store = new SqliteOrchestrationEngine(path);
        const string first = """{"title":"First"}""";
        const string sibling = """{"newWorktreesStartFromOrigin":true}""";
        var a = ProjectConfiguration.Read(first);
        var b = ProjectConfiguration.Read(sibling);
        store.WriteSettings([("project.location:a", "/checkout/a"), ("project.location:b", "/checkout/b"),
            (ProjectConfiguration.SettingKey("a"), first), (ProjectConfiguration.SettingKey("b"), sibling)]);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER ignore_provider_sibling BEFORE UPDATE ON app_settings
                WHEN OLD.key = 'project.settings:b' BEGIN SELECT RAISE(IGNORE); END;
                """;
            command.ExecuteNonQuery();
        }

        Assert.False(store.TryWriteProjectConfigurations(
            [("a", a with { DisabledProviderInstances = ["hidden"] }), ("b", b with { DisabledProviderInstances = ["hidden"] })],
            providerGroupBaselines: [("a", a), ("b", b)],
            providerGroupLocations: [("a", "/checkout/a"), ("b", "/checkout/b")]));
        Assert.Equal(first, store.ReadSetting(ProjectConfiguration.SettingKey("a")));
        Assert.Equal(sibling, store.ReadSetting(ProjectConfiguration.SettingKey("b")));
    }

    [Fact]
    public void ProviderGroupWriteRejectsBlindAndDuplicateCheckoutWrites()
    {
        using var store = new SqliteOrchestrationEngine(Path.Combine(_root, "blind-providers.db"));
        var a = new ProjectConfiguration();
        var edit = a with { DisabledProviderInstances = ["hidden"] };

        Assert.False(store.TryWriteProjectConfigurations([("a", edit), ("b", edit)],
            providerGroupBaselines: [("a", a)], providerGroupLocations: [("a", "/checkout/a")]));
        Assert.False(store.TryWriteProjectConfigurations([("a", edit)],
            providerGroupBaselines: [("a", a), ("a", a)], providerGroupLocations: [("a", "/checkout/a")]));
        Assert.False(store.TryWriteProjectConfigurations([("a", edit), ("a", edit)],
            providerGroupBaselines: [("a", a)], providerGroupLocations: [("a", "/checkout/a")]));
        Assert.False(store.TryWriteProjectConfigurations([("a", edit)],
            providerGroupBaselines: [("a", a)], providerGroupLocations: [("b", "/checkout/a")]));
        Assert.False(store.TryWriteProjectConfigurations([("a", edit)],
            providerGroupBaselines: [("a", a)], providerGroupLocations: [("a", "/checkout/a"), ("a", "/checkout/a")]));
        Assert.False(store.TryWriteProjectConfigurations([("a", edit)], providerGroupBaselines: [("a", a)]));
        Assert.Null(store.ReadSetting(ProjectConfiguration.SettingKey("a")));
        Assert.Null(store.ReadSetting(ProjectConfiguration.SettingKey("b")));
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("moved")]
    [InlineData("unregistered")]
    public void ProviderGroupWritesRequireTheExactRegisteredLocationEvenWithAnAbsentDefaultSettingsRow(string kind)
    {
        var path = Path.Combine(_root, $"provider-location-{kind}.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var peer = new SqliteOrchestrationEngine(path);
        const string aKey = "project.location:a", bKey = "project.location:b";
        const string aLocation = "/checkout/a", bLocation = "/checkout/b";
        store.WriteSetting(aKey, aLocation);
        if (kind != "unregistered") store.WriteSetting(bKey, bLocation);
        var defaults = new ProjectConfiguration();
        var change = defaults with { DisabledProviderInstances = ["hidden"] };
        if (kind == "deleted") peer.DeleteProject("b");
        if (kind == "moved") peer.WriteSetting(bKey, "/checkout/B");

        Assert.False(store.TryWriteProjectConfigurations([("a", change), ("b", change)],
            providerGroupBaselines: [("a", defaults), ("b", defaults)],
            providerGroupLocations: [("a", aLocation), ("b", bLocation)]));
        Assert.Null(peer.ReadSetting(ProjectConfiguration.SettingKey("a")));
        Assert.Null(peer.ReadSetting(ProjectConfiguration.SettingKey("b")));
        Assert.Equal(kind == "moved" ? "/checkout/B" : null, peer.ReadSetting(bKey));
        Assert.Equal(aLocation, peer.ReadSetting(aKey));
    }

    [Fact]
    public void FutureProjectOptionsRoundTripAsOpaqueTopLevelKeysOnly()
    {
        const string saved = """
            {
              "workspace":"local",
              "actionApprovals":{"existing":"local-only"},
              "addedByNewerServer":{"mode":"kept","disabledProviderInstances":["future"],
                                    "actionApprovals":{"x":"unused"},"remoteHost":"not-a-host"},
              "NewFlags":[null,true,9007199254740993],
              "unset":null
            }
            """;
        var updated = ProjectConfiguration.Read(saved) with { Workspace = "worktree" };
        var reopened = ProjectConfiguration.Read(updated.Serialize());
        Assert.Equal("worktree", reopened.Workspace);
        Assert.Null(reopened.RemoteHost);
        Assert.False(reopened.IsProviderDisabled("future"));
        var approval = Assert.Single(reopened.ActionApprovals);
        Assert.Equal("existing", approval.Key);
        Assert.Equal("local-only", approval.Value);
        using var before = JsonDocument.Parse(saved);
        using var after = JsonDocument.Parse(reopened.Serialize());
        foreach (var key in new[] { "addedByNewerServer", "NewFlags", "unset" })
            Assert.True(JsonElement.DeepEquals(before.RootElement.GetProperty(key), after.RootElement.GetProperty(key)));
        Assert.Single(after.RootElement.EnumerateObject(), pair => pair.Name == "workspace");
    }

    [Theory]
    [InlineData("""{"future":true,"pinned":"not a boolean"}""")]
    [InlineData("""{"pinned":true,"future":[""")]
    public void MalformedProjectSettingsStillFallBackToDefaults(string malformed) =>
        Assert.Equal(new ProjectConfiguration().Serialize(), ProjectConfiguration.Read(malformed).Serialize());

    [Theory]
    [InlineData("local", "worktree", "worktree", null, "local")]
    [InlineData(null, "local", "worktree", null, "local")]
    [InlineData(null, null, "worktree", null, "worktree")]
    [InlineData(null, null, null, null, "local")]
    [InlineData("invalid", "invalid", "worktree", null, "worktree")]
    [InlineData("worktree", "worktree", "worktree", "local", "local")]
    public void LocalNewThreadWorkspacePrefersExplicitUserSettingsOverRepositoryFile(string? projectMode,
        string? deviceMode, string? fileMode, string? checkoutMode, string expected)
    {
        var key = ProjectConfiguration.SettingKey("local-project-a");
        var checkoutKey = ProjectConfiguration.LocalCheckoutWorkspaceKey(_root);
        var path = Path.Combine(_root, "native-precedence.db");
        using (var store = new SqliteOrchestrationEngine(path))
            store.WriteSettings([
                (key, new ProjectConfiguration { Workspace = projectMode }.Serialize()),
                (ProjectConfiguration.DeviceThreadWorkspaceKey, deviceMode ?? ""),
                (checkoutKey, checkoutMode ?? ""),
                (ProjectConfiguration.SettingKey("local-project-b"), new ProjectConfiguration { Workspace = "worktree" }.Serialize())
            ]);
        File.WriteAllText(Path.Combine(_root, "t3.json"), fileMode is null ? "{}" :
            $$"""{"defaultThreadEnvMode":"{{fileMode}}"}""");
        using var reopened = new SqliteOrchestrationEngine(path);
        var project = ProjectConfiguration.Read(reopened.ReadSetting(key));
        var file = Assert.IsType<ProjectFile>(ProjectFileResult.Read(_root).File);
        Assert.Equal(expected, ProjectConfiguration.ResolveLocalThreadWorkspace(project.Workspace, file.DefaultThreadEnvMode,
            reopened.ReadSetting(ProjectConfiguration.DeviceThreadWorkspaceKey), reopened.ReadSetting(checkoutKey)));
        Assert.Equal("worktree", ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey("local-project-b"))).Workspace);
    }

    [Theory]
    [InlineData("local", "worktree", "worktree", "local")]
    [InlineData("worktree", "local", "local", "worktree")]
    [InlineData(null, "local", "worktree", "local")]
    [InlineData(null, "worktree", "local", "worktree")]
    [InlineData(null, null, "worktree", "worktree")]
    [InlineData(null, null, null, "local")]
    [InlineData("invalid", "", "worktree", "worktree")]
    public void ThreadWorkspaceResolvesTheSameDefaultsForPickerAndCreation(string? project, string? file,
        string? device, string expected) =>
        Assert.Equal(expected, ProjectConfiguration.ResolveThreadWorkspace(project, file, device));

    [Theory]
    [InlineData("local", null, "worktree", "worktree", "local")]
    [InlineData(null, "local", "worktree", "worktree", "local")]
    [InlineData(null, null, "local", "worktree", "worktree")]
    [InlineData(null, null, "worktree", "local", "local")]
    [InlineData(null, null, "worktree", "invalid", "worktree")]
    [InlineData(null, null, null, null, "local")]
    public void SshWorkspaceDefaultFallsBetweenProjectAndDevice(string? project, string? file,
        string? device, string? environment, string expected) =>
        Assert.Equal(expected, ProjectConfiguration.ResolveThreadWorkspace(project, file, device, environment));

    [Theory]
    [InlineData(0, "/workspace/shared", true)]
    [InlineData(0, "/workspace/moved", false)]
    [InlineData(0, "not an absolute root", false)]
    [InlineData(255, "", false)]
    public async Task SshCheckoutVerificationRequiresAnExactReachableRoot(int exit, string output, bool valid)
    {
        var machine = new ProjectMachine("alice@fixture.invalid", (location, command, args, _, _, _) =>
        {
            Assert.Equal("/workspace/shared/nested", location);
            Assert.Equal("git", command);
            Assert.Equal(["rev-parse", "--show-toplevel"], args);
            return Task.FromResult((exit, output + "\n", ""));
        });
        Assert.Equal(valid, await new GitWorkspaceService(machine)
            .IsCheckoutRootAsync("/workspace/shared/nested", "/workspace/shared"));
    }

    [Fact]
    public void SshCheckoutDefaultsUseHostAndPathRatherThanEnvironmentOrLocalStorageKeys()
    {
        const string path = "/workspace/shared";
        const string firstHost = "alice@station", secondHost = "bob@station";
        var first = ProjectConfiguration.SshCheckoutWorkspaceKey(firstHost, path);
        var second = ProjectConfiguration.SshCheckoutWorkspaceKey(secondHost, path);
        Assert.NotEqual(first, second);
        Assert.NotEqual(first, ProjectConfiguration.SshCheckoutWorkspaceKey(firstHost, path + "-other"));
        Assert.NotEqual(first, ProjectConfiguration.SshThreadWorkspaceKey(firstHost));
        Assert.NotEqual(first, ProjectConfiguration.LocalCheckoutWorkspaceKey(_root));
        using var db = new SqliteOrchestrationEngine(Path.Combine(_root, "ssh-checkout-defaults.db"));
        db.WriteSettings([(first, "worktree"), (second, "local")]);
        Assert.Equal("worktree", ProjectConfiguration.ResolveThreadWorkspace("local", "local", "local", "local", db.ReadSetting(first)));
        Assert.Equal("local", ProjectConfiguration.ResolveThreadWorkspace("worktree", "worktree", "worktree", "worktree", db.ReadSetting(second)));
    }

    [Fact]
    public async Task CheckoutOverridesAreSeparateForLinkedWorktreesOfTheSameRepository()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "main")).FullName;
        var linked = Path.Combine(_root, "linked");
        await RunGitAsync(root, "init", "--quiet");
        File.WriteAllText(Path.Combine(root, "tracked.txt"), "fixture");
        await RunGitAsync(root, "add", "tracked.txt");
        await RunGitAsync(root, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "-qm", "fixture");
        await RunGitAsync(root, "worktree", "add", "--quiet", "--detach", linked, "HEAD");
        var nested = Directory.CreateDirectory(Path.Combine(linked, "nested")).FullName;
        var git = new GitWorkspaceService();
        var first = Assert.IsType<GitCheckoutIdentity>(await git.ReadCheckoutIdentityAsync(root));
        var second = Assert.IsType<GitCheckoutIdentity>(await git.ReadCheckoutIdentityAsync(linked));
        var child = Assert.IsType<GitCheckoutIdentity>(await git.ReadCheckoutIdentityAsync(nested));
        Assert.Equal(first.Repository, second.Repository);
        Assert.Equal(second.CheckoutRoot, child.CheckoutRoot);
        Assert.NotEqual(first.CheckoutRoot, second.CheckoutRoot);
        var firstKey = ProjectConfiguration.LocalCheckoutWorkspaceKey(first.CheckoutRoot);
        var secondKey = ProjectConfiguration.LocalCheckoutWorkspaceKey(second.CheckoutRoot);
        Assert.NotEqual(firstKey, secondKey);
        Assert.Equal(secondKey, ProjectConfiguration.LocalCheckoutWorkspaceKey(child.CheckoutRoot + Path.DirectorySeparatorChar));
        using var db = new SqliteOrchestrationEngine(Path.Combine(_root, "checkout-defaults.db"));
        db.WriteSettings([(firstKey, "local"), (secondKey, "worktree")]);
        Assert.Equal("local", ProjectConfiguration.ResolveThreadWorkspace("worktree", "worktree", "worktree", "worktree", db.ReadSetting(firstKey)));
        Assert.Equal("worktree", ProjectConfiguration.ResolveThreadWorkspace("local", "local", "local", "local", db.ReadSetting(secondKey)));
        db.WriteSetting(secondKey, "");
        Assert.Equal("local", db.ReadSetting(firstKey));
        Assert.Equal("local", ProjectConfiguration.ResolveThreadWorkspace("local", null, "worktree", checkoutOverride: db.ReadSetting(secondKey)));
        await RunGitAsync(root, "worktree", "remove", linked);
        Assert.Null(await git.ReadCheckoutIdentityAsync(linked));
    }

    [Fact]
    public void SshWorkspaceStorageUsesExactHostIdentityNotDisplayName()
    {
        var alice = ProjectConfiguration.SshThreadWorkspaceKey("alice@station");
        var bob = ProjectConfiguration.SshThreadWorkspaceKey("bob@station");
        Assert.NotEqual(alice, bob);
        Assert.NotEqual(ProjectConfiguration.DeviceThreadWorkspaceKey, alice);
        Assert.NotEqual(bob, ProjectConfiguration.SettingKey("bob@station"));
    }

    [Fact]
    public void SameNameProjectsAndCheckoutRootsKeepIndependentLocalAndSshDefaultsAcrossReopen()
    {
        const string alice = "alice@scope-fixture.invalid";
        const string bob = "bob@scope-fixture.invalid";
        const string sameTitle = "Same project";
        var checkout = Path.Combine(_root, "same-checkout");
        var local = ProjectConfiguration.LocalCheckoutWorkspaceKey(checkout);
        var first = ProjectConfiguration.SshCheckoutWorkspaceKey(alice, checkout);
        var second = ProjectConfiguration.SshCheckoutWorkspaceKey(bob, checkout);
        var aliceEnvironment = ProjectConfiguration.SshThreadWorkspaceKey(alice);
        var bobEnvironment = ProjectConfiguration.SshThreadWorkspaceKey(bob);
        Assert.Equal(5, new[] { local, first, second, aliceEnvironment, bobEnvironment }.Distinct(StringComparer.Ordinal).Count());
        var path = Path.Combine(_root, "same-scope.db");
        using (var store = new SqliteOrchestrationEngine(path))
        {
            store.WriteSettings([
                (ProjectConfiguration.SettingKey("local-project"), new ProjectConfiguration { Title = sameTitle, Workspace = "local" }.Serialize()),
                (ProjectConfiguration.SettingKey("ssh-alice-project"), new ProjectConfiguration { Title = sameTitle, RemoteHost = alice, Workspace = "local" }.Serialize()),
                (ProjectConfiguration.SettingKey("ssh-bob-project"), new ProjectConfiguration { Title = sameTitle, RemoteHost = bob, Workspace = "worktree" }.Serialize()),
                (local, "worktree"), (first, "worktree"), (second, "local"), (aliceEnvironment, "local"), (bobEnvironment, "worktree")
            ]);
            store.WriteSetting(first, "");
        }

        using var reopened = new SqliteOrchestrationEngine(path);
        Assert.Equal("worktree", reopened.ReadSetting(local));
        Assert.Equal("", reopened.ReadSetting(first));
        Assert.Equal("local", reopened.ReadSetting(second));
        Assert.Equal("local", reopened.ReadSetting(aliceEnvironment));
        Assert.Equal("worktree", reopened.ReadSetting(bobEnvironment));

        var localProject = ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey("local-project")));
        var aliceProject = ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey("ssh-alice-project")));
        var bobProject = ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey("ssh-bob-project")));
        Assert.All(new[] { localProject, aliceProject, bobProject }, config => Assert.Equal(sameTitle, config.Title));
        Assert.Equal("worktree", ProjectConfiguration.ResolveThreadWorkspace(localProject.Workspace, null, null, checkoutOverride: reopened.ReadSetting(local)));
        Assert.Equal("local", ProjectConfiguration.ResolveThreadWorkspace(aliceProject.Workspace, null, null,
            reopened.ReadSetting(aliceEnvironment), reopened.ReadSetting(first)));
        Assert.Equal("local", ProjectConfiguration.ResolveThreadWorkspace(bobProject.Workspace, null, null,
            reopened.ReadSetting(bobEnvironment), reopened.ReadSetting(second)));
    }

    [Fact]
    public void LayoutApprovalAppliesOnlyToTheApprovedKindAndExactCommand()
    {
        File.WriteAllText(Path.Combine(_root, "t3.json"), """
            {
                // Checkout settings shared with T3.
                "defaultThreadEnvMode": "worktree",
                "worktreeSubmodules": "none",
                "scripts": [{ "name": "Build", "command": "make" }],
                "worktreeLayout": { "create": "make setup", "remove": "make clean" },
            }
            """);

        var file = Assert.IsType<ProjectFile>(ProjectFileResult.Read(_root).File);
        Assert.Equal("worktree", file.DefaultThreadEnvMode);
        Assert.True(Assert.Single(file.Scripts!).Async);
        var settings = new ProjectConfiguration().ApproveLayout("create", file.WorktreeLayout!.Create, true);
        var restored = ProjectConfiguration.Read(settings.Serialize());
        Assert.True(restored.IsLayoutApproved("create", "make setup"));
        Assert.False(restored.IsLayoutApproved("create", "make setup-all"));
        Assert.False(restored.IsLayoutApproved("remove", "make setup"));
        Assert.False(restored.ApproveLayout("create", "make setup", false).IsLayoutApproved("create", "make setup"));
    }

    [Fact]
    public async Task FileListingIncludesTrackedFoldersAndFindsNestedRepositories()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        var tracked = Directory.CreateDirectory(Path.Combine(_root, "tracked")).FullName;
        var suggestion = Directory.CreateDirectory(Path.Combine(_root, "suggested")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(root, "packages", "nested")).FullName;
        await RunGitAsync(child, "init", "--quiet");
        File.WriteAllText(Path.Combine(root, "project.code-workspace"), """
            { "folders": [{ "path": "../suggested", "name": "Docs" }] }
            """);
        File.WriteAllText(Path.Combine(tracked, "tracked.txt"), "tracked");
        File.WriteAllText(Path.Combine(suggestion, "suggested.txt"), "suggested");
        var settings = new ProjectConfiguration { Folders = [new(tracked, "Tracked")] };

        var folders = ProjectWorkspace.ListFolders(root, settings, null);
        Assert.Contains(folders, folder => folder.Path == child && folder.Source == "detected" && folder.IsRepository);
        Assert.Contains(folders, folder => folder.Path == suggestion && folder.Source == "workspace" && folder.Name == "Docs");
        var files = await ProjectWorkspace.ListFilesAsync(root, settings);
        Assert.Contains(Path.Combine(tracked, "tracked.txt"), files);
        Assert.DoesNotContain(Path.Combine(suggestion, "suggested.txt"), files);
    }

    [Fact]
    public void RemovingProjectOnlyDeletesItsRegistrationAndSessions()
    {
        var database = Path.Combine(_root, "workspace.db");
        var projectDirectory = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        var readme = Path.Combine(projectDirectory, "readme.md");
        File.WriteAllText(readme, "keep");
        var selection = new ModelSelection("codex", ProviderDriverKind.Codex, "test", "high");
        using (var engine = new SqliteOrchestrationEngine(database))
        {
            engine.CreateThread("one", "First", "First session", selection);
            engine.CreateThread("two", "Second", "Second session", selection);
            engine.WriteSettings([
                ("project.location:one", projectDirectory),
                ("project.icon:one", "icon"),
                (ProjectConfiguration.SettingKey("one"), new ProjectConfiguration { DefaultModel = selection }.Serialize()),
                (ProjectConfiguration.SettingKey("two"), new ProjectConfiguration { Pinned = true }.Serialize())
            ]);
        }

        using var reopened = new SqliteOrchestrationEngine(database);
        Assert.Equal(selection, ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey("one"))).DefaultModel);
        reopened.DeleteProject("one");
        Assert.Equal("two", Assert.Single(reopened.ListThreads()).ProjectId);
        Assert.True(ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.SettingKey("two"))).Pinned);
        Assert.Null(reopened.ReadSetting("project.location:one"));
        Assert.Null(reopened.ReadSetting("project.icon:one"));
        Assert.Null(reopened.ReadSetting(ProjectConfiguration.SettingKey("one")));
        Assert.Equal("keep", File.ReadAllText(readme));
    }

    [Fact]
    public async Task WorktreeUsesTheProjectSubdirectoryAndBranchSparsePatterns()
    {
        var gitRoot = Directory.CreateDirectory(Path.Combine(_root, "repository")).FullName;
        await RunGitAsync(gitRoot, "init", "--quiet");
        await RunGitAsync(gitRoot, "config", "user.name", "LiberCode test");
        await RunGitAsync(gitRoot, "config", "user.email", "test@example.invalid");
        var project = Directory.CreateDirectory(Path.Combine(gitRoot, "src", "example")).FullName;
        File.WriteAllText(Path.Combine(project, "included.txt"), "included");
        File.WriteAllText(Path.Combine(project, "excluded.txt"), "excluded");
        File.WriteAllText(Path.Combine(gitRoot, "patterns"), "/src/example/included.txt\n");
        await RunGitAsync(gitRoot, "add", ".");
        await RunGitAsync(gitRoot, "-c", "commit.gpgsign=false", "commit", "-qm", "fixture");
        File.WriteAllText(Path.Combine(gitRoot, "patterns"), "/src/example/excluded.txt\n");

        var result = await new WorktreeManager().CreateWorktreeAsync(project, "test-settings",
            worktreesRoot: Path.Combine(_root, "worktrees"), sparsePatternsPath: "patterns");
        Assert.True(result.Success, result.ErrorMessage);
        Assert.EndsWith(Path.Combine("src", "example"), result.WorktreePath);
        Assert.True(File.Exists(Path.Combine(result.WorktreePath, "included.txt")));
        Assert.False(File.Exists(Path.Combine(result.WorktreePath, "excluded.txt")));
    }

    [Fact]
    public async Task SparseWorktreeWithDashUsesItsPreviousCheckoutAndItsExactPatterns()
    {
        var gitRoot = Directory.CreateDirectory(Path.Combine(_root, "previous base")).FullName;
        await RunGitAsync(gitRoot, "init", "-qb", "previous");
        await RunGitAsync(gitRoot, "config", "user.name", "Fixture");
        await RunGitAsync(gitRoot, "config", "user.email", "fixture@example.invalid");
        await RunGitAsync(gitRoot, "config", "core.hooksPath", Path.Combine(gitRoot, ".no-hooks"));
        var project = Directory.CreateDirectory(Path.Combine(gitRoot, "src")).FullName;
        var assets = Directory.CreateDirectory(Path.Combine(gitRoot, "assets")).FullName;
        await File.WriteAllTextAsync(Path.Combine(project, "app.txt"), "previous content\n");
        await File.WriteAllTextAsync(Path.Combine(assets, "excluded.txt"), "outside sparse coverage\n");
        const string previousPatterns = "/*\n!/assets/\n";
        const string currentPatterns = "/*\n!/src/\n";
        var patternPath = Path.Combine(gitRoot, "patterns.txt");
        await File.WriteAllTextAsync(patternPath, previousPatterns);
        await RunGitAsync(gitRoot, "add", "--", ".");
        await RunGitAsync(gitRoot, "-c", "commit.gpgsign=false", "commit", "-qm", "previous checkout");
        var expected = await ReadGit(gitRoot, "rev-parse", "HEAD");
        var worktrees = Path.Combine(_root, "previous worktrees");
        var manager = new WorktreeManager();

        var missing = await manager.CreateWorktreeAsync(project, "fixture/no-previous", "-", worktrees,
            sparsePatternsPath: "./patterns.txt");
        Assert.False(missing.Success);
        Assert.Empty(await ReadGit(gitRoot, "branch", "--list", "fixture/no-previous"));

        await RunGitAsync(gitRoot, "checkout", "-qb", "active");
        await File.WriteAllTextAsync(patternPath, currentPatterns);
        await File.WriteAllTextAsync(Path.Combine(project, "app.txt"), "active checkout\n");
        await RunGitAsync(gitRoot, "add", "--", ".");
        await RunGitAsync(gitRoot, "-c", "commit.gpgsign=false", "commit", "-qm", "active checkout");
        var current = await ReadGit(gitRoot, "rev-parse", "HEAD");

        var result = await manager.CreateWorktreeAsync(project, "fixture/from-previous", "-", worktrees,
            sparsePatternsPath: "./patterns.txt");
        Assert.True(result.Success,
            $"Creating a sparse worktree from the previous checkout succeeds. {result.ErrorMessage}");
        Assert.EndsWith(Path.DirectorySeparatorChar + "src", result.WorktreePath);
        var created = Path.GetDirectoryName(result.WorktreePath)!;
        Assert.Equal("fixture/from-previous", await ReadGit(created, "branch", "--show-current"));
        Assert.Equal(expected, await ReadGit(created, "rev-parse", "HEAD"));
        Assert.Equal(previousPatterns.TrimEnd(), await ReadGit(created, "sparse-checkout", "list"));
        Assert.Equal("previous content\n", await File.ReadAllTextAsync(Path.Combine(result.WorktreePath, "app.txt")));
        Assert.False(File.Exists(Path.Combine(created, "assets", "excluded.txt")));

        // Desktop worktree creation resolves the base before calling the Git
        // driver. Keep the shorthand working through that entry point too.
        var file = new ProjectFile(null, "worktree", "none", null, null, null, "./patterns.txt");
        var managed = await new ManagedProjectWorktrees(Path.Combine(_root, "managed previous"))
            .CreateAsync(project, new ProjectConfiguration(), file, "fixture/managed-previous", "-", CancellationToken.None);
        Assert.Equal(expected, Assert.Single(managed.Checkouts).BaseCommit);
        Assert.Equal("fixture/managed-previous", await ReadGit(managed.ProjectPath, "branch", "--show-current"));
        Assert.Equal(previousPatterns.TrimEnd(), await ReadGit(managed.ProjectPath, "sparse-checkout", "list"));
        Assert.False(File.Exists(Path.Combine(Assert.Single(managed.Checkouts).Path, "assets", "excluded.txt")));

        Assert.Equal(currentPatterns, await File.ReadAllTextAsync(patternPath));
        Assert.Equal(current, await ReadGit(gitRoot, "rev-parse", "HEAD"));
        Assert.Equal("active", await ReadGit(gitRoot, "branch", "--show-current"));

        static async Task<string> ReadGit(string directory, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(directory, "git", args, CancellationToken.None,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file" });
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }

    [Fact]
    public async Task CustomLayoutRequiresSeparateApprovalForCreateAndRollback()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "custom")).FullName;
        var worktrees = Path.Combine(_root, "worktrees");
        var create = OperatingSystem.IsWindows() ? "echo created > started && exit /b 2" : "echo created > started; exit 2";
        var remove = "echo removed > cleaned";
        var layout = new ProjectWorktreeLayout(create, remove);
        var file = new ProjectFile(null, "worktree", null, null, layout, null);
        var settings = new ProjectConfiguration();
        var blocked = await ProjectWorkspace.CreateCustomWorktreeAsync(project, settings, file, layout,
            "fixture", null, CancellationToken.None, worktrees);
        Assert.False(blocked.Success);
        Assert.False(File.Exists(Path.Combine(project, "started")));

        settings = settings.ApproveLayout("create", create, true);
        var failed = await ProjectWorkspace.CreateCustomWorktreeAsync(project, settings, file, layout,
            "fixture", null, CancellationToken.None, worktrees);
        Assert.False(failed.Success);
        Assert.True(File.Exists(Path.Combine(project, "started")));
        Assert.False(File.Exists(Path.Combine(project, "cleaned")));

        settings = settings.ApproveLayout("remove", remove, true);
        failed = await ProjectWorkspace.CreateCustomWorktreeAsync(project, settings, file, layout,
            "fixture", null, CancellationToken.None, worktrees);
        Assert.False(failed.Success);
        Assert.True(File.Exists(Path.Combine(project, "cleaned")));
        Assert.Empty(Directory.EnumerateDirectories(worktrees));
    }

    private static async Task RunGitAsync(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardError = true
        };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await error);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
