using LiberCode.Core.Projects;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Audits T3 schemaJson.test.ts (15a3ce8) against existing native file and wire boundaries.</summary>
public sealed class T3SchemaJsonNativeTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-t3-schema-json-");

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void RepositoryConfigurationAcceptsJsoncWithoutRewritingStringContents(string eol)
    {
        const string script = "1/* https://example.invalid */2";
        var path = Path.Combine(_fixture.FullName, "t3.json");
        const string text = """
            {
              // Repository JSONC is a settings format, not an executable frame.
              "defaultThreadEnvMode": /* https://example.invalid/config // in the block */ "local",
              "scripts": [
                { "name": "a,]", "command": "1/* https://example.invalid */2", },
                { "name": "x,}", "command": "literal } brace // suffix", },
              ],
            }
            """;
        File.WriteAllText(path, text.ReplaceLineEndings(eol));

        var result = ProjectFileResult.Read(_fixture.FullName);
        Assert.Null(result.Error);
        var config = Assert.IsType<ProjectFile>(result.File);
        Assert.Equal("local", config.DefaultThreadEnvMode);
        Assert.Collection(Assert.IsType<ProjectAction[]>(config.Scripts),
            item =>
            {
                Assert.Equal("a,]", item.Name);
                Assert.Equal(script, item.Command);
                Assert.StartsWith("project-file:", item.Id);
            },
            item =>
            {
                Assert.Equal("x,}", item.Name);
                Assert.Equal("literal } brace // suffix", item.Command);
            });
        Assert.Equal(text.ReplaceLineEndings(eol), File.ReadAllText(path));
    }

    [Fact]
    public void WorkspaceFolderListingUsesLiteralLabelsFromScopedJsonc()
    {
        var child = _fixture.CreateSubdirectory("local-child");
        File.WriteAllText(Path.Combine(_fixture.FullName, "fixture.code-workspace"), """
            {
              /* format-specific local workspace comments */
              "folders": [
                { "path": "local-child", "name": "label,} // /* }", },
              ],
            }
            """);
        var folder = Assert.Single(ProjectWorkspace.ListFolders(_fixture.FullName, new ProjectConfiguration(), null));
        Assert.Equal(child.FullName, folder.Path);
        Assert.Equal("label,} // /* }", folder.Name);
        Assert.Equal("workspace", folder.Source);
        Assert.True(folder.Exists);
    }

    [Theory]
    [InlineData("prefix {\"defaultThreadEnvMode\":\"local\"} suffix")]
    [InlineData("```json\n{\"defaultThreadEnvMode\":\"local\"}\n```")]
    [InlineData("{\"defaultThreadEnvMode\":\"invalid\"}")]
    [InlineData("{\"iconPath\":\"../outside.png\",}")]
    [InlineData("{\"defaultThreadEnvMode\":\"local\"} {}")]
    public void RepositoryConfigurationDoesNotExtractProseOrBypassTypedValidation(string text)
    {
        File.WriteAllText(Path.Combine(_fixture.FullName, "t3.json"), text);
        var result = ProjectFileResult.Read(_fixture.FullName);
        Assert.Null(result.File);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void WireParserKeepsLiteralJsonContentButNeverPromotesProseOrJsoncToAFrame()
    {
        const string frame = """
          {"type":"system","subtype":"task_started","task_id":"fixture-task","description":"literal } brace,] /* keep */","extra":{"ok":true}}
          """;
        var valid = Assert.Single(ProviderOrchestrationEvents.ParseClaude(frame));
        Assert.Equal(ProviderStreamEventKind.Subagent, valid.Kind);
        Assert.Equal("fixture-task", valid.Subagent?.Id);
        Assert.Equal("literal } brace,] /* keep */", valid.Subagent?.Title);
        Assert.Empty(ProviderOrchestrationEvents.ParseClaude($"prefix {frame} suffix"));
        Assert.Empty(ProviderOrchestrationEvents.ParseClaude($"```json\n{frame}\n```"));
        Assert.Empty(ProviderOrchestrationEvents.ParseClaude(frame.Insert(1, "/* fixture */")));
        Assert.Empty(ProviderOrchestrationEvents.ParseClaude(frame.Insert(frame.Length - 1, ",")));
        Assert.Empty(ProviderOrchestrationEvents.ParseClaude($"{frame} {frame}"));
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
