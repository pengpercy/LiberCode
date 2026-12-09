using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Exercises the actual visible sidebar shelf projection using inert synthetic records.
    internal static void T3NativeSettledShelfOrdering()
    {
        var baseline = new DateTimeOffset(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);
        var seed = new InMemoryOrchestrationEngine();
        var template = seed.CreateThread("settled-sort-fixture", "Fixture", "Fixture", Selection);
        var newer = Settled("newer-completion", user: 0, completion: 30, ordinary: 0);
        var earlier = Settled("earlier-message", user: 4, completion: null, ordinary: 60);
        var left = Settled("tie-A", user: 2, completion: null, ordinary: 90);
        var right = Settled("tie-z", user: 2, completion: null, ordinary: 100);
        string[] expected = [newer.ThreadId, earlier.ThreadId, left.ThreadId, right.ThreadId];
        foreach (var rows in new ThreadRecord[][] { [right, earlier, left, newer], [left, newer, right, earlier] })
        {
            var model = new MainWindowViewModel(new InMemoryOrchestrationEngine(rows), staticPreview: true);
            Require(model.SettledThreads.Select(row => row.Thread.ThreadId).SequenceEqual(expected),
                "native settled shelf uses actual completion/message time and stable ordinal ties regardless of seed order");
        }

        ThreadRecord Settled(string id, int user, int? completion, int ordinary) => template with
        {
            ThreadId = id,
            IsSettled = true,
            LastActivityAt = baseline.AddMinutes(ordinary),
            Turns =
            [
                new("turn-" + id, "Fixture prompt", "", "Codex", "Fixture", "", "", [], [],
                    Execution: new(Selection, null, null, UserMessageAt: baseline.AddMinutes(user),
                        ProviderCompletedAt: completion is { } minutes ? baseline.AddMinutes(minutes) : null))
            ]
        };
    }
}
