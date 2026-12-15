using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeHostedThread()
    {
        var seed = new InMemoryOrchestrationEngine();
        var source = seed.CreateThread("local-hosted-fixture", "Fixture", "Source", Selection);
        var exact = seed.CreateThread(source.ProjectId, "Fixture", "Literal percent", Selection) with { ThreadId = "task%3A1" };
        var decoded = seed.CreateThread(source.ProjectId, "Fixture", "Colon", Selection) with { ThreadId = "task:1" };
        var dotted = seed.CreateThread(source.ProjectId, "Fixture", "Dotted", Selection) with { ThreadId = "task.foo" };
        var trap = seed.CreateThread(source.ProjectId, "Fixture", "Never guess", Selection) with { ThreadId = "other:1" };
        var engine = new InMemoryOrchestrationEngine([source, exact, decoded, dotted, trap]);
        const string reply = """
            [literal](https://app.t3.codes/threads/local/task%253A1) <https://app.t3.codes/threads/local/task%3A1>
            See https://app.t3.codes/threads/local/task.foo and [Docs](https://app.t3.codes/docs).
            [missing](https://app.t3.codes/threads/local/other%253A1) [foreign](https://app.t3.codes/threads/there/task.foo)
            [prompt](https://app.t3.codes/threads/local/task.foo?prompt=go) [extra](https://app.t3.codes/threads/local/task.foo/extra)
            `https://app.t3.codes/threads/local/task.foo`

            ~~~
            [example](https://app.t3.codes/threads/local/task.foo)
            ~~~
            """;
        const string user = "User https://app.t3.codes/threads/local/task%253A1";
        const string steer = "Guide https://app.t3.codes/threads/local/task.foo";
        engine.AppendTurn(source.ThreadId, user, reply, Selection, execution: new(Selection, null, null,
            NativeSteerMessages: [new(steer, 0, 0, DateTimeOffset.UtcNow.ToString("O"))]));
        var vm = new MainWindowViewModel(engine) { ActiveThread = engine.GetThread(source.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 980, Height = 740, Content = timeline, DataContext = vm };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launched.Add);
        window.Show();
        try
        {
            Pump(240);
            var links = timeline.GetVisualDescendants().OfType<Button>().Where(b =>
                b.IsEffectivelyVisible && b.IsEnabled && b.Classes.Contains("chatWebLink")).ToArray();
            var native = links.Where(b => b.Name == "NativeThreadLink").ToArray();
            Require(native.Length == 3 && links.Length == 4 && launched.Count == 0,
                "hosted thread links reserve only loaded local identities and keep unrelated HTTP links");
            var plain = timeline.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(block => block.IsEffectivelyVisible && (block.ChatPlainText == user || block.ChatPlainText == steer)).ToArray();
            Require(plain.Length == 2 && plain.Any(block => block.Text == user) &&
                plain.Any(block => block.Text == steer && block.FindAncestorOfType<SteeredMessageRow>() is not null) &&
                plain.All(block => !block.GetVisualDescendants().OfType<Button>().Any()),
                "authored and steered hosted links remain plain text without an authorized assistant route");
            var literalButton = native.Single(b => AutomationProperties.GetName(b) == exact.Title);
            var colonButton = native.Single(b => AutomationProperties.GetName(b) == decoded.Title);
            Require(native.Single(b => AutomationProperties.GetName(b) == dotted.Title).IsVisible,
                "an unwrapped hosted URL resolves a dotted thread ID");
            var docs = links.Single(b => AutomationProperties.GetName(b) == "Docs");
            Click(window, docs);
            Require(launched.Select(url => url.AbsoluteUri).SequenceEqual(["https://app.t3.codes/docs"]) &&
                vm.ActiveThread?.ThreadId == source.ThreadId, "an ordinary URL still reaches only the capture launcher");
            launched.Clear();

            var clipboard = window.Clipboard!;
            var copy = literalButton.ContextMenu!.Items.OfType<MenuItem>().Single();
            clipboard.SetTextAsync("before hosted copy").GetAwaiter().GetResult();
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(55);
            var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult() ?? "";
            Require(TranscriptMarkdown.TryReadInlineLink(copied, 0, out var token) &&
                NativeThreadLinks.LabelText(token.Label) == exact.Title &&
                token.Destination == "https://app.t3.codes/threads/local/task%253A1",
                "copy preserves the exact one-decode hosted destination rather than a v2 alias");

            var owner = vm.Threads.Single(t => t.ThreadId == source.ThreadId);
            var turn = vm.ActiveTurns.Single();
            vm.Threads.Remove(owner);
            clipboard.SetTextAsync("source revoked").GetAwaiter().GetResult();
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Click(window, literalButton);
            Require(vm.ActiveThread?.ThreadId == source.ThreadId && vm.ActiveTurns.Contains(turn) &&
                literalButton.IsEffectivelyVisible && launched.Count == 0 &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "source revoked",
                "the retained active turn alone cannot authorize a removed source for click or copy");
            vm.Threads.Add(owner with { ProjectId = "other-project" });
            Click(window, literalButton);
            Require(vm.ActiveThread?.ThreadId == source.ThreadId && launched.Count == 0,
                "a replacement source with the same ID and another project is not the owner");
            vm.Threads[vm.Threads.Count - 1] = owner;

            var loaded = vm.Threads.Single(t => t.ThreadId == exact.ThreadId);
            vm.Threads.Remove(loaded);
            Click(window, literalButton);
            Require(vm.ActiveThread?.ThreadId == source.ThreadId && vm.Threads.All(t => t.ThreadId != exact.ThreadId) &&
                launched.Count == 0, "a removed literal cannot load a record, launch HTTP or fall through to a decoded alias");
            vm.Threads.Add(loaded);
            Click(window, literalButton);
            Require(vm.ActiveThread?.ThreadId == exact.ThreadId && launched.Count == 0,
                "a real transcript click decodes exactly once and selects the literal percent ID");
            colonButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(45);
            Require(vm.ActiveThread?.ThreadId == exact.ThreadId && launched.Count == 0,
                "an old source button cannot steal navigation after the conversation changes");
        }
        finally { window.Close(); }
        Console.WriteLine("Hosted thread links: exact local click, stale owner, no alias or browser fallback.");
    }
}
