using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // LinearIssueTracker.test.ts:142. No issue lookup: only the real chat renderer and a capture-only launcher.
    internal static async Task NativeLinearIssueLinks()
    {
        const string bare = "https://linear.app/acme/issue/ENG-1";
        const string prompt = "See " + bare + ".";
        const string titled = bare + "/old-title?view=all#comment";
        const string other = "https://linear.app/other-workspace/issue/ENG-1";
        const string ordinary = "https://example.com/acme/issue/ENG-1";
        const string malformed = "https://linear.app/acme/issue/eng-1";
        const string reply = "Read [Review](" + titled + ") and [Review](" + other + ").\n\n" +
            "[Guide](" + ordinary + ") [Case](" + malformed + ") `" + bare + "`";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("linear-links", "Fixture", "Workspaces", Selection);
        engine.AppendTurn(thread.ThreadId, prompt, reply, Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1000, Height = 700, Content = timeline, DataContext = vm };
        var launched = new List<Uri>();
        var preview = vm.PreviewAddress;
        ChatBrowserLink.SetLauncher(window, launched.Add);
        window.Show();
        try
        {
            Pump(300);
            var links = timeline.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("chatWebLink")).ToArray();
            Require(links.Length == 5 && launched.Count == 0, "five authored links, inert inline code and no implicit launch");
            var first = Link(titled);
            var second = Link(other);
            var user = Link(bare);
            Require(Label(first) == "Review" && Label(second) == "Review" &&
                Name(first) == "Review (Linear: linear.app/acme/ENG-1)" &&
                Name(second) == "Review (Linear: linear.app/other-workspace/ENG-1)" &&
                Icon(first) == "IssueIcon" && Icon(second) == "IssueIcon",
                "same-key Linear links expose distinct workspace identities without replacing the authored labels");
            Require(Label(user) == bare && Name(user) == bare + " (Linear: linear.app/acme/ENG-1)" && Icon(user) == "IssueIcon",
                "a bare prompt URL remains fully visible with the same issue identity");
            Require(Name(Link(ordinary)) == "Guide" && Icon(Link(ordinary)) == "GlobeIcon" &&
                Name(Link(malformed)) == "Case" && Icon(Link(malformed)) == "GlobeIcon",
                "ordinary and malformed links retain their authored names and ordinary web icons");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
            var shortcut = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(g => g.Key == Key.C);
            var keys = shortcut.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            await Copy(timeline.GetVisualDescendants().OfType<FindTextBlock>().Single(t => t.ChatPlainText == prompt), prompt);
            var selected = first.GetVisualAncestors().OfType<FindTextBlock>().First();
            await Copy(selected, "Read Review and Review.");
            Require(launched.Count == 0 && selected.SelectionStart != selected.SelectionEnd,
                "selecting and copying do not activate links");

            // Click the transparent space beside the right-aligned prompt.
            // The timeline dismisses the copied selection before we follow a link.
            var turn = user.GetVisualAncestors().OfType<StackPanel>().Single(x => x.Name == "TurnContent");
            var blank = new Point(Center(turn, window).X - turn.Bounds.Width / 2 + 12, Center(user, window).Y);
            window.MouseMove(blank);
            Require(ReferenceEquals(window.InputHitTest(blank), turn), "the background click hits empty turn space");
            window.MouseDown(blank, MouseButton.Left);
            window.MouseUp(blank, MouseButton.Left);
            Pump(80);
            Require(selected.SelectionStart == selected.SelectionEnd && launched.Count == 0 &&
                await clipboard.TryGetTextAsync() == "Read Review and Review.",
                "a real background click dismisses the selection without opening a URL or replacing the copy");
            window.MouseMove(Center(first, window));
            Pump(60);
            Require(window.InputHitTest(Center(first, window)) is Visual hit && (hit == first || first.IsVisualAncestorOf(hit)),
                "the titled Linear button owns the actual pointer hit");
            Click(window, first);
            Require(launched.Count == 1 && launched[0].AbsoluteUri == titled,
                "one pointer click hands off the exact titled URL after selection dismissal");
            Require(second.Focus(NavigationMethod.Tab), "the other workspace link accepts keyboard focus");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(80);
            Click(window, user);
            Click(window, Link(malformed));
            Require(launched.Select(uri => uri.AbsoluteUri).SequenceEqual([titled, other, bare, malformed]) &&
                vm.PreviewAddress == preview && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "explicit pointer and keyboard clicks retain the original targets including title, query and fragment");
            Console.WriteLine("Native Linear links: distinct workspace identity, authored clipboard and explicit exact URL handoff.");

            Button Link(string url) => links.Single(b => Equals(ToolTip.GetTip(b), url));
            static string? Label(Button b) => b.GetVisualDescendants().OfType<TextBlock>().Single().Text;
            static string? Name(Button b) => AutomationProperties.GetName(b);
            static string? Icon(Button b) => b.GetVisualDescendants().OfType<SymbolIcon>().Single().IconKey;

            async Task Copy(FindTextBlock block, string expected)
            {
                Require(block.Focus(), "the native text selection owns keyboard input");
                block.SelectAll();
                await clipboard.SetTextAsync("not copied");
                window.KeyPress(Key.C, keys, PhysicalKey.C, null);
                window.KeyRelease(Key.C, keys, PhysicalKey.C, null);
                Pump(50);
                Require(await clipboard.TryGetTextAsync() == expected, "copy keeps only the exact visible text");
            }
        }
        finally { window.Close(); }
    }
}
