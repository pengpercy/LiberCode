using System.Reflection;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void TerminalUiPublication()
    {
        var append = typeof(TerminalTab).GetMethod("AppendLifecycleText", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<TerminalTab, string>>();

        // T3 KeyedCoalescingWorker.test.ts:10–40: real local dispatcher FIFO, no timing race.
        using (var busy = new TerminalTab("busy", "Fixture", ""))
        using (var quiet = new TerminalTab("quiet", "Fixture", ""))
        {
            var delivered = new List<string>();
            var number = 1;
            Observe(busy, value =>
            {
                delivered.Add("busy:" + value.Split('\n')[^1]);
                if (number < 4) append(busy, (++number).ToString(System.Globalization.CultureInfo.InvariantCulture));
            });
            Observe(quiet, value => delivered.Add("quiet:" + value));
            append(busy, "1");
            append(quiet, "1");
            Require(delivered.Count == 0, "terminal output callback does not run synchronously on append");
            Pump(120);
            Require(delivered.SequenceEqual(["busy:1", "quiet:1", "busy:2", "busy:3", "busy:4"]),
                "actual terminal dispatcher gives a waiting tab its turn while another tab continues publishing");
        }

        // T3 :42–96 / :175–222: local publications merge new transcript tail, then consume a follow-up.
        using (var busy = new TerminalTab("busy", "Fixture", ""))
        using (var quiet = new TerminalTab("quiet", "Fixture", ""))
        {
            var delivered = new List<string>();
            Observe(busy, value =>
            {
                delivered.Add("busy:" + value);
                if (value != "first") return;
                append(busy, "a");
                append(busy, "b");
                Require(delivered.Count == 1, "a follow-up cannot publish inside the ongoing notification");
            });
            Observe(quiet, value =>
            {
                delivered.Add("quiet:" + value);
                append(busy, "c");
            });
            append(busy, "first");
            append(quiet, "quiet");
            Pump(120);
            Require(delivered.SequenceEqual(["busy:first", "quiet:quiet", "busy:first\na\nb\nc"]),
                "queued terminal lines merge into one latest bound property update without losing their order");
        }

        // The app intentionally cancels unpublished UI work on close, not a T3 durable flush.
        using (var old = new TerminalTab("same-id", "Fixture old", "published"))
        using (var reopened = new TerminalTab("same-id", "Fixture reopened", ""))
        {
            var cancelled = 0;
            var received = new List<string>();
            Observe(old, _ => cancelled++);
            Observe(reopened, received.Add);
            append(old, "discarded");
            old.Dispose();
            append(old, "late");
            append(reopened, "new");
            Pump(120);
            Require(cancelled == 0 && old.Output == "published" && received.SequenceEqual(["new"]),
                "retiring a tab drops stale output while a new instance with the same ID keeps its own publication");
        }

        static void Observe(TerminalTab tab, Action<string> receive) =>
            tab.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(TerminalTab.Output)) receive(tab.Output);
            };
    }
}
