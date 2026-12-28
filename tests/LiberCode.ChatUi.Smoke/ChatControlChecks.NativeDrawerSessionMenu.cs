using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDrawerSessionMenu()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-terminal-menu";
        const string otherProject = "fixture-terminal-menu-empty";
        const string draft = "Exact independent authored draft";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var otherCheckout = fixture.Root.CreateSubdirectory("empty").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "workspace.sqlite"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        store.WriteSetting("project.location:" + otherProject, otherCheckout);
        string initial = new ProjectConfiguration { OverridesActions = true, Actions = [
            new("setup", "Setup Worktree", "never run this fixture script"),
            new("archive", "Archive Worktree", "never run this fixture script either") ] }.Serialize();
        store.WriteSetting(ProjectConfiguration.SettingKey(project), initial);
        store.WriteSetting(ProjectConfiguration.SettingKey(otherProject),
            new ProjectConfiguration { OverridesActions = true }.Serialize());
        var thread = store.CreateThread(project, "Fixture", "Current owner", Selection);
        var peer = store.CreateThread(project, "Fixture", "Foreign same-checkout owner", Selection);
        var empty = store.CreateThread(otherProject, "Fixture", "No sessions or scripts", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        var workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var route = new ProjectActionRoute(project, thread.ThreadId, checkout, null);
        var first = Inert("terminal-first", "Terminal 1", 1, route, "First exact screen");
        var second = Inert("terminal-second", "Terminal 2", 2, route, "Second exact screen");
        var foreign = Inert("terminal-foreign", "Foreign terminal", 3, route with { ThreadId = peer.ThreadId }, "Foreign exact screen");
        workspace.Terminals.Add(second);
        workspace.Terminals.Add(foreign);
        workspace.Terminals.Add(first);
        workspace.ActiveTerminal = second;
        workspace.IsTerminalOpen = true;
        var window = new MainWindow { Width = 1280, Height = 900, DataContext = workspace };
        window.Show(); window.Activate();
        try
        {
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            WaitFor(() => canvas.IsEffectivelyVisible && canvas.Bounds.Width > 0 &&
                ReferenceEquals(canvas.Session, second) && window.IsActive &&
                workspace.ActiveThread?.ThreadId == thread.ThreadId,
                "actual ordinary local bottom drawer owns the selected inert terminal");
            Require(workspace.CurrentProjectActions.Select(action => action.Action.Id).SequenceEqual(["setup", "archive"]) &&
                workspace.Terminals.SequenceEqual([second, foreign, first]) &&
                workspace.Terminals.All(NoBackend) && observer.ReadComposerDraft(thread.ThreadId) == draft,
                "exact two inert local sessions, foreign peer and configured script choices mounted without starting any backend");
            Console.WriteLine("Native drawer session menu preflight: exact ordinary local mounted drawer, two inert sessions, foreign peer, two configured scripts.");
            var button = drawer.FindControl<Button>("TerminalSessionMenuButton");
            if (button is null) Console.WriteLine("Native drawer session menu old outcome: mounted ordinary drawer has no session menu.");
            Require(button is not null, "native drawer session menu red: actual local bottom drawer needs a session chooser");
            var menuButton = button!;
            WaitFor(() => menuButton.IsEffectivelyEnabled && menuButton.IsEffectivelyVisible, "exact session menu is visible and enabled");
            var flyout = (Flyout)menuButton.Flyout!;
            var list = (StackPanel)((ScrollViewer)flyout.Content!).Content!;
            Open();
            Button[] Items() => list.Children.OfType<Button>().ToArray();
            var rows = Items();
            Require(rows.Select(item => item.Name).SequenceEqual(["TerminalSessionMenuSession", "TerminalSessionMenuSession",
                    "TerminalSessionMenuNew", "TerminalSessionMenuScript", "TerminalSessionMenuScript"]) &&
                ReferenceEquals(rows[0].Tag, first) && ReferenceEquals(rows[1].Tag, second) &&
                rows[1].Content is string current && current.StartsWith("✓ ", StringComparison.Ordinal) &&
                rows[2].IsEffectivelyEnabled && rows[3].Tag is ScopedProjectAction { Action.Id: "setup" } &&
                rows[4].Tag is ScopedProjectAction { Action.Id: "archive" } && rows[3].IsEffectivelyEnabled && rows[4].IsEffectivelyEnabled &&
                !rows.Any(item => ReferenceEquals(item.Tag, foreign)),
                "frozen ordered sessions, new terminal, configured scripts; current selection and foreign exclusion");
            var newStale = rows[2]; var scriptStale = rows[3];
            ClickPopup(rows[0]);
            WaitFor(() => !flyout.IsOpen && ReferenceEquals(workspace.ActiveTerminal, first) &&
                ReferenceEquals(canvas.Session, first) && canvas.IsFocused,
                "physical owned session choice selects exact terminal and focuses actual mounted canvas");
            Require(ExactBuffers() && workspace.Terminals.SequenceEqual([second, foreign, first]) &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0 &&
                observer.ListThreads().All(item => item.Turns.Count == 0),
                "session selection leaves exact other sessions, buffers, draft and all provider dispatch state unchanged");
            // Retired items share the same view/route but are consumed; no
            // stale command can create a shell or run its configured script.
            newStale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            scriptStale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(ExactBuffers() && workspace.Terminals.Count == 3, "consumed menu cannot replay new or script actions");
            Console.WriteLine("Native drawer session menu vector: ordered exact local sessions, New and configured scripts, real selection and focus; foreign and consumed actions inert.");
            Open();
            rows = Items();
            var duplicateStaleSession = rows[1];
            var duplicateStaleNew = rows[2];
            var duplicate = Inert(first.Id, "Foreign ambiguous ID", 4, route with { ThreadId = peer.ThreadId }, "Ambiguous exact screen");
            try
            {
                workspace.Terminals.Add(duplicate);
                WaitFor(() => !flyout.IsOpen && !menuButton.IsEffectivelyVisible, "foreign duplicate session ID refuses the whole offer");
                duplicateStaleSession.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                duplicateStaleNew.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(ReferenceEquals(workspace.ActiveTerminal, first) && workspace.Terminals.Count == 4 &&
                    ExactBuffers() && ExactScreen(duplicate, "Ambiguous exact screen"), "ambiguous stale action cannot select or create a session");
            }
            finally
            {
                workspace.Terminals.Remove(duplicate);
                duplicate.Dispose();
            }
            WaitFor(() => menuButton.IsEffectivelyVisible, "removing exact foreign ambiguity restores chooser");
            Open();
            rows = Items();
            var dismissedSession = rows[1];
            flyout.Hide();
            WaitFor(() => !flyout.IsOpen, "explicit dismissal retires session menu");
            dismissedSession.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(ReferenceEquals(workspace.ActiveTerminal, first) && workspace.Terminals.Count == 3 && ExactBuffers(),
                "dismissed session action cannot be replayed");
            Open();
            rows = Items();
            var staleSession = rows[1]; var staleNew = rows[2]; var staleScript = rows[3];
            workspace.ActiveThread = empty;
            WaitFor(() => !flyout.IsOpen && workspace.ActiveThread?.ThreadId == empty.ThreadId,
                "actual new visit retires exact old menu");
            var activeAfterVisit = workspace.ActiveTerminal;
            staleSession.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            staleNew.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            staleScript.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(ReferenceEquals(workspace.ActiveTerminal, activeAfterVisit) &&
                workspace.Terminals.SequenceEqual([second, foreign, first]) && ExactBuffers(),
                "stale route cannot select, create or execute in the new conversation");
            workspace.IsTerminalOpen = true;
            WaitFor(() => workspace.ActiveTerminal is null && menuButton.IsEffectivelyVisible && menuButton.IsEffectivelyEnabled &&
                workspace.CurrentProjectActions.Count == 0,
                "actual empty local drawer surface has no owned sessions or scripts");
            Open();
            rows = Items();
            Require(rows.Select(item => item.Name).SequenceEqual(["TerminalSessionMenuNew", "TerminalSessionMenuNoScripts"]) &&
                rows[0].IsEffectivelyEnabled && !rows[1].IsEnabled,
                "frozen New terminal precedes disabled no-project-scripts placeholder");
            flyout.Hide();
            WaitFor(() => !flyout.IsOpen, "empty native session menu closed");
            Require(workspace.Terminals.SequenceEqual([second, foreign, first]) && ExactBuffers() &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0 &&
                observer.ReadSetting(ProjectConfiguration.SettingKey(project)) == initial &&
                observer.ListThreads().All(item => item.Turns.Count == 0),
                "only exact native selection occurred; no real PTY, script, queue, dispatch or setting mutation");
            Console.WriteLine("Native drawer session menu accepted: real ordered session chooser, stale owner refusal, New before empty script placeholder, no backend or script execution.");

            void Open()
            {
                var point = Center(menuButton, window);
                Require(window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, menuButton) || menuButton.IsVisualAncestorOf(hit)), "actual toolbar menu button owns the physical pointer");
                Click(window, menuButton);
                WaitFor(() => flyout.IsOpen && Items().Length > 0, "physical menu button opens actual native flyout");
            }

            void ClickPopup(Button item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No mounted session menu popup.");
                var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
                Require(popup.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, item) || item.IsVisualAncestorOf(hit)), "actual mounted menu item owns the physical pointer");
                popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
            }

            bool ExactBuffers() => ExactScreen(first, "First exact screen") && ExactScreen(second, "Second exact screen") &&
                ExactScreen(foreign, "Foreign exact screen") && workspace.Terminals.All(NoBackend);
            static bool ExactScreen(TerminalTab tab, string text) => tab.Output.Contains(text, StringComparison.Ordinal) &&
                tab.ScreenBuffer.ExtractText(0, 0, 0, text.Length - 1, 0) == text;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            foreach (var tab in workspace.Terminals.ToArray()) tab.Dispose();
        }

        TerminalTab Inert(string id, string title, int number, ProjectActionRoute owner, string output)
        {
            var tab = new TerminalTab(id, title, output);
            Require(tab.WorkingDirectory is null && NoBackend(tab), "fixture terminal constructed without a backend");
            typeof(TerminalTab).GetField("<WorkingDirectory>k__BackingField", hidden)!.SetValue(tab, owner.Checkout);
            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, owner);
            typeof(TerminalTab).GetProperty("DisplayNumber", hidden)!.SetValue(tab, number);
            Require(NoBackend(tab) && tab.WorkingDirectory == owner.Checkout, "only inert route and display metadata assigned");
            return tab;
        }
        bool NoBackend(TerminalTab tab) => typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
    }
}
