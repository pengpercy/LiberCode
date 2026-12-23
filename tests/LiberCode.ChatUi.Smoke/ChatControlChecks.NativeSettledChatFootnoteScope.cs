using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSettledChatFootnoteScope()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-settled-chat-footnote";
        var fixture = Directory.CreateTempSubdirectory("libercode-settled-chat-footnote-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        const string firstText = "The first ordinary reference";
        const string secondText = "A second independent reference";
        const string definition = "Exact authored footnote destination";
        var padding = string.Join("\n\n", Enumerable.Range(1, 25).Select(i => $"Ordinary paragraph {i}, distinct inert filler in the same completed reply."));
        var source = firstText + "[^note].\n\n" + padding + "\n\n" + secondText + "[^note].\n\n" +
            "Escaped \\[^note] and inline code `[^note]`.\n\n" + padding +
            "\n\n```text\nliteral [^note]: code-only definition\n```\n\n" +
            "[^note]: " + definition + ".";
        const string peerSource = "Unrelated completed peer reply[^unsupported].\n\n[^unsupported]: First.\n    continuation";
        try
        {
            var root = fixture.CreateSubdirectory("workspace").FullName;
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Ordinary chat footnote", Selection);
            var turn = store.AppendTurn(thread.ThreadId, "Local synthetic prompt.", source, Selection);
            var peer = store.CreateThread(project, "Fixture", "Unrelated peer", Selection);
            store.AppendTurn(peer.ThreadId, "Peer local prompt.", peerSource, Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "synthetic local completed reply disables provider background access and updates");
            var workspace = vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            workspace.ActiveThread = store.GetThread(thread.ThreadId);
            var timeline = new MessagesTimeline { DataContext = workspace };
            window = new Window { Width = 1100, Height = 650, Content = timeline, DataContext = workspace };
            window.Show(); window.Activate(); Pump(180);
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            MarkdownBody? body = null;
            WaitFor(() => (body = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(candidate =>
                candidate.IsEffectivelyVisible && candidate.Name == "SettledAssistantMessage" &&
                candidate.SourceText == source && candidate.Turn is { HasFinalReply: true } owner &&
                owner.Record.TurnId == turn.TurnId)) is not null &&
                Blocks(body!).Any(block => Words(block).Contains(firstText, StringComparison.Ordinal)) &&
                Blocks(body!).Any(block => Words(block).Contains(secondText, StringComparison.Ordinal)) &&
                Blocks(body!).Any(block => Words(block).Contains(definition, StringComparison.Ordinal)) &&
                Blocks(body!).Any(block => block.Classes.Contains("markdownCodeText") &&
                    Words(block).Contains("literal [^note]: code-only definition", StringComparison.Ordinal)),
                "real persisted completed assistant body, two ordinary references, destination and literal fenced example are mounted");
            Require(Immutable(), "both original persisted replies unchanged");
            var references = References(body!);
            var backs = BackButtons(body!);
            Console.WriteLine("native settled chat footnote preflight: actual persisted completed reply and ordinary reference/definition text mounted; literal fenced example and original source intact");
            if (references.Length == 0 && backs.Length == 0 &&
                Blocks(body!).Any(block => Words(block).Contains(firstText + "[^note]", StringComparison.Ordinal)) &&
                Blocks(body!).Any(block => Words(block).Contains(secondText + "[^note]", StringComparison.Ordinal)))
                Console.WriteLine("native settled chat footnote old outcome: ordinary completed references are displayed literally without local navigation");
            Require(references.Length == 2 && backs.Length == 1,
                "native settled chat footnote red: two ordinary same-body references must mount one local destination and return control");

            var first = references[0];
            var second = references[1];
            var back = backs[0];
            Require((AutomationProperties.GetName(first) is "Go to footnote note" or "跳到脚注 note") &&
                (AutomationProperties.GetName(second) is "Go to footnote note" or "跳到脚注 note") &&
                (AutomationProperties.GetName(back) is "Return to footnote reference note" or "返回脚注引用 note"),
                "the actual footnote and return controls announce their exact local ID");
            second.BringIntoView();
            WaitFor(() => Hit(second) is not null && Hit(first) is null && Hit(back) is null,
                "second visible reference is separate from the offscreen first and destination");
            var secondOffset = scroll.Offset.Y;
            Press(second, "physical second ordinary reference");
            WaitFor(() => Hit(back) is not null && scroll.Offset.Y > secondOffset + 100,
                "physical second reference navigates the same completed reply to its own footnote");
            Press(back, "physical local return from footnote");
            WaitFor(() => Hit(second) is not null && second.IsKeyboardFocusWithin && Hit(first) is null,
                "return goes to the exact second clicked occurrence, not the first");
            first.BringIntoView();
            WaitFor(() => Hit(first) is not null && Hit(second) is null && Hit(back) is null,
                "first occurrence independently becomes visible");
            Press(first, "physical first ordinary reference");
            WaitFor(() => Hit(back) is not null, "first same-body reference also reaches the unique definition");
            Press(back, "physical return to first origin");
            WaitFor(() => Hit(first) is not null && first.IsKeyboardFocusWithin && Hit(second) is null,
                "return now goes to the first exact occurrence");
            Require(Immutable() && workspace.ActiveThread?.ThreadId == thread.ThreadId && body!.SourceText == source,
                "local navigation never writes or changes the conversation");
            workspace.OpenThreadFindCommand.Execute(null);
            var field = timeline.FindControl<TextBox>("ThreadFindField")!;
            field.Text = "[^note]";
            WaitFor(() => !workspace.IsThreadFindPending && (workspace.ThreadFindCount is "1/6" or "2/6" or "3/6" or "4/6" or "5/6" or "6/6") &&
                body!.FindQuery == "[^note]", "actual thread Find preserves all six raw authored marker matches");
            var count = typeof(MarkdownBody).GetMethod("CountFindOccurrences", hidden)!;
            var occurrence = typeof(MarkdownBody).GetMethod("FindOccurrence", hidden)!;
            Require((int)count.Invoke(body, null)! == 6, "all six indexed marker occurrences have rendered layout spans");
            var firstRow = first.FindAncestorOfType<FindTextBlock>()!;
            var secondRow = second.FindAncestorOfType<FindTextBlock>()!;
            var firstHit = ((FindTextBlock Text, Rect Bounds))occurrence.Invoke(body, [0])!;
            var secondHit = ((FindTextBlock Text, Rect Bounds))occurrence.Invoke(body, [1])!;
            Require(ReferenceEquals(firstHit.Text, firstRow) && ReferenceEquals(secondHit.Text, secondRow),
                "the first two raw Find ordinals map to their actual interactive reference rows");
            field.Text = definition;
            WaitFor(() => !workspace.IsThreadFindPending && workspace.ThreadFindCount == "1/1",
                "the exact standalone definition still has one native Find result");
            workspace.CloseThreadFindCommand.Execute(null); Pump(80);
            firstRow.BringIntoView();
            firstRow.SelectionStart = 0;
            firstRow.SelectionEnd = (int)typeof(FindTextBlock).GetProperty("TextLength", hidden)!.GetValue(firstRow)!;
            Require((string)typeof(FindTextBlock).GetMethod("CopyText", hidden)!.Invoke(firstRow, null)! == firstText + "[^note].",
                "native selectable copy expands the numbered control to its exact original marker");
            firstRow.SelectionStart = firstRow.SelectionEnd = 0;
            workspace.ActiveThread = store.GetThread(peer.ThreadId);
            WaitFor(() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(candidate =>
                candidate.Name == "SettledAssistantMessage" && candidate.IsEffectivelyVisible && candidate.SourceText == peerSource),
                "another actual completed conversation replaces the original owner");
            var peerOffset = scroll.Offset;
            first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Require(workspace.ActiveThread?.ThreadId == peer.ThreadId && scroll.Offset == peerOffset && Immutable(),
                "retired reference event cannot navigate another conversation or mutate history");
            var peerBody = timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(candidate =>
                candidate.Name == "SettledAssistantMessage" && candidate.IsEffectivelyVisible && candidate.SourceText == peerSource);
            Require(References(peerBody).Length == 0 && BackButtons(peerBody).Length == 0 &&
                Blocks(peerBody).Any(block => Words(block).Contains("[^unsupported]", StringComparison.Ordinal)),
                "the unsupported multiline definition remains ordinary literal Markdown in another body");
            workspace.ActiveThread = store.GetThread(thread.ThreadId);
            MarkdownBody? revisited = null;
            WaitFor(() => (revisited = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(candidate =>
                candidate.Name == "SettledAssistantMessage" && candidate.IsEffectivelyVisible && candidate.SourceText == source)) is not null &&
                References(revisited).Length == 2 && BackButtons(revisited).Length == 1,
                "revisiting the exact conversation mounts a fresh local navigation render");
            var fresh = References(revisited!)[0];
            Require(!ReferenceEquals(fresh, first), "an old occurrence is not rebound to a later visit");
            var returnedOffset = scroll.Offset;
            first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
            Require(scroll.Offset == returnedOffset && Immutable(), "retired occurrence remains inert after revisiting its original conversation");
            Console.WriteLine("native settled chat footnote scope accepted: six raw Find spans, raw marker copy, literal unsupported body and stale revisit refused");

            bool Immutable() => store.GetThread(thread.ThreadId)!.Turns.Single().AssistantMarkdown == source &&
                store.GetThread(peer.ThreadId)!.Turns.Single().AssistantMarkdown == peerSource &&
                !Directory.EnumerateFileSystemEntries(root).Any();

            static Button[] References(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("file-markdown-footnote-ref")).ToArray();
            static Button[] BackButtons(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("file-markdown-footnote-back")).ToArray();
            static IEnumerable<FindTextBlock> Blocks(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(block => block.IsEffectivelyVisible && block.Bounds.Height > 0);
            static string Words(FindTextBlock block) => block.Inlines is { Count: > 0 } inlines
                ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";

            Point? Hit(Button button)
            {
                if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                    Bounds: { Width: > 0, Height: > 0 } }) return null;
                foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                        if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window!) is { } point &&
                            window!.InputHitTest(point) is Visual visual &&
                            (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual))) return point;
                return null;
            }

            void Press(Button button, string reason)
            {
                WaitFor(() => Hit(button) is not null, reason);
                var point = Hit(button)!.Value;
                window!.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }
    }
}
