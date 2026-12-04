using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RecommendedComposerPromptTests
{
    [Fact]
    public void SuggestionsAreFiniteOfflineTemplatesWithUniqueStableKeys()
    {
        var prompts = RecommendedComposerPrompts.All;
        Assert.Equal(3, prompts.Count);
        Assert.Equal(prompts.Count, prompts.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(prompts, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.LabelKey));
            Assert.False(string.IsNullOrWhiteSpace(item.BodyKey));
        });
    }

    [Fact]
    public void SelectionFillsOnlyTheOriginalEmptyDraftAndNeverSends()
    {
        var folder = Directory.CreateTempSubdirectory("lc-recommended-draft-");
        try
        {
            var database = Path.Combine(folder.FullName, "suggestions.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var other = new SqliteOrchestrationEngine(database);
            var selection = new ModelSelection("provider", ProviderDriverKind.Codex, "model", "");
            var original = store.CreateThread("p", "Project", "Original", selection);
            var neighbor = store.CreateThread("p", "Project", "Neighbor", selection);
            var id = original.ThreadId;
            var prompt = RecommendedComposerPrompts.All[0].BodyKey;

            Assert.False(Apply(neighbor.ThreadId));
            Assert.False(Apply(null));
            Assert.False(Apply(id, text: " "));
            Assert.False(Apply(id, reply: true));
            Assert.False(Apply(id, files: true));
            Assert.Null(store.ReadComposerDraft(id));
            Assert.Null(store.ReadComposerDraft(neighbor.ThreadId));

            other.WriteComposerDraft(id, "", replyTurnId: "pending-reply");
            Assert.False(Apply(id));
            Assert.Equal("pending-reply", other.ReadComposerDraftState(id)?.ReplyTurnId);

            other.WriteComposerDraft(id, "");
            Assert.True(Apply(id));
            Assert.False(Apply(id));
            Assert.Equal(prompt, other.ReadComposerDraft(id));
            Assert.Null(other.ReadComposerDraft(neighbor.ThreadId));
            Assert.All(other.ListThreads(), thread =>
            {
                Assert.Equal(selection, thread.Selection);
                Assert.Empty(thread.Turns);
            });
            Assert.Empty(other.ReadComposerQueue());

            other.DeleteThread(id);
            Assert.False(Apply(id));
            Assert.Null(store.ReadComposerDraft(id));

            bool Apply(string? destination, string text = "", bool reply = false, bool files = false) =>
                store.TryInsertRecommendedComposerDraft(id, destination, text, reply, files, prompt);
        }
        finally { folder.Delete(recursive: true); }
    }
}
