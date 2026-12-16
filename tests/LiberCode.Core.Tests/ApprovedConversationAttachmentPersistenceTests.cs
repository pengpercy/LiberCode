using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ApprovedConversationAttachmentPersistenceTests
{
    [Theory]
    [InlineData("unchanged")]
    [InlineData("source")]
    [InlineData("target")]
    [InlineData("descriptor")]
    public async Task AppendRequiresBothDurableSnapshotsAndPreservesTheDraft(string changed)
    {
        var root = Directory.CreateTempSubdirectory("libercode-approved-context-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.db");
            using var db = new SqliteOrchestrationEngine(path);
            var model = new ModelSelection("codex", ProviderDriverKind.Codex, "fixture", "");
            var source = db.CreateThread("p", "Fixture", "Source", model);
            var target = db.CreateThread("p", "Fixture", "Target", model);
            db.AppendTurn(source.ThreadId, "approved question", "approved response", model);
            db.AppendTurn(target.ThreadId, "target question", "target response", model);
            var replyTurn = db.GetThread(target.ThreadId)!.Turns.Single().TurnId;
            db.WriteComposerDraft(target.ThreadId, "draft body", replyTurn);
            var expected = db.GetThread(source.ThreadId)!;
            var guard = db.ReadComposerDraftWriteGuard(target.ThreadId);
            var generated = Assert.IsType<ApprovedConversationAttachment>(ApprovedConversationAttachment.Create("local",
                expected.ThreadId, expected.Title, expected.LastActivityAt!.Value,
                expected.Turns.Select(turn => new ApprovedConversationTurn(turn.UserMessage, turn.AssistantMarkdown)).ToArray()));
            var descriptor = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(generated.Bytes)),
                generated.FileName, ApprovedConversationAttachment.MimeType, generated.Bytes.Length);
            using (var bytes = new MemoryStream(generated.Bytes))
                await db.QueuedFiles.SaveAsync(descriptor, bytes, CancellationToken.None);

            using var competing = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            if (changed == "source") competing.AppendTurn(source.ThreadId, "new question", "new response", model);
            if (changed == "target") competing.WriteComposerDraft(target.ThreadId, "newer draft", replyTurn);

            // A different claimed name cannot acquire a durable reference to the staged bytes.
            var proposed = changed == "descriptor" ? descriptor with { Name = "substituted.jsonl" } : descriptor;
            var appended = db.TryAppendApprovedConversationAttachment(expected, "local", target.ProjectId,
                target.ThreadId, guard, proposed);
            Assert.Equal(changed == "unchanged", appended);
            var draft = competing.ReadFullComposerDraftState(target.ThreadId)!.Value;
            Assert.Equal(changed == "target" ? "newer draft" : "draft body", draft.Body);
            Assert.Equal(replyTurn, draft.ReplyTurnId);
            Assert.Equal(appended, competing.ReadReferencedComposerFiles().Contains(descriptor.Hash));
            if (appended)
            {
                Assert.Equal(descriptor, Assert.Single(draft.Attachments));
                Assert.False(db.TryAppendApprovedConversationAttachment(expected, "local", target.ProjectId,
                    target.ThreadId, db.ReadComposerDraftWriteGuard(target.ThreadId), descriptor));
                Assert.Equal(descriptor, Assert.Single(competing.ReadFullComposerDraftState(target.ThreadId)!.Value.Attachments));
            }
            else Assert.Empty(draft.Attachments);
            Assert.Null(competing.ReadComposerDraft(source.ThreadId));
        }
        finally { root.Delete(recursive: true); }
    }
}
