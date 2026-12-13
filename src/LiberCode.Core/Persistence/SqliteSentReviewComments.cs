using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

// Local-only, never part of ThreadRecord, the event stream, or a provider request.
public sealed record ReviewSubmissionSnapshot(string ThreadId, string ProjectId, string Prompt,
    IReadOnlyList<ComposerReviewDraftReference> References);

public sealed record SentReviewComment(string Path, string Header, string Note, string Diff);

public sealed partial class SqliteOrchestrationEngine
{
    public ChatTurnRecord AppendReviewedTurn(string threadId, string prompt, string transcript, ModelSelection selection,
        IReadOnlyList<TurnActivityItem> activities, IReadOnlyList<MessageAttachment> attachments,
        TurnExecutionInfo execution, TurnWorkLog workLog, TurnReplyReference? replyTo, ReviewSubmissionSnapshot reviews) =>
        AppendOwnedTurnCore(threadId, prompt, transcript, selection, activities, null, attachments, execution,
            workLog, replyTo, null, reviews);

    private static string ReviewMessageHash(string prompt) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt)));

    private static string? DirectReviewRun(ChatTurnRecord turn) => turn is
        { IsInherited: false, Execution: { Status: ThreadStatus.Completed, Started: true, IsAgentWake: false,
            DeliveryRunId: null, ComposerQueueId: null, ApplicationRunId: { Length: > 0 and <= 128 } run } } ? run : null;

    private static void SaveSentReviewComments(SqliteConnection conn, SqliteTransaction tx, ThreadRecord thread,
        ChatTurnRecord turn, ReviewSubmissionSnapshot capture)
    {
        if (DirectReviewRun(turn) is not { } run || thread.ThreadId != capture.ThreadId ||
            thread.ProjectId != capture.ProjectId || turn.UserMessage != capture.Prompt ||
            capture.References.Count is 0 or > MaximumReviewDraftReferences ||
            capture.References.Any(row => row.Revision < 1 || !IsValidReviewDraftReference(row))) return;

        using var write = conn.CreateCommand();
        write.Transaction = tx;
        write.CommandText = """
            INSERT INTO sent_review_comments(thread_id,turn_id,run_id,prompt_hash,ordinal,relative_path,hunk_header,note,diff)
            VALUES($thread,$turn,$run,$hash,$index,$file,$header,$note,$diff);
            """;
        write.Parameters.AddWithValue("$thread", thread.ThreadId);
        write.Parameters.AddWithValue("$turn", turn.TurnId);
        write.Parameters.AddWithValue("$run", run);
        write.Parameters.AddWithValue("$hash", ReviewMessageHash(turn.UserMessage));
        var index = write.Parameters.Add("$index", SqliteType.Integer);
        var file = write.Parameters.Add("$file", SqliteType.Text);
        var header = write.Parameters.Add("$header", SqliteType.Text);
        var note = write.Parameters.Add("$note", SqliteType.Text);
        var diff = write.Parameters.Add("$diff", SqliteType.Text);
        for (var i = 0; i < capture.References.Count; i++)
        {
            var record = capture.References[i];
            index.Value = i;
            file.Value = record.Path;
            header.Value = record.Header;
            note.Value = record.Note;
            diff.Value = record.Diff;
            write.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<SentReviewComment> ReadSentReviewComments(string threadId, ChatTurnRecord turn)
    {
        if (DirectReviewRun(turn) is not { } run) return [];
        using var conn = OpenConnection();
        using var read = conn.CreateCommand();
        read.CommandTimeout = 1;
        read.CommandText = """
            SELECT relative_path,hunk_header,note,diff FROM sent_review_comments
            WHERE thread_id=$thread AND turn_id=$turn AND run_id=$run AND prompt_hash=$hash
              AND length(CAST(relative_path AS BLOB)) <= 16384 AND length(CAST(hunk_header AS BLOB)) <= 16384
              AND length(CAST(note AS BLOB)) <= 16000 AND length(CAST(diff AS BLOB)) <= 65536
              AND length(relative_path) BETWEEN 1 AND 4096 AND length(hunk_header) BETWEEN 1 AND 4096
              AND length(note) BETWEEN 1 AND 4000 AND length(diff) BETWEEN 1 AND 16384
            ORDER BY ordinal LIMIT $limit;
            """;
        read.Parameters.AddWithValue("$thread", threadId);
        read.Parameters.AddWithValue("$turn", turn.TurnId);
        read.Parameters.AddWithValue("$run", run);
        read.Parameters.AddWithValue("$hash", ReviewMessageHash(turn.UserMessage));
        read.Parameters.AddWithValue("$limit", MaximumReviewDraftReferences);
        using var rows = read.ExecuteReader();
        var result = new List<SentReviewComment>();
        while (rows.Read())
        {
            var item = new SentReviewComment(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3));
            if (item.Path.Length <= 4096 && !item.Path.Any(char.IsControl) && item.Header.Length <= 4096 &&
                item.Note.Length <= 4000 && item.Diff.Length <= 16384) result.Add(item);
        }
        return result;
    }
}
