using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarSearchTests
{
    [Theory]
    [InlineData("\uFEFF“release notes\u0022\u00A0")]
    [InlineData("\u2003\u0022release notes”\uFEFF")]
    [InlineData("”release notes“")]
    public void MixedDoubleQuoteWrappersStillRequireAnExactPhrase(string query)
    {
        var engine = new InMemoryOrchestrationEngine();
        var model = new ModelSelection("test", ProviderDriverKind.Codex, "test", "");
        var together = engine.CreateThread("p", "Project", "Release notes", model);
        var apart = engine.CreateThread("p", "Project", "Release updated notes", model);
        engine.AppendTurn(together.ThreadId, "Read the release\uFEFF\u00A0notes.", "", model);
        engine.AppendTurn(apart.ThreadId, "Release the updated notes.", "", model);

        var search = new ThreadSearchQuery(query);
        Assert.Single(search.FindMessages(engine.GetThread(together.ThreadId)!));
        Assert.Empty(search.FindMessages(engine.GetThread(apart.ThreadId)!));
        var entries = new[] { new ThreadSearchEntry(together, together.Title, "Project", null, null),
            new ThreadSearchEntry(apart, apart.Title, "Project", null, null) };
        Assert.Equal(together.ThreadId, Assert.Single(search.RankMetadata(entries)).Entry.Thread.ThreadId);
    }

    [Theory]
    [InlineData("'release notes'")]
    [InlineData("`release notes`")]
    [InlineData("‘release notes’")]
    [InlineData("\uFEFF'`release notes`'\u2003")]
    public void OtherOuterQuotesAreIgnoredForTextWithoutBecomingExact(string query)
    {
        var engine = new InMemoryOrchestrationEngine();
        var model = new ModelSelection("test", ProviderDriverKind.Codex, "test", "");
        var thread = engine.CreateThread("p", "Project", "Thread", model);
        engine.AppendTurn(thread.ThreadId, "Release the updated notes.", "", model);

        Assert.Single(new ThreadSearchQuery(query).FindMessages(engine.GetThread(thread.ThreadId)!));
    }

    [Fact]
    public void LiteralFilenameQuotesStayIntactAndInteriorApostrophesFoldForText()
    {
        var engine = new InMemoryOrchestrationEngine();
        var model = new ModelSelection("test", ProviderDriverKind.Codex, "test", "");
        var thread = engine.CreateThread("p", "Project", "Thread", model);
        engine.AppendTurn(thread.ThreadId, "Read the engineer‘s status.", "", model, attachments:
        [
            new("unquoted status.txt", "text/plain", "/test/hidden-1"),
            new("'status'.txt", "text/plain", "/test/hidden-2")
        ]);
        var saved = engine.GetThread(thread.ThreadId)!;

        var literal = new ThreadSearchQuery("'status'");
        Assert.Equal("'status'", literal.LiteralQuery);
        Assert.Equal(1, Assert.Single(literal.FindMessages(saved).Where(hit => hit.AttachmentIndex is not null)).AttachmentIndex);
        Assert.Single(new ThreadSearchQuery("engineer's").FindMessages(saved));
    }

    [Fact]
    public void SidebarSearchFindsPersistedAttachmentNamesWithoutReadingFilesOrDrafts()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-attachment-search-");
        try
        {
            var model = new ModelSelection("test", ProviderDriverKind.Codex, "test", "");
            var database = Path.Combine(directory.FullName, "workspace.db");
            string conversation, turn;
            using (var engine = new SqliteOrchestrationEngine(database))
            {
                conversation = engine.CreateThread("p", "Project", "Thread", model).ThreadId;
                var path = Path.Combine(directory.FullName, "private-storage-name.bin");
                File.WriteAllText(path, "Private unindexed contents");
                turn = engine.AppendTurn(conversation, "", "Generic response", model, attachments:
                [
                    new("public [Report]+v2.md", "application/hidden-mime", path),
                    new("unrelated.md", "text/plain", "/private/cache/report+v2.md")
                ]).TurnId;
                engine.WriteComposerDraft(conversation, "unsent note not searchable");
            }

            using var reopened = new SqliteOrchestrationEngine(database);
            var transcript = reopened.GetThread(conversation)!;
            var hit = Assert.Single(new ThreadSearchQuery("“[report]+V2.md”").FindMessages(transcript));
            Assert.Equal(turn, hit.TurnId);
            Assert.True(hit.IsUser);
            Assert.Equal(0, hit.AttachmentIndex);
            Assert.Equal("public [Report]+v2.md", hit.Snippet);
            Assert.Empty(new ThreadSearchQuery("public v2").FindMessages(transcript));
            Assert.Empty(new ThreadSearchQuery("private-storage-name").FindMessages(transcript));
            Assert.Empty(new ThreadSearchQuery("hidden-mime").FindMessages(transcript));
            Assert.Empty(new ThreadSearchQuery("unindexed contents").FindMessages(transcript));
            Assert.Empty(new ThreadSearchQuery("unsent note").FindMessages(transcript));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void SentAttachmentSearchMatchesOneResultPerCardUsingOnlyItsName()
    {
        MessageAttachment[] cards =
        [
            new("需求+v2 需求+v2.png", "image/png", "/cache-a/hidden-path"),
            new("other.bin", "application/hidden-mime", "/private/需求+v2.txt"),
            new("需求+V2 需求+V2.png", "image/png", "/cache-b/missing")
        ];
        var hits = ThreadFind.AttachmentHits("turn-1", cards, "需求+v2").ToArray();
        Assert.Equal([0, 2], hits.Select(hit => hit.AttachmentIndex));
        Assert.All(hits, hit =>
        {
            Assert.Equal("turn-1", hit.TurnId);
            Assert.True(hit.IsUser);
            Assert.Null(hit.ProgressIndex);
        });
        Assert.Empty(ThreadFind.AttachmentHits("turn-1", cards, "hidden-path"));
        Assert.Empty(ThreadFind.AttachmentHits("turn-1", cards, "hidden-mime"));
        Assert.Empty(ThreadFind.AttachmentHits("turn-1", cards, ""));
    }

    [Fact]
    public void FileReferenceSearchUsesTheRenderedNameAndLineInsteadOfMarkupOrDestination()
    {
        var files = new[] {
            new InlineFileReference("Guide.md", "/local-fixture/a/Guide.md", "L12", "", "MD"),
            new InlineFileReference("Guide.md", "/local-fixture/b/Guide.md", "L53", "", "MD")
        };
        const string raw = """
            [hidden label](/local-fixture/b/Guide.md:27)
            [fallback heading](missing.md)
            """;
        var rendered = ThreadFind.VisibleMarkdown(raw, files);
        Assert.Contains("Guide.md:27", rendered);
        Assert.Contains("fallback heading", rendered);
        Assert.DoesNotContain("hidden label", rendered);
        Assert.DoesNotContain("/local-fixture/", rendered);
        Assert.DoesNotContain("Guide.md:12", rendered);
        Assert.DoesNotContain("Guide.md:53", rendered);
        Assert.Equal("Guide.md:53", ThreadFind.VisibleMarkdown("[anything](/local-fixture/b/Guide.md)", files));
        Assert.Equal("Guide.md:12", ThreadFind.VisibleMarkdown("[anything](Guide.md)", files));
    }

    [Fact]
    public void VisibleTableSearchOmitsAlignmentSyntaxAndDoesNotJoinCells()
    {
        const string table = """
            | Left Header | Right Header |
            | :---------- | -----------: |
            | alpha \| beta | [Visible Label](https://hidden.example) |
            | `a|b` | **second value** | not drawn |
            """;
        var blocks = ThreadFind.VisibleMarkdownBlocks(table).ToArray();
        Assert.Equal(["Left Header", "Right Header", "alpha | beta", "Visible Label", "a|b", "second value"], blocks);
        Assert.DoesNotContain(blocks, block => ThreadFind.Occurrences(block, "----------").Any());
        Assert.DoesNotContain(blocks, block => ThreadFind.Occurrences(block, "Left Header | Right Header").Any());
        Assert.DoesNotContain(blocks, block => ThreadFind.Occurrences(block, "hidden.example").Any());
        Assert.Single(blocks, block => ThreadFind.Occurrences(block, "alpha | beta").Any());
    }

    [Fact]
    public void VisibleEmbeddedLabelsMapToTheirLayoutSlot()
    {
        Assert.Equal([(7, 1)], ThreadFind.LayoutOccurrences("Before \uFFFC after", "Label", [(7, "Visible Label")]).ToArray());
        Assert.Equal([(7, 7)], ThreadFind.LayoutOccurrences("Before \uFFFC after", "Label after", [(7, "Visible Label")]).ToArray());
        Assert.Empty(ThreadFind.LayoutOccurrences("Before \uFFFC after", "https://hidden.example", [(7, "Visible Label")]));
    }

    [Fact]
    public void ThreadFindPreservesCodeLiteralsAndOmitsOnlyVisibleScaffolding()
    {
        const string raw = """
            # Heading
            - **A = "<Tag>"**
            ```sql
            1. SELECT `value` = '<Tag>' AS `key`;
            **literal [label](destination)** and "<Tag>"
            ```
            `[inline](kept)` and [click me](https://hidden.example)
            """;
        var display = ThreadFind.VisibleMarkdown(raw);
        Assert.DoesNotContain("```sql", display);
        Assert.DoesNotContain("https://hidden.example", display);
        Assert.Contains("1. SELECT `value` = '<Tag>' AS `key`;", display);
        Assert.Contains("**literal [label](destination)**", display);
        Assert.Contains("[inline](kept) and click me", display);
        Assert.Equal(2, ThreadFind.Occurrences(display, "\"<Tag>\"").Count());
        Assert.Single(ThreadFind.Occurrences(display, "`value` = '<Tag>'"));
    }

    [Fact]
    public void ThreadFindCountsLiteralOccurrencesWithoutSearchingLinkDestinations()
    {
        var visible = ThreadFind.VisibleMarkdown("**Check the build** [check the build](https://hidden.example/needle)");
        Assert.Equal([0, 16], ThreadFind.Occurrences(visible, "CHECK THE BUILD"));
        Assert.Empty(ThreadFind.Occurrences(visible, "hidden.example"));
        Assert.Equal([0], ThreadFind.Occurrences("don’t restart", "don't"));
        Assert.Equal([0, 3], ThreadFind.Occurrences("导航 导航", "导航"));
        Assert.Empty(ThreadFind.Occurrences("café", "cafe"));
    }

    [Fact]
    public void MetadataRanksWordStartsAheadOfMidwordMatchesAndFindsBranchAndPr()
    {
        var workspace = new InMemoryOrchestrationEngine();
        var middle = Entry("Homework notes");
        var prefix = Entry("WORKTREE cleanup");
        var whole = Entry("Fix work status", "refs/heads/feature/session-index", "#42 Update the index");
        var entries = new[] { middle, prefix, whole };
        Assert.Equal([whole, prefix, middle], new ThreadSearchQuery("work").RankMetadata(entries).Select(hit => hit.Entry));
        Assert.Equal(ThreadSearchField.Branch,
            Assert.Single(new ThreadSearchQuery("session-index").RankMetadata(entries)).Field);
        Assert.Equal(ThreadSearchField.PullRequest,
            Assert.Single(new ThreadSearchQuery("PR #42").RankMetadata(entries)).Field);
        Assert.Equal(ThreadSearchField.Project,
            Assert.Single(new ThreadSearchQuery("Café").RankMetadata([whole])).Field);
        Assert.Equal(whole, Assert.Single(new ThreadSearchQuery("sta tus").RankMetadata(entries)).Entry);
        Assert.Equal(whole, Assert.Single(new ThreadSearchQuery("sttaus").RankMetadata(entries)).Entry);
        return;

        ThreadSearchEntry Entry(string title, string? branch = null, string? pr = null)
        {
            var thread = workspace.CreateThread("p", "Cafe", title,
                new("test", ProviderDriverKind.Codex, "test", ""));
            return new(thread, title, "Cafe", branch, pr);
        }
    }

    [Fact]
    public void MessageMatchesIdentifyExactTurnAndRoleAndSearchVisibleCjkAndMarkdown()
    {
        var engine = new InMemoryOrchestrationEngine();
        var model = new ModelSelection("test", ProviderDriverKind.Codex, "test", "");
        var thread = engine.CreateThread("p", "Project", "Thread", model);
        var first = engine.AppendTurn(thread.ThreadId, "整理键盘导航", "Use [café menu](https://example.local/secret-path).", model);
        engine.AppendTurn(thread.ThreadId, "café after the second menu", "Review drafts later.", model);
        var stored = engine.GetThread(thread.ThreadId)!;

        var exact = Assert.Single(new ThreadSearchQuery("\"cafe menu\"").FindMessages(stored));
        Assert.Equal(first.TurnId, exact.TurnId);
        Assert.False(exact.IsUser);
        Assert.Contains("café menu", exact.Snippet);
        Assert.Empty(new ThreadSearchQuery("secret-path").FindMessages(stored));
        var chinese = Assert.Single(new ThreadSearchQuery("导航").FindMessages(stored));
        Assert.True(chinese.IsUser);
        Assert.Equal(first.TurnId, chinese.TurnId);
        Assert.Empty(new ThreadSearchQuery("fts").FindMessages(stored));
        Assert.False(new ThreadSearchQuery("ui").CanSearchMessages);
    }
}
