using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectDraftSidebarPreviewTests
{
    private const string Quote = "[Assistant quote](t3-citation://v1/env/thread%2Fid/message?text=Cache+the+parsed+config+per+worktree.&start=0&end=37&prefix=&suffix=)";

    [Fact]
    public void PersistedSidebarProjectionIsScopedAndReadsOnlyAnInertDisplayCopy()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-sidebar-draft-projection-");
        var database = Path.Combine(folder.FullName, "desktop.db");
        try
        {
            using var editor = new SqliteOrchestrationEngine(database);
            using var viewer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            editor.WriteSetting("project.location:shown", folder.FullName);
            editor.WriteSetting("project.location:hidden", folder.FullName);
            var revision = editor.WriteProjectComposerDraft("shown", "First draft", previousRevision: null);
            Assert.NotNull(revision);
            Assert.NotNull(editor.WriteProjectComposerDraft("hidden", "not needed in this projection", previousRevision: null));
            var initial = Assert.Single(viewer.ReadProjectDraftSidebarPreviews(["shown"], "Assistant quote"));
            Assert.Equal("shown", initial.Key);
            Assert.Equal("First draft", initial.Value.Preview);

            var authored = Quote + "\nWhy per worktree?";
            var changed = editor.WriteProjectComposerDraft("shown", authored, revision);
            Assert.NotNull(changed);
            var after = Assert.Single(viewer.ReadProjectDraftSidebarPreviews(["shown"], "Assistant quote")).Value;
            Assert.Equal(initial.Value.DraftId, after.DraftId);
            Assert.Equal(changed, after.Revision);
            Assert.NotEqual(initial.Value.Revision, after.Revision);
            Assert.Equal("Cache the parsed config per worktree. Why per worktree?", after.Preview);
            Assert.Equal(authored, viewer.ReadProjectComposerDraft("shown")?.Body);

            Assert.Null(editor.WriteProjectComposerDraft("shown", "", changed));
            Assert.Empty(viewer.ReadProjectDraftSidebarPreviews(["shown"], "Assistant quote"));
            Assert.NotNull(editor.WriteProjectComposerDraft("shown", "Separate draft", previousRevision: null));
            Assert.NotEqual(after.DraftId, Assert.Single(viewer.ReadProjectDraftSidebarPreviews(["shown"], "Assistant quote")).Value.DraftId);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("text=%C3%28&start=0&end=4&prefix=&suffix=")]
    [InlineData("text=first&text=second&start=0&end=5&prefix=&suffix=")]
    [InlineData("text=first&start=5&end=4&prefix=&suffix=")]
    public void MalformedCitationNeverExposesRawIdentifiersInThePreview(string query)
    {
        var input = "[Assistant quote](t3-citation://v1/real-environment/private-thread/secret-message?" + query + ") and my request";
        Assert.Equal("Quote not shown and my request", ProjectDraftSidebarPreview.Format(input, "Quote not shown"));
    }

    [Fact]
    public void QuoteCommentAndGraphemeSafeBoundsAreDeterministic()
    {
        var withComment = Quote[..^1] + "&comment=Keep+the+cache.) after";
        Assert.Equal("Cache the parsed config per worktree. Comment: Keep the cache. after", ProjectDraftSidebarPreview.Format(withComment));
        const string grapheme = "👨‍💻";
        var body = string.Concat(Enumerable.Repeat(grapheme, 97));
        Assert.Equal(string.Concat(Enumerable.Repeat(grapheme, 96)) + "…", ProjectDraftSidebarPreview.Format(body));
    }
}
