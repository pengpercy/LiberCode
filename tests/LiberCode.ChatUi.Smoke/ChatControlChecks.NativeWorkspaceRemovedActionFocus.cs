using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkspaceRemovedActionFocus(string route)
    {
        // Frozen workspaceFocus.browser.test.ts:99–123. Each mutation runs on a
        // separate, genuine focusable control, in a mounted native MainWindow.
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-action-focus-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Keep this unsent draft";
        try
        {
            var root = fixture.CreateSubdirectory("project");
            var path = Path.Combine(root.FullName, "source.ts");
            File.WriteAllText(path, "const marker = 'source-match';\n");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:workspace-action-focus", root.FullName);
            var thread = store.CreateThread("workspace-action-focus", "Fixture", "Focus recovery", Selection);
            store.AppendTurn(thread.ThreadId, "One inert prompt", "assistant-marker", Selection);
            var snapshot = store.GetThread(thread.ThreadId)!;
            var inPanel = route == "native-workspace-focus-panel-removed";
            var vm = new MainWindowViewModel(store) { ActiveThread = snapshot, IsRightPanelOpen = inPanel, IsSidebarOpen = true, ComposerText = draft };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                Pump(200);
                var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                Require(input.IsEffectivelyVisible && input.Text == draft, "the main composer has the original unsent draft");

                if (inPanel)
                {
                    vm.SelectInspectorTabCommand.Execute("Files");
                    var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                    var query = panel.FindControl<TextBox>("VisibleContentQuery")!;
                    var submit = panel.FindControl<Button>("FindVisibleContents")!;
                    WaitFor(() => query.IsEffectivelyVisible && vm.VisibleFileTreeNodes.Any(n => n.FullPath == path),
                        "the real Files panel mounted its local search");
                    Own(query);
                    window.KeyTextInput("source-match");
                    WaitFor(() => vm.VisibleContentQuery == "source-match", "the native panel input received the real search query");
                    Click(window, submit);
                    WaitFor(() => !vm.FindVisibleContentsCommand.IsRunning && vm.VisibleContentResults.Count == 1,
                        "the real search produced a focusable result row");
                    var result = panel.GetVisualDescendants().OfType<Button>().Single(b =>
                        b.IsEffectivelyVisible && b.Classes.Contains("visible-content-result"));
                    Own(result);
                    ParkComposerSelection(result);
                    // The result is revoked by an actual search scope change, without a focus event
                    // from the initiating pointer; this reproduces background loss of the focused row.
                    vm.VisibleContentMatchCase = !vm.VisibleContentMatchCase;
                    WaitFor(() => !result.IsAttachedToVisualTree() && vm.VisibleContentResults.Count == 0,
                        "the real Files result was removed while the panel remains open");
                    WaitFor(() => query.IsEffectivelyVisible && query.IsFocused &&
                        ReferenceEquals(window.FocusManager?.GetFocusedElement(), query),
                        "W1020 red panel removed: focus must recover to the active Files search, not leave the panel.");
                }
                else
                {
                    var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                    if (route == "native-workspace-focus-timeline-removed")
                    {
                        string[] labels = ["Reply to this response", "回复这条消息"];
                        WaitFor(() => timeline.GetVisualDescendants().OfType<Button>().Any(b =>
                            b.IsEffectivelyVisible && labels.Contains(AutomationProperties.GetName(b) ?? "", StringComparer.Ordinal)),
                            "the real timeline assistant reply action is mounted");
                        var reply = timeline.GetVisualDescendants().OfType<Button>().Single(b =>
                            b.IsEffectivelyVisible && labels.Contains(AutomationProperties.GetName(b) ?? "", StringComparer.Ordinal));
                        Own(reply);
                        ParkComposerSelection(reply);
                        // Apply a same-conversation snapshot revision, not a conversation switch;
                        // the real timeline reconciles and detaches its previously focused item.
                        vm.ActiveThread = snapshot with { Turns = [] };
                        WaitFor(() => !reply.IsAttachedToVisualTree() && vm.ActiveThread?.ThreadId == thread.ThreadId,
                            "the same-conversation timeline revision removed the focused reply action");
                        WaitFor(() => input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input),
                            "W1020 red timeline removed: focus must recover to the same conversation's composer.");
                    }
                    else
                    {
                        vm.OpenThreadFindCommand.Execute(null);
                        var find = timeline.FindControl<TextBox>("ThreadFindField")!;
                        WaitFor(() => find.IsEffectivelyVisible, "the real timeline find is mounted");
                        Own(find);
                        window.KeyTextInput("assistant-marker");
                        WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches,
                            "timeline Find installs a real match");
                        string[] labels = ["Next match", "下一处匹配"];
                        var next = timeline.GetVisualDescendants().OfType<Button>().Single(b =>
                            b.IsEffectivelyVisible && labels.Contains(AutomationProperties.GetName(b) ?? "", StringComparer.Ordinal));
                        Own(next);
                        ParkComposerSelection(next);
                        if (route == "native-workspace-focus-new-owner")
                        {
                            var search = window.FindControl<WorkspaceSidebar>("Sidebar")!.FindControl<TextBox>("ThreadSearchField")!;
                            WaitFor(() => search.IsEffectivelyVisible && search.IsEffectivelyEnabled && search.Bounds.Width > 0,
                                "the real sidebar search is mounted and usable");
                            var target = Center(search, window);
                            Require(window.InputHitTest(target) is Avalonia.Visual hit &&
                                (ReferenceEquals(hit, search) || search.IsVisualAncestorOf(hit)),
                                "the sidebar search owns the pointer hit point");
                            // Clearing Find disables the old action synchronously. Do not
                            // pump UI between this ownership loss and the new mouse input.
                            vm.ThreadFindQuery = "";
                            Require(next.IsEffectivelyVisible && !next.IsEffectivelyEnabled,
                                "the previously focused timeline command loses eligibility before the next pointer event");
                            window.MouseDown(target, MouseButton.Left);
                            window.MouseUp(target, MouseButton.Left);
                            Require(search.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), search),
                                "the real sidebar pointer focus choice takes effect before deferred recovery");
                            var selectionAfterPointer = (input.CaretIndex, input.SelectionStart, input.SelectionEnd);
                            var pointerFocusTarget = window.FocusManager!.GetFocusedElement();
                            var composerFocusEvents = 0;
                            input.GotFocus += (_, _) => composerFocusEvents++;
                            Require(input.Text == draft && vm.ComposerText == draft,
                                "the sidebar pointer choice itself does not change the unsent draft");
                            Pump(250);
                            var focused = window.FocusManager?.GetFocusedElement();
                            var selectionAfterDrain = (input.CaretIndex, input.SelectionStart, input.SelectionEnd);
                            Console.WriteLine($"W1020 newer focus: sidebar={search.IsFocused}, composer={input.IsFocused}, " +
                                $"composer focus events={composerFocusEvents}, focus={((focused as Control)?.Name ?? focused?.GetType().Name ?? "<none>")}, " +
                                $"selection after pointer={selectionAfterPointer}, after drain={selectionAfterDrain}");
                            Require(search.IsFocused && ReferenceEquals(focused, pointerFocusTarget) &&
                                ReferenceEquals(focused, search) && !input.IsFocused && composerFocusEvents == 0,
                                "deferred timeline recovery must never steal the genuine newer sidebar focus");
                            Require(input.Text == draft && vm.ComposerText == draft &&
                                vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                                "deferred recovery must not modify the draft or persistent conversation");
                            Require(selectionAfterDrain == selectionAfterPointer,
                                "the parked selection after the genuine pointer action must not change during deferred recovery");
                            return;
                        }

                        vm.ThreadFindQuery = "a distinct nonexistent result";
                        WaitFor(() => next.IsEffectivelyVisible && !next.IsEffectivelyEnabled,
                            "a real query change disables the still-mounted timeline action");
                        WaitFor(() => input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input),
                            "W1020 red timeline disabled: focus must recover to the same conversation's composer.");
                    }
                }

                Require(input.Text == draft && vm.ComposerText == draft && input.SelectedText == "this" &&
                    input.CaretIndex == 9 && input.SelectionStart == 5 && input.SelectionEnd == 9 &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                    "focus recovery never changes the draft, parked selection, conversation or persistent timeline");

                void ParkComposerSelection(Control source)
                {
                    // Park only after the genuine source has focus. The TextBox's
                    // ordinary blur policy must not erase a selection before our mutation.
                    input.CaretIndex = 9;
                    input.SelectionStart = 5;
                    input.SelectionEnd = 9;
                    Require(input.CaretIndex == 9 && input.SelectionStart == 5 && input.SelectionEnd == 9 &&
                        input.SelectedText == "this" && source.IsFocused && !input.IsFocused &&
                        ReferenceEquals(window.FocusManager?.GetFocusedElement(), source),
                        "the draft selection is parked while the exact source still owns real focus");
                }

                void Own(Control control)
                {
                    Require(control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focus() && control.IsFocused &&
                        ReferenceEquals(window.FocusManager?.GetFocusedElement(), control),
                        "the real native action owns keyboard focus before invalidation");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
