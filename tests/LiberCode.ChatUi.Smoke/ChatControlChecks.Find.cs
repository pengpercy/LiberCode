using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void FindFeedback()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Find", Selection);
        const string decorated = "**已返回总部工作。**据美联社报道 and ~~删除。~~后续";
        const string inert = """<Button variant="[literal](https://inert.example.invalid/private)">""";
        const string userFixture = "needle and needle; Add “use client” at the top; Add \"use server\" at the top; İİİ offsetmarker; aaaa";
        engine.AppendTurn(thread.ThreadId, userFixture,
            $"Some reply\n\n{decorated}\n\n{inert}\n\n[ordinary](https://hidden.example.invalid/private)", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1000, Height = 600, Content = timeline };
        window.Show();
        try
        {
            Pump(250);
            vm.OpenThreadFindCommand.Execute(null);
            Pump(220);
            var input = timeline.FindControl<TextBox>("ThreadFindField")!;
            var bubble = timeline.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(x => x.Text == userFixture);
            Require(input.IsEffectivelyVisible && input.IsFocused, "opening Find focuses the real query field");
            Require(vm.ThreadFindCount == "" && vm.ThreadFindHighlightQuery == "", "an empty query has no count or highlight");

            input.Text = "needle";
            Require(vm.IsThreadFindPending && string.IsNullOrEmpty(bubble.FindQuery), "pending search cannot highlight raw text");
            WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches, "first installed match");
            Require(vm.ThreadFindCount == "1/2" && bubble.FindQuery == "needle", "results drive rendered highlight and count");

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(80);
            Require(vm.ThreadFindCount == "2/2", "Enter moves to the next occurrence");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(80);
            Require(vm.ThreadFindCount == "1/2", "next wraps at the last occurrence");
            window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
            Pump(80);
            Require(vm.ThreadFindCount == "2/2", "Shift+Enter wraps to the previous occurrence");
            Require(engine.GetThread(thread.ThreadId)?.Turns.Count == 1, "keyboard Find does not send a prompt");

            input.Text = "not present in the fixture";
            Require(string.IsNullOrEmpty(bubble.FindQuery), "a new query clears the previous highlight immediately");
            WaitFor(() => !vm.IsThreadFindPending && vm.HasNoThreadFindMatches, "completed no-result search");
            Require(vm.ThreadFindCount == "0/0" && string.IsNullOrEmpty(bubble.FindQuery), "no matches remain a distinct state");
            var marked = timeline.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(text => text.Classes.Contains("noMatches"));
            Require(marked?.Text == "0/0", "the real Find bar marks the no-results count");

            input.Text = "删除。后续";
            WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches, "find joins visible strike text and following prose");
            Require(vm.ThreadFindCount == "1/1", "one occurrence across the displayed decoration boundary");
            var strike = timeline.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(block => block.Inlines is not null)
                .SelectMany(block => block.Inlines!.OfType<Avalonia.Controls.Documents.Run>())
                .Any(run => run.Text == "删除。" && run.TextDecorations == Avalonia.Media.TextDecorations.Strikethrough);
            Require(strike, "assistant Markdown renders a struck run without delimiter glyphs");

            input.Text = "inert.example.invalid/private";
            WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches, "finder indexes verbatim attributes in an inert tag");
            Require(vm.ThreadFindCount == "1/1", "inert attribute is visible searchable text, not an embedded action");
            input.Text = "hidden.example.invalid/private";
            WaitFor(() => !vm.IsThreadFindPending && vm.HasNoThreadFindMatches, "normal Markdown link destination stays hidden");

            input.Text = "\"use client\"";
            WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches, "straight Find query locates curly quotes");
            Require(vm.ThreadFindCount == "1/1" && bubble.FindQuery == "\"use client\"", "the original curly label is highlighted");
            input.Text = "“use server”";
            WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches, "curly Find query locates straight quotes");
            Require(vm.ThreadFindCount == "1/1" && bubble.FindQuery == "“use server”", "the original straight label is highlighted");
            input.Text = "aa";
            WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches, "Find finds both nonoverlapping pairs");
            Require(vm.ThreadFindCount == "1/2", "repeated native text does not produce overlapping hits");
            var announcement = timeline.FindControl<TextBlock>("ThreadFindAnnouncementRegion")!;
            Require(announcement.Text == "1/2", "the real Find live region publishes the first settled result");

            // A revised synthetic transcript uses the same preserve-selection path as a live refresh.
            engine.AppendTurn(thread.ThreadId, "aa", "", Selection);
            vm.ActiveThread = engine.GetThread(thread.ThreadId);
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/3", "revised transcript refreshes visible count");
            Require(announcement.Text == "1/2", "a passive refresh does not repeat the settled announcement");

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(80);
            Require(announcement.Text == "2/3", "explicit navigation announces the updated count");

            vm.CloseThreadFindCommand.Execute(null);
            Pump(60);
            Require(!input.IsEffectivelyVisible && vm.ThreadFindCount == "" && string.IsNullOrEmpty(announcement.Text) && string.IsNullOrEmpty(bubble.FindQuery),
                "closing Find hides the count and clears highlight");
        }
        finally { window.Close(); }
        Console.WriteLine("Find: focus / pending highlight gate / next and previous / wrapping / no results / visible Markdown / close");
        T3SidebarSearch();
    }

    private static void WaitFor(Func<bool> condition, string description)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(3)) Pump(20);
        Require(condition(), description);
    }
}
