using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 work-log/presentation.test.ts:229; only reads with existing local file identities coalesce.
    internal static void T3NativeWorkLogFileCount()
    {
        const string alpha = "/fixture/src/a.ts";
        const string beta = "/fixture/src/b.ts";
        const string otherAlpha = "/fixture/tests/a.ts";
        var refA = new InlineFileReference("a.ts", alpha, "1–20", "fixture", "TS");
        var refB = new InlineFileReference("b.ts", beta, null, "fixture", "TS");
        var otherRef = new InlineFileReference("a.ts", otherAlpha, null, "fixture", "TS");
        var a = Read("a", alpha);
        var chunk = Read("a2", alpha);
        var b = Read("b", "Read", [beta]);

        var grouped = Group([a, chunk, b], [refA, refB]);
        Require(ReadCount(grouped, 2) && grouped.Entries.Count == 3,
            "work header counts one read file across chunks without collapsing the individual rows");

        var unknown = Group([a, chunk, b, Read("unknown-1"), Read("unknown-2")], [refA, refB]);
        Require(ReadCount(unknown, 4) && unknown.Entries.Count == 5,
            "generic Read labels are not treated as evidence that two otherwise unidentified reads are the same");

        var differentPath = Group([a, chunk, b, Read("same-name", otherAlpha)], [refA, refB, otherRef]);
        Require(ReadCount(differentPath, 3), "equal file names in different directories stay distinct");

        static TurnActivityItem Read(string id, string title = "Read", string[]? paths = null) =>
            new(id, ActivityKind.ReadOrSearch, title, "", "00:00", ChangedFiles: paths,
                Lifecycle: TurnActivityLifecycle.Completed);

        static TurnActivityGroupViewModel Group(TurnActivityItem[] rows, InlineFileReference[] files)
        {
            var turn = new ChatTurnViewModel(new ChatTurnRecord("fixture-native-file-count", "Prompt", "",
                "Codex", "Offline", "", "00:00", rows, files)) { IsWorkExpanded = true };
            return turn.PresentedWorkRows.OfType<TurnActivityGroupViewModel>().Single();
        }

        static bool ReadCount(TurnActivityGroupViewModel group, int count) =>
            group.Label == $"Read {count} files" || group.Label == $"已读取 {count} 个文件";
    }
}
