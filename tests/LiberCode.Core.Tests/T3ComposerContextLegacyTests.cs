using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerContextLegacyTests
{
    public const string LiteralMixedEnvelope = """
        See ￼ and ￼; retain this literal.
        <review_comment sectionId="s" filePath="f.ts" startIndex="1" endIndex="1">
        Why? &lt;/review_comment&gt; still text
        ```diff
        +x
        ```
        </review_comment>

        <terminal_context>
        - T line 1:
          1 | trace
        </terminal_context>

        <element_context>
        - <div>:
          url: http://example.invalid/
        </element_context>

        <preview_annotation>
        Preview annotation:
        Id: p1
        Page: First
        </preview_annotation>
        <preview_annotation>
        Preview annotation:
        Id: p2
        Page: Second
        </preview_annotation>
        ![not an attachment](t3-context://v1/image/legacy_fake)
        """;

    [Fact]
    public void OldNativeDraftReaderRestoresOnlyAUniqueLocalSidecarAndKeepsTheRawEnvelope()
    {
        var root = Directory.CreateTempSubdirectory("libercode-legacy-context-");
        try
        {
            var databasePath = Path.Combine(root.FullName, "offline.db");
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            string threadId;
            string otherId;
            string turnId;
            using (var store = new SqliteOrchestrationEngine(databasePath))
            {
                threadId = store.CreateThread("project", "Fixture", "Trusted owner", model).ThreadId;
                otherId = store.CreateThread("project", "Fixture", "Different context", model).ThreadId;
                turnId = store.AppendTurn(threadId, "question", "native reply", model).TurnId;
                store.WriteComposerDraft(threadId, LiteralMixedEnvelope, turnId);
                store.WriteComposerDraft(otherId, LiteralMixedEnvelope, turnId);
            }
            using var reopened = new SqliteOrchestrationEngine(databasePath);
            var exact = reopened.ReadFullComposerDraftState(threadId) ??
                throw new InvalidOperationException("Expected preserved native draft");
            Assert.Equal(LiteralMixedEnvelope, exact.Body);
            Assert.Empty(exact.Attachments);
            var thread = reopened.GetThread(threadId)!;
            var local = ComposerContextPresentation.FindStoredLocalReplySource(thread, exact.ReplyTurnId);
            Assert.NotNull(local);
            Assert.Equal(turnId, local.Value.Turn.TurnId);
            Assert.Null(local.Value.ActivityId);
            Assert.Null(ComposerContextPresentation.FindStoredLocalReplySource(thread, LiteralMixedEnvelope));
            Assert.Null(ComposerContextPresentation.FindStoredLocalReplySource(thread with
            {
                Turns = [local.Value.Turn, local.Value.Turn]
            }, exact.ReplyTurnId));
            var foreign = reopened.ReadFullComposerDraftState(otherId) ??
                throw new InvalidOperationException("Expected preserved foreign-source draft");
            Assert.Null(ComposerContextPresentation.FindStoredLocalReplySource(reopened.GetThread(otherId)!, foreign.ReplyTurnId));
            Assert.Equal(LiteralMixedEnvelope, foreign.Body);
            Assert.Empty(foreign.Attachments);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void NativeToolOnlySourceRemainsAnExactReferenceWithoutInferringTerminalContext()
    {
        var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("project", "Fixture", "Tool only", model);
        var turn = engine.AppendTurn(owner.ThreadId, "tool", "", model,
            [new("step-1", ActivityKind.Command, "Never export command", "Not a context snapshot", "")]);
        var reference = ToolStepCitation.Create(owner.ThreadId, turn, "step-1")!;
        var key = ToolStepCitation.StorageKey(reference);
        var stored = ComposerContextPresentation.FindStoredLocalReplySource(engine.GetThread(owner.ThreadId)!, key);
        Assert.Equal("step-1", stored?.ActivityId);
        Assert.Equal(turn, stored?.Turn);
        Assert.Equal("Tool step 1: command", reference.Excerpt);
        Assert.Null(ComposerContextPresentation.FindStoredLocalReplySource(engine.GetThread(owner.ThreadId)!,
            "t3-context://v1/terminal/legacy_terminal_1"));
    }
}
