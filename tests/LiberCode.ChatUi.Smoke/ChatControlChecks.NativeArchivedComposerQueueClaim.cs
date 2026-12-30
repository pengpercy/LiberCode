using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen RunCompletionReads.test.ts:28, archive eligibility slice only.
    // The actual durable queue reservation is exercised with two isolated
    // SQLite windows. No provider run, external work or application dispatch.
    internal static void NativeArchivedComposerQueueClaim()
    {
        const string project = "archived-queue-claim-fixture";
        const string targetDraft = "Independent newer target draft";
        const string peerDraft = "Independent peer draft";
        var original = new ModelSelection("fixture-original", ProviderDriverKind.Codex, "original-model", "");
        var staged = new ModelSelection("fixture-staged", ProviderDriverKind.Claude, "staged-model", "");
        using var folder = new TempInspectorFindDirectory();
        var db = Path.Combine(folder.Root.FullName, "fixture.sqlite");
        using var owner = new SqliteOrchestrationEngine(db);
        using var stale = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        using var archiver = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var target = owner.CreateThread(project, "Fixture", "Archived ordinary queue", original);
        var peer = owner.CreateThread(project, "Fixture", "Independent queue", original);
        var targetId = target.ThreadId;
        var peerId = peer.ThreadId;
        StoredComposerPrompt Prompt(string id, ModelSelection model, string body, long order) =>
            new(Guid.NewGuid(), id, body, model, null, null, order);
        var priorPrompt = Prompt(targetId, original, "Exact earlier pending prompt", 0);
        var targetPrompt = Prompt(targetId, staged, "Exact awaiting target prompt", 1);
        var peerPrompt = Prompt(peerId, original, "Exact independent peer prompt", 0);
        Require(owner.TryWritePendingComposerModel(targetId, original, staged) &&
            owner.TryQueueComposerPrompt(priorPrompt, promote: false) &&
            owner.TryQueueComposerPrompt(targetPrompt, promote: false) &&
            owner.TryQueueComposerPrompt(peerPrompt, promote: false), "real ordinary queue rows and exact staged model exist before archive");
        owner.WriteComposerDraft(targetId, targetDraft);
        owner.WriteComposerDraft(peerId, peerDraft);
        var stalePrompt = stale.ReadComposerQueue().Single(row => row.Id == targetPrompt.Id);
        Require(stalePrompt.ThreadId == targetId && stalePrompt.Selection == staged &&
            !stalePrompt.Claimed && stale.GetThread(targetId)?.Selection == original &&
            stale.ReadPendingComposerModel(targetId, original) == staged &&
            (!stale.ReadThreadUiStates().TryGetValue(targetId, out var beforeArchive) || !beforeArchive.IsArchived),
            "stale independent window read an ordinary exact unarchived queued receipt");

        using var sql = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString);
        sql.Open();
        string[] ReadRows(string statement)
        {
            using var cmd = sql.CreateCommand();
            cmd.CommandText = statement;
            using var row = cmd.ExecuteReader();
            var result = new List<string>();
            while (row.Read())
                result.Add(JsonSerializer.Serialize(Enumerable.Range(0, row.FieldCount)
                    .Select(index => row.IsDBNull(index) ? null : row.GetValue(index).ToString()).ToArray()));
            return result.ToArray();
        }
        string[] QueueBytes() => ReadRows("SELECT prompt_id, thread_id, queue_order, claimed, payload_json FROM composer_queue ORDER BY queue_order,prompt_id;");
        string[] DraftModelBytes() => ReadRows("SELECT thread_id, base_json, pick_json FROM composer_model_drafts ORDER BY thread_id;");
        string[] Receipts() => ReadRows("SELECT prompt_id, thread_id, turn_id FROM composer_queue_receipts ORDER BY prompt_id;");
        string[] ThreadBytes() => ReadRows("SELECT thread_id, payload_json, updated_at FROM threads ORDER BY thread_id;");
        string[] DraftBytes() => ReadRows("SELECT thread_id, body, attachments_json FROM composer_drafts ORDER BY thread_id;");
        var exactQueue = QueueBytes();
        var rawQueue = exactQueue.Select(raw => JsonSerializer.Deserialize<string?[]>(raw)!).ToArray();
        var earlier = rawQueue.Single(row => row[0] == priorPrompt.Id.ToString("N"));
        var awaiting = rawQueue.Single(row => row[0] == targetPrompt.Id.ToString("N"));
        var independent = rawQueue.Single(row => row[0] == peerPrompt.Id.ToString("N"));
        Require(rawQueue.Length == 3 &&
            earlier[1] == targetId && earlier[2] == "0" && earlier[3] == "0" &&
            awaiting[1] == targetId && awaiting[2] == "1" && awaiting[3] == "0" &&
            independent[1] == peerId && independent[2] == "0" && independent[3] == "0" &&
            stalePrompt.QueueOrder == 1,
            "raw durable prior rank 0 and exact target rank 1 establish deterministic same-owner FIFO independent of GUID tie; peer stays separate");
        var exactModel = DraftModelBytes();
        var exactReceipts = Receipts();
        var exactThread = ThreadBytes();
        var exactDraft = DraftBytes();
        var archiveState = new ThreadUiState(false, false, true, null, true, null, null, null)
        { SettledAt = DateTimeOffset.UtcNow };
        var token = archiver.TryArchiveSidebarThreadUiState(targetId, project, archiveState);
        bool Unchanged() => QueueBytes().SequenceEqual(exactQueue) && DraftModelBytes().SequenceEqual(exactModel) &&
            Receipts().SequenceEqual(exactReceipts) && ThreadBytes().SequenceEqual(exactThread) && DraftBytes().SequenceEqual(exactDraft) &&
            observer.GetThread(targetId)?.Selection == original && observer.GetThread(targetId)?.Turns.Count == 0 &&
            observer.GetThread(peerId)?.Selection == original && observer.GetThread(peerId)?.Turns.Count == 0 &&
            observer.ReadComposerDraft(targetId) == targetDraft && observer.ReadComposerDraft(peerId) == peerDraft &&
            observer.ReadPendingComposerModel(targetId, original) == staged &&
            observer.ReadProviderStartup(targetId) is null && observer.ReadProviderStartup(peerId) is null;
        Require(token is { Length: 32 } && observer.ReadThreadUiStates().TryGetValue(targetId, out var archived) &&
            archived.IsArchived && Unchanged(),
            "independent actual archive committed after stale exact queue observation; every queue, draft, model and receipt byte remains unchanged");
        Console.WriteLine("Native archived composer queue preflight: independent durable archive after stale exact read, queue/model/drafts/receipts unchanged.");

        Require(stale.ClaimComposerPromptAndApplyStagedModel(stalePrompt, out var priorBlocked) ==
            ComposerQueueClaim.BlockedByPriorPrompt && priorBlocked is null && Unchanged(),
            "existing exact earlier queue arbitration still wins even when its later owner has been archived");
        // Explicitly retire ONLY the disposable earlier row using the
        // existing local cancellation API; do not let archive refuse the
        // user's removal intent or alter any other durable owner.
        var queueWithoutEarlier = exactQueue.Where(raw => JsonSerializer.Deserialize<string?[]>(raw)![0] !=
            priorPrompt.Id.ToString("N")).ToArray();
        Require(queueWithoutEarlier.Length == exactQueue.Length - 1 && exactReceipts.Length == 0 &&
            archiver.RemoveComposerPrompt(targetId, priorPrompt.Id) &&
            QueueBytes().SequenceEqual(queueWithoutEarlier),
            "explicit synthetic earlier-row removal leaves exact other queue bytes unchanged");
        var retired = JsonSerializer.Serialize(new string?[] { priorPrompt.Id.ToString("N"), targetId, null });
        Require(Receipts().SequenceEqual([retired]), "the existing cancellation retires only its exact earlier receipt");
        exactQueue = queueWithoutEarlier;
        exactReceipts = [retired];
        Require(Unchanged(), "no other queue, staged model, thread or draft changed while the archive remains durable");
        Console.WriteLine("Native archived composer queue order: existing earlier-row block wins, explicit earlier cancellation leaves archived target exact.");

        var result = stale.ClaimComposerPromptAndApplyStagedModel(stalePrompt, out var changed);
        if (result == ComposerQueueClaim.Claimed && changed?.Selection == staged &&
            observer.ReadComposerQueue().Single(row => row.Id == stalePrompt.Id).Claimed)
            Console.WriteLine("Native archived composer queue OLD red: stale exact claim consumed archived owner eligibility and staged model.");
        Require(result.ToString() == "OwnerArchived" && changed is null && Unchanged(),
            "archived exact ordinary claim must defer before changing queue ownership, staged model, draft, receipt or transcript");
        Require(stale.ClaimComposerPromptForGuide(stalePrompt).ToString() == "OwnerArchived" &&
            stale.ClaimSelectedComposerPromptForGuide(stalePrompt, []).ToString() == "OwnerArchived" &&
            !stale.TryClaimComposerPrompt(targetId, stalePrompt.Id) && Unchanged(),
            "all existing claim entry paths share the durable archive barrier, never start an actual provider");
        Require(stale.ClaimComposerPromptAndApplyStagedModel(peerId, stalePrompt.Id, out var foreign) == ComposerQueueClaim.Unavailable &&
            foreign is null && Unchanged(), "wrong owner cannot acquire the archived receipt or consume either draft");
        Console.WriteLine("Native archived composer queue refused: ordinary, head guide, selected guide and simple reservation are deferred; exact bytes and peer preserved.");

        Require(archiver.TryUndoSidebarThreadArchive(targetId, project, archiveState, token!) &&
            observer.ReadThreadUiStates().TryGetValue(targetId, out var restored) && !restored.IsArchived &&
            Unchanged(), "the actual exact archive owner undo restores eligibility without changing queued data");
        Require(stale.ClaimComposerPromptAndApplyStagedModel(stalePrompt, out var selected) == ComposerQueueClaim.Claimed &&
            selected?.Selection == staged && observer.GetThread(targetId)?.Selection == staged &&
            observer.ReadComposerQueue().Single(row => row.Id == stalePrompt.Id).Claimed &&
            !observer.ReadComposerQueue().Single(row => row.Id == peerPrompt.Id).Claimed &&
            observer.ReadPendingComposerModel(targetId, original) is null &&
            observer.ReadComposerDraft(targetId) == targetDraft && observer.ReadComposerDraft(peerId) == peerDraft &&
            Receipts().SequenceEqual(exactReceipts) && observer.ReadProviderStartup(targetId) is null &&
            observer.GetThread(targetId)?.Turns.Count == 0 && observer.GetThread(peerId)?.Turns.Count == 0,
            "actual independent unarchive enables exactly the original eligible reservation, no provider or transcript execution");
        Require(stale.ClaimComposerPromptAndApplyStagedModel(stalePrompt, out _) == ComposerQueueClaim.StartedElsewhere,
            "existing duplicate-claim ownership remains intact after actual unarchive");
        var deletedId = owner.CreateThread(project, "Fixture", "Synthetic deleted queue owner", original).ThreadId;
        var deleted = Prompt(deletedId, original, "Synthetic deleted pending prompt", 0);
        Require(owner.TryQueueComposerPrompt(deleted, promote: false), "independent disposable deleted-owner fixture queue");
        var captured = stale.ReadComposerQueue().Single(row => row.Id == deleted.Id);
        archiver.DeleteThread(deletedId);
        Require(stale.ClaimComposerPromptAndApplyStagedModel(captured, out var missing) == ComposerQueueClaim.Unavailable &&
            missing is null && observer.GetThread(deletedId) is null &&
            observer.ReadComposerQueue().All(row => row.Id != captured.Id) &&
            !observer.ReadComposerQueue().Single(row => row.Id == peerPrompt.Id).Claimed &&
            observer.ReadComposerDraft(peerId) == peerDraft,
            "existing deleted owner and unrelated peer barriers are preserved");
        Console.WriteLine("Native archived composer queue accepted: stale archived claim refused, exact unarchive resumes eligibility once, deleted and peer guards intact, no dispatch.");
    }
}
