using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native existing linked-sender record, not a real send or provider run.
    // Same local lexical file evidence must not grant a received message an action.
    internal static void NativeAuthoredLinkedSenderFileCode()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-authored-linked-file", raw = "open `src/app.ts`";
        const string text = "const original = 42;\n", sentinel = "Independent original clipboard";
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1", "isolated native fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var source = Path.Combine(checkout.CreateSubdirectory("src").FullName, "app.ts");
        File.WriteAllText(source, text);
        var bytes = File.ReadAllBytes(source);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var sender = store.CreateThread(project, "Fixture", "Linked sender", Selection);
        var ordinary = store.CreateThread(project, "Fixture", "Ordinary owner", Selection);
        var recipient = store.CreateThread(project, "Fixture", "Linked recipient", Selection);
        var file = new InlineFileReference("app.ts", source, null, "", "TS");
        var ordinaryTurn = store.AppendTurn(ordinary.ThreadId, raw, "Inert ordinary fixture reply.", Selection, files: [file]);
        var incoming = store.AppendTurn(recipient.ThreadId, raw, "Inert received fixture reply.", Selection, files: [file],
            execution: new(Selection, null, null, SenderThreadId: sender.ThreadId, SenderTitle: sender.Title));
        foreach (var owner in new[] { sender, ordinary, recipient })
            store.WriteComposerDraft(owner.ThreadId, "Draft:" + owner.Title);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var persisted = observer.GetThread(recipient.ThreadId)!.Turns.Single();
        Require(persisted.TurnId == incoming.TurnId && persisted.UserMessage == raw &&
            persisted.ReferencedFiles.SequenceEqual([file]) && persisted.Execution is { IsAgentWake: false } execution &&
            execution.SenderThreadId == sender.ThreadId && execution.SenderTitle == sender.Title &&
            observer.GetThread(sender.ThreadId) is { Turns.Count: 0 },
            "independent SQLite read verifies real recorded sender provenance and exact same local file evidence");
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(ordinary.ThreadId), IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var requests = new List<string>();
        typeof(MainWindowViewModel).GetProperty("EditorCitationVerifier", hidden)!.SetValue(vm,
            (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)((path, root, roots, token) =>
            {
                requests.Add(path);
                return Task.FromResult<string?>(null);
            }));
        var timeline = new MessagesTimeline { DataContext = vm };
        var panel = new RightPanelTabs { DataContext = vm };
        var layout = new Grid { ColumnDefinitions = new("*,420"), Children = { timeline, panel } };
        Grid.SetColumn(panel, 1);
        var window = new Window { Width = 1280, Height = 740, Content = layout, DataContext = vm };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launched.Add);
        try
        {
            window.Show(); window.Activate(); vm.SelectInspectorTabCommand.Execute("Files");
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var opening = timeline.FindControl<Grid>("ConversationOpening")!;
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            WaitFor(() => Settled(ordinary.ThreadId) && Body(ordinaryTurn.TurnId) is { } block && Pill(block) is { IsEffectivelyEnabled: true, Bounds.Width: > 0, Bounds.Height: > 0 },
                "actual ordinary message same raw text and file evidence has enabled native basename pill");
            var ordinaryControl = Body(ordinaryTurn.TurnId)!;
            Require(ordinaryControl.DataContext is ChatTurnViewModel { IsLive: false, HasThreadSender: false, IsAgentWake: false } ordinaryModel &&
                LexicalGrant(ordinaryModel) && AutomationProperties.GetName(Pill(ordinaryControl)!) == "app.ts" &&
                Unchanged() && vm.OpenFiles.Count == 0 && requests.Count == 0 && launched.Count == 0 && Read() == sentinel,
                "positive ordinary grant binds without verifier, open or clipboard write");
            vm.ActiveThread = store.GetThread(recipient.ThreadId);
            ToggleButton? Disclosure() => timeline.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(control =>
                control.Name == "ThreadSenderDisclosure" && control.IsEffectivelyVisible &&
                control.DataContext is ChatTurnViewModel model && model.Record.TurnId == incoming.TurnId);
            WaitFor(() => Settled(recipient.ThreadId) && Disclosure() is { IsChecked: false, Bounds.Width: > 0, Bounds.Height: > 0 } &&
                Body(incoming.TurnId) is null, "actual linked-sender disclosure initially folds received body");
            var linked = vm.ActiveTurns.Single();
            Require(linked.HasThreadSender && !linked.IsLive && !linked.IsAgentWake &&
                linked.Record.Execution?.SenderThreadId == sender.ThreadId && linked.Record.Execution?.SenderTitle == sender.Title &&
                linked.Record.UserMessage == raw && linked.Record.ReferencedFiles.SequenceEqual([file]) &&
                LexicalGrant(linked) && requests.Count == 0 && vm.OpenFiles.Count == 0 && Unchanged(),
                "actual linked sender otherwise has same valid existing lexical citation grant, with no new file authority");
            Press(Disclosure()!, "physical current linked-sender disclosure");
            WaitFor(() => Settled(recipient.ThreadId) && Disclosure()?.IsChecked == true && Body(incoming.TurnId) is { } body &&
                Pill(body) is { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 }, "actual received authored body unfolds with visible basename pill");
            var received = Body(incoming.TurnId)!;
            var disabled = Pill(received)!;
            Require(ReferenceEquals(received.DataContext, linked) && AutomationProperties.GetName(disabled) == "app.ts" &&
                !disabled.IsEffectivelyEnabled && disabled.ContextMenu is null && requests.Count == 0 && launched.Count == 0 &&
                vm.OpenFiles.Count == 0 && Read() == sentinel && Unchanged(),
                "real linked sender with valid exact recorded path remains inert with no copy/open authority");
            // The existing timeline may still be committing a new headless
            // window's input scene after the fold transition. Settle a real
            // neutral pointer first, then require exact disabled pill geometry.
            NeutralMove(received);
            received.BringIntoView();
            Point? actual = null;
            bool OwnsDisabled(Point point) => Settled(recipient.ThreadId) && Disclosure()?.IsChecked == true &&
                ReferenceEquals(Body(incoming.TurnId), received) && ReferenceEquals(received.DataContext, linked) &&
                ReferenceEquals(Pill(received), disabled) && disabled.IsEffectivelyVisible && !disabled.IsEffectivelyEnabled &&
                disabled.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(disabled), window) &&
                window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, received) || received.IsVisualAncestorOf(hit));
            try
            {
                WaitFor(() =>
                {
                    if (disabled.Bounds is not { Width: > 0, Height: > 0 }) return false;
                    var center = Center(disabled, window);
                    if (!OwnsDisabled(center)) return false;
                    actual = center; return true;
                }, "actual pointer over disabled basename remains on current received message visual");
            }
            catch (InvalidOperationException)
            {
                Console.WriteLine($"native authored linked sender pill diagnostic: bounds={disabled.Bounds}, " +
                    $"center={Center(disabled, window)}, hit={HitChain(window.InputHitTest(Center(disabled, window)) as Visual)}, " +
                    $"scrollHit={scroll.IsHitTestVisible}, opacity={scroll.Opacity}, viewport={scroll.Viewport}, skeleton={opening.IsVisible}");
                throw;
            }
            window.MouseMove(actual!.Value); Pump(80);
            Require(OwnsDisabled(actual.Value), "exact disabled current bubble still owns pointer after move");
            window.MouseDown(actual.Value, MouseButton.Left);
            Require(OwnsDisabled(actual.Value), "exact disabled current bubble still owns physical release point");
            window.MouseUp(actual.Value, MouseButton.Left); Pump(100);
            disabled.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
            Require(!disabled.IsEffectivelyEnabled && requests.Count == 0 && launched.Count == 0 && vm.OpenFiles.Count == 0 &&
                vm.ActiveInspectorFile is null && Read() == sentinel && Unchanged(), "physical and routed disabled click cannot enter file verifier or change clipboard");
            Press(Disclosure()!, "physical fold current received message");
            WaitFor(() => Disclosure()?.IsChecked == false && Body(incoming.TurnId) is null, "actual received message folds again");
            disabled.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(90);
            Require(requests.Count == 0 && launched.Count == 0 && vm.OpenFiles.Count == 0 && Read() == sentinel && Unchanged(),
                "retired hidden linked-sender pill cannot acquire action");
            vm.ActiveThread = store.GetThread(ordinary.ThreadId);
            WaitFor(() => Settled(ordinary.ThreadId) && Body(ordinaryTurn.TurnId) is { } block && Pill(block) is { IsEffectivelyEnabled: true },
                "ordinary peer remount still authorizes only its own existing exact citation");
            Require(requests.Count == 0 && launched.Count == 0 && vm.OpenFiles.Count == 0 && Read() == sentinel && Unchanged(),
                "all original persisted source messages, independent drafts and queue remain exact, no dispatch or actual open");
            Console.WriteLine("native authored linked sender file accepted: actual persisted sender disclosure, exact lexical grant but inert file pill, no verifier or mutation");

            bool Settled(string id) => window.IsActive && window.IsVisible && vm.ActiveThread?.ThreadId == id &&
                scroll.IsHitTestVisible && scroll.Opacity == 1 && scroll.Viewport is { Width: > 0, Height: > 0 } && !opening.IsVisible;
            string HitChain(Visual? visual) => visual is null ? "<none>" :
                string.Join(" > ", visual.GetVisualAncestors().Prepend(visual).Select(item => item.GetType().Name));
            void NeutralMove(Visual target)
            {
                foreach (var neutral in new[] { new Point(3, 3), new Point(10, 10), new Point(20, 10),
                    new Point(window.Bounds.Width - 3, 3), new Point(3, window.Bounds.Height - 3) })
                {
                    if (neutral.X <= 0 || neutral.Y <= 0 || neutral.X >= window.Bounds.Width || neutral.Y >= window.Bounds.Height) continue;
                    if (window.InputHitTest(neutral) is Visual visual &&
                        (ReferenceEquals(visual, target) || target.IsVisualAncestorOf(visual) ||
                            visual.GetVisualAncestors().Prepend(visual).Any(ancestor => ancestor is Button or FindTextBlock ||
                                ancestor is Control control && ToolTip.GetTip(control) is not null))) continue;
                    window.MouseMove(neutral); break;
                }
                Pump(520);
            }
            FindTextBlock? Body(string id) => timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(block =>
                block.Classes.Contains("sentMessageProse") && block.IsEffectivelyVisible && block.ChatPlainText == raw &&
                block.DataContext is ChatTurnViewModel turn && turn.Record.TurnId == id);
            static Button? Pill(FindTextBlock block) => block.Inlines?.OfType<InlineUIContainer>().Select(container => container.Child)
                .OfType<Button>().SingleOrDefault(button => button.Name == "AuthoredRecordedFileCodePill");
            bool LexicalGrant(ChatTurnViewModel turn) =>
                Equals(typeof(MainWindowViewModel).GetMethod("MatchRawEditorCitation", hidden)!.Invoke(vm, [turn, "src/app.ts"]), file) &&
                typeof(MainWindowViewModel).GetMethod("BindLocalEditorCitation", hidden)!.Invoke(vm, [turn, "src/app.ts", file, true]) is not null;
            bool Unchanged() => vm.SideThread is null && File.ReadAllBytes(source).SequenceEqual(bytes) &&
                observer.GetThread(sender.ThreadId) is { Turns.Count: 0 } &&
                observer.GetThread(ordinary.ThreadId)?.Turns is [var original] && original.TurnId == ordinaryTurn.TurnId &&
                original.UserMessage == raw && original.ReferencedFiles.SequenceEqual([file]) &&
                observer.GetThread(recipient.ThreadId)?.Turns is [var receivedTurn] && receivedTurn.TurnId == incoming.TurnId &&
                receivedTurn.UserMessage == raw && receivedTurn.ReferencedFiles.SequenceEqual([file]) &&
                receivedTurn.Execution?.SenderThreadId == sender.ThreadId && receivedTurn.Execution?.SenderTitle == sender.Title &&
                new[] { sender, ordinary, recipient }.All(owner => observer.ReadComposerDraft(owner.ThreadId) == "Draft:" + owner.Title) &&
                observer.ReadComposerQueue().Count == 0;
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Press(Button button, string reason)
            {
                NeutralMove(button);
                button.BringIntoView();
                Point? target = null;
                bool Owns(Point point) => Settled(recipient.ThreadId) && ReferenceEquals(Disclosure(), button) &&
                    button.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return false;
                    foreach (var y in new[] { .5, .25, .75 })
                    foreach (var x in new[] { .5, .25, .75 })
                        if (button.TranslatePoint(new Point(button.Bounds.Width*x, button.Bounds.Height*y), window) is { } point &&
                            Owns(point))
                        { target = point; return true; }
                    return false;
                }, reason);
                window.MouseMove(target!.Value); Pump(80);
                Require(Owns(target.Value), "actual disclosure still owns pointer after move");
                window.MouseDown(target.Value, MouseButton.Left);
                Require(Owns(target.Value), "actual disclosure still owns physical release point");
                window.MouseUp(target.Value, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
