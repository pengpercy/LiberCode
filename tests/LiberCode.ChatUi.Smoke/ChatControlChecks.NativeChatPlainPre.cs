using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen wordsHast.test.ts:182: four exact raw plain <pre> forms.
    // Actual native history rows and clipboard; no provider or HTML execution.
    internal static async Task NativeChatPlainPre()
    {
        const string draft = "Independent unsent draft";
        var samples = new (string Raw, string Rendered)[]
        {
            ("<pre>\n$ npm install\n</pre>", "$ npm install\n"),
            ("<pre>\r\n$ npm install\r\n</pre>", "$ npm install\n"),
            ("<pre>\n\nafter a blank line\n</pre>", "\nafter a blank line\n"),
            ("<pre>  kept indent\n</pre>", "  kept indent\n"),
            ("<pre>\nhttps://example.invalid/log **literal**\n</pre>", "https://example.invalid/log **literal**\n"),
        };
        var engine = new InMemoryOrchestrationEngine();
        var execution = new TurnExecutionInfo(Selection, null, null);
        var rows = samples.Select((sample, i) =>
        {
            var thread = engine.CreateThread("native-chat-pre", "Fixture", $"Log {i}", Selection);
            var turn = engine.AppendTurn(thread.ThreadId, "Stored prompt", sample.Raw, Selection, execution: execution);
            return (thread.ThreadId, turn.TurnId);
        }).ToArray();
        const string authored = "<pre>\nauthored literal\n</pre>";
        var negativeSources = new[]
        {
            "<pre class=\"shell\">\nattribute remains literal\n</pre>",
            "<pre>\n<nested>literal</nested>\n</pre>",
            "<pre>\nentity &lt; remains literal\n</pre>",
            "<pre>\nunfinished literal",
            "before\n\n<pre>\nmixed source remains literal\n</pre>",
        };
        var negatives = negativeSources.Select((source, i) =>
        {
            var thread = engine.CreateThread("native-chat-pre", "Fixture", $"Negative {i}", Selection);
            var turn = engine.AppendTurn(thread.ThreadId, i == 0 ? authored : "Prompt", source, Selection, execution: execution);
            return (thread.ThreadId, turn.TurnId);
        }).ToArray();
        const string fenced = "```text\n<pre>\nordinary fenced raw\n</pre>\n```";
        var fenceThread = engine.CreateThread("native-chat-pre", "Fixture", "Ordinary fence", Selection);
        var fenceTurn = engine.AppendTurn(fenceThread.ThreadId, "Prompt", fenced, Selection, execution: execution);
        var liveThread = engine.CreateThread("native-chat-pre", "Fixture", "Not settled", Selection);
        var liveTurn = engine.AppendTurn(liveThread.ThreadId, "Prompt", "<pre>\nunsettled literal\n</pre>", Selection,
            execution: execution with { Status = ThreadStatus.Running });
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        { ActiveThread = engine.GetThread(rows[0].ThreadId), ComposerText = draft };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var host = new Window { Width = 1050, Height = 800, Content = timeline, DataContext = workspace };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(host, launched.Add);
        host.Show(); host.Activate();
        try
        {
            var first = Mounted(rows[0].TurnId, samples[0].Raw, "$ npm install");
            // Give both old and candidate the same real attached/loaded turn visit before the red assertion.
            Pump(180);
            first = Mounted(rows[0].TurnId, samples[0].Raw, "$ npm install");
            var clipboard = host.Clipboard!;
            await clipboard.SetTextAsync("before exact native pre copy");
            Require(workspace.ComposerText == draft && engine.GetThread(rows[0].ThreadId)?.Turns.Single().AssistantMarkdown == samples[0].Raw &&
                await clipboard.TryGetTextAsync() == "before exact native pre copy" && launched.Count == 0,
                "actual settled log mount does not change raw source, independent draft or clipboard");
            Console.WriteLine("native chat plain pre preflight: exact settled frozen source, visible log text and independent draft/clipboard mounted");
            Require(Code(first) is [{ }], "native chat plain pre red: exact frozen plain pre must be one native selectable literal log");

            for (var i = 0; i < samples.Length; i++)
            {
                workspace.ActiveThread = engine.GetThread(rows[i].ThreadId);
                var view = Mounted(rows[i].TurnId, samples[i].Raw, samples[i].Rendered.Trim());
                WaitFor(() => Code(view) is [{ }], "the exact mounted current visit projects one literal log");
                var code = Code(view).Single();
                var expected = samples[i].Rendered;
                Require(Displayed(code) == expected && ReferenceEquals(SelectionOwner(code), view) &&
                    code.TextLayout.HitTestTextPosition(0).Height > 0 &&
                    !view.GetVisualDescendants().OfType<InlineFileChip>().Any() &&
                    !view.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("assistantImage") || button.Classes.Contains("chatWebLink")) &&
                    view.SourceText == samples[i].Raw && launched.Count == 0,
                    "actual native monospace log keeps exact normalized first-line/indent/trailing-newline semantics and no new file or image action");
                code.SelectionStart = 0;
                code.SelectionEnd = expected.Length;
                Require(CopyText(code) == expected, "native mounted selectable text keeps the complete literal body including its ending");
                code.SelectionStart = code.SelectionEnd = 0;
                if (i != 0) continue;

                var copyCode = view.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("markdownCodeCopy"));
                Press(copyCode, "exact literal log copy button owns a real hit");
                Require(await clipboard.TryGetTextAsync() == expected && workspace.ComposerText == draft,
                    "physical native code copy returns plain exact log bytes, not raw wrapper");
                workspace.OpenThreadFindCommand.Execute(null);
                workspace.ThreadFindQuery = "npm install";
                WaitFor(() => !workspace.IsThreadFindPending && workspace.ThreadFindCount == "1/1" &&
                    workspace.ActiveThreadFindHit is { Offset: 2, Occurrence: 0, IsUser: false } &&
                    FindSpans(code).SequenceEqual(new[] { (2, 11) }),
                    "actual thread Find and mounted code layout share the same literal occurrence and offset");
                workspace.ThreadFindQuery = "<pre>";
                WaitFor(() => !workspace.IsThreadFindPending && workspace.ThreadFindCount == "0/0" && FindSpans(code).Length == 0,
                    "hidden plain wrapper is not a ghost Find result");
                workspace.CloseThreadFindCommand.Execute(null);
                view.BringIntoView(); Pump(150);
                host.MouseMove(Center(view, host)); Pump(120);
                var rawCopy = timeline.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.DataContext, view.Turn) && button.Content is SymbolIcon { IconKey: "CopyMessageIcon" } &&
                    button.FindAncestorOfType<StackPanel>() is { } actions && actions.Classes.Contains("assistantActions"));
                Press(rawCopy, "actual completed-assistant raw clipboard button owns physical click");
                Require(await clipboard.TryGetTextAsync() == samples[i].Raw && engine.GetThread(rows[i].ThreadId)?.Turns.Single().AssistantMarkdown == samples[i].Raw &&
                    workspace.ComposerText == draft && launched.Count == 0, "physical raw reply copy retains original wrappers and bytes");
            }
            // A history-only revision can retain the same text and HasFinalReply
            // on the existing mounted model while changing eligibility.
            var original = engine.GetThread(rows[0].ThreadId)!;
            workspace.ActiveThread = original;
            var revisionBody = Mounted(rows[0].TurnId, samples[0].Raw, "$ npm install");
            WaitFor(() => Code(revisionBody) is [{ }], "same exact current main log ready before history revision");
            var owner = revisionBody.Turn!;
            var beforeRecord = owner.Record;
            var retiredCode = Code(revisionBody).Single();
            var failedRecord = beforeRecord with { Execution = beforeRecord.Execution! with { Status = ThreadStatus.Failed } };
            Require(failedRecord != beforeRecord && failedRecord.AssistantMarkdown == beforeRecord.AssistantMarkdown &&
                owner.HasFinalReply && !owner.IsLive, "same-source history fixture changes only eligibility, not lifetime/text");
            workspace.ActiveThread = workspace.ActiveThread! with { Turns = [failedRecord] };
            Require(ReferenceEquals(workspace.ActiveTurns.Single(), owner) && ReferenceEquals(owner.Record, failedRecord) &&
                owner.HasFinalReply && !owner.IsLive, "production same-thread history revision reuses the exact mounted completed model");
            WaitFor(() => Body(rows[0].TurnId) is { } ineligible && ReferenceEquals(ineligible.Turn, owner) &&
                ineligible.SourceText == samples[0].Raw && Code(ineligible).Length == 0 &&
                !retiredCode.IsAttachedToVisualTree(),
                "ineligible record immediately retires the former plain log without changing source or owner");
            workspace.OpenThreadFindCommand.Execute(null);
            workspace.ThreadFindQuery = "<pre>";
            WaitFor(() => !workspace.IsThreadFindPending && workspace.ThreadFindCount == "1/1" &&
                Body(rows[0].TurnId) is { } fallback && fallback.GetVisualDescendants().OfType<FindTextBlock>()
                    .Any(text => text.IsEffectivelyVisible && FindSpans(text).Length == 1),
                "same-source ineligible history revision restores actual visible wrapper Find projection");
            var restoredRecord = beforeRecord with { WorkedDurationLabel = "Refreshed same-source completion" };
            workspace.ActiveThread = workspace.ActiveThread! with { Turns = [restoredRecord] };
            Require(ReferenceEquals(workspace.ActiveTurns.Single(), owner) && ReferenceEquals(owner.Record, restoredRecord) &&
                owner.HasFinalReply && !owner.IsLive && restoredRecord.AssistantMarkdown == failedRecord.AssistantMarkdown,
                "actual history revision restores eligible exact source with a new record reference on same mounted model");
            WaitFor(() => !workspace.IsThreadFindPending && workspace.ThreadFindCount == "0/0" &&
                Body(rows[0].TurnId) is { } eligible && ReferenceEquals(eligible.Turn, owner) &&
                Code(eligible) is [{ } active] && !ReferenceEquals(active, retiredCode) && Displayed(active) == samples[0].Rendered,
                "eligible restored record remounts exact literal log while actual Find retires obsolete wrapper hits");
            workspace.CloseThreadFindCommand.Execute(null);

            // A known local main owner can change to a side visit without granting
            // that other pane our display projection. Re-opening the main restores it.
            var currentMain = workspace.ActiveThread!;
            workspace.ActiveThread = currentMain with { LocalSideChatParentId = "unrelated-parent" };
            WaitFor(() => !workspace.IsThreadFindOpen && Body(rows[0].TurnId) is { } side &&
                side.SourceText == samples[0].Raw && Code(side).Length == 0,
                "same exact source outside the opted-in main owner returns to old literal presentation");
            workspace.ActiveThread = currentMain;
            WaitFor(() => Body(rows[0].TurnId) is { } restored && Code(restored) is [{ }],
                "switch back restores the opt-in whole settled body from exact original history");

            // Reject narrower security/formatting boundaries without promoting an
            // arbitrary HTML parser or reinterpreting the user's submitted source.
            for (var i = 0; i < negatives.Length; i++)
            {
                workspace.ActiveThread = engine.GetThread(negatives[i].ThreadId);
                var view = Mounted(negatives[i].TurnId, negativeSources[i], "<pre");
                Require(Code(view).Length == 0 && view.SourceText == negativeSources[i] && launched.Count == 0,
                    "attributes, nested markup, entities and mixed/incomplete source stay existing literal fallback");
                if (i == 0)
                    Require(workspace.ActiveTurns.Single().Record.UserMessage == authored &&
                        timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                            text.IsEffectivelyVisible && Displayed(text).Contains(authored, StringComparison.Ordinal) &&
                            !text.Classes.Contains("markdownCodeText")),
                        "actual authored message retains its ordinary literal source, not a settled assistant log");
            }
            var parser = typeof(ThreadFind).Assembly.GetType("LiberCode.Core.Orchestration.PlainPreTranscript", true)!
                .GetMethod("TryRead", BindingFlags.Public | BindingFlags.Static)!;
            foreach (var oversized in new[] { "<pre>\n" + new string('x', 32768) + "\n</pre>",
                "<pre>\n" + string.Concat(Enumerable.Repeat("line\n", 257)) + "</pre>", "<pre>\rbad\n</pre>", "<pre>\n\0bad\n</pre>" })
            {
                object?[] args = [oversized, null];
                Require(parser.Invoke(null, args) is false, "actual parser refuses bounded or malformed input");
            }
            workspace.ActiveThread = engine.GetThread(liveThread.ThreadId);
            var unsettled = Mounted(liveTurn.TurnId, "<pre>\nunsettled literal\n</pre>", "unsettled literal");
            Require(Code(unsettled).Length == 0, "unfinished execution keeps literal fallback even if the data row has text");
            workspace.ActiveThread = engine.GetThread(fenceThread.ThreadId);
            var regular = Mounted(fenceTurn.TurnId, fenced, "ordinary fenced raw");
            Require(Displayed(Code(regular).Single()) == "<pre>\nordinary fenced raw\n</pre>" &&
                regular.SourceText == fenced && launched.Count == 0,
                "ordinary Markdown fence keeps its exact nested raw pre spelling and prior code presentation");
            Console.WriteLine("native chat plain pre accepted: four exact frozen log forms, native code selection and physical raw/body copy, actual Find alignment, same-source history revision, own-side/negative and regular fence preserved");
        }
        finally { host.Close(); }

        MarkdownBody? Body(string id) => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
            body.IsEffectivelyVisible && body.Name == "SettledAssistantMessage" && body.Turn?.Record.TurnId == id);
        MarkdownBody Mounted(string id, string source, string visible)
        {
            MarkdownBody? result = null;
            WaitFor(() => (result = Body(id)) is { } body && body.SourceText == source && body.Bounds.Width > 0 &&
                body.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                    text.IsEffectivelyVisible && Displayed(text).Contains(visible, StringComparison.Ordinal)),
                "actual exact completed native reply and its visible content are mounted");
            return result!;
        }
        static FindTextBlock[] Code(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("markdownCodeText")).ToArray();
        static string Displayed(FindTextBlock text) => text.Inlines?.Text ?? text.Text ?? "";
        static MarkdownBody? SelectionOwner(FindTextBlock text) =>
            (MarkdownBody?)typeof(FindTextBlock).GetProperty("SelectionOwner", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(text);
        static string CopyText(FindTextBlock text) =>
            (string)typeof(FindTextBlock).GetMethod("CopyText", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(text, null)!;
        static (int Offset, int Length)[] FindSpans(FindTextBlock text) =>
            ((int Offset, int Length)[])typeof(FindTextBlock).GetMethod("FindSpans", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(text, null)!;
        Point? Hit(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                !ReferenceEquals(TopLevel.GetTopLevel(button), host)) return null;
            foreach (var target in button.GetVisualDescendants().Where(visual => visual is SymbolIcon or TextBlock).Take(8).Append(button))
            {
                if (!target.IsEffectivelyVisible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0) continue;
                foreach (var x in new[] { .5, .3, .7 })
                foreach (var y in new[] { .5, .3, .7 })
                    if (target.TranslatePoint(new Point(target.Bounds.Width * x, target.Bounds.Height * y), host) is { } point &&
                        host.InputHitTest(point) is Visual visual &&
                        (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)))
                        return point;
            }
            return null;
        }
        void Press(Button button, string reason)
        {
            button.BringIntoView(); Pump(120);
            WaitFor(() => Hit(button) is not null, reason);
            host.MouseMove(Hit(button)!.Value); Pump(80);
            var point = Hit(button);
            Require(point is not null, reason);
            host.MouseDown(point!.Value, MouseButton.Left); host.MouseUp(point.Value, MouseButton.Left); Pump(160);
        }
    }
}
