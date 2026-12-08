using System.Text.Json;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectFilePathTests : IDisposable
{
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("libercode-project-file-paths-");

    [Theory]
    [InlineData("iconPath", "/unrelated/example.svg", "iconPath")]
    [InlineData("iconPath", "C:/assets/example.svg", "iconPath")]
    [InlineData("iconPath", "   ", "iconPath")]
    [InlineData("worktreeSparsePatternsPath", "../other/patterns", "worktreeSparsePatternsPath")]
    [InlineData("worktreeSparsePatternsPath", "folder\\..\\elsewhere", "worktreeSparsePatternsPath")]
    [InlineData("worktreeSparsePatternsPath", "\\\\example\\share\\patterns", "worktreeSparsePatternsPath")]
    [InlineData("worktreeSparsePatternsPath", "patterns:stream", "worktreeSparsePatternsPath")]
    [InlineData("ignoreRepositories", "~/separately-tracked", "ignoreRepositories[0]")]
    [InlineData("ignoreRepositories", "  ", "ignoreRepositories[0]")]
    [InlineData("ignoreRepositories", "../separately-tracked", "ignoreRepositories[0]")]
    [InlineData("ignoreRepositories", "nested/.. /folder", "ignoreRepositories[0]")]
    [InlineData("ignoreRepositories", null, "ignoreRepositories[0]")]
    public void RejectsPathsNotBoundToTheConfigurationCheckout(string property, string? path, string field)
    {
        File.WriteAllText(Path.Combine(_workspace.FullName, "t3.json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                [property] = property == "ignoreRepositories" ? new[] { path } : path
            }));
        var result = ProjectFileResult.Read(_workspace.FullName);
        Assert.Null(result.File);
        Assert.Contains(field, result.Error);
    }

    [Fact]
    public void NormalizesPortablePathsWithoutChangingScriptTextOrGrantingAutomaticImport()
    {
        File.WriteAllText(Path.Combine(_workspace.FullName, "t3.json"), """
            {
              // Comments and trailing commas remain supported.
              "iconPath": "  .\\assets\\logo.svg ",
              "worktreeSparsePatternsPath": "./.t3/patterns",
              "ignoreRepositories": [" ./vendor\\big ", "some folders/cache"],
              "scripts": [
                {"name": "Ordinary action", "command": "  inert fixture text  ", "runOnWorktreeCreate":true}
              ],
              "worktreeLayout": {"create": "  inert layout text  "},
            }
            """);
        var file = Assert.IsType<ProjectFile>(ProjectFileResult.Read(_workspace.FullName).File);
        Assert.Equal("assets/logo.svg", file.IconPath);
        Assert.Equal(".t3/patterns", file.WorktreeSparsePatternsPath);
        Assert.Equal(["vendor/big", "some folders/cache"], file.IgnoreRepositories!);
        Assert.Equal("  inert layout text  ", file.WorktreeLayout!.Create);
        var imported = Assert.Single(file.Scripts!).AsManualImport("local");
        Assert.Equal("  inert fixture text  ", imported.Command);
        Assert.False(imported.RunOnWorktreeCreate);
        Assert.False(new ProjectConfiguration().IsLayoutApproved("create", file.WorktreeLayout.Create));
    }

    [Fact]
    public void T3ProjectJsoncPreservesIconAndInertScriptCandidateWithNestedTrailingCommas()
    {
        File.WriteAllText(Path.Combine(_workspace.FullName, "t3.json"), """
            {
              // team scripts
              "iconPath": "assets/logo.svg",
              "scripts": [
                { "name": "Dev", "command": "pnpm dev", "stopOnSettle": true, },
              ],
            }
            """);
        var result = ProjectFileResult.Read(_workspace.FullName);
        Assert.Null(result.Error);
        var file = Assert.IsType<ProjectFile>(result.File);
        Assert.Equal("assets/logo.svg", file.IconPath);
        var script = Assert.Single(Assert.IsType<ProjectAction[]>(file.Scripts));
        Assert.Equal("Dev", script.Name);
        Assert.Equal("pnpm dev", script.Command);
        Assert.True(script.StopOnSettle);
        Assert.StartsWith("project-file:", script.Id);
        Assert.False(script.AsManualImport("local-inert-fixture").StopOnSettle);
    }

    public void Dispose() => _workspace.Delete(recursive: true);
}
