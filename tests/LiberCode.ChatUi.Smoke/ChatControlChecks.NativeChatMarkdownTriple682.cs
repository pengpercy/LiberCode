using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ChatMarkdown.browser.test.tsx:682: same visible labels and
    // four adjacent-prose physical triple-clicks. The only substitution is
    // the disposable, exactly recorded local absolute file destination.
    // Neither link is activated; the web icon is the existing inert glyph.
    internal static void NativeChatMarkdownTriple682()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native selection fixture");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-frozen-triple-682";
        const string docsLine = "Before docs after words";
        const string fileLine = "Before App.tsx after words";
        const string peerLine = "Independent untouched peer paragraph";
        const string draft = "Untouched original draft";
        const string peerDraft = "Untouched peer draft";
        const string sentinel = "native clipboard before explicit triple-click copy";
        const string code = "export const fixture = 1;\n";
        var fixture = Directory.CreateTempSubdirectory("native-triple-682-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var root = fixture.CreateSubdirectory("repo").FullName;
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "src")).FullName, "App.tsx");
            File.WriteAllText(file, code);
            var fileBytes = File.ReadAllBytes(file);
            var fileTime = File.GetLastWriteTimeUtc(file);
            var raw = $"Before [docs](https://example.com/docs) after words\n\nBefore [App.tsx]({file}) after words";
            store.WriteSetting("project.location:" + project, root);
            var owner = store.CreateThread(project, "Fixture", "Exact frozen adjacent selection", Selection);
            var peer = store.CreateThread(project, "Fixture", "Distinct peer", Selection);
            var saved = store.AppendTurn(owner.ThreadId, "Show the recorded labels", raw, Selection,
                files: [new("App.tsx", file, null, "", "TSX")]);
            store.AppendTurn(peer.ThreadId, "Peer prompt", peerLine, Selection);
            store.WriteComposerDraft(owner.ThreadId, draft);
            store.WriteComposerDraft(peer.ThreadId, peerDraft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "store.db"));
            var ownerRecord = Exact(observer.GetThread(owner.ThreadId)!);
            var peerRecord = Exact(observer.GetThread(peer.ThreadId)!);
            var ownerDraft = observer.ReadComposerDraftWriteGuard(owner.ThreadId);
            var otherDraft = observer.ReadComposerDraftWriteGuard(peer.ThreadId);
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == owner.ThreadId);
            var turn = vm.ActiveTurns.Single(row => row.Record.TurnId == saved.TurnId);
            var body = new MarkdownBody { Turn = turn, SourceText = turn.AssistantDisplayMarkdown,
                OpenChatLinksExternally = true, DataContext = turn };
            var main = window = new Window { Width = 1080, Height = 480, Content = body, DataContext = vm };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(main, launches.Add);
            main.Show(); main.Activate(); Pump(250);
            var clipboard = main.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
            var copy = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C);
            var modifiers = copy.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            var blocks = body.GetVisualDescendants().OfType<FindTextBlock>().Where(x =>
                x.IsEffectivelyVisible && x.Classes.Contains("markdownProse")).ToArray();
            Require(blocks.Length == 2 && Owns() && Durable(),
                "both exact ordinary mounted frozen paragraphs and immutable source/drafts");
            var docs = blocks[0].GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink"));
            var chip = blocks[1].GetVisualDescendants().OfType<InlineFileChip>().Single(control =>
                control.IsEffectivelyVisible && control.File?.FullPath == file);
            var codeButton = chip.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible);
            Require(AutomationProperties.GetName(docs) == "docs" && Equals(ToolTip.GetTip(docs), "https://example.com/docs") &&
                docs.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "docs" && text.IsEffectivelyVisible) &&
                codeButton.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "App.tsx" && text.IsEffectivelyVisible) &&
                chip.File is { FileName: "App.tsx", LineRange: null, Column: null } &&
                blocks.All(block => block.Inlines is { Count: 3 } inlines && inlines[0] is Run { Text: "Before " } &&
                    inlines[1] is InlineUIContainer && inlines[2] is Run { Text: " after words" } &&
                    block.TextLayout.TextLines.Count == 1) &&
                launches.Count == 0 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
                "each actual single layout line is exact prose, one ordinary embedded label, then exact prose; zero link activation");
            Console.WriteLine("Native frozen triple 682 preflight: ordinary mounted docs and recorded App.tsx labels in exact two lines, actual local owner and durable source intact.");

            var observed = new List<(int Row, int Word, int Start, int End, string? Copy)>();
            for (var row = 0; row < 2; row++)
            {
                var block = blocks[row];
                var link = row == 0 ? docs : codeButton;
                var clicks = new List<int>();
                block.AddHandler(InputElement.PointerPressedEvent, (_, e) => clicks.Add(e.ClickCount),
                    RoutingStrategies.Tunnel, handledEventsToo: true);
                // Native layout: Before (7 UTF-16 positions), one embedded
                // label slot, space then after. Hit inside each prose word.
                foreach (var word in new[] { 3, 11 })
                {
                    Pump(700);
                    clicks.Clear();
                    var caret = block.TextLayout.HitTestTextPosition(word);
                    var point = block.TranslatePoint(new Point(block.Padding.Left + caret.Left + .5,
                        block.Padding.Top + caret.Center.Y), main) ?? throw new InvalidOperationException("Detached prose.");
                    var hit = main.InputHitTest(point) as Visual;
                    Require(hit is not null && (ReferenceEquals(hit, block) || block.IsVisualAncestorOf(hit)) &&
                        !ReferenceEquals(hit, link) && !link.IsVisualAncestorOf(hit) && Owns() && Durable(),
                        "actual exact adjacent prose hit, never the embedded link");
                    clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                    main.MouseMove(point);
                    for (var click = 0; click < 3; click++)
                    {
                        main.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                        main.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                    }
                    Pump(80);
                    Require(clicks.SequenceEqual([1, 2, 3]) && block.IsFocused &&
                        ReferenceEquals(main.FocusManager?.GetFocusedElement(), block) && Owns() && Durable() &&
                        clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                        "real physical triple-click belongs to this prose row, not activation or clipboard write");
                    var first = Math.Min(block.SelectionStart, block.SelectionEnd);
                    var last = Math.Max(block.SelectionStart, block.SelectionEnd);
                    main.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
                    main.KeyRelease(Key.C, modifiers, PhysicalKey.C, null); Pump(90);
                    var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                    Require(Owns() && Durable() && launches.Count == 0 && vm.ActiveInspectorFile is null &&
                        vm.OpenFiles.Count == 0, "physical Ctrl+C retains same owner, no link activation and no file or draft mutation");
                    observed.Add((row, word, first, last, copied));
                }
            }
            Require(observed.Count == 4 && Owns() && Durable(), "all four exact physical gestures executed");
            var expected = new[] { docsLine, fileLine };
            foreach (var value in observed)
                Console.WriteLine($"Native frozen triple 682 observed row={value.Row}, word={value.Word}, selection={value.Start}:{value.End}, copy={JsonSerializer.Serialize(value.Copy)}");
            var mismatch = observed.Any(value => value.Start != 0 || value.End != 20 || value.Copy != expected[value.Row]);
            // Retire the selected owner through the real VM/visual replacement,
            // then a fresh physical single click and Copy on ordinary peer prose.
            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == peer.ThreadId);
            var peerTurn = vm.ActiveTurns.Single();
            var peerBody = new MarkdownBody { Turn = peerTurn, SourceText = peerTurn.AssistantDisplayMarkdown,
                OpenChatLinksExternally = true, DataContext = peerTurn };
            main.Content = peerBody;
            Pump(700);
            var peerBlock = peerBody.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(block => block.IsEffectivelyVisible && block.Classes.Contains("markdownProse"));
            var peerCaret = peerBlock.TextLayout.HitTestTextPosition(3);
            var peerPoint = peerBlock.TranslatePoint(new Point(peerBlock.Padding.Left + peerCaret.Left + .5,
                peerBlock.Padding.Top + peerCaret.Center.Y), main) ?? throw new InvalidOperationException("Detached peer.");
            Require(main.InputHitTest(peerPoint) is Visual peerHit &&
                (ReferenceEquals(peerHit, peerBlock) || peerBlock.IsVisualAncestorOf(peerHit)) &&
                ReferenceEquals(vm.ActiveThread, vm.Threads.Single(row => row.ThreadId == peer.ThreadId)) &&
                peerBody.SourceText == peerLine && !body.IsAttachedToVisualTree(),
                "actual independently mounted peer owner retires the original selected paragraph");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            main.MouseMove(peerPoint); main.MouseDown(peerPoint, MouseButton.Left); main.MouseUp(peerPoint, MouseButton.Left); Pump(80);
            main.KeyPress(Key.C, modifiers, PhysicalKey.C, null); main.KeyRelease(Key.C, modifiers, PhysicalKey.C, null); Pump(80);
            Require(peerBlock.IsFocused && peerBlock.SelectionStart == peerBlock.SelectionEnd &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && launches.Count == 0 &&
                vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 && Durable(),
                "actual peer single caret cannot copy retired selection; immutable files, drafts and queue");
            Console.WriteLine("Native frozen triple 682 physical controls: all four genuine prose triple-click and clipboard gestures, retired peer and zero link activation.");
            if (mismatch)
                Console.WriteLine("Native frozen triple 682 actual mismatch: at least one exact adjacent-prose triple-click does not select and copy the entire mounted ordinary link or file-chip line.");
            Require(!mismatch, "native frozen triple 682 red: both adjacent prose words on both exact paragraphs select and copy the whole line");
            Console.WriteLine("Native frozen triple 682 accepted: four exact physical whole-line selections and copies, ordinary docs and App.tsx labels, zero link activation and durable owner intact.");

            bool Owns() => main.IsActive && ReferenceEquals(main.Content, body) && body.IsEffectivelyVisible &&
                ReferenceEquals(body.DataContext, turn) && ReferenceEquals(body.Turn, turn) && body.SourceText == raw &&
                ReferenceEquals(vm.ActiveThread, vm.Threads.Single(row => row.ThreadId == owner.ThreadId)) &&
                ReferenceEquals(vm.ActiveTurns.Single(row => row.Record.TurnId == saved.TurnId), turn) &&
                vm.Providers.Count == 0;
            bool Durable() => observer.GetThread(owner.ThreadId) is { } own && Exact(own) == ownerRecord &&
                observer.GetThread(peer.ThreadId) is { } other && Exact(other) == peerRecord &&
                observer.ReadComposerDraftWriteGuard(owner.ThreadId) == ownerDraft &&
                observer.ReadComposerDraftWriteGuard(peer.ThreadId) == otherDraft &&
                observer.ReadComposerQueue().Count == 0 && File.ReadAllBytes(file).SequenceEqual(fileBytes) &&
                File.GetLastWriteTimeUtc(file) == fileTime;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }
        static string Exact(ThreadRecord thread) => JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
    }
}
