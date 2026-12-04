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
