using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerStashTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void ReopensMostRecentInSameConversationAndNeverOverwritesExistingDraft()
    {
        using var fixture = new StashDatabase();
        string thread, other;
        using (var store = new SqliteOrchestrationEngine(fixture.Path))
        {
            thread = store.CreateThread("project", "Project", "First", Selection).ThreadId;
            other = store.CreateThread("project", "Project", "Second", Selection).ThreadId;
            foreach (var text in new[] { "first", "  second\n  indented\n" })
            {
                store.WriteComposerDraft(thread, text);
                Assert.True(store.TryStashComposerDraft(thread, text));
                Assert.Null(store.ReadComposerDraft(thread));
            }
        }

        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        Assert.Null(reopened.TryRestoreStashedComposerDraft(other));
        reopened.WriteComposerDraft(thread, "already editing");
        Assert.Null(reopened.TryRestoreStashedComposerDraft(thread));
        Assert.Equal("already editing", reopened.ReadComposerDraft(thread));
        reopened.WriteComposerDraft(thread, "");
        Assert.Equal("  second\n  indented\n", reopened.TryRestoreStashedComposerDraft(thread));
        Assert.Equal("  second\n  indented\n", reopened.ReadComposerDraft(thread));
        Assert.Null(reopened.TryRestoreStashedComposerDraft(thread));
        reopened.WriteComposerDraft(thread, "");
        Assert.Equal("first", reopened.TryRestoreStashedComposerDraft(thread));
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Empty(reopened.GetThread(thread)!.Turns);
    }

    [Fact]
    public void StaleBodyRichDraftAndFullStashDoNotLoseCurrentText()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var id = store.CreateThread("project", "Project", "First", Selection).ThreadId;
        store.WriteComposerDraft(id, "text", replyTurnId: "turn");
        Assert.False(store.TryStashComposerDraft(id, "text"));
        store.WriteComposerDraft(id, "text", attachments: [new(new string('A', 64), "test.txt", "text/plain", 6)]);
        Assert.False(store.TryStashComposerDraft(id, "text"));
        store.WriteComposerDraft(id, "edited");
        Assert.False(store.TryStashComposerDraft(id, "text"));
        Assert.Equal("edited", store.ReadComposerDraft(id));

        for (var i = 0; i < SqliteOrchestrationEngine.ComposerStashLimit; i++)
        {
            store.WriteComposerDraft(id, i.ToString());
            Assert.True(store.TryStashComposerDraft(id, i.ToString()));
        }
        store.WriteComposerDraft(id, "keep it");
        Assert.False(store.TryStashComposerDraft(id, "keep it"));
        Assert.Equal("keep it", store.ReadComposerDraft(id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingTheConversationOrProjectCleansItsStash(bool deleteProject)
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var id = store.CreateThread("project", "Project", "First", Selection).ThreadId;
        store.WriteComposerDraft(id, "do not retain");
        Assert.True(store.TryStashComposerDraft(id, "do not retain"));
        if (deleteProject) store.DeleteProject("project"); else store.DeleteThread(id);

        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.Path}");
        conn.Open();
        using var command = conn.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM composer_stash;";
        Assert.Equal(0L, command.ExecuteScalar());
        Assert.Null(store.TryRestoreStashedComposerDraft(id));
    }

    [Fact]
    public void ExplicitProjectRestoreTakesLatestOtherConversationAndLeavesOwnAndOtherProjectsAlone()
    {
        using var fixture = new StashDatabase();
        string destination, first, latest, unrelated;
        using (var store = new SqliteOrchestrationEngine(fixture.Path))
        {
            destination = store.CreateThread("p", "Local", "Destination", Selection).ThreadId;
            first = store.CreateThread("p", "Local", "Older", Selection).ThreadId;
            latest = store.CreateThread("p", "Local", "Newest", Selection).ThreadId;
            unrelated = store.CreateThread("q", "Unrelated", "Outside", Selection).ThreadId;
            Stash(store, first, "older");
            Stash(store, latest, "  newest\n multi-line \n");
            Stash(store, destination, "own");
            Stash(store, unrelated, "different project");
        }
        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        reopened.WriteComposerDraft(destination, "already editing");
        Assert.Null(reopened.TryRestoreLatestProjectComposerStash(destination));
        Assert.Equal("already editing", reopened.ReadComposerDraft(destination));
        reopened.WriteComposerDraft(destination, "");
        Assert.Equal("  newest\n multi-line \n", reopened.TryRestoreLatestProjectComposerStash(destination));
        Assert.Equal("  newest\n multi-line \n", reopened.ReadComposerDraft(destination));
        Assert.Null(reopened.TryRestoreStashedComposerDraft(latest));
        Assert.Null(reopened.ReadComposerDraft(latest));
        Assert.Equal("different project", reopened.TryRestoreStashedComposerDraft(unrelated));
        reopened.WriteComposerDraft(destination, "");
        Assert.Equal("own", reopened.TryRestoreStashedComposerDraft(destination));
        reopened.WriteComposerDraft(destination, "");
        Assert.Equal("older", reopened.TryRestoreLatestProjectComposerStash(destination));
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Empty(reopened.GetThread(destination)!.Turns);
    }

    [Fact]
    public void ExplicitProjectRestoreRejectsArchivedAndRemoteScopesAndReplyDrafts()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var source = store.CreateThread("p", "Local", "Source", Selection).ThreadId;
        var destination = store.CreateThread("p", "Local", "Destination", Selection).ThreadId;
        var archive = new ThreadUiState(false, false, true, null, false, null, null, null);
        Stash(store, source, "original");
        store.WriteThreadUiStates([new(source, archive)]);
        Assert.Null(store.TryRestoreLatestProjectComposerStash(destination));
        store.WriteThreadUiStates([new(source, archive with { IsArchived = false }), new(destination, archive)]);
        Assert.Null(store.TryRestoreLatestProjectComposerStash(destination));
        store.WriteThreadUiStates([new(destination, archive with { IsArchived = false })]);

        store.WriteSetting(ProjectConfiguration.SettingKey("p"), new ProjectConfiguration { RemoteHost = "other.example" }.Serialize());
        Assert.Null(store.TryRestoreLatestProjectComposerStash(destination));
        store.WriteSetting(ProjectConfiguration.SettingKey("p"), new ProjectConfiguration { Archived = true }.Serialize());
        Assert.Null(store.TryRestoreLatestProjectComposerStash(destination));
        store.WriteSetting(ProjectConfiguration.SettingKey("p"), new ProjectConfiguration().Serialize());
        store.WriteComposerDraft(destination, "", replyTurnId: "pending-reply");
        Assert.Null(store.TryRestoreLatestProjectComposerStash(destination));
        Assert.Equal("pending-reply", store.ReadComposerDraftState(destination)?.ReplyTurnId);
        store.WriteComposerDraft(destination, "");
        Assert.Equal("original", store.TryRestoreLatestProjectComposerStash(destination));
    }

    [Fact]
    public async Task ConcurrentProjectRestoresCanTakeAnEntryOnlyOnce()
    {
        using var fixture = new StashDatabase();
        using var one = new SqliteOrchestrationEngine(fixture.Path);
        using var two = new SqliteOrchestrationEngine(fixture.Path);
        var source = one.CreateThread("p", "Local", "Source", Selection).ThreadId;
        var first = one.CreateThread("p", "Local", "First", Selection).ThreadId;
        var second = one.CreateThread("p", "Local", "Second", Selection).ThreadId;
        Stash(one, source, "once");
        var attempts = await Task.WhenAll(Task.Run(() => one.TryRestoreLatestProjectComposerStash(first)),
            Task.Run(() => two.TryRestoreLatestProjectComposerStash(second)));
        Assert.Single(attempts, item => item == "once");
        Assert.Single(new[] { one.ReadComposerDraft(first), one.ReadComposerDraft(second) }, item => item == "once");
        Assert.Null(two.TryRestoreStashedComposerDraft(source));
    }

    [Fact]
    public void ProjectListIsBoundedAndAnOlderExactChoiceLeavesNewerEntriesUntouched()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var source = store.CreateThread("p", "Local", "Source", Selection).ThreadId;
        var destination = store.CreateThread("p", "Local", "Destination", Selection).ThreadId;
        for (var index = 0; index < 25; index++) Stash(store, source, $"Entry {index:D2}");
        var longBody = new string('x', 200);
        Stash(store, source, longBody);
        Stash(store, destination, "own entry is not listed");

        var entries = store.ListProjectComposerStash(destination);
        Assert.Equal(SqliteOrchestrationEngine.ProjectComposerStashListLimit, entries.Count);
        Assert.True(entries[0].IsTruncated);
        Assert.Equal(112, entries[0].Preview.Length);
        Assert.Equal("Source", entries[1].SourceTitle);
        Assert.Equal("Entry 24", entries[1].Preview);
        Assert.Equal("Entry 06", entries[^1].Preview);
        var chosen = entries[10];
        store.WriteComposerDraft(destination, "", attachments: [new(new string('B', 64), "text.txt", "text/plain", 8)]);
        Assert.Null(store.TryRestoreProjectComposerStashEntry(destination, chosen.Id, chosen.Token));
        Assert.Single(store.ReadFullComposerDraftState(destination)!.Value.Attachments);
        store.WriteComposerDraft(destination, "");
        Assert.Equal(chosen.Preview, store.TryRestoreProjectComposerStashEntry(destination, chosen.Id, chosen.Token));
        Assert.DoesNotContain(store.ListProjectComposerStash(destination), row => row.Token == chosen.Token);
        Assert.Equal(entries[0], store.ListProjectComposerStash(destination)[0]);
        Assert.Empty(store.GetThread(destination)!.Turns);
        Assert.Empty(store.ReadComposerQueue());
    }

    [Fact]
    public void ReusedRowIdDoesNotMakeAnOldSelectionTakeTheReplacement()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var source = store.CreateThread("p", "Local", "Source", Selection).ThreadId;
        var destination = store.CreateThread("p", "Local", "Destination", Selection).ThreadId;
        Stash(store, source, "prompt");
        var stale = Assert.Single(store.ListProjectComposerStash(destination));
        Assert.Equal("prompt", store.TryRestoreStashedComposerDraft(source));
        Stash(store, source, "prompt");
        var replacement = Assert.Single(store.ListProjectComposerStash(destination));
        Assert.Equal(stale.Id, replacement.Id);
        Assert.NotEqual(stale.Token, replacement.Token);
        Assert.Null(store.TryRestoreProjectComposerStashEntry(destination, stale.Id, stale.Token));
        Assert.Null(store.ReadComposerDraft(destination));
        Assert.Equal(replacement, Assert.Single(store.ListProjectComposerStash(destination)));
        Assert.Equal("prompt", store.TryRestoreProjectComposerStashEntry(destination, replacement.Id, replacement.Token));
        Assert.Empty(store.GetThread(destination)!.Turns);
    }

    [Fact]
    public void LegacyTokenlessStashRowsBecomeSelectableAfterUpgrade()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var source = store.CreateThread("p", "Local", "Source", Selection).ThreadId;
        var destination = store.CreateThread("p", "Local", "Destination", Selection).ThreadId;
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.Path}"))
        {
            connection.Open();
            using var migration = connection.CreateCommand();
            migration.CommandText = """
                DROP TABLE composer_stash;
                CREATE TABLE composer_stash(stash_id INTEGER PRIMARY KEY, thread_id TEXT NOT NULL, body TEXT NOT NULL);
                INSERT INTO composer_stash(thread_id, body) VALUES($thread, 'legacy text');
                """;
            migration.Parameters.AddWithValue("$thread", source);
            migration.ExecuteNonQuery();
        }
        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        var row = Assert.Single(reopened.ListProjectComposerStash(destination));
        Assert.True(Guid.TryParseExact(row.Token, "N", out _));
        Assert.Equal("legacy text", reopened.TryRestoreProjectComposerStashEntry(destination, row.Id, row.Token));
    }

    [Fact]
    public void SameConversationListIsBoundedAndExactChoiceDoesNotTouchOtherPrompts()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var thread = store.CreateThread("p", "Project", "First", Selection).ThreadId;
        var other = store.CreateThread("p", "Project", "Other", Selection).ThreadId;
        for (var index = 0; index < 26; index++) Stash(store, thread, $"Entry {index:D2}");
        Stash(store, other, "unrelated");
        var entries = store.ListThreadComposerStash(thread);
        Assert.Equal(SqliteOrchestrationEngine.ThreadComposerStashListLimit, entries.Count);
        Assert.Equal("Entry 25", entries[0].Preview);
        Assert.Equal("Entry 06", entries[^1].Preview);

        var choice = entries[3];
        store.WriteComposerDraft(thread, "", replyTurnId: "pending-reply");
        Assert.Null(store.TryRestoreThreadComposerStashEntry(thread, choice.Id, choice.Token));
        Assert.Equal("pending-reply", store.ReadComposerDraftState(thread)?.ReplyTurnId);
        Assert.Null(store.TryRestoreThreadComposerStashEntry(other, choice.Id, choice.Token));
        store.WriteComposerDraft(thread, "");
        Assert.Equal("Entry 22", store.TryRestoreThreadComposerStashEntry(thread, choice.Id, choice.Token));
        Assert.Equal("Entry 22", store.ReadComposerDraft(thread));
        Assert.DoesNotContain(store.ListThreadComposerStash(thread), item => item.Token == choice.Token);
        store.WriteComposerDraft(thread, "");
        Assert.Equal("Entry 25", store.TryRestoreStashedComposerDraft(thread));
        Assert.Equal("unrelated", store.TryRestoreStashedComposerDraft(other));
        Assert.Empty(store.ReadComposerQueue());
        Assert.Empty(store.GetThread(thread)!.Turns);
    }

    [Fact]
    public void AStaleSameConversationChoiceCannotConsumeReusedId()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var thread = store.CreateThread("p", "Project", "First", Selection).ThreadId;
        Stash(store, thread, "first");
        var stale = Assert.Single(store.ListThreadComposerStash(thread));
        Assert.Equal("first", store.TryRestoreStashedComposerDraft(thread));
        Stash(store, thread, "replacement");
        var replacement = Assert.Single(store.ListThreadComposerStash(thread));
        Assert.Equal(stale.Id, replacement.Id);
        Assert.Null(store.TryRestoreThreadComposerStashEntry(thread, stale.Id, stale.Token));
        Assert.Null(store.ReadComposerDraft(thread));
        Assert.Equal("replacement", store.TryRestoreThreadComposerStashEntry(thread, replacement.Id, replacement.Token));
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    public void PreviouslyListedStashCannotOverwriteDraftCommittedByAnotherInstance(
        bool project, bool exactChoice, bool attachmentOnly)
    {
        using var fixture = new StashDatabase();
        using var chooser = new SqliteOrchestrationEngine(fixture.Path);
        using var writer = new SqliteOrchestrationEngine(fixture.Path);
        var target = chooser.CreateThread("p", "Local", "Target", Selection).ThreadId;
        var source = project ? chooser.CreateThread("p", "Local", "Source", Selection).ThreadId : target;
        const string original = "Originally stashed and not sent";
        Stash(chooser, source, original);
        var offered = List(chooser);
        Assert.Equal(original, offered.Preview);

        // This is intentionally ordered rather than sleep-based: a different
        // connection owner commits its new target draft after the menu opens.
        const string lateBody = "Newer draft from second instance";
        var lateAttachment = new ComposerQueueAttachment(new string('A', 64), "late.txt", "text/plain", 8);
        if (attachmentOnly)
            writer.WriteComposerDraft(target, "", attachments: [lateAttachment]);
        else
            writer.WriteComposerDraft(target, lateBody, replyTurnId: "late-reply");

        Assert.Null(Restore());
        var saved = chooser.ReadFullComposerDraftState(target)!.Value;
        Assert.Equal(attachmentOnly ? "" : lateBody, saved.Body);
        Assert.Equal(attachmentOnly ? null : "late-reply", saved.ReplyTurnId);
        if (attachmentOnly) Assert.Equal(lateAttachment, Assert.Single(saved.Attachments));
        else Assert.Empty(saved.Attachments);
        Assert.Equal(offered, List(writer));

        writer.WriteComposerDraft(target, "");
        Assert.Equal(original, Restore());
        Assert.Equal(original, writer.ReadComposerDraft(target));
        Assert.Empty(writer.ListThreadComposerStash(source));
        Assert.Null(Restore());
        Assert.Empty(writer.GetThread(target)!.Turns);
        Assert.Empty(writer.ReadComposerQueue());

        (long Id, string Token, string Preview) List(SqliteOrchestrationEngine engine)
        {
            if (project)
            {
                var entry = Assert.Single(engine.ListProjectComposerStash(target));
                return (entry.Id, entry.Token, entry.Preview);
            }
            var own = Assert.Single(engine.ListThreadComposerStash(target));
            return (own.Id, own.Token, own.Preview);
        }

        string? Restore() => (project, exactChoice) switch
        {
            (true, true) => chooser.TryRestoreProjectComposerStashEntry(target, offered.Id, offered.Token),
            (true, false) => chooser.TryRestoreLatestProjectComposerStash(target),
            (false, true) => chooser.TryRestoreThreadComposerStashEntry(target, offered.Id, offered.Token),
            _ => chooser.TryRestoreStashedComposerDraft(target)
        };
    }

    [Fact]
    public async Task RichStashSurvivesReopenAndRetainsSnapshotOwnershipWithoutCrossThreadLeakage()
    {
        using var fixture = new StashDatabase();
        var bytes = "attachment bytes"u8.ToArray();
        var attachment = new ComposerQueueAttachment(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
            "fixture.txt", "text/plain", bytes.Length);
        string source, destination, turnId;
        using (var store = new SqliteOrchestrationEngine(fixture.Path))
        {
            source = store.CreateThread("p", "Project", "Source", Selection).ThreadId;
            destination = store.CreateThread("p", "Project", "Destination", Selection).ThreadId;
            turnId = store.AppendTurn(source, "original", "assistant reply", Selection).TurnId;
            using var input = new MemoryStream(bytes);
            await store.QueuedFiles.SaveAsync(attachment, input, CancellationToken.None);
            store.WriteComposerDraft(source, "  rich\n", turnId, [attachment]);
            Assert.True(store.TryStashComposerDraft(source, "  rich\n", turnId, [attachment]));
            Assert.Null(store.ReadFullComposerDraftState(source));
            Assert.Contains(attachment.Hash, store.ReadReferencedComposerFiles());
        }

        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        var choice = Assert.Single(reopened.ListThreadComposerStash(source));
        Assert.True(choice.HasReply);
        Assert.True(choice.HasAttachments);
        Assert.Empty(reopened.ListProjectComposerStash(destination));
        Assert.Null(reopened.TryRestoreProjectComposerStashEntry(destination, choice.Id, choice.Token));
        Assert.Null(reopened.TryRestoreFullThreadComposerStashEntry(destination, choice.Id, choice.Token));
        Assert.Null(reopened.TryRestoreThreadComposerStashEntry(source, choice.Id, choice.Token));
        var restored = Assert.IsType<StashedComposerDraft>(reopened.TryRestoreFullThreadComposerStashEntry(source, choice.Id, choice.Token));
        Assert.Equal("  rich\n", restored.Body);
        Assert.Equal(turnId, restored.ReplyTurnId);
        Assert.Equal(attachment, Assert.Single(restored.Attachments));
        Assert.True(await reopened.QueuedFiles.VerifyAsync(attachment, CancellationToken.None));
        Assert.Contains(attachment.Hash, reopened.ReadReferencedComposerFiles());
        Assert.Null(reopened.TryRestoreFullThreadComposerStashEntry(source, choice.Id, choice.Token));
        Assert.Single(reopened.GetThread(source)!.Turns);
        Assert.Empty(reopened.ReadComposerQueue());
        reopened.WriteComposerDraft(source, "");
        Assert.DoesNotContain(attachment.Hash, reopened.ReadReferencedComposerFiles());
    }

    [Fact]
    public async Task CrossThreadTransferKeepsFullVerifiedAttachmentsAndNeverCarriesReply()
    {
        using var fixture = new StashDatabase();
        using var owner = new SqliteOrchestrationEngine(fixture.Path);
        using var other = new SqliteOrchestrationEngine(fixture.Path);
        var source = owner.CreateThread("p", "Project", "Source", Selection).ThreadId;
        var target = owner.CreateThread("p", "Project", "Target", Selection).ThreadId;
        var foreign = owner.CreateThread("q", "Another", "Foreign", Selection).ThreadId;
        var reply = owner.AppendTurn(source, "question", "answer", Selection).TurnId;
        var bytes = "stash snapshot"u8.ToArray();
        var file = new ComposerQueueAttachment(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
            "preserved.txt", "text/plain", bytes.Length);
        await owner.QueuedFiles.SaveAsync(file, new MemoryStream(bytes), default);
        owner.WriteComposerDraft(source, "  rich\n", reply, [file]);
        Assert.True(owner.TryStashComposerDraft(source, "  rich\n", reply, [file]));

        var choice = Assert.Single(other.ListProjectComposerStash(target, includeAttachments: true));
        Assert.True(choice.HasAttachments);
        Assert.True(choice.HasReply);
        Assert.Empty(other.ListProjectComposerStash(foreign, includeAttachments: true));
        Assert.Null(await other.VerifyProjectComposerStashAsync(foreign, choice.Id, choice.Token, default));
        var transfer = Assert.IsType<ProjectComposerStashTransfer>(
            await owner.VerifyProjectComposerStashAsync(target, choice.Id, choice.Token, default));
        Assert.True(transfer.DropsSourceReply);
        Assert.Null(other.ReadFullComposerDraftState(target));
        Assert.Contains(file.Hash, other.ReadReferencedComposerFiles());

        other.WriteComposerDraft(target, "competing draft");
        Assert.Null(owner.TryCommitProjectComposerStash(transfer));
        Assert.Single(other.ListThreadComposerStash(source));
        Assert.Equal("competing draft", other.ReadComposerDraft(target));
        other.WriteComposerDraft(target, "");

        var restored = Assert.IsType<StashedComposerDraft>(owner.TryCommitProjectComposerStash(transfer));
        Assert.Null(restored.ReplyTurnId);
        Assert.Equal("  rich\n", restored.Body);
        Assert.Equal(file, Assert.Single(restored.Attachments));
        Assert.Equal(file, Assert.Single(other.ReadFullComposerDraftState(target)!.Value.Attachments));
        Assert.Single(other.GetThread(source)!.Turns);
        Assert.Empty(other.ListThreadComposerStash(source));
        Assert.Null(owner.TryCommitProjectComposerStash(transfer));
        Assert.Empty(other.ReadComposerQueue());
        Assert.Contains(file.Hash, other.ReadReferencedComposerFiles());
    }

    [Fact]
    public async Task CorruptionBeforeOrAfterVerificationPreservesStashAndEmptyTarget()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var source = store.CreateThread("p", "Project", "Source", Selection).ThreadId;
        var target = store.CreateThread("p", "Project", "Target", Selection).ThreadId;
        var bytes = "exact"u8.ToArray();
        var file = new ComposerQueueAttachment(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
            "kept.txt", "text/plain", bytes.Length);
        var path = store.QueuedFiles.PathFor(file);
        await store.QueuedFiles.SaveAsync(file, new MemoryStream(bytes), default);
        store.WriteComposerDraft(source, "", attachments: [file]);
        Assert.True(store.TryStashComposerDraft(source, "", null, [file]));
        var transfer = Assert.IsType<ProjectComposerStashTransfer>(
            await store.VerifyProjectComposerStashAsync(target, null, null, default));
        await File.WriteAllBytesAsync(path, "wrong"u8.ToArray());
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        Assert.Null(store.TryCommitProjectComposerStash(transfer));
        Assert.Null(await store.VerifyProjectComposerStashAsync(target, null, null, default));
        Assert.Single(store.ListThreadComposerStash(source));
        Assert.Null(store.ReadFullComposerDraftState(target));
    }

    [Fact]
    public void RichOnlyStashRetainsBothLiveDraftAndStashWhenAnotherInstanceEdits()
    {
        using var fixture = new StashDatabase();
        using var first = new SqliteOrchestrationEngine(fixture.Path);
        using var second = new SqliteOrchestrationEngine(fixture.Path);
        var thread = first.CreateThread("p", "Project", "Source", Selection).ThreadId;
        var firstFile = new ComposerQueueAttachment(new string('A', 64), "same.txt", "text/plain", 5);
        var secondFile = firstFile with { Hash = new string('B', 64) };
        first.WriteComposerDraft(thread, "", attachments: [firstFile]);
        var pendingGuard = first.ReadComposerDraftWriteGuard(thread);

        second.WriteComposerDraft(thread, "", attachments: [secondFile]);
        Assert.False(first.TryStashComposerDraft(thread, "", null, [firstFile]));
        Assert.False(first.TryStashComposerDraft(thread, "pending new text", null, [firstFile], pendingGuard));
        Assert.Equal(secondFile, Assert.Single(first.ReadFullComposerDraftState(thread)!.Value.Attachments));
        Assert.Empty(first.ListThreadComposerStash(thread));

        Assert.True(second.TryStashComposerDraft(thread, "", null, [secondFile]));
        var choice = Assert.Single(first.ListThreadComposerStash(thread));
        first.WriteComposerDraft(thread, "", attachments: [firstFile]);
        Assert.Null(second.TryRestoreFullThreadComposerStashEntry(thread, choice.Id, choice.Token));
        Assert.Equal(firstFile, Assert.Single(second.ReadFullComposerDraftState(thread)!.Value.Attachments));
        Assert.Equal(choice, Assert.Single(second.ListThreadComposerStash(thread)));
        first.WriteComposerDraft(thread, "");
        Assert.Equal(secondFile, Assert.Single(first.TryRestoreFullStashedComposerDraft(thread)!.Attachments));
    }

    [Fact]
    public void BufferedEditAndStashAreAtomicEvenWhenCapacityIsReached()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var thread = store.CreateThread("p", "Project", "Source", Selection).ThreadId;
        Assert.True(store.TryStashComposerDraft(thread, "buffered", null, [], store.ReadComposerDraftWriteGuard(thread)));
        for (var i = 1; i < SqliteOrchestrationEngine.ComposerStashLimit; i++)
            Stash(store, thread, $"entry {i}");
        store.WriteComposerDraft(thread, "old draft");
        Assert.False(store.TryStashComposerDraft(thread, "new draft", null, [], store.ReadComposerDraftWriteGuard(thread)));
        Assert.Equal("old draft", store.ReadComposerDraft(thread));
    }

    [Fact]
    public void StaleReplyCannotBeRestoredWithAnotherTurnsIdentity()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var thread = store.CreateThread("p", "Project", "Source", Selection).ThreadId;
        store.WriteComposerDraft(thread, "keep text", "missing-turn");
        Assert.True(store.TryStashComposerDraft(thread, "keep text", "missing-turn", []));
        var restored = Assert.IsType<StashedComposerDraft>(store.TryRestoreFullStashedComposerDraft(thread));
        Assert.Null(restored.ReplyTurnId);
        Assert.Equal(("keep text", (string?)null), store.ReadComposerDraftState(thread));
    }

    private static void Stash(SqliteOrchestrationEngine store, string threadId, string body)
    {
        store.WriteComposerDraft(threadId, body);
        Assert.True(store.TryStashComposerDraft(threadId, body));
    }

    private sealed class StashDatabase : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("libercode-stash-").FullName;
        public string Path => System.IO.Path.Combine(_dir, "stash.db");
        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_dir, recursive: true);
        }
    }
}
