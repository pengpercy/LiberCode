using static LiberCode.Core.Orchestration.BackgroundThreadAnnouncement;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAttentionStretchVectors()
    {
        // Framework-neutral direct Core regression: identical frozen sequence,
        // executed by the offline Native smoke executable without VSTest.
        var working = new Snapshot("fixture", "Attention fixture", null, null,
            "run-1", null, null, false);
        var a = working with { Pending = Request.Approval, RequestId = "a" };
        var b = a with { RequestId = "b" };
        var unkeyed = a with { RequestId = null };
        IReadOnlyDictionary<string, MemoryEntry> memory = new Dictionary<string, MemoryEntry>();
        int count = 0;
        Observe(working, 0); Observe(a, 1); Observe(a with { }, 1);
        Observe(b, 2); Observe(a, 2, returning: true);
        Observe(working, 2); Observe(a, 3);
        Observe(unkeyed, 4); Observe(a, 4); Observe(unkeyed, 5);
        Observe(working, 5); Observe(working with
        {
            Terminal = Outcome.Done, CompletedAt = DateTimeOffset.UnixEpoch.AddSeconds(1)
        }, 6, Kind.Done);
        Console.WriteLine("attention-stretch vectors final: exact frozen five attention notices then one completion.");

        var cold = Next(new Dictionary<string, MemoryEntry>(), [a], null);
        Require(cold.Notices.Count == 0, "cold attention consumed without notification");
        var muted = Next(cold.Memory, [b], working.Id);
        Require(muted.Notices.Count == 0, "foreground attention consumed without notification");
        var replay = Next(muted.Memory, [a], null);
        Require(replay.Notices.Count == 0, "cold key must remain consumed after a muted different key");
        var otherKind = Next(replay.Memory, [a with { Pending = Request.Input }], null);
        Require(Only(otherKind, Kind.NeedsInput), "same raw ID with independent request kind can announce");
        memory = otherKind.Memory;
        for (int i = 0; i < 256; i++)
            memory = Next(memory, [a with { RequestId = $"bound-{i}" }], null).Memory;
        Require(Next(memory, [a with { RequestId = "overflow-new" }], null).Notices.Count == 0 &&
            Next(memory, [b], null).Notices.Count == 0,
            "keyed requests stay quiet after the finite stretch budget while their current ID remains separate");
        var nullAfterOverflow = Next(memory, [unkeyed], null);
        Require(Only(nullAfterOverflow, Kind.NeedsApproval) &&
            Next(nullAfterOverflow.Memory, [unkeyed], null).Notices.Count == 0,
            "unkeyed attention still follows its own transition semantics after keyed overflow");
        var overflowReplay = Next(nullAfterOverflow.Memory, [a], null);
        Require(overflowReplay.Notices.Count == 0 && overflowReplay.Memory[working.Id].RequestId == a.RequestId,
            "unkeyed transition does not reset overflow or overwrite the current ID");
        var reset = Next(overflowReplay.Memory, [working], null);
        Require(Only(Next(reset.Memory, [a], null), Kind.NeedsApproval),
            "non-attention resets finite key budget");
        var oversized = Next(reset.Memory, [a with { RequestId = new string('x', 1025) }], null);
        Require(oversized.Notices.Count == 0 && Next(oversized.Memory, [a], null).Notices.Count == 0,
            "oversized key fails quiet without forgetting existing stretch state");
        Console.WriteLine("attention-stretch vectors final: cold/muted, kind partition, overflow, unkeyed transition and reset.");

        bool Only(Frame frame, Kind kind) =>
            frame.Notices.SequenceEqual([new Notice(kind, working.Id, working.Title)]);

        void Observe(Snapshot snapshot, int expected, Kind kind = Kind.NeedsApproval, bool returning = false)
        {
            var result = Next(memory, [snapshot], null);
            Require(result.Notices.All(notice => notice == new Notice(kind, working.Id, working.Title)),
                "exact frozen notification kind and owning thread");
            count += result.Notices.Count;
            if (returning && count == 3)
                Console.WriteLine("attention-stretch vectors old outcome: A-B-A delivered three notices instead of two.");
            Require(count == expected, "attention-stretch vectors red: keyed attention must announce only once within one stretch.");
            Require(result.Memory[working.Id].RequestId == snapshot.RequestId,
                "current request identity reflects exact latest observation");
            memory = result.Memory;
        }
    }
}
