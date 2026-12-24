using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarNamedTreeHeaderFocus()
    {
        // Supplemental native tree evidence for frozen sidebarTree.browser.test.ts:37/58.
        // Use genuine mounted named Active disclosures and a nonempty Snoozed shelf;
        // navigation must not rewrite the durable named group or thread UI state.
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "native-tree-named-fixture";
        const string Folded = "Folded group";
        const string Open = "Open group";
        const string Draft = "Keep unsent text outside the groups";
        var fixture = Directory.CreateTempSubdirectory("native-tree-named-focus-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting($"project.location:{Project}", fixture.CreateSubdirectory("project").FullName);
            var active = store.CreateThread(Project, "Fixture", "Outside both groups", Selection);
            var folded = store.CreateThread(Project, "Fixture", "Hidden member", Selection);
            var openFirst = store.CreateThread(Project, "Fixture", "Open member A", Selection);
            var openLast = store.CreateThread(Project, "Fixture", "Open member B", Selection);
            var snoozed = store.CreateThread(Project, "Fixture", "Temporarily parked", Selection);
            var state = new ThreadUiState(false, false, false, null, true, 10, null, null);
            store.WriteThreadUiStates([
                new(active.ThreadId, state),
                new(folded.ThreadId, state with { SortIndex = 20 }),
                new(openFirst.ThreadId, state with { SortIndex = 30 }),
                new(openLast.ThreadId, state with { SortIndex = 40 }),
                new(snoozed.ThreadId, state with { SortIndex = 50, SnoozedUntil = DateTimeOffset.UtcNow.AddDays(2) })
            ]);
            store.WriteComposerDraft(active.ThreadId, Draft);
            string document = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, enabled: true)!;
            MoveTo(folded.ThreadId, Folded);
            MoveTo(openFirst.ThreadId, Open);
            MoveTo(openLast.ThreadId, Open);
            Require(SidebarActiveGroupDocument.TryRead(document, out var groups), "named traversal fixture membership is valid");
            var foldedKey = new SidebarActiveGroupFoldKey(Project, groups.Projects.Single().Groups.Single(g => g.Name == Folded).Id);
            var folds = SidebarActiveGroupFold.Change(null, Guid.Empty, foldedKey, collapsed: true)!;
            store.WriteSetting(SidebarActiveGroupDocument.Key, document);
            store.WriteSetting(SidebarActiveGroupFold.Key, folds);
            var vm = new MainWindowViewModel(store) { IsSnoozedSectionOpen = true };
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var outside = new TextBox { Text = "Independent outside editor", Height = 42 };
            var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("460,*") };
            layout.Children.Add(sidebar);
            layout.Children.Add(outside);
            Grid.SetColumn(outside, 1);
            var window = new Window { Width = 820, Height = 800, Content = layout };
            try
            {
                vm.SelectThreadCommand.Execute(vm.Threads.Single(thread => thread.ThreadId == active.ThreadId));
                window.Show();
                window.Activate();
                Pump(280);
                Button VisibleRow(string id) => Row(id) ?? throw new InvalidOperationException("Missing visible tree fixture row: " + id);
                var first = VisibleRow(active.ThreadId);
                var closedHeader = Header(Folded);
                var openHeader = Header(Open);
                var memberA = VisibleRow(openFirst.ThreadId);
                var memberB = VisibleRow(openLast.ThreadId);
                var snoozedHeader = sidebar.FindControl<ToggleButton>("SnoozedShelfHeader")!;
                var parked = VisibleRow(snoozed.ThreadId);
                var tree = new Button[] { first, closedHeader, openHeader, memberA, memberB, snoozedHeader, parked };
                Require(vm.SidebarActiveGroupSections.Select(section => section.Name).SequenceEqual([null, Folded, Open]) &&
                    vm.SidebarActiveGroupSections[0].Rows.Single().Thread.ThreadId == active.ThreadId &&
                    ReferenceEquals(vm.SidebarActiveGroupSections[1], closedHeader.DataContext) &&
                    ReferenceEquals(vm.SidebarActiveGroupSections[2], openHeader.DataContext) &&
                    vm.SidebarActiveGroupSections[2].Rows.Select(row => row.Thread.ThreadId).SequenceEqual([openFirst.ThreadId, openLast.ThreadId]) &&
                    closedHeader.IsChecked == false && openHeader.IsChecked == true && Row(folded.ThreadId) is null &&
                    vm.RunningThreads.Count == 0 && vm.SettledThreads.Count == 0 && vm.SnoozedThreads.Count == 1 &&
                    snoozedHeader.IsChecked == true && tree.All(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.IsTabStop && button.Focusable),
                    "named tree preflight: mounted exact owned headers, collapsed member excluded, open members ordered, nonempty Snoozed and empty other shelves");
                Require(first.Focus(NavigationMethod.Tab) && first.IsFocused && vm.ActiveThread?.ThreadId == active.ThreadId && vm.ComposerText == Draft,
                    "named tree preflight: native focus starts on first ordinary row while current draft remains untouched");
                var initialUi = store.ReadThreadUiStates().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
                var initialThreadIds = store.ListThreads().Select(thread => thread.ThreadId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                var initialEvents = initialThreadIds.Select(id => store.GetEvents(id).Count).ToArray();
                var clicks = 0;
                foreach (var button in tree) button.Click += (_, _) => clicks++;
                Console.WriteLine("Native named tree preflight: current exact header sections, two real open children, folded hidden member and real Snoozed shelf.");
                for (var i = 1; i < tree.Length; i++)
                {
                    Press(Key.Down, PhysicalKey.ArrowDown);
                    Console.WriteLine($"Native named tree Down step {i}: expectedFocused={tree[i].IsFocused}, clicks={clicks}.");
                    Require(tree[i].IsFocused && clicks == 0,
                        "native named tree header red: Down follows each visible owned header and member without activation (step " + i + ")");
                }
                Press(Key.Down, PhysicalKey.ArrowDown);
                Require(parked.IsFocused && clicks == 0, "Down clamps before empty trailing Settled shelf");
                for (var i = tree.Length - 2; i >= 0; i--)
                {
                    Press(Key.Up, PhysicalKey.ArrowUp);
                    Require(tree[i].IsFocused && clicks == 0, "Up reverses exact visible tree order (step " + i + ")");
                }
                Press(Key.Up, PhysicalKey.ArrowUp);
                Require(first.IsFocused && clicks == 0, "Up clamps at first visible ordinary row");
                Press(Key.End, PhysicalKey.End);
                Require(parked.IsFocused && clicks == 0, "End reaches visible Snoozed member, ignoring empty shelves");
                Press(Key.Up, PhysicalKey.ArrowUp);
                Require(snoozedHeader.IsFocused && clicks == 0, "Up returns to actual nonempty Snoozed header");
                Press(Key.Home, PhysicalKey.Home);
                Require(first.IsFocused && clicks == 0, "Home on Snoozed header returns to first visible ordinary row");
                var point = Center(outside, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(150);
                Require(outside.IsFocused && tree.All(button => !button.IsFocused), "pointer moves real focus outside sidebar ownership");
                Press(Key.Home, PhysicalKey.Home);
                Press(Key.End, PhysicalKey.End);
                Require(outside.IsFocused && outside.Text == "Independent outside editor" && tree.All(button => !button.IsFocused),
                    "Home and End outside the sidebar cannot claim a former focused header or row");
                Require(closedHeader.IsChecked == false && openHeader.IsChecked == true && Row(folded.ThreadId) is null &&
                    vm.IsSnoozedSectionOpen && vm.ActiveThread?.ThreadId == active.ThreadId && vm.ComposerText == Draft &&
                    !vm.IsBatchSelection && clicks == 0 && store.ReadSetting(SidebarActiveGroupDocument.Key) == document &&
                    store.ReadSetting(SidebarActiveGroupFold.Key) == folds && store.ReadComposerDraft(active.ThreadId) == Draft &&
                    initialUi.SequenceEqual(store.ReadThreadUiStates().OrderBy(pair => pair.Key, StringComparer.Ordinal)) &&
                    initialThreadIds.SequenceEqual(store.ListThreads().Select(thread => thread.ThreadId).OrderBy(id => id, StringComparer.Ordinal)) &&
                    initialEvents.SequenceEqual(initialThreadIds.Select(id => store.GetEvents(id).Count)) &&
                    store.ReadComposerQueue().Count == 0 && store.ListThreads().All(thread => thread.Turns.Count == 0),
                    "focus-only navigation preserves durable membership, fold revision, all thread UI states, draft, event counts, and queue");
                Console.WriteLine("Native named tree header focus passed: visible named disclosures, Snoozed ownership, empty shelves excluded, unchanged SQLite state.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(vm, null);
            }
            void MoveTo(string id, string label)
            {
                Require(SidebarActiveGroupDocument.TryRead(document, out var current), "previous named group fixture is valid");
                document = SidebarActiveGroupDocument.Move(document, current.Revision, Project, id, null, label, null)
                    ?? throw new InvalidOperationException("Could not seed exact named group member.");
            }
            ToggleButton Header(string label) => sidebar.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
                button is { IsEffectivelyVisible: true, Name: "SidebarActiveGroupDisclosure" } &&
                button.DataContext is SidebarActiveGroupSection section && section.Name == label);
            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(150);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
