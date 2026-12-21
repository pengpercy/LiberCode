using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using System.Reflection;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 markdownLinks.test.ts L46–53, L103–114 and L153–160.
    private static void T3RenderedMarkdownDestinations()
    {
        const string source = "[first](app/(marketing)/page.tsx#L42-L64) " +
            "[Documentation](https://fixture.invalid/docs/(nested)/more) " +
            "[not referenced](/private/unlisted.ts)";
        var known = new InlineFileReference("page.tsx", "app/(marketing)/page.tsx", null, "", "");
        var vm = new ChatTurnViewModel(new ChatTurnRecord("t3-md", "", source, "Offline", "Offline",
            "", Time, [], [known]));
        var markdown = new MarkdownBody { Turn = vm, SourceText = source, OpenChatLinksExternally = true };
        var window = new Window { Width = 1040, Height = 380, Content = markdown };
        var captured = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, captured.Add);
        window.Show();
        try
        {
            Pump(175);
            var file = markdown.GetVisualDescendants().OfType<InlineFileChip>().Single(chip => chip.IsEffectivelyVisible);
            Require(file.File is { FullPath: "app/(marketing)/page.tsx", LineRange: "L42-L64" },
                "balanced file destination still uses only the authorized structured reference and retains its range");
            var link = markdown.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink") &&
                AutomationProperties.GetName(button) == "Documentation");
            Require(captured.Count == 0, "rendering opens no URL");
            Click(window, link);
            Require(captured.Count == 1 && captured[0].Host == "fixture.invalid" &&
                Uri.UnescapeDataString(captured[0].AbsolutePath) == "/docs/(nested)/more",
                "same intercepted route receives the entire balanced HTTP destination without external traffic");
            var visible = ThreadFind.VisibleMarkdown(source, [known]);
            Require(visible.Contains("Documentation", StringComparison.Ordinal) && visible.Contains("not referenced", StringComparison.Ordinal) &&
                !visible.Contains("nested", StringComparison.Ordinal), "search and rendering agree that the URL is not visible prose");
        }
        finally { window.Close(); }
        T3NativeCodexCitationRoute();
        T3RenderedWindowsPathSpellings();
        NativeCompletedMarkdownReferenceLinks();
        Console.WriteLine("T3 Markdown destinations: rendered balanced paths, safe referenced-file range, and browser route capture.");
    }

    private static void NativeCompletedMarkdownReferenceLinks()
    {
        const string destination = "https://reference.fixture.invalid/private-definition-target";
        const string afterLink = "after-link-needle";
        const string afterDefinition = "after-definition-needle";
        const string visibleFirst = "Begin 😀 Guide " + afterLink + ".";
        const string fenceDefinition = "[fenced-only]: https://fence.fixture.invalid/should-remain-code";
        const string source = "Begin 😀 [Guide][docs] " + afterLink + ".\r\n\r\n" +
            "[docs]: " + destination + "\r\n\r\n" + afterDefinition + "\r\n\r\n" +
            "[Not a fence reference][fenced-only] [Unsafe label][unsafe]\r\n\r\n" +
            "[unsafe]: javascript:blocked-in-fixture\r\n\r\n" +
            "```txt\r\n" + fenceDefinition + "\r\n```";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("reference-links", "Fixture", "Completed reference link", Selection);
        var saved = engine.AppendTurn(thread.ThreadId, "A prior local prompt.", source, Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1100, Height = 790, Content = timeline, DataContext = workspace };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        window.Show();
        window.Activate();
        try
        {
            MarkdownBody? completed = null;
            WaitFor(() => (completed = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.IsEffectivelyVisible && body.SourceText == source &&
                body.Turn is { HasFinalReply: true } owner && owner.Record.TurnId == saved.TurnId)) is not null,
                "the real completed assistant body is mounted with original CRLF Markdown");
            var body = completed!;
            Require(launches.Count == 0 && engine.GetThread(thread.ThreadId)?.Turns.Single().AssistantMarkdown == source,
                "rendering has not opened anything or modified the original completed turn");

            var urls = body.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink")).ToArray();
            Require(urls.Length == 1 && AutomationProperties.GetName(urls[0]) == "Guide",
                "native Markdown reference semantic red: only the safe full reference activates, not hidden definitions, unsafe targets or fenced labels");
            var renderedText = string.Join("\n", body.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible)
                .Select(text => (text.Text ?? "") + string.Concat(text.Inlines?.OfType<Run>().Select(run => run.Text) ?? [])));
            Require(!renderedText.Contains("[docs]:", StringComparison.Ordinal) &&
                !renderedText.Contains(destination, StringComparison.Ordinal) &&
                renderedText.Contains(fenceDefinition, StringComparison.Ordinal),
                "the real body hides its definition while plain fenced definition text remains visible and inert");
            Require(Find(afterLink) is [{ IsUser: false, Occurrence: 0 } linkHit] &&
                linkHit.Offset == visibleFirst.IndexOf(afterLink, StringComparison.Ordinal) &&
                Find(afterDefinition) is [{ IsUser: false, Occurrence: 0 } laterHit] &&
                laterHit.Offset == visibleFirst.Length + 1 && Find("private-definition-target").Length == 0 &&
                Find("should-remain-code") is [{ IsUser: false }],
                "projected UTF-16 offsets account for surrogate characters, shorter reference labels and hidden definition rows");

            Press(urls[0]);
            Require(launches.Select(uri => uri.AbsoluteUri).SequenceEqual([destination]),
                "actual mouse activation sends only the exact safe target to the inert browser recorder");
            var copy = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Content is SymbolIcon { IconKey: "CopyMessageIcon" } &&
                button.GetVisualAncestors().OfType<StackPanel>().Any(parent => parent.Classes.Contains("assistantActions")) &&
                button.DataContext is ChatTurnViewModel owner && owner.Record.TurnId == saved.TurnId);
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync("untouched prior clipboard").GetAwaiter().GetResult();
            Press(copy);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == source,
                "the completed native Copy Message action preserves exact original Markdown, definitions, fences and CRLF");
            Require(launches.Count == 1 && body.SourceText == source &&
                engine.GetThread(thread.ThreadId)?.Turns.Single().AssistantMarkdown == source,
                "selection and copy do not dispatch another URL or rewrite the transcript");
            Console.WriteLine("Native completed Markdown references: exact physical link activation, inert code and unsafe targets, unclobbered raw copy and Find offsets.");

            ThreadFindHit[] Find(string query) => ThreadFind.TranscriptHits(saved.TurnId, "", source,
                [], [], [], [], [], text => text, query, CancellationToken.None, webReferenceLinks: true).ToArray();
            void Press(Button control)
            {
                control.BringIntoView();
                WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                    control.IsArrangeValid && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                    window.InputHitTest(Center(control, window)) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                    "the exact mounted control receives the native pointer gesture");
                Click(window, control);
            }
        }
        finally { window.Close(); }
    }

    private static void T3RenderedWindowsPathSpellings()
    {
        const string authoredPath = @"C:\R&D folder\.t3\shot.png";
        const string copied = @"C\:\proj\\\_\_init\_\_.py and C:\me\.t3\shot.png";
        const string expected = @"C:\proj\__init__.py and C:\me\.t3\shot.png";
        var known = new InlineFileReference("shot.png", authoredPath, null, "", "PNG");
        var linkSource = $"[shot](<{authoredPath}>)";
        var turn = new ChatTurnViewModel(new ChatTurnRecord("windows-path-fixture", "", linkSource, "Offline", "Local", "", Time, [], [known]));
        var link = new MarkdownBody { Turn = turn, SourceText = linkSource, OpenChatLinksExternally = true };
        var prose = new MarkdownBody { SourceText = copied, OpenChatLinksExternally = true };
        var window = new Window { Width = 920, Height = 300, Content = new StackPanel { Children = { link, prose } } };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        window.Show();
        try
        {
            Pump(150);
            var chip = link.GetVisualDescendants().OfType<InlineFileChip>().Single(item => item.IsEffectivelyVisible);
            Require(chip.File?.FullPath == authoredPath, "existing structured Windows chip retains authored separators and ampersand");
            var block = prose.GetVisualDescendants().OfType<FindTextBlock>().Single();
            var rendered = string.Concat(block.Inlines!.OfType<Run>().Select(run => run.Text));
            Require(rendered == expected && ThreadFind.VisibleMarkdown(copied) == expected &&
                browser.Count == 0 && !prose.GetVisualDescendants().OfType<Button>().Any(),
                "copied drive colon decodes once in native rendering and find, but stays inert prose");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 Windows path spellings: existing structured reference, inert copied-prose projection, no file/browser invocation.");
    }

    private static void T3NativeCodexCitationRoute()
    {
        var fixture = Directory.CreateTempSubdirectory("lc-t3-citations-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            var workspaceRoot = fixture.CreateSubdirectory("repo").FullName;
            var allowed = Path.Combine(workspaceRoot, "config");
            var denied = Path.Combine(fixture.FullName, "outside");
            File.WriteAllText(allowed, "controlled local citation\n");
            File.WriteAllText(denied, "outside scope marker\n");
            store.WriteSetting("project.location:citation-fixture", workspaceRoot);
            var thread = store.CreateThread("citation-fixture", "Fixture", "Local citation", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            var url = new Uri(allowed).AbsoluteUri;
            var source = $$"""
                :codex-file-citation{path="{{url}}" line_range_start="7" git_url="https://fixture.invalid/ignored"}
                :codex-file-citation{path="{{denied}}" line_range_start="9"}
                :codex-file-citation{path="unlisted.txt"}
                :codex-file-citation{path="https://fixture.invalid/explicit"}
                """;
            InlineFileReference[] files = [new("config", allowed, null, "", "TXT"), new("outside", denied, null, "", "TXT")];
            var turn = new ChatTurnViewModel(new ChatTurnRecord("citation-test", "", source, "Offline", "Local", "", Time, [], files));
            var markdown = new MarkdownBody { Turn = turn, SourceText = source, OpenChatLinksExternally = true };
            var window = new Window { Width = 760, Height = 375, DataContext = workspace, Content = markdown };
            var browser = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, browser.Add);
            window.Show();
            try
            {
                Pump(200);
                var links = markdown.GetVisualDescendants().OfType<Button>().Where(button => button.Name == "CodexCitationLink").ToArray();
                var positive = links.Single(button => AutomationProperties.GetName(button) == "config:7");
                var negative = links.Single(button => AutomationProperties.GetName(button) == "outside:9");
                Require(positive.IsEnabled && !negative.IsEnabled && browser.Count == 0 &&
                    !markdown.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("chatWebLink")),
                    "known allowed path actionable, known foreign disabled, unlisted/URL citations inert; no browser launch");
                Click(window, positive);
                for (var i = 0; i < 50 && !workspace.InspectorFileText.Contains("controlled local citation", StringComparison.Ordinal); i++) Pump(25);
                Require(workspace.ActiveInspectorFile is { LineRange: "L7" } active && active.FullPath == allowed &&
                    workspace.OpenFiles.Count == 1 && workspace.InspectorFileText.Contains("controlled local citation", StringComparison.Ordinal) && browser.Count == 0,
                    "citation click opens the native Inspector, reads only the approved file and keeps the first cited line");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
