using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAssistantMixedListBidi()
    {
        const string lead = "The following report uses English for the main discussion. This introduction explains the comparison in ordinary English. Every item is kept in its original language.";
        const string heading = "للنمو والتقوية";
        const string firstTail = "، Haarserum 100 مل، 14,95 €. سيروم مخصص للشعر الطويل بالكافيين، أغلى واحد في القائمة.";
        const string secondTail = "، زيت إكليل الجبل للفروة والشعر، موجه للشعر اللي بيخف.";
        const string first = "Plantur" + firstTail;
        const string second = "Bali Curls" + secondTail;
        const string englishItem = "A plain English list item.";
        const string tail = "This conclusion is written in plain English. The product labels remain exact.";
        // Exact frozen Arabic item bytes in a surrounding reply whose overall vote is LTR.
        const string mixed = lead + "\n\n## " + heading + "\n\n- **Plantur**" + firstTail +
            "\n- **Bali Curls**" + secondTail + "\n- " + englishItem + "\n\n" + tail;
        const string copied = lead + "\n\n" + heading + "\n\n- " + first + "\n- " + second +
            "\n- " + englishItem + "\n\n" + tail;
        const string code = "const a = 'مرحبا';";
        const string task = "npm تشغيل الأوامر من المجلد الرئيسي ";
        const string guard = lead + "\n\n- [ ] " + task + "`npm --version`\n\n```text\n" + code + "\n```\n\n" + tail;
        const string hebrew = "תתקן את זה:\n\nותריץ שוב";
        Require(TranscriptMarkdown.ResolveProseDirection(mixed) == ProseDirection.LeftToRight &&
            TranscriptMarkdown.ResolveProseDirection(guard) == ProseDirection.LeftToRight &&
            TranscriptMarkdown.ResolveProseDirection(first) == ProseDirection.RightToLeft &&
            TranscriptMarkdown.ResolveProseDirection(second) == ProseDirection.RightToLeft,
            "actual existing whole-reply resolver votes LTR while each exact frozen mixed Arabic row votes RTL");
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("assistant-mixed-list-bidi", "Fixture", "Mixed Markdown", Selection);
        var turn = store.AppendTurn(thread.ThreadId, "One", mixed, Selection);
        var guardedTurn = store.AppendTurn(thread.ThreadId, "Two", guard, Selection);
        var hebrewTurn = store.AppendTurn(thread.ThreadId, "Three", hebrew, Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = store.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1050, Height = 1200, Content = timeline, FlowDirection = FlowDirection.LeftToRight };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => Body(turn.TurnId, mixed) is { } body && Find(body, first) is { } a && HasLayout(a) &&
                Find(body, second) is { } b && HasLayout(b) && Find(body, englishItem) is { } e && HasLayout(e) &&
                Find(body, lead) is not null && Find(body, tail) is not null,
                "actual completed ordinary assistant owns all frozen list rows and surrounding English visible prose");
            var body = Body(turn.TurnId, mixed)!;
            var a = Find(body, first)!;
            var b = Find(body, second)!;
            var ordinary = Find(body, englishItem)!;
            Require(new[] { (a, "Plantur"), (b, "Bali Curls") }.All(pair => pair.Item1.Inlines!.OfType<Run>().Any(run =>
                    run.Text == pair.Item2 && run.FontWeight == FontWeight.SemiBold)) &&
                body.SourceText == mixed && Immutable(),
                "actual exact frozen first names keep bold styling and unaltered original saved source");
            CopyVisible(a);
            Require(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == copied && Immutable(),
                "real selected visible copy retains exact logical text with no inserted directional mark");
            Require(ordinary.FlowDirection == FlowDirection.LeftToRight &&
                Find(body, lead)!.FlowDirection == FlowDirection.LeftToRight &&
                Find(body, tail)!.FlowDirection == FlowDirection.LeftToRight &&
                body.FlowDirection == FlowDirection.LeftToRight && timeline.FlowDirection == FlowDirection.LeftToRight,
                "surrounding ordinary English text and native chrome remain LTR");
            Console.WriteLine("Native mixed assistant list preflight: actual completed English-majority reply, exact frozen bold Arabic items, physical selection and clipboard.");
            if (a.FlowDirection == FlowDirection.LeftToRight && b.FlowDirection == FlowDirection.LeftToRight)
                Console.WriteLine("Native mixed assistant list old outcome: actual frozen Arabic list items inherit incorrect whole-reply LTR.");
            Require(a.FlowDirection == FlowDirection.RightToLeft && b.FlowDirection == FlowDirection.RightToLeft,
                "native mixed assistant list red: exact Latin-leading Arabic list prose needs its own native RTL layout inside English reply");
            foreach (var row in new[] { a, b })
            {
                var firstGlyph = row.TextLayout.HitTestTextPosition(0).Center;
                var nextGlyph = row.TextLayout.HitTestTextPosition(1).Center;
                var grid = row.GetVisualAncestors().OfType<Grid>().First(g => g.Classes.Contains("markdownListRow"));
                var gutter = grid.Children.OfType<TextBlock>().Single();
                Require(firstGlyph.X < nextGlyph.X && Math.Abs(firstGlyph.Y - nextGlyph.Y) < 1 &&
                    grid.FlowDirection == FlowDirection.LeftToRight && gutter.FlowDirection == FlowDirection.LeftToRight &&
                    gutter.Text == "•" && Grid.GetColumn(gutter) == 0,
                    "Latin first glyphs retain LTR order in each RTL prose while the list gutter and grid stay unchanged");
            }
            CopyVisible(a);
            Require(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == copied && Immutable(),
                "new exact direction preserves physical selected visible copy and original UTF16 source");
            WaitFor(() => Body(guardedTurn.TurnId, guard) is { } current &&
                current.GetVisualDescendants().OfType<FindTextBlock>().Any(row => row.IsEffectivelyVisible &&
                    row.Classes.Contains("markdownProse") && Text(row).StartsWith(task.TrimEnd(), StringComparison.Ordinal)) &&
                current.GetVisualDescendants().OfType<FindTextBlock>().Any(row => row.IsEffectivelyVisible && row.Classes.Contains("markdownCodeText")),
                "actual completed task and code guard is mounted");
            var guardBody = Body(guardedTurn.TurnId, guard)!;
            var taskBlock = guardBody.GetVisualDescendants().OfType<FindTextBlock>().Single(row => row.IsEffectivelyVisible &&
                row.Classes.Contains("markdownProse") && Text(row).StartsWith(task.TrimEnd(), StringComparison.Ordinal));
            var taskRow = taskBlock.GetVisualAncestors().OfType<Grid>().First(g => g.Classes.Contains("markdownListRow"));
            var marker = taskRow.Children.OfType<TextBlock>().Single();
            var codeBlock = guardBody.GetVisualDescendants().OfType<FindTextBlock>().Single(row => row.IsEffectivelyVisible && row.Classes.Contains("markdownCodeText"));
            var pill = guardBody.GetVisualDescendants().OfType<SelectableTextBlock>().Single(row => row.IsEffectivelyVisible &&
                row.Classes.Contains("markdownInlineCodeText") && row.Text == "npm --version");
            Require(taskBlock.FlowDirection == FlowDirection.RightToLeft && marker.Text == "☐" &&
                marker.FlowDirection == FlowDirection.LeftToRight && taskRow.FlowDirection == FlowDirection.LeftToRight &&
                AutomationProperties.GetName(marker) is "Incomplete task" or "未完成任务" &&
                codeBlock.FlowDirection == FlowDirection.LeftToRight && Text(codeBlock).TrimEnd('\n') == code &&
                pill.FlowDirection == FlowDirection.LeftToRight && guardBody.SourceText == guard,
                "frozen task checkbox marker remains intact; inline and fenced literal code stay LTR");
            WaitFor(() => Body(hebrewTurn.TurnId, hebrew) is { } h && Find(h, "תתקן את זה:") is not null &&
                Find(h, "ותריץ שוב") is not null, "existing complete Hebrew ordinary prose case mounts");
            var hebrewBody = Body(hebrewTurn.TurnId, hebrew)!;
            Require(Find(hebrewBody, "תתקן את זה:")!.FlowDirection == FlowDirection.RightToLeft &&
                Find(hebrewBody, "ותריץ שוב")!.FlowDirection == FlowDirection.RightToLeft,
                "whole-reply RTL fallback remains unchanged");

            var loose = new MarkdownBody { SourceText = mixed };
            var streaming = new MarkdownBody { SourceText = mixed, IsStreamingReply = true };
            var secondary = new Window { Width = 920, Height = 900, Content = new ScrollViewer
                { Content = new StackPanel { Children = { loose, streaming } } }, FlowDirection = FlowDirection.LeftToRight };
            secondary.Show();
            try
            {
                WaitFor(() => Find(loose, first) is not null && Find(streaming, first) is not null,
                    "generic unbound and streaming literal surfaces both mount the same list text");
                Require(Find(loose, first)!.FlowDirection == FlowDirection.LeftToRight &&
                    Find(streaming, first)!.FlowDirection == FlowDirection.LeftToRight &&
                    loose.SourceText == mixed && streaming.SourceText == mixed,
                    "unowned and streaming rendering does not gain completed assistant item direction");
            }
            finally { secondary.Close(); }
            Require(Immutable(), "rendering and copying preserve all saved source and never add a turn");
            Console.WriteLine("Native mixed assistant list accepted: exact RTL list rows in LTR reply, Latin glyph order, physical copy, task/code/unowned/streaming controls and global RTL fallback.");

            MarkdownBody? Body(string id, string source) => timeline.GetVisualDescendants().OfType<MarkdownBody>()
                .SingleOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.Name == "SettledAssistantMessage" &&
                    candidate.Turn?.Record.TurnId == id && candidate.SourceText == source);
            static FindTextBlock? Find(MarkdownBody body, string text) => body.GetVisualDescendants().OfType<FindTextBlock>()
                .SingleOrDefault(block => block.IsEffectivelyVisible && block.Classes.Contains("markdownProse") && Text(block) == text);
            static bool HasLayout(FindTextBlock block) => block.Bounds.Width > 0 && block.TextLayout.TextLines.Count > 0 &&
                block.TextLayout.HitTestTextPosition(0).Height > 0;
            static string Text(FindTextBlock block) => block.Text ?? block.Inlines?.Text ?? "";
            bool Immutable() => vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns
                .Select(row => row.AssistantMarkdown).SequenceEqual([mixed, guard, hebrew]);
            void CopyVisible(FindTextBlock row)
            {
                Require(row.Focus() && row.IsFocused, "actual selectable assistant item owns native keyboard");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing real headless clipboard.");
                clipboard.SetTextAsync("previous clipboard").GetAwaiter().GetResult();
                var hotkeys = Application.Current!.PlatformSettings!.HotkeyConfiguration;
                var select = hotkeys.SelectAll.First(key => key.Key == Key.A).KeyModifiers;
                var copy = hotkeys.Copy.First(key => key.Key == Key.C).KeyModifiers;
                Require((select is KeyModifiers.Control or KeyModifiers.Meta) && (copy is KeyModifiers.Control or KeyModifiers.Meta),
                    "real keyboard select-all and copy gestures available");
                Press(Key.A, PhysicalKey.A, select); Press(Key.C, PhysicalKey.C, copy);
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == copied &&
                    row.SelectedText == first, "actual complete item selection and exact logical clipboard text");
            }
            void Press(Key key, PhysicalKey physical, KeyModifiers modifiers)
            {
                var raw = modifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(key, raw, physical, null); window.KeyRelease(key, raw, physical, null); Pump(90);
            }
        }
        finally { window.Close(); }
    }
}
