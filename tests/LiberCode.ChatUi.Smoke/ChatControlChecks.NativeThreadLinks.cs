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
    private static void NativeThreadLinksInTranscript()
    {
        var seed = new InMemoryOrchestrationEngine();
        var owner = seed.CreateThread("local-threadfixture", "Fixture", "Source", Selection);
        const string exactTitle = @"[Project] C:\*draft\ [x] &copy;";
        var exact = seed.CreateThread(owner.ProjectId, "Fixture", exactTitle, Selection) with { ThreadId = "provider%3A1" };
        var decoded = seed.CreateThread(owner.ProjectId, "Fixture", "Decoded candidate", Selection) with { ThreadId = "provider:1" };
        var engine = new InMemoryOrchestrationEngine([owner, exact, decoded]);
        const string reply = """
            Read <t3-thread://v1/provider%3A1> and [old](t3-thread://v2/local/provider:1).
            [foreign](t3-thread://v2/there/provider%3A1), <t3-thread://v2/local/missing>, and `<t3-thread://v2/local/provider%3A1>`.

            > > ```md
            >> <t3-thread://v2/local/provider%3A1>
            >>```
            """;
        engine.AppendTurn(owner.ThreadId, "Synthetic thread links", reply, Selection);
        var vm = new MainWindowViewModel(engine) { ActiveThread = engine.GetThread(owner.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 900, Height = 650, Content = timeline, DataContext = vm };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        window.Show();
        try
        {
            Pump(230);
            var buttons = timeline.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Name == "NativeThreadLink" && button.IsEffectivelyVisible && button.IsEnabled).ToArray();
            Require(buttons.Length == 2 && browser.Count == 0,
                "only settled local transcript links resolve, never code, missing, or foreign targets");
            var exactButton = buttons.Single(button => AutomationProperties.GetName(button) == exactTitle);
            Require(buttons.Any(button => AutomationProperties.GetName(button) == decoded.Title),
                "v2 local title is resolved from the current workspace");

            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync("before explicit native link copy").GetAwaiter().GetResult();
            var item = exactButton.ContextMenu!.Items.OfType<MenuItem>().Single();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(80);
            var link = clipboard.TryGetTextAsync().GetAwaiter().GetResult() ?? "";
            Require(TranscriptMarkdown.TryReadInlineLink(link, 0, out var serialized) &&
                NativeThreadLinks.LabelText(serialized.Label) == exactTitle &&
                NativeThreadLinks.Parse(serialized.Destination) == new NativeThreadLink("local", exact.ThreadId),
                "native menu copies an escaped title and the exact local target, not any hosted URL");
            Click(window, exactButton);
            Require(vm.ActiveThread?.ThreadId == exact.ThreadId && browser.Count == 0,
                "actual native click selects the literal candidate via existing conversation navigation, never browser");
            clipboard.SetTextAsync("after source ownership changed").GetAwaiter().GetResult();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(80);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "after source ownership changed",
                "recycled or stale source links cannot export a target after switching conversations");
        }
        finally { window.Close(); }
        Console.WriteLine("Native thread links: actual transcript navigation, literal-first ownership, inert foreign/code targets and clipboard.");
    }
}
