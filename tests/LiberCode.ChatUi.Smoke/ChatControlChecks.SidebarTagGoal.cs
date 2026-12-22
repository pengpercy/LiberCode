using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Raw;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeSidebarActiveGroups()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-active-group-sidebar-");
        try
        {
            var path = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:group-a", fixture.CreateSubdirectory("a").FullName);
            store.WriteSetting("project.location:group-b", fixture.CreateSubdirectory("b").FullName);
            var a = store.CreateThread("group-a", "Same project label", "Same conversation label", Selection);
            var b = store.CreateThread("group-a", "Same project label", "Same conversation label", Selection);
            var other = store.CreateThread("group-b", "Same project label", "Same conversation label", Selection);
            store.WriteComposerDraft(a.ThreadId, "first untouched draft");
            store.WriteComposerDraft(b.ThreadId, "second untouched draft");
            const string groupName = "Current review";
            const string foldKey = "sidebar.active-conversation-group-folds.v1";
            const string membershipKey = "sidebar.active-conversation-groups.v1";
            string? savedFold = null;
            var scope = new MainWindowViewModel(store) { ActiveThread = a };
            var sidebar = new WorkspaceSidebar { DataContext = scope };
            var window = new Window { Width = 730, Height = 840, Content = sidebar };
            window.Show();
            window.Activate();
            try
            {
                WaitUntil(() => a.ProjectId == scope.ActiveThread?.ProjectId &&
                    Rows(sidebar).Select(RowId).ToHashSet().SetEquals([a.ThreadId, b.ThreadId, other.ThreadId]),
                    "both local projects' real Active rows are mounted without grouping");
                var initial = OpenRow(a.ThreadId);
                Require(initial.Items.OfType<MenuItem>().Any(i => i.Header is "重命名" or "Rename"),
                    "the physical current row exposes its ordinary context actions");
                var enable = initial.Items.OfType<MenuItem>().SingleOrDefault(i => i.Name == "SidebarEnableActiveGroups");
                Require(enable is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                    !initial.Items.OfType<MenuItem>().Any(i => i.Name == "SidebarAssignActiveGroup"),
                    "native sidebar active group red: a real local Active row offers opt-in but no mutation while disabled");
                Activate(enable!);
                WaitUntil(() => !initial.IsOpen, "enabling the feature closes the native row menu");
                Require(Rows(sidebar).Select(RowId).ToHashSet().SetEquals([a.ThreadId, b.ThreadId, other.ThreadId]) &&
                    Headers(sidebar).Length == 0, "opt-in alone does not add headers, rows or a fake group");

                Assign(a.ThreadId, groupName);
                WaitUntil(() => GroupMembers(sidebar, groupName).SequenceEqual([a.ThreadId]),
                    "the actual grouped section contains only the first exact Active conversation");
                Assign(b.ThreadId, "  CURRENT REVIEW  ");
                WaitUntil(() => GroupMembers(sidebar, groupName).ToHashSet().SetEquals([a.ThreadId, b.ThreadId]) &&
                    Headers(sidebar).Length == 1 && Rows(sidebar).Select(RowId).Distinct().Count() == 3,
                    "same-project case-varied name joins the existing section, with no duplicated real row");
                Require(Rows(sidebar).Any(x => RowId(x) == other.ThreadId) &&
                    !GroupMembers(sidebar, groupName).Contains(other.ThreadId),
                    "the same-titled conversation in another project stays outside the group");

                var menu = OpenRow(a.ThreadId);
                Activate(menu.Items.OfType<MenuItem>().Single(x => x.Name == "SidebarRemoveActiveGroup"));
                WaitUntil(() => GroupMembers(sidebar, groupName).SequenceEqual([b.ThreadId]) &&
                    Rows(sidebar).Count(x => RowId(x) == a.ThreadId) == 1,
                    "physical removal returns only the exact row to the ordinary Active list");
                Require(scope.ActiveThread?.ThreadId == a.ThreadId, "organizing the sidebar never switches the current conversation");

                var disclosure = SidebarDisclosure(sidebar);
                Require(disclosure is { IsChecked: true, IsEffectivelyEnabled: true },
                    "native sidebar active group disclosure red: the visible named group has an expanded native disclosure");
                var membership = store.ReadSetting(membershipKey);
                Activate(disclosure!);
                WaitUntil(() => !Rows(sidebar).Any(x => RowId(x) == b.ThreadId) &&
                    Rows(sidebar).Select(RowId).ToHashSet().SetEquals([a.ThreadId, other.ThreadId]),
                    "physical header toggle collapses only the real group member");
                savedFold = store.ReadSetting(foldKey);
                Require(!string.IsNullOrEmpty(savedFold) && store.ReadSetting(membershipKey) == membership,
                    "folding saves only a presentation preference, not membership");

                var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                var searchRows = sidebar.FindControl<ItemsControl>("ThreadSearchList")!;
                Activate(search);
                WaitUntil(() => search.IsFocused, "native sidebar search owns keyboard focus");
                window.KeyTextInput("Same conversation label");
                Button? match = null;
                WaitUntil(() => (match = searchRows.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                    x.IsEffectivelyVisible && x.DataContext is SidebarSearchRow hit && hit.Row.Thread.ThreadId == b.ThreadId)) is not null,
                    "the real search can still locate the exact durable member in a folded group");
                Activate(match!);
                WaitUntil(() => scope.ActiveThread?.ThreadId == b.ThreadId && search.Text == "Same conversation label",
                    "explicit search-result click selects the exact member and keeps the native query until Escape");
                // Existing search retains its query on row selection. Return to
                // the ordinary sidebar through its actual escape gesture.
                Activate(search);
                WaitUntil(() => search.IsFocused, "the original search control owns the Escape route");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitUntil(() => !searchRows.IsEffectivelyVisible && string.IsNullOrEmpty(search.Text) &&
                    GroupMembers(sidebar, groupName).SequenceEqual([b.ThreadId]),
                    "a search visit temporarily reveals the actual selected group member");
                Require(store.ReadSetting(foldKey) == savedFold && store.ReadSetting(membershipKey) == membership,
                    "the temporary reveal never overwrites the explicit fold or group membership");
                Activate(Rows(sidebar).Single(x => RowId(x) == a.ThreadId));
                WaitUntil(() => scope.ActiveThread?.ThreadId == a.ThreadId && !Rows(sidebar).Any(x => RowId(x) == b.ThreadId),
                    "leaving the revealed member restores its saved folded state");
                Require(store.ReadSetting(foldKey) == savedFold && store.ReadSetting(membershipKey) == membership,
                    "leaving the temporary visit requires no persistence write");

                void Assign(string id, string value)
                {
                    var menu = OpenRow(id);
                    Activate(menu.Items.OfType<MenuItem>().Single(x => x.Name == "SidebarAssignActiveGroup"));
                    Window? dialog = null;
                    WaitUntil(() => (dialog = window.OwnedWindows.SingleOrDefault(x => x.Name == "SidebarActiveGroupEditor" &&
                        x.IsEffectivelyVisible)) is not null, "the actual named-group input is attached to this owner window");
                    var input = dialog!.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "SidebarActiveGroupName");
                    Require(input.Focus(), "the real group name editor accepts keyboard text");
                    input.SelectAll();
                    dialog.KeyTextInput(value);
                    WaitUntil(() => input.Text == value, "the exact entered group name belongs to the native editor");
                    Activate(dialog.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "ConfirmSidebarActiveGroup"));
                    WaitUntil(() => !dialog.IsVisible, "explicit Save closes the owned group dialog");
                }

                ContextMenu OpenRow(string id)
                {
                    var row = Rows(sidebar).Single(x => RowId(x) == id);
                    row.BringIntoView();
                    var at = Hit(row, window);
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Right);
                    window.MouseUp(at, MouseButton.Right);
                    ContextMenu? menu = null;
                    WaitUntil(() => (menu = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>()
                        .SingleOrDefault(x => x.IsOpen)) is not null, "right click opened the real native Active row menu");
                    return menu!;
                }
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(scope, null);
            }

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var restored = new MainWindowViewModel(reopened) { ActiveThread = reopened.GetThread(a.ThreadId) };
            var secondSidebar = new WorkspaceSidebar { DataContext = restored };
            var secondWindow = new Window { Width = 730, Height = 840, Content = secondSidebar };
            secondWindow.Show();
            try
            {
                WaitUntil(() => SidebarDisclosure(secondSidebar) is { IsChecked: false } &&
                    Rows(secondSidebar).Select(RowId).ToHashSet().SetEquals([a.ThreadId, other.ThreadId]),
                    "a new mounted workspace and engine restore the exact group folded, not its transient reveal");
                Require(reopened.ReadSetting(foldKey) == savedFold, "reopening reads but does not rewrite the saved fold choice");
                var beforeRename = reopened.ReadSetting(membershipKey);
                Require(SidebarActiveGroupDocument.TryRead(beforeRename, out var groupBeforeRename),
                    "load the exact established group identity for the rename check");
                var beforeProject = groupBeforeRename.Projects.Single(x => x.ProjectId == a.ProjectId);
                var beforeGroupId = beforeProject.Groups.Single(x => x.Name == groupName).Id;
                var disclosureForRename = SidebarDisclosure(secondSidebar)!;
                var headerPoint = Hit(disclosureForRename, secondWindow);
                secondWindow.MouseMove(headerPoint);
                secondWindow.MouseDown(headerPoint, MouseButton.Right);
                secondWindow.MouseUp(headerPoint, MouseButton.Right);
                MenuItem? rename = null;
                WaitUntil(() => (rename = secondWindow.OpenedPopups.Select(x => x.Child).OfType<ContextMenu>()
                        .Where(x => x.IsOpen).SelectMany(x => x.Items.OfType<MenuItem>())
                        .SingleOrDefault(x => x.Name == "SidebarRenameActiveGroup" && x.IsEffectivelyEnabled)) is not null,
                    "native sidebar active group rename red: the actual folded group header offers its own rename menu");
                Activate(rename!);
                Window? editor = null;
                WaitUntil(() => (editor = secondWindow.OwnedWindows.SingleOrDefault(x => x.Name == "SidebarRenameActiveGroupEditor" &&
                    x.IsVisible)) is not null, "renaming opens an actually owned native editor");
                var labelInput = editor!.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "SidebarRenameActiveGroupName");
                Require(labelInput.Text == groupName && labelInput.Focus(), "the rename dialog starts with the current exact name");
                const string renamed = "Release review";
                labelInput.SelectAll();
                editor.KeyTextInput(renamed);
                WaitUntil(() => labelInput.Text == renamed, "native keyboard input edits the actual group name field");
                Activate(editor.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "ConfirmSidebarRenameActiveGroup"));
                WaitUntil(() => !editor.IsVisible && Headers(secondSidebar).Single().Text == renamed &&
                    SidebarDisclosure(secondSidebar) is { IsChecked: false } &&
                    !Rows(secondSidebar).Any(x => RowId(x) == b.ThreadId), "renaming updates the folded header without revealing the hidden member");
                Require(reopened.ReadSetting(foldKey) == savedFold &&
                    SidebarActiveGroupDocument.TryRead(reopened.ReadSetting(membershipKey), out var groupAfterRename) &&
                    groupAfterRename.Projects.Single(x => x.ProjectId == a.ProjectId).Groups.Any(x => x.Id == beforeGroupId && x.Name == renamed) &&
                    groupAfterRename.Projects.Single(x => x.ProjectId == a.ProjectId).Members.SequenceEqual(beforeProject.Members),
                    "rename preserves the same durable group ID, hidden membership and exact saved fold");
                Activate(SidebarDisclosure(secondSidebar)!);
                WaitUntil(() => GroupMembers(secondSidebar, renamed).SequenceEqual([b.ThreadId]) &&
                    Rows(secondSidebar).Select(RowId).ToHashSet().SetEquals([a.ThreadId, b.ThreadId, other.ThreadId]),
                    "a newly mounted sidebar and a reopened engine restore exactly the saved membership");
                Require(reopened.GetThread(a.ThreadId)?.ProjectId == a.ProjectId &&
                    reopened.GetThread(b.ThreadId)?.ProjectId == b.ProjectId &&
                    reopened.GetThread(other.ThreadId)?.ProjectId == other.ProjectId &&
                    reopened.ReadComposerDraft(a.ThreadId) == "first untouched draft" &&
                    reopened.ReadComposerDraft(b.ThreadId) == "second untouched draft" &&
                    reopened.ReadComposerQueue().Count == 0 && reopened.ListThreads().All(t => t.Turns.Count == 0),
                    "the feature does not modify real project ownership, drafts, conversation history, or the send queue");
            }
            finally
            {
                secondWindow.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(restored, null);
            }
        }
        finally { fixture.Delete(recursive: true); }

        static Button[] Rows(Visual ancestor) => ancestor.GetVisualDescendants().OfType<Button>()
            .Where(x => x.IsEffectivelyVisible && x.Classes.Contains("threadRow") && x.DataContext is ThreadRow).ToArray();
        static string RowId(Button button) => ((ThreadRow)button.DataContext!).Thread.ThreadId;
        static TextBlock[] Headers(Visual parent) => parent.GetVisualDescendants().OfType<TextBlock>()
            .Where(x => x.IsEffectivelyVisible && x.Name == "SidebarActiveGroupHeader").ToArray();
        static ToggleButton? SidebarDisclosure(Visual parent) => parent.GetVisualDescendants().OfType<ToggleButton>()
            .SingleOrDefault(x => x.IsEffectivelyVisible && x.Name == "SidebarActiveGroupDisclosure");
        static string[] GroupMembers(Visual parent, string name) => Headers(parent)
            .Where(x => x.Text == name).SelectMany(x => Rows(x.GetVisualAncestors().OfType<StackPanel>()
                .First(panel => panel.Children.OfType<ItemsControl>().Any())).Select(RowId)).ToArray();
        static void Activate(Control action)
        {
            var host = TopLevel.GetTopLevel(action)!;
            var at = Hit(action, host);
            host.MouseMove(at);
            host.MouseDown(at, MouseButton.Left);
            host.MouseUp(at, MouseButton.Left);
            Pump(90);
        }
        static Point Hit(Control control, TopLevel top)
        {
            Point? at = null;
            WaitUntil(() =>
            {
                foreach (var x in new[] { .5, .25, .75 })
                foreach (var y in new[] { .5, .25, .75 })
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), top) is { } p &&
                        top.InputHitTest(p) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                    {
                        at = p;
                        return true;
                    }
                return false;
            }, "the actual row, popup item or dialog action owns the physical hit point");
            return at!.Value;
        }
        static void WaitUntil(Func<bool> ready, string description)
        {
            for (var i = 0; i < 160 && !ready(); i++) Pump(20);
            Require(ready(), description);
        }
    }

    private static void NativeSidebarActiveGroupDissolve()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-sidebar-group-dissolve-");
        try
        {
            var path = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:dissolve-a", fixture.CreateSubdirectory("a").FullName);
            store.WriteSetting("project.location:dissolve-b", fixture.CreateSubdirectory("b").FullName);
            var member = store.CreateThread("dissolve-a", "Fixture", "Visible member", Selection);
            var archived = store.CreateThread("dissolve-a", "Fixture", "Archived member", Selection);
            var sibling = store.CreateThread("dissolve-a", "Fixture", "Other Active group", Selection);
            var other = store.CreateThread("dissolve-b", "Fixture", "Same label in the other project", Selection);
            const string groupKey = SidebarActiveGroupDocument.Key;
            const string foldKey = SidebarActiveGroupFold.Key;
            Require(store.TryTransformSetting(groupKey, raw => SidebarActiveGroupDocument.SetEnabled(raw, Guid.Empty, true)),
                "seed the real local feature preference through its public setting transform");
            Seed(member.ProjectId, member.ThreadId, "Review");
            Seed(archived.ProjectId, archived.ThreadId, "Review");
            Seed(sibling.ProjectId, sibling.ThreadId, "Keep apart");
            Seed(other.ProjectId, other.ThreadId, "Review");
            var beforeRaw = store.ReadSetting(groupKey);
            Require(SidebarActiveGroupDocument.TryRead(beforeRaw, out var before),
                "real independent group identities have been persisted");
            var home = before.Projects.Single(x => x.ProjectId == member.ProjectId);
            var group = home.Groups.Single(x => x.Name == "Review");
            var groupFold = new SidebarActiveGroupFoldKey(home.ProjectId, group.Id);
            Require(store.TryTransformSetting(foldKey, raw => SidebarActiveGroupFold.Change(raw, Guid.Empty, groupFold, true)),
                "the real group is folded before the user opens the sidebar");
            store.WriteThreadUiStates([new(archived.ThreadId, new(false, true, true, null, true, 19, null, null))]);
            store.WriteComposerDraft(archived.ThreadId, "Keep the hidden member's draft");
            var beforeFold = store.ReadSetting(foldKey);
            var beforeThreadState = store.ReadThreadUiStates().OrderBy(x => x.Key).ToArray();

            var vm = new MainWindowViewModel(store) { ActiveThread = sibling };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 730, Height = 840, Content = sidebar };
            window.Show();
            window.Activate();
            try
            {
                Wait(() => Header() is { IsChecked: false } && IsVisible(sibling.ThreadId) && IsVisible(other.ThreadId) &&
                           !IsVisible(member.ThreadId) && !IsVisible(archived.ThreadId),
                    "the exact same-project folded group is mounted while the other shelf rows are unaffected");
                var cancel = Open();
                HitClick(cancel.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "CancelSidebarDissolveActiveGroup"));
                Wait(() => !cancel.IsVisible, "physical Cancel dismisses the native confirmation");
                Require(store.ReadSetting(groupKey) == beforeRaw && store.ReadSetting(foldKey) == beforeFold,
                    "cancel leaves entire membership and preference bytes unchanged");

                var confirm = Open();
                HitClick(confirm.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "ConfirmSidebarDissolveActiveGroup"));
                Wait(() => !confirm.IsVisible && Header() is null && IsVisible(member.ThreadId) &&
                    IsVisible(sibling.ThreadId) && IsVisible(other.ThreadId) && !IsVisible(archived.ThreadId),
                    "dissolving removes the exact header and returns only its eligible member to ordinary Active rows");
                using var check = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                Require(SidebarActiveGroupDocument.TryRead(check.ReadSetting(groupKey), out var remaining) &&
                    remaining.Projects.Single(x => x.ProjectId == member.ProjectId).Members.Single().ThreadId == sibling.ThreadId &&
                    remaining.Projects.Single(x => x.ProjectId == other.ProjectId).Members.Single().ThreadId == other.ThreadId,
                    "the archived member is also removed from the exact dissolved group; sibling and cross-project memberships survive");
                Require(check.ReadSetting(foldKey) == beforeFold && vm.ActiveThread?.ThreadId == sibling.ThreadId &&
                    check.ReadThreadUiStates().OrderBy(x => x.Key).SequenceEqual(beforeThreadState) &&
                    check.ReadComposerDraft(archived.ThreadId) == "Keep the hidden member's draft" &&
                    check.GetThread(member.ThreadId)?.ProjectId == member.ProjectId &&
                    check.GetThread(archived.ThreadId)?.ProjectId == archived.ProjectId && check.ReadComposerQueue().Count == 0,
                    "dissolving does not change fold history, selection, ranks, archive state, drafts, or real projects");

                Window Open()
                {
                    var at = Hit(Header() ?? throw new InvalidOperationException("The group title is not mounted."), window);
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Right);
                    window.MouseUp(at, MouseButton.Right);
                    MenuItem? item = null;
                    Wait(() => (item = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                        .Where(menu => menu.IsOpen).SelectMany(menu => menu.Items.OfType<MenuItem>())
                        .SingleOrDefault(row => row.Name == "SidebarDissolveActiveGroup" && row.IsEffectivelyEnabled)) is not null,
                        "native sidebar active group dissolve red: the real folded group has an explicit dissolve action");
                    HitClick(item!);
                    Window? result = null;
                    Wait(() => (result = window.OwnedWindows.SingleOrDefault(x => x.Name == "SidebarDissolveActiveGroupDialog" &&
                        x.IsVisible)) is not null, "dissolving asks in the actual owning window before writing");
                    return result!;
                }
            }
            finally
            {
                foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            ToggleButton? Header() => sidebar.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(x =>
                x.IsEffectivelyVisible && x.Name == "SidebarActiveGroupDisclosure" &&
                x.DataContext is SidebarActiveGroupSection section && section.FoldKey == groupFold);
            bool IsVisible(string id) => sidebar.GetVisualDescendants().OfType<Button>().Any(x =>
                x.IsEffectivelyVisible && x.Classes.Contains("threadRow") && x.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            void Seed(string project, string thread, string name)
            {
                Require(SidebarActiveGroupDocument.TryRead(store.ReadSetting(groupKey), out var state) &&
                    store.TryTransformSetting(groupKey, raw => SidebarActiveGroupDocument.Move(raw, state.Revision, project,
                        thread, null, name, null)), "seed group membership with the same bounded owner transform the feature uses");
            }
        }
        finally { fixture.Delete(recursive: true); }

        static void HitClick(Control action)
        {
            var top = TopLevel.GetTopLevel(action)!;
            var at = Hit(action, top);
            top.MouseMove(at);
            top.MouseDown(at, MouseButton.Left);
            top.MouseUp(at, MouseButton.Left);
            Pump(80);
        }

        static Point Hit(Control control, TopLevel top)
        {
            Point? at = null;
            Wait(() =>
            {
                foreach (var x in new[] { .5, .25, .75 })
                foreach (var y in new[] { .5, .25, .75 })
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), top) is { } p &&
                        top.InputHitTest(p) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                    {
                        at = p;
                        return true;
                    }
                return false;
            }, "the exact group header, popup action or native dialog owns the pointer");
            return at!.Value;
        }

        static void Wait(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 160 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }

    internal static void SidebarTagGoal()
    {
        NativeSidebarGroupDraft();
        NativeSidebarActiveGroupDissolve();
        NativeSidebarActiveGroups();
        LocalThreadCommands();
        LocalAgentActivity();
        var folder = Directory.CreateTempSubdirectory("libercode-sidebar-tags-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            var first = store.CreateThread("alpha", "Same project label", "Same match", Selection);
            var folded = store.CreateThread("alpha", "Same project label", "Same match", Selection);
            var remote = store.CreateThread("beta", "Same project label", "Same match", Selection);
            var archived = store.CreateThread("alpha", "Same project label", "Same match", Selection);
            store.SetThreadTag(first.ThreadId, "Review", true);
            store.SetThreadTag(folded.ThreadId, "review", true);
            store.SetThreadTag(remote.ThreadId, "Review", true);
            store.SetThreadTag(archived.ThreadId, "Review", true);
            store.SetThreadTag(archived.ThreadId, "Archive only", true);
            store.WriteThreadUiStates([
                new KeyValuePair<string, ThreadUiState>(archived.ThreadId, new(false, false, true, null, true, null, null, null))
            ]);

            var workspace = new MainWindowViewModel(store) { ActiveThread = first };
            var sidebar = new WorkspaceSidebar { DataContext = workspace };
            var window = new Window { Width = 450, Height = 750, Content = sidebar };
            window.Show();
            try
            {
                Pump(280);
                var filter = sidebar.FindControl<Button>("SidebarTagFilterButton")!;
                Require(filter.IsEffectivelyVisible && workspace.RecentThreads.Count == 3,
                    "the actual persistent sidebar exposes its tag filter but not archived rows");
                var menu = OpenMenu();
                Require(menu.Items.OfType<MenuItem>().Select(item => item.Header).OfType<string>().SequenceEqual(
                    ["清除会话标签筛选", "Review", "review", "隐藏带标签的会话"]),
                    "menu retains distinct case and excludes archived-only labels");
                Choose(menu, "Review");
                Require(workspace.HasSidebarTagFilter && workspace.RecentThreads.Select(row => row.Thread.ThreadId)
                    .ToHashSet().SetEquals([first.ThreadId, remote.ThreadId]) &&
                    workspace.ActiveThread?.ThreadId == first.ThreadId,
                    "tag selects exact stored IDs without changing the active conversation");
                Require(filter.Classes.Contains("selected"), "selector shows a persistent active state");

                workspace.ToggleProjectFilter(first);
                Require(workspace.RecentThreads.Single().Thread.ThreadId == first.ThreadId,
                    "tag selection intersects a project scope even when project names agree");
                workspace.SelectThreadCommand.Execute(remote);
                var threadCount = store.ListThreads().Count;
                workspace.OpenNewThreadCommand.Execute(null);
                Require(workspace.IsNewThreadOpen && workspace.NewThreadProject?.Id == first.ProjectId &&
                    workspace.ActiveThread?.ThreadId == remote.ThreadId && store.ListThreads().Count == threadCount,
                    "new-thread chooser uses the one exact scoped project without switching or creating a thread");
                workspace.CloseOverlayCommand.Execute(null);
                workspace.SelectThreadCommand.Execute(first);
                var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                search.Text = "Same match";
                Pump(180);
                Require(workspace.SearchResults.Single().Row.Thread.ThreadId == first.ThreadId,
                    "real sidebar search recognizes only the current exact tag and project intersection");
                workspace.ToggleThreadSelection(first);
                Require(workspace.IsBatchSelection, "the visible thread can still be selected");
                Choose(OpenMenu(), "review");
                Require(workspace.SearchResults.Single().Row.Thread.ThreadId == folded.ThreadId && !workspace.IsBatchSelection &&
                    workspace.ActiveThread?.ThreadId == first.ThreadId,
                    "switching tags cancels hidden selections without changing active chat or clearing search");
                search.Text = "";
                Pump(120);
                Require(workspace.RecentThreads.Single().Thread.ThreadId == folded.ThreadId,
                    "clearing search retains the chosen tag");
                Choose(OpenMenu(), "清除会话标签筛选");
                Require(workspace.RecentThreads.Select(row => row.Thread.ThreadId).ToHashSet().SetEquals([first.ThreadId, folded.ThreadId]) &&
                    store.ReadSetting("workspace.sidebar.thread-tag") == "",
                    "reset clears only the tag, not the project, with no archive widening");
                ToggleHidden("Review");
                Require(workspace.RecentThreads.Single().Thread.ThreadId == folded.ThreadId &&
                    filter.Classes.Contains("selected") &&
                    store.ReadSetting("workspace.sidebar.hidden-thread-tags") == "Review",
                    "native hide menu excludes exact matches only, independently of the include choice");
                search.Text = "Same match";
                Pump(180);
                Require(workspace.SearchResults.Single().Row.Thread.ThreadId == folded.ThreadId,
                    "native search does not return a thread hidden by its exact tag");
                search.Text = "";
                Pump(120);
                ToggleHidden("review");
                Require(workspace.ShowEmptySidebarTagFilter && workspace.RecentThreads.Count == 0,
                    "multiple exact hidden tags can leave the sidebar empty without restoring hidden rows");
                ToggleHidden("review");
                Choose(OpenMenu(), "review");
                var edit = typeof(MainWindowViewModel).GetMethod("SetThreadTag",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                Task.Run(() => edit.Invoke(workspace, [folded.ThreadId, "review", false])).GetAwaiter().GetResult();
                Pump(100);
                Require(workspace.ShowEmptySidebarTagFilter && workspace.SidebarTagFilter == "review",
                    "an off-UI-thread edit refreshes the current filter without widening an empty scope");
                Task.Run(() => edit.Invoke(workspace, [folded.ThreadId, "review", true])).GetAwaiter().GetResult();
                Pump(100);
                Require(workspace.RecentThreads.Single().Thread.ThreadId == folded.ThreadId,
                    "restoring a tag selects its row again");
            }
            finally { window.Close(); }

            using var reopened = new SqliteOrchestrationEngine(database);
            var restored = new MainWindowViewModel(reopened);
            Require(restored.RecentThreads.Single().Thread.ThreadId == folded.ThreadId && restored.SidebarTagFilter == "review",
                "project and tag preferences both regain their exact selection after reopen");
            Require(reopened.ReadSetting("workspace.sidebar.hidden-thread-tags") == "Review" &&
                restored.HasSidebarTagScope && restored.RecentThreads.Single().Thread.ThreadId == folded.ThreadId,
                "independent native hide choice survives reopening the persistent application profile");
            reopened.WriteSetting("workspace.sidebar.hidden-thread-tags", "Review\nreview");
            var allHidden = new MainWindowViewModel(reopened);
            Require(allHidden.ShowEmptySidebarTagFilter && allHidden.ActiveThread is null,
                "startup never uses a hidden row as its fallback conversation");
            reopened.WriteSetting("workspace.sidebar.hidden-thread-tags", "Review");
            var goalRuntime = new MainWindowViewModel(reopened) { ActiveThread = first };
            const string objective = "Verify the local tray without sending anything";
            reopened.SetThreadGoal(first.ThreadId, null, objective);
            var composer = new Composer { DataContext = goalRuntime };
            var composeWindow = new Window { Width = 550, Height = 420, Content = composer };
            composeWindow.Show();
            try
            {
                Pump(180);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var menu = input.ContextMenu!;
                menu.Open(input);
                Pump(60);
                var recommendation = menu.Items.OfType<MenuItem>().Single(item => item.Name == "RecommendedComposerPrompts")
                    .Items.OfType<MenuItem>().Single(item => item.Name == "RecommendedPrompt_savedGoal");
                Require(recommendation.IsVisible, "saved objective has an explicit contextual recommendation");
                recommendation.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Pump(140);
                Require(goalRuntime.ComposerText.Contains(objective, StringComparison.Ordinal) &&
                    reopened.ReadComposerDraft(first.ThreadId) == goalRuntime.ComposerText &&
                    reopened.GetThread(first.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                    "clicking the goal recommendation fills the visible and durable draft only, with no turn or queue entry");
            }
            finally { composeWindow.Close(); }

            ContextMenu OpenMenu()
            {
                var anchor = sidebar.FindControl<Button>("SidebarTagFilterButton")!;
                Click(window, anchor, 100);
                return anchor.ContextMenu ?? throw new InvalidOperationException("The real tag filter menu did not open.");
            }

            void ToggleHidden(string label)
            {
                var menu = OpenMenu();
                var hide = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "隐藏带标签的会话"));
                hide.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, label))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Pump(180);
            }

            void Choose(ContextMenu menu, string label)
            {
                var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, label));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Pump(180);
            }
        }
        finally { folder.Delete(recursive: true); }
        Console.WriteLine("Sidebar tags and goal recommendations: exact identity, project/search/archive, reopen, and draft-only selection.");
    }
}
