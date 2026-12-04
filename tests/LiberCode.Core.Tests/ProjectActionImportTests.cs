using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectActionImportTests
{
    [Fact]
    public void ImportedRepositoryScriptIsManualUntilLocalTriggersAreExplicitlySaved()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-project-action-fixture-");
        try
        {
            // This fixture is read and serialized only. Its command is never run.
            File.WriteAllText(Path.Combine(directory.FullName, "t3.json"), """
                {
                    "scripts": [{
                        "id": "supplied-by-repository",
                        "name": "Inert fixture",
                        "command": "inert fixture command",
                        "icon": "configure",
                        "shortcut": "Ctrl+Shift+R",
                        "runOnWorktreeCreate": true,
                        "runOnSettle": true,
                        "stopOnSettle": true,
                        "async": false,
                        "previewUrl": "https://example.invalid/fixture",
                        "autoOpenPreview": true
                    }]
                }
                """);
            var file = ProjectFileResult.Read(directory.FullName);
            Assert.Null(file.Error);
            var declared = Assert.Single(file.File!.Scripts!);
            Assert.True(declared.RunOnWorktreeCreate);
            Assert.True(declared.RunOnSettle);
            Assert.True(declared.AutoOpenPreview);

            var imported = declared.AsManualImport("local-action");
            var restoredConfig = ProjectConfiguration.Read(new ProjectConfiguration
            {
                OverridesActions = true,
                Actions = [imported]
            }.Serialize());
            var restored = Assert.Single(restoredConfig.Actions);
            Assert.Equal("local-action", restored.Id);
            Assert.Equal(declared.Command, restored.Command);
            Assert.Equal(declared.Name, restored.Name);
            Assert.Equal(declared.Icon, restored.Icon);
            Assert.Equal(declared.PreviewUrl, restored.PreviewUrl);
            Assert.False(restored.Async);
            Assert.Null(restored.Shortcut);
            Assert.False(restored.RunOnWorktreeCreate);
            Assert.False(restored.RunOnSettle);
            Assert.False(restored.StopOnSettle);
            Assert.False(restored.AutoOpenPreview);

            var optedIn = restored with { RunOnWorktreeCreate = true };
            var afterLocalEdit = Assert.Single(ProjectConfiguration.Read((restoredConfig with { Actions = [optedIn] }).Serialize()).Actions);
            Assert.True(afterLocalEdit.RunOnWorktreeCreate);
            Assert.False(afterLocalEdit.RunOnSettle);
            Assert.False(afterLocalEdit.AutoOpenPreview);
            Assert.True(file.File.Scripts![0].RunOnSettle);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void RepositoryIdsAreIgnoredAndEquivalentCandidatesResolveToTheFirstRow()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-project-action-identity-");
        try
        {
            var path = Path.Combine(directory.FullName, "t3.json");
            const string json = """
                {
                    "scripts": [
                        { "id": "already-installed", "name": " Build ", "command": "  first inert fixture  " },
                        { "id": "already-installed", "name": "Test", "command": "second inert fixture" },
                        { "name": "build", "command": "conflicting inert fixture" },
                        { "name": "Test alias", "command": " second inert fixture " },
                        { "name": "Check", "command": "third inert fixture" },
                        { "name": "Check", "command": "third inert fixture" }
                    ]
                }
                """;
            File.WriteAllText(path, json);
            var first = Assert.IsType<ProjectFile>(ProjectFileResult.Read(directory.FullName).File).Scripts!;
            Assert.Equal([" Build ", "Test", "Check"], first.Select(script => script.Name));
            Assert.Equal(first.Length, first.Select(script => script.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.All(first, script => Assert.StartsWith("project-file:", script.Id));
            Assert.Equal("  first inert fixture  ", first[0].Command);

            File.WriteAllText(path, json.Replace("already-installed", "changed-untrusted-id", StringComparison.Ordinal));
            var reopened = Assert.IsType<ProjectFile>(ProjectFileResult.Read(directory.FullName).File).Scripts!;
            Assert.Equal(first.Select(script => script.Id), reopened.Select(script => script.Id));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ExplicitReimportCreatesANewManualActionWithoutReplacingASavedId()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-project-action-reimport-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "t3.json"), """
                { "scripts": [
                    { "id": "local-installed", "name": "Fixture import", "command": " inert distinct command ",
                      "runOnWorktreeCreate": true, "runOnSettle": true, "autoOpenPreview": true }
                ] }
                """);
            var candidate = Assert.Single(Assert.IsType<ProjectFile>(ProjectFileResult.Read(directory.FullName).File).Scripts!);
            var installed = new ProjectAction("local-installed", "Other local action", "other inert command", RunOnSettle: true);
            Assert.False(installed.HasSameImportIdentity(candidate));

            var firstImport = candidate.AsManualImport("first-explicit-import");
            var saved = ProjectConfiguration.Read(new ProjectConfiguration { Actions = [installed, firstImport] }.Serialize());
            Assert.Equal(installed, saved.Actions[0]);
            Assert.True(saved.Actions[1].HasSameImportIdentity(candidate));
            Assert.True((saved.Actions[1] with { Name = "Other label", Command = "inert distinct command" }).HasSameImportIdentity(candidate));
            Assert.True((saved.Actions[1] with { Name = " FIXTURE IMPORT ", Command = "other content" }).HasSameImportIdentity(candidate));

            var afterExplicitDeletion = saved with { Actions = [installed] };
            Assert.DoesNotContain(afterExplicitDeletion.Actions, action => action.HasSameImportIdentity(candidate));
            var reimported = candidate.AsManualImport("second-explicit-import");
            Assert.NotEqual(firstImport.Id, reimported.Id);
            Assert.NotEqual(installed.Id, reimported.Id);
            Assert.False(reimported.RunOnWorktreeCreate);
            Assert.False(reimported.RunOnSettle);
            Assert.False(reimported.AutoOpenPreview);
            Assert.Equal(" inert distinct command ", reimported.Command);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void AlreadyConfiguredLocalActionsKeepTheirExistingLifecycleBehavior()
    {
        var installed = new ProjectAction("existing", "Configured Action", "inert installed command",
            RunOnWorktreeCreate: true, RunOnSettle: true, StopOnSettle: true);
        var imported = installed.AsManualImport("new-copy");
        var reopened = ProjectConfiguration.Read(new ProjectConfiguration { Actions = [installed, imported] }.Serialize());
        Assert.Equal(installed, reopened.Actions[0]);
        Assert.True(reopened.Actions[0].RunOnWorktreeCreate);
        Assert.True(reopened.Actions[0].RunOnSettle);
        Assert.False(reopened.Actions[1].RunOnWorktreeCreate);
        Assert.False(reopened.Actions[1].RunOnSettle);
    }
}
