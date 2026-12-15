using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRawCitationDragTripleClick()
    {
        // Frozen ChatMarkdown.browser.test.tsx:718, case db17663f6d6ef6c1.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string relative = "config/app.yaml.example";
        const string line = "The template (config/app.yaml.example) and two docs still say 5 fps.";
        const string raw = "The template (`config/app.yaml.example`) and two docs still say 5 fps.";
        var fixture = Directory.CreateTempSubdirectory("raw-citation-drag-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var root = fixture.CreateSubdirectory("repo").FullName;
            var config = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
            var authorized = Path.Combine(config, "app.yaml.example");
            File.WriteAllText(authorized, "sample");
            var suffixDirectory = Directory.CreateDirectory(Path.Combine(root, "other", "unlisted")).FullName;
            var suffix = Path.Combine(suffixDirectory, "app.yaml.example");
            File.WriteAllText(suffix, "not the requested spelling");
            const string project = "fixture-raw-drag";
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Raw path", Selection);
            store.AppendTurn(thread.ThreadId, "Show the recorded path", raw + "\n\nUnlisted: `unlisted/app.yaml.example`.",
                Selection, files: [new("app.yaml.example", authorized, null, "", "YAML"),
                    new("app.yaml.example", suffix, null, "", "YAML")]);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var turn = vm.ActiveTurns.Single();
            var body = new MarkdownBody { Turn = turn, SourceText = turn.AssistantDisplayMarkdown, OpenChatLinksExternally = true };
            var window = new Window { Width = 1080, Height = 480, Content = body, DataContext = vm };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            var alternate = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var releaseStorage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Show();
            try
            {
                Pump(200);
                var blocks = body.GetVisualDescendants().OfType<FindTextBlock>().Where(x => x.IsEffectivelyVisible).ToArray();
                Require(blocks.Length == 2, "both original Markdown prose paragraphs are mounted");
                var block = blocks[0];
                var initialChip = block.GetVisualDescendants().OfType<InlineFileChip>().SingleOrDefault(x =>
                    x.IsEffectivelyVisible && x.File?.FullPath == authorized) ??
                    throw new InvalidOperationException("the exact recorded raw relative inline-code path is a native file chip");
                var initialButton = initialChip.GetVisualDescendants().OfType<Button>().Single();
                Require(initialButton.IsEffectivelyEnabled && AutomationProperties.GetName(initialButton) == relative &&
                    !blocks[1].GetVisualDescendants().OfType<InlineFileChip>().Any(x => x.IsEffectivelyVisible),
                    "chip presents the literal path, but a recorded suffix alone cannot authorize another relative token");

                // The embedded inline occupies one layout position. Hit the 'n' in 'and',
                // not the control, and observe real headless triple-click input.
                const int adjacentOffset = 14 + 1 + 2 + 1;
                var caret = block.TextLayout.HitTestTextPosition(adjacentOffset);
                var prosePoint = block.TranslatePoint(new Point(block.Padding.Left + caret.Left + 0.5,
                    block.Padding.Top + caret.Center.Y), window)!.Value;
                var proseHit = window.InputHitTest(prosePoint) as Visual;
                Require(proseHit is not null && (proseHit == block || block.IsVisualAncestorOf(proseHit)) &&
                    proseHit != initialButton && !initialButton.IsVisualAncestorOf(proseHit), "the pointer target is adjacent prose, not the chip");
                var clicks = new List<int>();
                block.AddHandler(InputElement.PointerPressedEvent, (_, e) => clicks.Add(e.ClickCount),
                    RoutingStrategies.Tunnel, handledEventsToo: true);
                window.MouseMove(prosePoint);
                for (var i = 0; i < 3; i++)
                {
                    window.MouseDown(prosePoint, MouseButton.Left, RawInputModifiers.None);
                    window.MouseUp(prosePoint, MouseButton.Left, RawInputModifiers.None);
                }
                Pump(65);
                Require(clicks.SequenceEqual([1, 2, 3]) && block.IsFocused,
                    "native input delivered a triple click to adjacent prose");
                var clipboard = window.Clipboard!;
                clipboard.SetTextAsync("before native copy").GetAwaiter().GetResult();
                var copy = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C);
                var modifiers = copy.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifiers, PhysicalKey.C, null);
                Pump(75);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult()?.Trim() == line,
                    "triple click selects and copies the full rendered line, including the complete file chip spelling");

                var attempts = 0;
                var payloadPaths = Array.Empty<string?>();
                var payloadFormats = Array.Empty<DataFormat>();
                var effects = DragDropEffects.None;
                Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> transfer = (_, data, offered) =>
                {
                    attempts++;
                    effects = offered;
                    payloadFormats = data.Formats.ToArray();
                    payloadPaths = data.TryGetFiles()?.Select(file => file.TryGetLocalPath()).ToArray() ?? [];
                    return Task.FromResult(DragDropEffects.Copy);
                };
                var transport = typeof(InlineFileChip).GetProperty("EditorCitationDragTransport", hidden) ??
                    throw new InvalidOperationException("native file drag exposes only the terminal platform transport seam");
                Pump(650); // Start a distinct gesture after the triple-click/copy layout.
                var (dragChip, _, start) = CurrentPointerTarget();
                transport.SetValue(dragChip, transfer);
                var moved = new Point(start.X + 12, start.Y);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(moved, RawInputModifiers.LeftMouseButton);
                for (var i = 0; i < 120 && attempts == 0; i++) Pump(20);
                window.MouseUp(moved, MouseButton.Left, RawInputModifiers.None);
                Pump(110);
                Require(attempts == 1 && effects == DragDropEffects.Copy &&
                    payloadFormats.SequenceEqual([DataFormat.File]) && payloadPaths.SequenceEqual([authorized]) &&
                    vm.OpenFiles.Count == 0 && launches.Count == 0,
                    "one actual pointer drag offers just the exact verified local storage file and never clicks through to navigation");
                var beforeStorage = typeof(InlineFileChip).GetProperty("BeforeEditorCitationDragStorage", hidden);
                Require(beforeStorage is not null, "the native drag has a post-stat, pre-storage verification barrier");
                var waitingForStorage = false;
                var resumedStorage = false;
                async Task HoldStorage()
                {
                    waitingForStorage = true;
                    await releaseStorage.Task;
                    resumedStorage = true;
                }
                Pump(650); // Keep this a new press, not the previous click count.
                var (chip, button, staleStart) = CurrentPointerTarget();
                var staleMove = new Point(staleStart.X + 12, staleStart.Y);
                transport.SetValue(chip, transfer);
                beforeStorage!.SetValue(chip, (Func<Task>)HoldStorage);
                window.MouseMove(staleStart);
                window.MouseDown(staleStart, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(staleMove, RawInputModifiers.LeftMouseButton);
                for (var i = 0; i < 120 && !waitingForStorage; i++) Pump(20);
                Require(waitingForStorage && attempts == 1, "second native drag reached the real post-stat barrier");
                var detached = false;
                chip.DetachedFromVisualTree += (_, _) => detached = true;
                button.DetachedFromVisualTree += (_, _) => detached = true;
                window.DataContext = alternate;
                Pump(75);
                Require(ExactOriginalVisualsRemain() && ReferenceEquals(body.DataContext, alternate) &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && alternate.ActiveThread?.ThreadId == thread.ThreadId &&
                    !alternate.ActiveTurns.Any(otherTurn => ReferenceEquals(otherTurn, turn)),
                    "only the mounted workspace owner changes: original enabled chip, button and exact turn remain attached");
                releaseStorage.TrySetResult();
                for (var i = 0; i < 120 && !resumedStorage; i++) Pump(20);
                Require(resumedStorage, "the stale owner is observed by the actual async drag continuation");
                Pump(95);
                Require(ExactOriginalVisualsRemain(),
                    "cancellation happens with the original chip and button still mounted, not after a rerender detaches them");

                bool ExactOriginalVisualsRemain() => !detached &&
                    ReferenceEquals(TopLevel.GetTopLevel(body), window) &&
                    ReferenceEquals(TopLevel.GetTopLevel(chip), window) &&
                    ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
                    body.IsVisualAncestorOf(chip) && chip.IsVisualAncestorOf(button) &&
                    body.GetVisualDescendants().OfType<InlineFileChip>().Any(x => ReferenceEquals(x, chip)) &&
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    ReferenceEquals(body.Turn, turn) && vm.ActiveTurns.Any(x => ReferenceEquals(x, turn));
                window.MouseUp(staleMove, MouseButton.Left, RawInputModifiers.None);
                Pump(95);
                Require(attempts == 1 && vm.OpenFiles.Count == 0 && alternate.OpenFiles.Count == 0 && launches.Count == 0 &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult()?.Trim() == line &&
                    body.SourceText == turn.AssistantDisplayMarkdown,
                    "rebinding while file verification is pending cannot transfer, navigate, or alter the original line");

                window.DataContext = vm;
                Pump(650); // Reset click count and allow the legitimate route to rebind.
                var restored = body.GetVisualDescendants().OfType<InlineFileChip>()
                    .Single(x => x.IsEffectivelyVisible && x.File?.FullPath == authorized);
                var restoredButton = restored.GetVisualDescendants().OfType<Button>().Single();
                Require(restoredButton.IsEffectivelyEnabled, "restoring the real owner re-enables an ordinary link click");
                Click(window, restoredButton);
                for (var i = 0; i < 120 && vm.ActiveInspectorFile?.FullPath != authorized; i++) Pump(20);
                Require(vm.ActiveInspectorFile?.FullPath == authorized && vm.OpenFiles.Count == 1 &&
                    alternate.OpenFiles.Count == 0 && attempts == 1 && launches.Count == 0,
                    "a later ordinary click still opens the correct local inspector file without starting a drag");
                Console.WriteLine("Raw native file drag and adjacent-prose whole-line triple click passed.");

                (InlineFileChip Chip, Button Button, Point Point) CurrentPointerTarget()
                {
                    for (var i = 0; i < 40; i++)
                    {
                        var current = body.GetVisualDescendants().OfType<InlineFileChip>().SingleOrDefault(x =>
                            x.IsEffectivelyVisible && x.File?.FullPath == authorized &&
                            ReferenceEquals(TopLevel.GetTopLevel(x), window));
                        var currentButton = current?.GetVisualDescendants().OfType<Button>().SingleOrDefault();
                        if (current is not null && currentButton is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } &&
                            ReferenceEquals(TopLevel.GetTopLevel(currentButton), window) &&
                            currentButton.TranslatePoint(new Point(currentButton.Bounds.Width / 2,
                                currentButton.Bounds.Height / 2), window) is { } point &&
                            window.InputHitTest(point) is Visual hit &&
                            (ReferenceEquals(hit, currentButton) || currentButton.IsVisualAncestorOf(hit)))
                            return (current, currentButton, point);
                        Pump(20);
                    }
                    throw new InvalidOperationException("the currently mounted authorized chip owns the new drag's actual pointer hit");
                }
            }
            finally
            {
                releaseStorage.TrySetResult();
                window.Close();
                var close = typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!;
                close.Invoke(alternate, []);
                close.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
