using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAssistantQuote()
    {
        const string reply = "left quote one; other quote two; left quote two";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("local-quote-fixture", "Fixture", "Quoted reply", Selection);
        var answer = engine.AppendTurn(thread.ThreadId, "Question", reply, Selection);
        var vm = new MainWindowViewModel(engine) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1050, Height = 760, Content = timeline, DataContext = vm };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        window.Show();
        try
        {
            Pump(260);
            var turn = vm.ActiveTurns.Single();
            var body = timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(b =>
                b.IsEffectivelyVisible && b.SourceText == reply && ReferenceEquals(b.Turn, turn));
            var block = body.GetVisualDescendants().OfType<FindTextBlock>().Single();
            var clipboard = window.Clipboard!;
            Write("before quote");
            var from = At(38);
            var to = At(43);
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Pump(60);
            Require(block.IsFocused && block.SelectedText == "quote" && block.SelectionStart == 38,
                "drag selects the final occurrence in the settled assistant answer");
            var menu = Open();
            var copy = Find(menu, "CopyAssistantQuote");
            Require(copy is { IsEnabled: true } && Read() == "before quote", "settled selection offers explicit contextual quote copy");
            Require(copy!.Header is "复制引用（含会话和消息 ID 及前后文）" or "Copy quote with thread and message IDs and context",
                "the menu spells out the extra data before copying");
            Invoke(copy);
            string Marker(string prefix, string suffix) =>
                $"[Assistant quote](t3-citation://v1/local/{Uri.EscapeDataString(thread.ThreadId)}/{Uri.EscapeDataString(answer.TurnId)}?text=quote&start=38&end=43&prefix={prefix}&suffix={suffix})";
            var marker = Marker("uote+one%3B+other+quote+two%3B+left+", "+two");
            Require(Read() == marker && !menu.IsOpen, "the clipboard has exactly one canonical marker with visible context");
            block.SelectionStart = block.SelectionEnd = 0;
            var locate = Find(Open(), "LocateAssistantQuote");
            Require(locate is { IsEnabled: true }, "relocation is explicit even without a selection");
            Invoke(locate!);
            Require(block.IsFocused && block.SelectionStart == 38 && block.SelectionEnd == 43 && block.SelectedText == "quote",
                "clipboard context reselects the matching occurrence, not the first word");
            var keys = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(k => k.Key == Key.C)
                .KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, keys, PhysicalKey.C, null);
            window.KeyRelease(Key.C, keys, PhysicalKey.C, null);
            Pump(65);
            Require(Read() == "quote", "ordinary copy still exports only selected plain text");

            foreach (var denied in new[]
            {
                Marker("", ""), marker.Replace("/local/", "/elsewhere/"),
                marker.Replace("/local/", "/local/another-"), marker.Replace("?text=", "-other?text="),
                marker.Replace("text=quote", "text=forged"), marker.Replace("&start=", "&text=quote&start="),
                marker + " trailing", "https://invalid.example"
            })
            {
                block.SelectionStart = block.SelectionEnd = 0;
                Write(denied);
                Invoke(Find(Open(), "LocateAssistantQuote")!);
                Require(!block.CanCopy && Read() == denied && vm.ActiveThread?.ThreadId == thread.ThreadId && launches.Count == 0,
                    "ambiguous, foreign, altered and non-citation clipboard text stays inert");
            }

            block.SelectionStart = 38;
            block.SelectionEnd = 43;
            var stale = Open();
            var retainedCopy = Find(stale, "CopyAssistantQuote")!;
            var retainedLocate = Find(stale, "LocateAssistantQuote")!;
            vm.Threads.Remove(vm.Threads.Single(t => t.ThreadId == thread.ThreadId));
            Write("source removed");
            Invoke(retainedCopy);
            Require(Read() == "source removed", "a menu retained across source removal cannot export the old selection");
            block.SelectionStart = block.SelectionEnd = 0;
            Write(marker);
            Invoke(retainedLocate);
            Require(!block.CanCopy && vm.ActiveTurns.Contains(turn) && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                launches.Count == 0 && vm.ReplyDraft is null && vm.ComposerText.Length == 0 &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "a retained turn cannot authorize relocation, send, switch or launch");

            Point At(int index)
            {
                var caret = block.TextLayout.HitTestTextPosition(index);
                return block.TranslatePoint(new Point(block.Padding.Left + caret.Left + 0.5,
                    block.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached quote.");
            }

            ContextMenu Open()
            {
                var point = At(39);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Pump(95);
                return window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>().Single(m => m.IsOpen);
            }

            static MenuItem? Find(ContextMenu target, string name) => target.Items.OfType<MenuItem>().SingleOrDefault(i => i.Name == name);
            static void Invoke(MenuItem item)
            {
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(75);
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string text) => clipboard.SetTextAsync(text).GetAwaiter().GetResult();
        }
        finally { window.Close(); }
        Console.WriteLine("Assistant quote: drag, contextual marker, local relocation, ordinary copy and stale rejection.");
    }
}
