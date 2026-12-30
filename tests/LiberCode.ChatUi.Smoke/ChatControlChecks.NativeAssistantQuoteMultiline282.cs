using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen assistantTextSelection.test.ts:282. Only explicit passive copy
    // from an already mounted, ordinary local plain multiline reply.
    internal static void NativeAssistantQuoteMultiline282()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless physical selection only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-assistant-quote-282";
        const string quote = "selected\r\n  code 🚀";
        const string visibleQuote = "selected\ncode 🚀";
        const string inserted = "Inserted paragraph.\n";
        const string draft = "Unchanged original ordinary draft";
        const string peerDraft = "Unchanged separate peer draft";
        const string sentinel = "original native quote clipboard";
        var prefix = new string('x', 31);
        var suffix = new string('y', 31);
        var raw = $"{quote} elsewhere\n😀{prefix}{quote}{suffix}🚀";
        var projected = $"{visibleQuote} elsewhere\n😀{prefix}{visibleQuote}{suffix}🚀";
        var rawStart = raw.LastIndexOf(quote, StringComparison.Ordinal);
        var first = projected.LastIndexOf(visibleQuote, StringComparison.Ordinal);
        var last = first + visibleQuote.Length;
        var start = "selected code 🚀 elsewhere 😀".Length + prefix.Length;
        var end = start + "selected code 🚀".Length;
        var expected = new AssistantTextSelector(quote, start, end, prefix, suffix);
        var projectedSelector = expected with { Text = visibleQuote };
        Require(AssistantTextSelector.Capture(raw, rawStart, rawStart + quote.Length) == expected &&
            expected.Find(raw) == (start, end) && expected.Find(inserted + raw) ==
                ("Inserted paragraph. ".Length + start, "Inserted paragraph. ".Length + end),
            "independent exact frozen raw repeated multiline selector and normalized relocated range");

        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("repo");
        var database = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var owner = store.CreateThread(project, "Fixture", "Exact repeated raw quote", Selection);
        var peer = store.CreateThread(project, "Fixture", "Untouched peer", Selection);
        var answer = store.AppendTurn(owner.ThreadId, "Inspect the saved reply", raw, Selection);
        store.AppendTurn(peer.ThreadId, "Peer prompt", "Separate ordinary peer response.", Selection);
        store.WriteComposerDraft(owner.ThreadId, draft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var ownRecord = Exact(observer.GetThread(owner.ThreadId));
        var peerRecord = Exact(observer.GetThread(peer.ThreadId));
        var ownDraft = observer.ReadComposerDraftWriteGuard(owner.ThreadId);
        var otherDraft = observer.ReadComposerDraftWriteGuard(peer.ThreadId);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert fixture disables app/background updates");
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ActiveThread = null;
        vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == owner.ThreadId);
        vm.IsRightPanelOpen = false;
        vm.IsTerminalOpen = false;
        var turn = vm.ActiveTurns.Single(item => item.Record.TurnId == answer.TurnId);
        var main = new MainWindow { Width = 1220, Height = 850, DataContext = vm };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(main, launches.Add);
        try
        {
            main.Show(); main.Activate(); Pump(200);
            var timeline = main.FindControl<MessagesTimeline>("Timeline")!;
            MarkdownBody? body = null;
            FindTextBlock? mounted = null;
            WaitFor(() =>
            {
                body = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.SourceText == raw && ReferenceEquals(candidate.Turn, turn));
                mounted = body?.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Classes.Contains("markdownProse"));
                return main.IsActive && mounted is not null && mounted.Bounds.Height > 0;
            }, "actual exact saved raw source and one native ordinary multiline prose block are mounted");
            var block = mounted ?? throw new InvalidOperationException("Missing actual prose.");
            var rendered = body ?? throw new InvalidOperationException("Missing actual owner body.");
            Require(block.Inlines is { Count: 1 } runs && runs[0] is Run { Text: var text } &&
                text == projected && rendered.GetVisualDescendants().OfType<FindTextBlock>().Count(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Classes.Contains("markdownProse")) == 1 &&
                turn.Record.AssistantMarkdown == raw && Owns() && Durable(),
                "actual plain paragraph projection is exact visible CRLF/indent-normalized text, raw source remains exact");
            var clipboard = main.Clipboard ?? throw new InvalidOperationException("Missing actual native clipboard.");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var from = At(first);
            var to = At(last);
            Require(Hit(from) && Hit(to), "physical endpoints both hit exact current prose, never another visual");
            main.MouseMove(from); main.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            main.MouseMove(to, RawInputModifiers.LeftMouseButton); main.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => block.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), block) &&
                Math.Min(block.SelectionStart, block.SelectionEnd) == first &&
                Math.Max(block.SelectionStart, block.SelectionEnd) == last && block.SelectedText == visibleQuote,
                "actual physical multiline drag selects the exact second occurrence in visible prose");
            Require(Owns() && Durable() && Read() == sentinel,
                "ordinary physical selection does not copy, activate or alter the current owner");
            var copy = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(key => key.Key == Key.C);
            var mods = copy.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            main.KeyPress(Key.C, mods, PhysicalKey.C, null); main.KeyRelease(Key.C, mods, PhysicalKey.C, null);
            WaitFor(() => Read() == visibleQuote, "ordinary physical Copy exports exactly the visible multiline selection");
            Require(Owns() && Durable() && block.SelectedText == visibleQuote,
                "ordinary Copy retains exact selection and untouched source/draft/peer");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var context = At(first + 2);
            Require(Hit(context), "physical right click hits the selected second quote's prose");
            main.MouseMove(context); main.MouseDown(context, MouseButton.Right); main.MouseUp(context, MouseButton.Right);
            WaitFor(() => main.OpenedPopups.Any(popup => popup.Child is ContextMenu { IsOpen: true }),
                "actual physical right click opens native assistant quote menu");
            var menu = main.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(candidate => candidate.IsOpen);
            var item = menu.Items.OfType<MenuItem>().Single(candidate => candidate.Name == "CopyAssistantQuote");
            Require(item.IsEffectivelyVisible && item.IsEnabled && Read() == sentinel &&
                block.SelectedText == visibleQuote && Owns() && Durable(),
                "existing explicitly labeled quote Copy action is enabled on the exact selected current local reply");
            var popupRoot = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Missing native menu root.");
            Point? menuPoint = null;
            WaitFor(() =>
            {
                if (!menu.IsOpen || !item.IsEffectivelyVisible || !item.IsEffectivelyEnabled ||
                    item.Bounds.Width <= 0 || item.Bounds.Height <= 0 ||
                    item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popupRoot) is not { } point ||
                    popupRoot.InputHitTest(point) is not Visual hit ||
                    !(ReferenceEquals(item, hit) || item.IsVisualAncestorOf(hit))) return false;
                menuPoint = point; return true;
            }, "actual mounted native quote menu item owns physical pointer hit");
            Console.WriteLine("Native multiline quote 282 preflight: exact second visible multiline selection, raw CRLF/indent source, physical ordinary copy and current native quote menu intact.");
            var at = menuPoint ?? throw new InvalidOperationException("Missing actual quote menu hit.");
            popupRoot.MouseMove(at); popupRoot.MouseDown(at, MouseButton.Left); popupRoot.MouseUp(at, MouseButton.Left);
            WaitFor(() => !menu.IsOpen && Read() != sentinel && AssistantQuoteLink.Parse(Read()) is not null,
                "explicit physical quote Copy returns a canonical passive local marker");
            var marker = Read() ?? throw new InvalidOperationException("Missing existing native quote marker.");
            var parsed = AssistantQuoteLink.Parse(marker) ?? throw new InvalidOperationException("Missing canonical local marker.");
            Require(parsed.EnvironmentId == "local" && parsed.ThreadId == owner.ThreadId && parsed.MessageId == answer.TurnId &&
                parsed.Serialize() == marker && parsed.Selector.Start == start && parsed.Selector.End == end &&
                parsed.Selector.Prefix == prefix && parsed.Selector.Suffix == suffix &&
                parsed.Selector.Find(raw) == (start, end) && parsed.Selector.Find(inserted + raw) ==
                    ("Inserted paragraph. ".Length + start, "Inserted paragraph. ".Length + end) &&
                Owns() && Durable(), "actual passive marker keeps exact owner, normalized range and context; no navigation or source change");
            Console.WriteLine($"Native multiline quote 282 observed: quote={JsonSerializer.Serialize(parsed.Selector.Text)}, start={parsed.Selector.Start}, end={parsed.Selector.End}.");
            if (parsed.Selector == projectedSelector)
                Console.WriteLine("Native multiline quote 282 actual mismatch: exact second owned quote marker serializes normalized visible LF text without original CRLF and indentation.");
            Require(parsed.Selector == expected && parsed.LocateLocal(owner.ThreadId, answer.TurnId, raw) ==
                (rawStart, rawStart + quote.Length) && parsed.LocateLocal(owner.ThreadId, answer.TurnId, inserted + raw) ==
                (inserted.Length + rawStart, inserted.Length + rawStart + quote.Length),
                "frozen exact physical multiline quote copy preserves original selected CRLF/indent text and matching second occurrence through its canonical local marker");
            Console.WriteLine("Native multiline quote 282 accepted: actual exact selected raw CRLF and indentation, canonical marker/context, shifted matching range and unchanged source/draft.");

            bool Hit(Point point) => main.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(block, hit) || block.IsVisualAncestorOf(hit));
            Point At(int offset)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                return block.TranslatePoint(new Point(block.Padding.Left + caret.Left + .5,
                    block.Padding.Top + caret.Center.Y), main) ?? throw new InvalidOperationException("Detached exact quote block.");
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            bool Owns() => main.IsActive && ReferenceEquals(main.DataContext, vm) &&
                ReferenceEquals(timeline.DataContext, vm) && ReferenceEquals(rendered.Turn, turn) &&
                rendered.SourceText == raw && rendered.IsEffectivelyVisible && block.IsAttachedToVisualTree() &&
                ReferenceEquals(vm.ActiveThread, vm.Threads.Single(item => item.ThreadId == owner.ThreadId)) &&
                ReferenceEquals(vm.ActiveTurns.Single(item => item.Record.TurnId == answer.TurnId), turn) &&
                vm.Providers.Count == 0 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 &&
                vm.SendPromptCommand.ExecutionTask is null && vm.ReplyDraft is null && launches.Count == 0;
            bool Durable() => observer.ListThreads().Count == 2 && Exact(observer.GetThread(owner.ThreadId)) == ownRecord &&
                Exact(observer.GetThread(peer.ThreadId)) == peerRecord &&
                observer.ReadComposerDraftWriteGuard(owner.ThreadId) == ownDraft &&
                observer.ReadComposerDraftWriteGuard(peer.ThreadId) == otherDraft &&
                observer.ReadComposerQueue().Count == 0 && vm.ComposerText == draft && !root.EnumerateFileSystemInfos().Any();
        }
        finally
        {
            main.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string Exact(ThreadRecord? record) => JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
    }
}
