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
    internal static void NativeSidebarActiveGroupKeys()
    {
        // Frozen sidebarTree.browser.test.ts:58, on physically focused native named Active groups.
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "active-group-keys";
        const string Group = "Current review";
        const string Neighbor = "Other review";
        const string Draft = "Unsent outside both groups";
        var fixture = Directory.CreateTempSubdirectory("active-group-keys-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting($"project.location:{Project}", fixture.CreateSubdirectory("project").FullName);
            var active = store.CreateThread(Project, "Fixture", "Current conversation", Selection);
            var member = store.CreateThread(Project, "Fixture", "Grouped conversation", Selection);
            var neighbor = store.CreateThread(Project, "Fixture", "Neighbor conversation", Selection);
            store.WriteComposerDraft(active.ThreadId, Draft);
            string document = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, enabled: true)!;
            MoveTo(member.ThreadId, Group);
            MoveTo(neighbor.ThreadId, Neighbor);
            Require(SidebarActiveGroupDocument.TryRead(document, out var saved), "the Active group fixture is valid");
            var key = new SidebarActiveGroupFoldKey(Project, saved.Projects.Single().Groups.Single(g => g.Name == Group).Id);
            store.WriteSetting(SidebarActiveGroupDocument.Key, document);
            store.WriteSetting(SidebarActiveGroupFold.Key, SidebarActiveGroupFold.Change(null, Guid.Empty, key, collapsed: true)!);

            var workspace = new MainWindowViewModel(store);
            var sidebar = new WorkspaceSidebar { DataContext = workspace };
            var window = new Window { Width = 650, Height = 800, Content = sidebar };
            try
            {
                workspace.SelectThreadCommand.Execute(workspace.Threads.Single(t => t.ThreadId == active.ThreadId));
                window.Show();
                window.Activate();
                Pump(280);
                Require(workspace.ActiveThread?.ThreadId == active.ThreadId && workspace.ComposerText == Draft &&
                    Header(Group) is { IsChecked: false } start && Header(Neighbor) is { IsChecked: true } &&
                    Row(member.ThreadId) is null && Row(neighbor.ThreadId) is not null &&
                    start.Focus(NavigationMethod.Tab) && start.IsFocused,
                    "real sidebar starts with one focused persisted collapsed group, a separate open group and its untouched active draft");

                Press(Key.Right, PhysicalKey.ArrowRight);
                Require(Header(Group) is { IsChecked: true, IsFocused: true } &&
                    Row(member.ThreadId) is not null && Header(Neighbor) is { IsChecked: true },
                    "native named Active group keys red: physical Right opens only the focused collapsed group without activating a conversation or moving to its first child");
                Require(Fold().Collapsed.Length == 0, "Right clears exactly the focused group's durable fold");
                Press(Key.Right, PhysicalKey.ArrowRight);
                Require(Row(member.ThreadId) is { IsFocused: true, IsTabStop: true } && !Header(Neighbor)!.IsFocused,
                    "second physical Right enters the focused group's first local visible member");
                Press(Key.Left, PhysicalKey.ArrowLeft);
                Require(Header(Group) is { IsChecked: true, IsFocused: true },
                    "physical Left returns from the member to its actual containing named group");
                Press(Key.Left, PhysicalKey.ArrowLeft);
                Require(Header(Group) is { IsChecked: false, IsFocused: true } &&
                    Header(Neighbor) is { IsChecked: true } && Row(member.ThreadId) is null &&
                    Row(neighbor.ThreadId) is not null && Fold().Collapsed.SequenceEqual([key]),
                    "physical Left again collapses only the exact durable named Active group without losing focus");

                Require(workspace.ActiveThread?.ThreadId == active.ThreadId && workspace.ComposerText == Draft &&
                    store.ReadComposerDraft(active.ThreadId) == Draft && store.ReadSetting(SidebarActiveGroupDocument.Key) == document &&
                    store.ReadComposerQueue().Count == 0 && store.ListThreads().All(thread => thread.Turns.Count == 0),
                    "named group keyboard navigation never switches active thread or mutates its draft, group membership, history or queue");
                Console.WriteLine("Native named Active group: physical Right/Left, exact member and parent focus, durable fold, untouched peer and draft.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(workspace, null);
            }

            void MoveTo(string id, string label)
            {
                Require(SidebarActiveGroupDocument.TryRead(document, out var state), "previous fixture group document is valid");
                document = SidebarActiveGroupDocument.Move(document, state.Revision, Project, id, null, label, null)
                    ?? throw new InvalidOperationException("Failed to seed the exact fixture group.");
            }
            SidebarActiveGroupFoldState Fold()
            {
                Require(SidebarActiveGroupFold.TryRead(store.ReadSetting(SidebarActiveGroupFold.Key), out var state),
                    "local Active group folds are parseable");
                return state;
            }
            ToggleButton? Header(string label) => sidebar.GetVisualDescendants().OfType<ToggleButton>()
                .SingleOrDefault(button => button is { IsEffectivelyVisible: true, Name: "SidebarActiveGroupDisclosure" } &&
                    button.DataContext is SidebarActiveGroupSection section && section.Name == label);
            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            void Press(Key keyValue, PhysicalKey physical)
            {
                window.KeyPress(keyValue, RawInputModifiers.None, physical, null);
                window.KeyRelease(keyValue, RawInputModifiers.None, physical, null);
                Pump(250);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
