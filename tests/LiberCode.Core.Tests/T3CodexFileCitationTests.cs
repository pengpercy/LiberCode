using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

// Frozen T3 packages/shared/src/codexFileCitations.test.ts; see docs/test-parity/t3-license.txt.
public sealed class T3CodexFileCitationTests
{
    [Theory]
    [InlineData(""":codex-file-citation{path="/workspace/outputs/issue-2387-sparse-diagonal.xlsx" purpose="output"}""", "/workspace/outputs/issue-2387-sparse-diagonal.xlsx", "issue-2387-sparse-diagonal.xlsx", "/workspace/outputs/issue-2387-sparse-diagonal.xlsx", null)] // :9
    [InlineData(""":codex-file-citation{path="src/main.ts" line_range_start="42" line_range_end="48" git_url="https://example.com/main.ts"}""", "src/main.ts", "main.ts", "src/main.ts#L42", 42)] // :22
    [InlineData(""":codex-file-citation{path="reports/100% #1? draft.md" line_range_start="7"}""", "reports/100% #1? draft.md", "100% #1? draft.md", "./reports/100%25 %231%3F draft.md#L7", 7)] // :38
    public void NativeMetadataPreservesLiteralPathAndFirstCitedLine(string source, string path, string label, string href, int? line)
    {
        var citation = Parse(source);
        Assert.Equal(path, citation.Path);
        Assert.Equal(label, citation.Label);
        Assert.Equal(href, citation.Href);
        Assert.Equal(href, citation.LocalDestination);
        Assert.Equal(line, MarkdownFileLinks.Parse(citation.LocalDestination!)?.Line);
        Assert.Null(TranscriptMarkdown.ResolveCodexFileCitation(citation, []));
        var known = new InlineFileReference(label, path, null, "", "TXT");
        var bound = TranscriptMarkdown.ResolveCodexFileCitation(citation, [known]);
        Assert.Equal(path, bound?.FullPath);
        Assert.Equal(line is null ? null : $"L{line}", bound?.LineRange);
    }

    [Theory] // :52 lexical href only; HTTPS is never opened from a citation.
    [InlineData("https://example.com/report.pdf", false)]
    [InlineData(@"C:\Users\test\report.md", true)]
    public void SupportedLexicalPathSpellingsArePreservedWithoutGrant(string path, bool local)
    {
        var citation = Parse(":codex-file-citation{path=\"" + path + "\"}");
        Assert.Equal(path, citation.Href);
        Assert.Equal(local ? path : null, citation.LocalDestination);
        Assert.Null(TranscriptMarkdown.ResolveCodexFileCitation(citation, []));
    }

    [Theory] // :61 lexical absolute/extensionless line retained; the desktop explicitly declines outside roots.
    [InlineData("/project/config", "/project/config")]
    [InlineData("file:///project/config", "/project/config")]
    [InlineData("/project/a b#1", "/project/a b#1")]
    public void UnlistedAbsoluteCitationsAreLexicalOnlyAndUnapprovedRootsRemainClosed(string path, string expected)
    {
        var citation = Parse(":codex-file-citation{path=\"" + path + "\" line_range_start=\"7\"}");
        Assert.Equal(new MarkdownFilePosition(expected, 7), MarkdownFileLinks.Parse(citation.LocalDestination!));
        Assert.Null(TranscriptMarkdown.ResolveCodexFileCitation(citation, []));
        var root = Path.Combine(Path.GetTempPath(), "isolated-repo");
        var outside = Path.Combine(root, "..", "unapproved", "config");
        Assert.Equal(WorkspaceFilePreviewKind.Rejected, WorkspaceFilePreviewRoute.Resolve(outside, root, [root]).Kind);
    }

    [Theory]
    [InlineData("file://foreign-host/project/config")]
    [InlineData("file:///project/config%3Aother")]
    [InlineData("javascript:alert(1)")]
    public void OtherAuthoritiesOrSchemesNeverProduceLocalDestination(string path) =>
        Assert.Null(Parse(":codex-file-citation{path=\"" + path + "\"}").LocalDestination);

    [Fact]
    public void FindShowsTheNativeLabelButNotGitMetadata()
    {
        const string source = """:codex-file-citation{path="src/main.ts" line_range_start="42" git_url="https://example.invalid/secret"}""";
        Assert.Equal("main.ts", ThreadFind.VisibleMarkdown(source));
        Assert.Equal("main.ts:42", ThreadFind.VisibleMarkdown(source,
            [new InlineFileReference("main.ts", "src/main.ts", null, "", "TXT")]));
    }

    private static TranscriptMarkdown.CodexFileCitation Parse(string source)
    {
        Assert.True(TranscriptMarkdown.TryReadCodexFileCitation(source, 0, out var parsed));
        Assert.Equal(source.Length, parsed.End);
        return parsed;
    }
}
