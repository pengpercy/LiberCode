using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen MessagesTimeline.browser.test.tsx:694–737, exact compact spelling
    // and body size, not the React profiler or the full 80-row benchmark.
    internal static async Task NativeInlineMarkdownDisclosure()
    {
        const string opening = "<details><summary>Reply 0</summary>";
        const string closing = "</details>";
        const string small = "Second independent body";
        var longBody = string.Concat(Enumerable.Repeat("compact ", 2250));
        var source = "Previous paragraph.\n\n" + opening + longBody + closing +
            "\n\n" + opening + small + closing + "\n\nAfter paragraph.";
        // Measure the actual article, not the ScrollViewer's viewport-sized
        // stretch allocation when the article is shorter than the viewport.
        var markdown = new MarkdownBody { SourceText = source, OpenChatLinksExternally = true, VerticalAlignment = VerticalAlignment.Top };
        var scroll = new ScrollViewer { Content = markdown };
        var window = new Window { Width = 850, Height = 570, Content = scroll };
        var openedUris = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, openedUris.Add);
        window.Show();
        window.Activate();
        try
        {
            WaitFor(() => markdown.IsEffectivelyVisible && markdown.Bounds.Width > 300 && markdown.Bounds.Height > 0 &&
                markdown.SourceText == source && (Headers(markdown).Length > 0 || TextBlocks(markdown).Any()),
                "the actual native Markdown source and measured content are mounted");
            var headers = Headers(markdown);
            Console.WriteLine($"native inline details preflight: exact frozen 18000-character one-line source is mounted; articleHeight={markdown.Bounds.Height:F1}");
            if (headers.Length == 0 && TextBlocks(markdown).Any(text =>
                    Displayed(text).Contains(opening, StringComparison.Ordinal) &&
                    Displayed(text).Contains("compact compact compact", StringComparison.Ordinal)) &&
                markdown.Bounds.Height > scroll.Viewport.Height + 100)
                Console.WriteLine("native inline details old outcome: raw details and long body are visible without any disclosure");
            Require(headers.Length == 2 && headers.All(header => AutomationProperties.GetName(header) == "Reply 0"),
                "native inline details red: the two exact plain one-line details must become independent native disclosure headers");
            var first = headers[0];
            var second = headers[1];
            Require(Visible("Previous paragraph.") && Visible("After paragraph.") &&
                !Visible(longBody.TrimEnd()) && !Visible(small) &&
                first.IsChecked == false && second.IsChecked == false,
                "both original compact bodies are initially collapsed and the surrounding prose is preserved");
            // The first render can precede template layout; wait for both
            // concrete hit targets before taking the collapsed measurement.
            try
            {
                WaitFor(() => markdown.Bounds.Height < scroll.Viewport.Height && Hit(first) is not null && Hit(second) is not null,
                    "both same-name disclosure headers are physically accessible in the compact viewport");
            }
            finally
            {
                var firstHit = Hit(first, diagnostics: true) is not null;
                var secondHit = Hit(second, diagnostics: true) is not null;
                Console.WriteLine($"native inline details compact geometry: articleHeight={markdown.Bounds.Height:F1}; viewportHeight={scroll.Viewport.Height:F1}; firstHit={firstHit}; secondHit={secondHit}");
            }
            var collapsedHeight = markdown.Bounds.Height;
            Require(collapsedHeight < scroll.Viewport.Height && Hit(first) is not null && Hit(second) is not null,
                "both same-name disclosure headers are physically accessible in the compact viewport");
            Press(first, "the exact first summary owns the actual expansion click");
            WaitFor(() => first.IsChecked == true && Visible(longBody.TrimEnd()) &&
                markdown.Bounds.Height > collapsedHeight + 100,
                "the exact original compact body is actually rendered after expansion, increasing measured native height");
            Require(second.IsChecked == false && !Visible(small) && markdown.SourceText == source && openedUris.Count == 0,
                "opening the first summary never opens an identical neighbor or alters the raw source");
            Press(first, "the same exact summary owns the actual collapse click");
            WaitFor(() => first.IsChecked == false && !Visible(longBody.TrimEnd()) &&
                Math.Abs(markdown.Bounds.Height - collapsedHeight) <= 2, "collapsing removes the measured long body again");
            Press(second, "the second identical-named summary owns its distinct physical click");
            Require(second.IsChecked == true && Visible(small) && first.IsChecked == false &&
                !Visible(longBody.TrimEnd()) && openedUris.Count == 0, "the second header opens only its own literal prose");
            Press(second, "the same second summary closes through its own actual pointer");
            WaitFor(() => second.IsChecked == false && !Visible(small), "the second body is once again collapsed");

            const string negative = """
                <details open><summary>Raw Attribute</summary>Unsupported attribute source</details>

                <details><summary>Raw HTML</summary><script>INERT_SOURCE</script></details>

                ```text
                <details><summary>Fenced source</summary>Keep literal</details>
                ```
                """;
            // Mount a second real document to check safety without mixing its
            // behavior with the valid compact-fold scroll measurements.
            var negativeView = new MarkdownBody { SourceText = negative, OpenChatLinksExternally = true };
            scroll.Content = negativeView;
            WaitFor(() => negativeView.Bounds.Width > 0 && TextBlocks(negativeView).Any(), "negative native source mounts");
            Require(Headers(negativeView).Length == 0 &&
                TextBlocks(negativeView).Any(text => Displayed(text).Contains("Unsupported attribute source", StringComparison.Ordinal)) &&
                TextBlocks(negativeView).Any(text => Displayed(text).Contains("INERT_SOURCE", StringComparison.Ordinal)) &&
                TextBlocks(negativeView).Any(text => Displayed(text).Contains("<details><summary>Fenced source</summary>", StringComparison.Ordinal)) &&
                openedUris.Count == 0,
                "unsupported attributes, raw HTML and fenced details stay inert source, not native disclosure controls");

            // Verify the actual completed-assistant copy entry point, not a
            // renderer's source property alone. The provider never runs.
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("inline-details-fixture", "Fixture", "Compact historical reply", Selection);
            var reply = engine.AppendTurn(thread.ThreadId, "Stored prompt", source, Selection);
            var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
            var owner = workspace.ActiveTurns.Single(turn => turn.Record.TurnId == reply.TurnId);
            var timeline = new MessagesTimeline { DataContext = workspace };
            window.Content = timeline;
            window.Width = 1060;
            window.Height = 740;
            MarkdownBody? rendered = null;
            WaitFor(() => (rendered = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.IsEffectivelyVisible && body.Name == "SettledAssistantMessage" &&
                ReferenceEquals(body.Turn, owner) && body.SourceText == source)) is not null &&
                Headers(rendered).Length == 2 && Headers(rendered).All(header => header.IsChecked == false),
                "the genuine completed historical reply uses the same collapsed inline disclosure projection");
            window.MouseMove(Center(rendered!, window));
            Pump(100);
            Button? copy = null;
            WaitFor(() => (copy = timeline.GetVisualDescendants().OfType<StackPanel>()
                .Where(panel => panel.IsEffectivelyVisible && panel.Classes.Contains("assistantActions") && ReferenceEquals(panel.DataContext, owner))
                .SelectMany(panel => panel.GetVisualDescendants().OfType<Button>())
                .SingleOrDefault(button => button.IsEffectivelyVisible && button.Content is SymbolIcon { IconKey: "CopyMessageIcon" })) is not null &&
                Hit(copy) is not null, "the actual completed assistant copy action owns a real pointer hit");
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("before exact literal source copy");
            Press(copy!, "physical copy of the completed assistant row");
            Require(await clipboard.TryGetTextAsync() == source && owner.Record.AssistantMarkdown == source &&
                Headers(rendered!).All(header => header.IsChecked == false) && openedUris.Count == 0,
                "copying the settled assistant reply preserves exact original details markup and hidden body, with no external action");
            Console.WriteLine("native inline details accepted: compact history folds without losing original literal copy or inert negative markup");

            bool Visible(string value) => TextBlocks(markdown).Any(text => Displayed(text) == value);
            Point? Hit(Button? button, bool diagnostics = false)
            {
                if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Width: > 0, Bounds.Height: > 0 } ||
                    !ReferenceEquals(TopLevel.GetTopLevel(button), window))
                {
                    if (diagnostics) Console.WriteLine($"native inline details hit preflight: unavailable button bounds={button?.Bounds}; visible={button?.IsEffectivelyVisible}; enabled={button?.IsEffectivelyEnabled}");
                    return null;
                }

                // Sample the actual live visual label/chevron (or copy icon),
                // then the button itself. A transparent ghost header's center
                // may land between painted content. No guessed window points.
                var visuals = button.GetVisualDescendants()
                    .Where(visual => visual is TextBlock or SymbolIcon)
                    .Take(12).Append(button);
                foreach (var target in visuals)
                {
                    if (!target.IsEffectivelyVisible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0) continue;
                    foreach (var x in new[] { .5, .25, .75 })
                    foreach (var y in new[] { .5, .25, .75 })
                    {
                        var point = target.TranslatePoint(new Point(target.Bounds.Width * x, target.Bounds.Height * y), window);
                        if (point is not { } p) continue;
                        // Reject transformed points outside the actual header;
                        // only a genuine hit on this exact owned button counts.
                        var local = window.TranslatePoint(p, button);
                        if (local is not { } q || !new Rect(button.Bounds.Size).Contains(q)) continue;
                        var visual = window.InputHitTest(p) as Visual;
                        var owned = visual is not null && (ReferenceEquals(button, visual) || button.IsVisualAncestorOf(visual));
                        if (diagnostics)
                            Console.WriteLine($"native inline details hit sample: button={AutomationProperties.GetName(button)}; target={target.GetType().Name}; bounds={target.Bounds}; point={p}; actual={visual?.GetType().Name ?? "none"}; owned={owned}");
                        if (owned) return p;
                    }
                }
                return null;
            }
            void Press(Button button, string reason)
            {
                try { WaitFor(() => Hit(button) is not null, reason); }
                catch { _ = Hit(button, diagnostics: true); throw; }
                var point = Hit(button)!.Value;
                window.MouseMove(point);
                Pump(30);
                var afterHover = Hit(button);
                if (afterHover is null) _ = Hit(button, diagnostics: true);
                Require(afterHover is not null, reason);
                point = afterHover!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(160);
            }
        }
        finally { window.Close(); }

        static ToggleButton[] Headers(MarkdownBody body) => body.GetVisualDescendants().OfType<ToggleButton>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("markdownDisclosureToggle")).ToArray();
        static IEnumerable<FindTextBlock> TextBlocks(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Bounds.Height > 0);
        static string Displayed(FindTextBlock text) => text.Inlines?.Text ?? text.Text ?? "";
    }
}
