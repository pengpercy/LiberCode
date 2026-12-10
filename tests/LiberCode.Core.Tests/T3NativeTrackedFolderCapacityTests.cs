using System.Text.Json;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeTrackedFolderCapacityTests
{
    [Fact]
    public void KeepsAll128ExplicitFoldersWithoutExpandingDiscoveryBudgets()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-tracked-capacity-");
        try
        {
            var root = Directory.CreateDirectory(Path.Combine(fixture.FullName, "workspace")).FullName;
            var configured = Enumerable.Range(0, 129).Select(index =>
                new TrackedProjectFolder(
                    Directory.CreateDirectory(Path.Combine(fixture.FullName, $"tracked-{index:D3}")).FullName,
                    $"Tracked {index}")).ToArray();
            var hints = Enumerable.Range(0, 60).Select(index => new
            {
                path = Directory.CreateDirectory(Path.Combine(fixture.FullName, $"hint-{index:D3}")).FullName,
                name = $"Hint {index}"
            }).ToArray();
            File.WriteAllText(Path.Combine(root, "example.code-workspace"), JsonSerializer.Serialize(new { folders = hints }));
            var nestedRoot = Directory.CreateDirectory(Path.Combine(root, "packages")).FullName;
            for (var index = 0; index < 60; index++)
                Directory.CreateDirectory(Path.Combine(nestedRoot, $"repo-{index:D3}", ".git"));
            var settings = ProjectConfiguration.Read(new ProjectConfiguration { Folders = configured }.Serialize());

            var expanded = ProjectWorkspace.ListFolders(root, settings, null);
            var legacyWidth = ProjectWorkspace.ListFolders(root, settings with { Folders = configured[..50] }, null);

            Assert.Equal(128, ProjectWorkspace.MaximumTrackedFolders);
            Assert.Equal(configured.Take(128).Select(folder => folder.Path),
                expanded.Where(folder => folder.Source == "tracked").Select(folder => folder.Path));
            Assert.Equal(hints.Take(50).Select(folder => folder.path),
                expanded.Where(folder => folder.Source == "workspace").Select(folder => folder.Path));
            Assert.Equal(50, expanded.Count(folder => folder.Source == "detected"));
            Assert.Equal(legacyWidth.Where(folder => folder.Source != "tracked").Select(folder => folder.Path).Order(),
                expanded.Where(folder => folder.Source != "tracked").Select(folder => folder.Path).Order());
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }
}
