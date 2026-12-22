using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTranscriptSelectionEscape()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-selection-escape";
        const string draft = "Unsent workspace draft";
        const string peerDraft = "Unrelated second draft";
        const string reply = "left quote one; other quote two; left quote two";
        const string sideReply = reply + " in the child";
        const string pendingSide = "Independent side editor draft";
        const string clipboardSentinel = "Selection Escape must not write clipboard.";
        using var fixture = new TempInspectorFindDirectory();
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, fixture.Root.FullName);
        var main = store.CreateThread(project, "Fixture", "Selection owner", Selection);
        var first = store.CreateThread(project, "Fixture", "First marked", Selection);
        var second = store.CreateThread(project, "Fixture", "Second marked", Selection);
        store.AppendTurn(first.ThreadId, "First marked has history", "Inert first reply", Selection);
        store.AppendTurn(second.ThreadId, "Second marked has history", "Inert second reply", Selection);
        var saved = store.AppendTurn(main.ThreadId, "A question with two possible quotes", reply, Selection);
        var child = store.CreateLocalSideChat(main.ThreadId, project, "Exact owned side", Selection,
            main.RuntimeMode, main.InteractionMode)
            ?? throw new InvalidOperationException("The local owned child could not be seeded.");
        var savedSide = store.AppendTurn(child.ThreadId, "Actual side question", sideReply, Selection);
        var reference = store.AppendTurn(main.ThreadId, "Actual native side reference",
            NativeThreadLinks.FormatLocal(child.ThreadId, child.Title)!, Selection);
        store.WriteComposerDraft(main.ThreadId, draft);
        store.WriteComposerDraft(first.ThreadId, peerDraft);

        var vm = new MainWindowViewModel(store)
        {
            ActiveThread = store.GetThread(main.ThreadId), IsSidebarOpen = true, IsRightPanelOpen = false, IsTerminalOpen = false
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1380, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
            clipboard.SetTextAsync(clipboardSentinel).GetAwaiter().GetResult();
            MarkdownBody? OwnedBody() => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.IsEffectivelyVisible && body.SourceText == reply && body.Turn?.Record.TurnId == saved.TurnId);
            WaitFor(() => window.IsActive && OwnedBody() is { Bounds.Width: > 0 } && composer.Text == draft,
                "the native transcript mounts the exact saved assistant text and existing draft");
            var source = OwnedBody()!;
            var block = source.GetVisualDescendants().OfType<FindTextBlock>().Single(x =>
                x.IsEffectivelyVisible && x.Classes.Contains("markdownProse"));

            MarkBoth();
            DragExactQuote(block);
            Console.WriteLine("Native selection Escape preflight: physical paragraph drag selects the exact last quote, with independent batch marks.");
            Pump(280);
            Require(Action() is { } button && HasPhysicalHit(button),
                "W1196 red: physical transcript selection must show the owned copy affordance before Escape");
            Escape();
            Require(Action() is null && MarksRemain() && DataIntact(),
                "first real Escape dismisses the owned main selection action without propagating to sidebar batch or touching stored state");
            Escape();
            Require(Action() is null && MarksCleared() && DataIntact(),
                "a second real Escape with no selection action restores normal sidebar routing");

            MarkBoth();
            DragExactQuote(block);
            WaitFor(() => Action() is { } next && HasPhysicalHit(next), "another actual drag re-arms the native selection action");
            // The frozen DOM test dispatches from outside while the action
            // is already visible. A real focus transfer may itself dismiss
            // selection, so exercise the genuine native route independently.
            var outsideFirst = OutsideEscape();
            Require(outsideFirst.Handled && Action() is null && MarksRemain() && block.IsFocused && DataIntact(),
                "Escape routed from an outside editor dismisses the visible owned action without reaching the sidebar");
            _ = OutsideEscape();
            Require(Action() is null && MarksCleared() && block.IsFocused && DataIntact(),
                "the second outside-source Escape is available to the normal window/sidebar route");

            var link = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Name == "NativeThreadLink" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                AutomationProperties.GetName(button) == child.Title);
            Require(HasPhysicalHit(link), "exact owned side link is visible and physically actionable");
            Click(window, link);
            Grid? SidePane() => window.GetVisualDescendants().OfType<Grid>().SingleOrDefault(grid =>
                grid.Name == "SideChat" && grid.IsEffectivelyVisible);
            MarkdownBody? SideBody() => SidePane()?.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.IsEffectivelyVisible && body.SourceText == sideReply && body.Bounds.Width > 0);
            WaitFor(() => vm.IsRightPanelOpen && vm.IsSideThreadTab && vm.SideThread?.ThreadId == child.ThreadId &&
                SideBody() is not null, "actual native side reference opened the exact saved child transcript");
            var pane = SidePane()!;
            var sideEditor = pane.GetVisualDescendants().OfType<TextBox>().Single(input =>
                input.Name == "SideReplyInput" && input.IsEffectivelyVisible);
            Require(sideEditor.Focus() || sideEditor.IsFocused, "the actual side editor accepts focus");
            window.KeyTextInput(pendingSide);
            WaitFor(() => vm.SideReply == pendingSide && sideEditor.Text == pendingSide,
                "the real side editor holds its own actual unsent input");
            var sideBlock = SideBody()!.GetVisualDescendants().OfType<FindTextBlock>().Single(x =>
                x.IsEffectivelyVisible && x.Classes.Contains("markdownProse"));
            var sideEscapes = new List<bool>();
            window.AddHandler(InputElement.KeyDownEvent, (_, args) =>
            {
                if (args.Key == Key.Escape && args.Source is Visual origin && pane.IsVisualAncestorOf(origin))
                    sideEscapes.Add(args.Handled);
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            DragExactQuote(sideBlock);
            WaitFor(() => Action() is { } sideAction && HasPhysicalHit(sideAction),
                "a real mouse drag in the exact local child shows the same concrete selection action");
            Escape();
            Require(Action() is null && sideEscapes.All(handled => handled) && SideDataIntact(),
                "first physical Escape in the actual side pane does not bubble as unhandled or touch either draft");
            Escape();
            Require(Action() is null && sideEscapes.Count(handled => !handled) == 1 && SideDataIntact(),
                "second physical Escape bubbles unclaimed from the actual side pane while keeping parent and child unchanged");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == clipboardSentinel,
                "dismissal does not copy or change the clipboard");
            // A distinct first occurrence is a new drag, not another click
            // in the native multi-click interval at the last occurrence.
            DragExactQuote(sideBlock, start: 5);
            WaitFor(() => Action() is { } copyButton && HasPhysicalHit(copyButton),
                "a fresh real child selection exposes an actionable Copy button");
            Click(window, Action()!);
            WaitFor(() => Action() is null && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "quote",
                "clicking the actual affordance writes only the owned selected text and retires it");
            Require(SideDataIntact(), "copying the visible child selection never mutates the transcript or draft");
            Console.WriteLine("Native selection Escape accepted: visible main and side actions claim first Escape only, including an outside-source route.");

            void MarkBoth()
            {
                vm.ToggleThreadSelection(first);
                vm.ToggleThreadSelection(second);
                WaitFor(MarksRemain, "two real independent sidebar rows are marked in the same window");
            }

            void DragExactQuote(FindTextBlock text, int start = 38)
            {
                Require((ReferenceEquals(text, block) && ReferenceEquals(OwnedBody(), source)) ||
                    (SideBody() is { } childBody && childBody.IsVisualAncestorOf(text)),
                    "physical selection still belongs to its exact current mounted transcript");
                var from = At(text, start);
                var to = At(text, start + 5);
                Require(window.InputHitTest(from) is Visual hit &&
                    (ReferenceEquals(hit, text) || text.IsVisualAncestorOf(hit)), "the saved assistant paragraph owns the pointer start");
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                WaitFor(() => text.IsFocused && text.SelectionStart == start && text.SelectedText == "quote",
                    "actual native drag isolated the intended quote rather than a whole reply");
            }

            Point At(FindTextBlock text, int index)
            {
                var caret = text.TextLayout.HitTestTextPosition(index);
                return text.TranslatePoint(new Point(text.Padding.Left + caret.Left + .5,
                    text.Padding.Top + caret.Center.Y), window)
                    ?? throw new InvalidOperationException("The owned quote lacks a physical target.");
            }

            Button? Action() => window.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                x.Name == "TranscriptSelectionCopy" && x.IsEffectivelyVisible &&
                x.IsEffectivelyEnabled && x.Bounds.Width > 0 && x.Bounds.Height > 0);
            bool HasPhysicalHit(Button button) => window.InputHitTest(Center(button, window)) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));
            bool DataIntact() => vm.ActiveThread?.ThreadId == main.ThreadId && vm.ComposerText == draft &&
                reader.GetThread(main.ThreadId)?.Turns is { Count: 2 } turns &&
                turns[0].TurnId == saved.TurnId && turns[0].AssistantMarkdown == reply &&
                turns[1].TurnId == reference.TurnId && turns[1].AssistantMarkdown == reference.AssistantMarkdown &&
                reader.GetThread(child.ThreadId)?.Turns.SingleOrDefault() is { } childTurn &&
                childTurn.TurnId == savedSide.TurnId && childTurn.AssistantMarkdown == sideReply &&
                reader.ReadComposerDraftState(main.ThreadId) is { ReplyTurnId: null } currentDraft &&
                currentDraft.Body == draft && reader.ReadComposerDraft(first.ThreadId) == peerDraft &&
                reader.ReadComposerQueue().Count == 0;

            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            bool MarksRemain() => vm.IsBatchSelection &&
                vm.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet().SetEquals([first.ThreadId, second.ThreadId]) &&
                Row(first.ThreadId)?.Classes.Contains("batch") == true && Row(second.ThreadId)?.Classes.Contains("batch") == true;
            bool MarksCleared() => !vm.IsBatchSelection && !vm.SelectedThreads.Any() &&
                Row(first.ThreadId)?.Classes.Contains("batch") == false && Row(second.ThreadId)?.Classes.Contains("batch") == false;

            bool SideDataIntact() => DataIntact() && vm.IsRightPanelOpen && vm.IsSideThreadTab &&
                vm.SideThread?.ThreadId == child.ThreadId && vm.SideReply == pendingSide && sideEditor.Text == pendingSide;

            KeyEventArgs OutsideEscape()
            {
                var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = composer,
                    Key = Key.Escape, PhysicalKey = PhysicalKey.Escape };
                composer.RaiseEvent(args);
                Pump(120);
                return args;
            }

            void Escape()
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
