using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeOwnedSideReplyFocus()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string original = "Keep this unsent main draft";
        const string sideDraft = "Reply only in the side pane";
        const string expectedRed = "opening the owned side pane focuses its newly available native editor";
        var root = Directory.CreateTempSubdirectory("lc-owned-side-focus-");
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", root.CreateSubdirectory("empty").FullName);
            var database = Path.Combine(root.FullName, "side-focus.db");
            using var seed = new SqliteOrchestrationEngine(database);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            seed.WriteSetting("providers.enableUpdateChecks", "false");
            seed.WriteSetting("providers.configured", "[]");
            seed.WriteSetting("project.location:local", root.CreateSubdirectory("checkout").FullName);
            var parent = seed.CreateThread("local", "Fixture", "Owned parent", Selection);
            var child = AddSide("First exact side chat");
            var other = AddSide("Another exact side chat");
            var links = string.Join("  \n", new[] { child, other }.Select(row => NativeThreadLinks.FormatLocal(row.ThreadId, row.Title)!));
            seed.AppendTurn(parent.ThreadId, "Read the references", links, Selection);
            seed.WriteComposerDraft(parent.ThreadId, original);
            var originalTurns = peer.ListThreads().Select(row => (row.ThreadId, row.Turns.Count)).OrderBy(row => row.ThreadId).ToArray();
            var workspace = new MainWindowViewModel(seed) { IsSidebarOpen = true, IsThreadDetailsOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var window = new MainWindow { Width = 1440, Height = 870, DataContext = workspace };
            try
            {
                window.Show();
                window.Activate();
                workspace.SelectThreadCommand.Execute(workspace.Threads.Single(row => row.ThreadId == parent.ThreadId));
                var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                var sidebarStart = window.FindControl<WorkspaceSidebar>("Sidebar")!.FindControl<Button>("NewConversationButton")!;
                var editor = inspector.FindControl<TextBox>("SideReplyInput")!;
                WaitFor(() => composer.IsEffectivelyVisible && composer.Text == original && Link(child) is not null &&
                    Link(other) is not null && !workspace.IsRightPanelOpen, "the exact parent draft and local references are mounted");
                Require(composer.Focus() && composer.IsFocused, "the actual main editor initially owns focus");

                editor.IsVisible = false;
                ClickReference(child);
                WaitOpen(child);
                Require(!editor.IsFocused && !editor.IsEffectivelyVisible, "opening a pane must not focus an unready editor");
                editor.IsVisible = true;
                WaitReady();
                WaitFor(() => editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor), expectedRed);
                window.KeyTextInput(sideDraft);
                WaitFor(() => editor.Text == sideDraft && workspace.SideReply == sideDraft,
                    "real keyboard input reaches only the owned side reply");
                var bringBack = Action(workspace.AddSideChatToConversationCommand);
                var clicked = 0;
                bringBack.Click += (_, _) => clicked++;
                PressF6();
                WaitFor(() => bringBack.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), bringBack),
                    "F6 from the side editor reaches the visible Add to conversation action without clicking");
                Require(clicked == 0 && composer.Text == original && workspace.SideReply == sideDraft &&
                    workspace.ActiveThread?.ThreadId == parent.ThreadId, "F6 changes only the focus owner, never a draft or session");
                Require(editor.Focus(), "prepare the existing side input for the modified F6 regressions");
                PressF6(OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
                WaitFor(() => sidebarStart.IsFocused, "primary F6 still follows native workspace order to the sidebar");
                Require(editor.Focus(), "prepare the same source for backward workspace navigation");
                PressF6(RawInputModifiers.Shift);
                WaitFor(() => composer.IsFocused, "Shift+F6 still follows backward workspace order to the main editor");
                Require(clicked == 0 && workspace.SideReply == sideDraft && composer.Text == original,
                    "the unchanged modified routes do not activate panel actions or move either draft");

                var clear = Action(workspace.ClearSideChatCommand);
                Click(window, clear);
                WaitFor(() => workspace.SideReply == "", "the user's mouse clears only the side reply for the next case");
                editor.IsVisible = false;
                ClickReference(other);
                WaitOpen(other);
                ClickComposer();
                editor.IsVisible = true;
                WaitReady();
                Pump(120);
                Require(composer.IsFocused && !editor.IsFocused && workspace.SideReply == "",
                    "newer actual mouse focus in the main composer cancels delayed side focus");

                editor.IsVisible = false;
                var anchor = Link(child)!;
                Require(anchor.Focus() && anchor.IsFocused, "the native link is an exact initial focus anchor");
                ClickReference(child);
                WaitOpen(child);
                Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), anchor),
                    "the original visible link is still focused while the side editor waits");
                Require(composer.Focus() && composer.IsFocused && anchor.Focus() && anchor.IsFocused,
                    "programmatic native focus really moved away and back without raw pointer or keyboard input");
                editor.IsVisible = true;
                WaitReady();
                Pump(120);
                Require(anchor.IsFocused && !editor.IsFocused,
                    "focus generations revoke the pending request even when the anchor becomes current again");

                editor.IsVisible = false;
                ClickReference(other);
                WaitOpen(other);
                peer.WriteThreadUiStates([new(other.ThreadId, new(false, false, true, null, true, null, null, null))]);
                editor.IsVisible = true;
                WaitReady();
                Pump(120);
                Require(!editor.IsFocused && workspace.ActiveThread?.ThreadId == parent.ThreadId &&
                    peer.ReadThreadUiStates()[other.ThreadId].IsArchived,
                    "a newly archived peer child cannot receive late focus after the viewport becomes ready");
                Require(peer.ReadComposerDraft(parent.ThreadId) == original && workspace.ComposerText == original &&
                    peer.ListThreads().Select(row => (row.ThreadId, row.Turns.Count)).OrderBy(row => row.ThreadId).SequenceEqual(originalTurns) &&
                    peer.ReadComposerQueue().Count == 0 && clicked == 0,
                    "side focus, F6 and cancellation leave both durable content and the original draft untouched");
                Console.WriteLine("Native owned side reply focus: real open, F6 action without click, later pointer and peer archive guarded.");

                Button? Link(ThreadRecord row) => window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.Name == "NativeThreadLink" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    AutomationProperties.GetName(button) == row.Title && button.Bounds.Width > 0);
                Button Action(System.Windows.Input.ICommand command) => inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && ReferenceEquals(button.Command, command));
                void ClickReference(ThreadRecord row)
                {
                    WaitFor(() => Link(row) is { } button && Hit(button), "the exact local link owns its actual window hit");
                    Click(window, Link(row)!);
                }
                void ClickComposer()
                {
                    WaitFor(() => Hit(composer), "the main composer owns the next actual window input point");
                    var at = Center(composer, window);
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Left);
                    window.MouseUp(at, MouseButton.Left);
                    WaitFor(() => composer.IsFocused, "the newer real pointer has moved focus to the main composer");
                }
                bool Hit(Control control) => TopLevel.GetTopLevel(control) == window && control.Bounds.Width > 0 &&
                    window.InputHitTest(Center(control, window)) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
                void WaitOpen(ThreadRecord row) => WaitFor(() => workspace.IsRightPanelOpen && workspace.IsSideThreadTab &&
                    workspace.SideThread?.ThreadId == row.ThreadId && workspace.ActiveThread?.ThreadId == parent.ThreadId &&
                    inspector.IsEffectivelyVisible && inspector.Bounds.Width > 0, "the exact child is open in its original parent's real right pane");
                void WaitReady() => WaitFor(() => TopLevel.GetTopLevel(editor) == window && editor.IsEffectivelyVisible &&
                    editor.IsEffectivelyEnabled && editor.Bounds.Width > 0 && editor.Bounds.Height > 0,
                    "the native side editor is laid out before checking focus");
                void PressF6(RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    window.KeyPress(Key.F6, modifiers, PhysicalKey.F6, null);
                    window.KeyRelease(Key.F6, modifiers, PhysicalKey.F6, null);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }

            ThreadRecord AddSide(string title)
            {
                var row = seed.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, title, Selection,
                    parent.RuntimeMode, parent.InteractionMode)!;
                seed.AppendTurn(row.ThreadId, "Side question", title + " answer", Selection);
                return row;
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            root.Delete(recursive: true);
        }

        static void WaitFor(Func<bool> condition, string reason)
        {
            for (var i = 0; i < 78 && !condition(); i++) Pump(16);
            Require(condition(), reason);
        }
    }
}
