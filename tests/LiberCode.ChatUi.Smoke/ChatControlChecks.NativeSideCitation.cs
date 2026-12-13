using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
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
    internal static void NativeSideCitation()
    {
        // assistantCitationNavigation.test.ts:70: the native local conversation reference
        // identifies a thread only, not a user-authored quote or a nested message anchor.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string original = "keep the parent draft";
        const string answer = "A settled reply in the side pane";
        const string pending = "keep the unsent side reply";
        var root = Directory.CreateTempSubdirectory("lc-side-citation-");
        try
        {
            var database = Path.Combine(root.FullName, "local.sqlite");
            using var seed = new SqliteOrchestrationEngine(database);
            seed.WriteSetting("project.location:local", root.CreateSubdirectory("checkout").FullName);
            var parent = seed.CreateThread("local", "Fixture", "Parent", Selection);
            var earlier = seed.AppendTurn(parent.ThreadId, "Question", "First answer", Selection);
            var fork = seed.ForkThread(parent.ThreadId, "Ordinary fork", earlier.TurnId);
            var side = Side("Right pane", answer);
            var other = Side("Other side", "Different reply");
            var foreign = seed.CreateLocalSideChat(fork.ThreadId, fork.ProjectId, "Other parent", Selection,
                fork.RuntimeMode, fork.InteractionMode)!;
            var links = string.Join("  \n", new[] { side, other, fork, foreign }.Select(thread =>
                NativeThreadLinks.FormatLocal(thread.ThreadId, thread.Title)!));
            seed.AppendTurn(parent.ThreadId, "References", links, Selection);
            seed.WriteComposerDraft(parent.ThreadId, original);
            var histories = History();

            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == parent.ThreadId);
            var main = new MainWindow { Width = 1380, Height = 850, DataContext = vm };
            var browser = new List<Uri>();
            ChatBrowserLink.SetLauncher(main, browser.Add);
            main.Show();
            try
            {
                WaitFor(() => Link(side) is not null && Link(other) is not null && Link(fork) is not null &&
                    vm.ComposerText == original && !vm.IsSideThreadTab, "all local references mounted in the actual parent timeline");
                Pump(130);
                Follow(side);
                WaitFor(() => vm.ActiveThread?.ThreadId == side.ThreadId || vm.IsSideThreadTab && vm.SideThread?.ThreadId == side.ThreadId,
                    "the native reference button handled the click");
                var promoted = vm.ActiveThread?.ThreadId == side.ThreadId;
                Require(!promoted && vm.ActiveThread?.ThreadId == parent.ThreadId,
                    $"Side reference switched the main conversation: promoted={promoted}.");
                WaitFor(() => vm.IsRightPanelOpen && vm.IsSideThreadTab && vm.SideThread?.ThreadId == side.ThreadId &&
                    main.GetVisualDescendants().OfType<Grid>().Any(grid => grid.Name == "SideChat" && grid.IsEffectivelyVisible &&
                        grid.GetVisualDescendants().OfType<MarkdownBody>().Any(body => body.IsEffectivelyVisible && body.SourceText == answer)),
                    "the owned side panel displays the child's actual reply");
                Require(Link(foreign) is null, "a child of another parent is not an actionable side reference");
                var editor = main.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "SideReplyInput" && box.IsEffectivelyVisible);
                Require(editor.Focus(), "the side reply editor owns input");
                main.KeyTextInput(pending);
                Pump(90);
                Require(vm.SideReply == pending && editor.Text == pending, "a distinct unsent side reply is present");
                Follow(side);
                Follow(other);
                Pump(90);
                Require(vm.SideThread?.ThreadId == side.ThreadId && vm.SideReply == pending && editor.Text == pending &&
                    vm.ComposerText == original && vm.ActiveThread?.ThreadId == parent.ThreadId,
                    "neither a repeat nor a different reference may clear or move the unsent reply");
                Require(editor.Focus(), "the same input can regain focus");
                editor.SelectAll();
                main.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                main.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                WaitFor(() => vm.SideReply == "", "only the user's explicit clearing releases the side reply");
                seed.WriteThreadUiStates([new(other.ThreadId, new(false, false, true, null, true, null, null, null))]);
                Follow(other);
                Pump(90);
                Require(vm.SideThread?.ThreadId == side.ThreadId && vm.ActiveThread?.ThreadId == parent.ThreadId,
                    "a second window's archive invalidates a mounted local reference");
                Follow(fork);
                WaitFor(() => vm.ActiveThread?.ThreadId == fork.ThreadId, "a normal fork still navigates on its own");
                Require(store.ReadComposerDraft(parent.ThreadId) == original && History().SequenceEqual(histories) &&
                    store.ReadComposerQueue().Count == 0 && browser.Count == 0, "no URL, new session, changed turn, queued or sent prompt");
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            void Follow(ThreadRecord target)
            {
                var button = Link(target)!;
                var clicked = false;
                button.AddHandler(Button.ClickEvent, (_, _) => clicked = true, handledEventsToo: true);
                Click(main, button);
                Require(clicked, "the real pointer click reached the displayed reference");
            }

            Button? Link(ThreadRecord target) => main.GetVisualDescendants().OfType<Button>().SingleOrDefault(item =>
                item.Name == "NativeThreadLink" && item.IsEffectivelyVisible && item.IsEffectivelyEnabled &&
                AutomationProperties.GetName(item) == target.Title && item.Bounds.Width > 0);

            ThreadRecord Side(string title, string response)
            {
                var child = seed.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, title, Selection,
                    parent.RuntimeMode, parent.InteractionMode)!;
                seed.AppendTurn(child.ThreadId, "Side question", response, Selection);
                return child;
            }

            string[] History() => seed.ListThreads().OrderBy(row => row.ThreadId, StringComparer.Ordinal)
                .Select(row => row.ThreadId + ":" + string.Join(",", row.Turns.Select(turn =>
                    $"{turn.TurnId}:{turn.UserMessage}:{turn.AssistantMarkdown}"))).ToArray();
        }
        finally { root.Delete(recursive: true); }
    }
}
