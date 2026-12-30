using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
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
    internal static void NativeLocalResponseForkGroup()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-fork-group", sourceTitle = "Side chat parent", response = "SOURCE";
        const string peerDraft = "Unrelated peer draft", sourceDraft = "Unsent original draft";
        Run("positive");
        Run("disabled");
        Run("collision");
        Run("stale");
        DirectRefusals();
        Console.WriteLine("Native local fork group refusal controls: disabled, title collision, stale exact document, malformed/budget/durable owner, active native child and side creation preserve original fork behavior and unrelated data.");
        Console.WriteLine("Native local fork group accepted: actual first and later response forks share exact group; disabled, collision, stale, malformed, budget, durable-owner, active-native-child and side controls; durable guard and focus preserved.");

        void DirectRefusals()
        {
            using var directory = new TempInspectorFindDirectory();
            var path = Path.Combine(directory.Root.FullName, "refusal.db");
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting($"project.location:{project}", directory.Root.FullName);
            var source = store.CreateThread(project, "Fixture", "Bounded source", Selection);
            var turn = store.AppendTurn(source.ThreadId, "Original prompt", response, Selection);
            source = store.GetThread(source.ThreadId)!;
            var peer = store.CreateThread(project, "Fixture", "Independent member", Selection);
            var method = typeof(SqliteOrchestrationEngine).GetMethod("ForkLocalResponseWithSidebarGroup",
                BindingFlags.Instance | BindingFlags.Public)!;
            var original = JsonSerializer.Serialize(observer.GetThread(source.ThreadId), LiberCodeJsonContext.Default.ThreadRecord);
            var raw = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true)!;
            Require(SidebarActiveGroupDocument.TryRead(raw, out var initial), "enabled bounded document");
            var peerRaw = SidebarActiveGroupDocument.Move(raw, initial.Revision, project, peer.ThreadId, null, "Bounded peer", null)!;
            Require(SidebarActiveGroupDocument.TryRead(peerRaw, out var peerState), "bounded peer group");
            var peerGroup = peerState.Projects.Single().Groups.Single().Id;
            var bounded = peerRaw;
            for (var i = 0; i < 254; i++)
            {
                Require(SidebarActiveGroupDocument.TryRead(bounded, out var before), "bounded fixture intermediate document");
                bounded = SidebarActiveGroupDocument.Move(bounded, before.Revision, project, $"fixture-member-{i}", null, null, peerGroup)!;
            }
            Require(SidebarActiveGroupDocument.TryRead(bounded, out var full) && full.Projects.Single().Members.Length == 255,
                "bounded source grouping would stage the 256th member then exceed the cap on fork; no half-group allowed");
            Refuse("{", "Malformed");
            Refuse(bounded, "Member cap");
            store.WriteSetting($"project.settings:{project}", "{");
            Refuse(peerRaw, "Malformed current project configuration");
            store.WriteSetting($"project.settings:{project}", "{}");
            var native = new DelegatedTaskRecord("fixture-native-task", source.ThreadId, null, "Inert native child",
                Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Running, null,
                DateTimeOffset.UtcNow, null, IsNative: true);
            var writeTask = typeof(SqliteOrchestrationEngine).GetMethod("WriteDelegatedTask", hidden)!;
            writeTask.Invoke(store, [native, false]);
            Refuse(peerRaw, "Active native child on durable parent");
            writeTask.Invoke(store, [native with { State = DelegatedTaskState.Completed, CompletedAt = DateTimeOffset.UtcNow }, false]);
            store.WriteThreadUiStates([KeyValuePair.Create(source.ThreadId,
                new ThreadUiState(false, false, false, DateTimeOffset.UtcNow.AddHours(1), true, 0, null, null))]);
            Refuse(peerRaw, "Current durable snooze");

            void Refuse(string document, string label)
            {
                observer.WriteSetting(SidebarActiveGroupDocument.Key, document);
                object?[] args = [source, turn.TurnId, label, directory.Root.FullName, document, false];
                var fork = (ThreadRecord)method.Invoke(store, args)!;
                Require(args[5] is false && observer.ReadSetting(SidebarActiveGroupDocument.Key) == document &&
                    observer.GetThread(fork.ThreadId) is { Turns: [var inherited], ForkedFrom: { } origin } &&
                    origin.ThreadId == source.ThreadId && origin.TurnId == turn.TurnId &&
                    inherited.IsInherited && inherited.AssistantMarkdown == response &&
                    JsonSerializer.Serialize(observer.GetThread(source.ThreadId), LiberCodeJsonContext.Default.ThreadRecord) == original &&
                    observer.ReadComposerQueue().Count == 0,
                    $"exact scoped fork must succeed without any group write for {label}");
            }
        }

        void Run(string vector)
        {
            using var directory = new TempInspectorFindDirectory();
            var path = Path.Combine(directory.Root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting($"project.location:{project}", directory.Root.FullName);
            var source = store.CreateThread(project, "Fixture", sourceTitle, Selection);
            var turn = store.AppendTurn(source.ThreadId, "Original prompt", response, Selection);
            source = store.GetThread(source.ThreadId)!;
            var peer = store.CreateThread(project, "Fixture", "Independent member", Selection);
            store.WriteComposerDraft(source.ThreadId, sourceDraft);
            store.WriteComposerDraft(peer.ThreadId, peerDraft);
            store.WriteThreadUiStates([
                KeyValuePair.Create(source.ThreadId, new ThreadUiState(false, false, false, null, true, 0, null, null)),
                KeyValuePair.Create(peer.ThreadId, new ThreadUiState(false, false, false, null, true, 1, null, null))]);
            var raw = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true)!;
            Require(SidebarActiveGroupDocument.TryRead(raw, out var enabled), "synthetic enabled group is valid");
            raw = SidebarActiveGroupDocument.Move(raw, enabled.Revision, project, peer.ThreadId, null,
                vector == "collision" ? sourceTitle : "Independent group", null)!;
            Require(SidebarActiveGroupDocument.TryRead(raw, out var seeded), "synthetic independent group is valid");
            var peerGroup = seeded.Projects.Single().Groups.Single();
            var folded = SidebarActiveGroupFold.Change(null, Guid.Empty,
                new SidebarActiveGroupFoldKey(project, peerGroup.Id), collapsed: true)!;
            store.WriteSetting(SidebarActiveGroupFold.Key, folded);
            if (vector == "disabled") raw = SidebarActiveGroupDocument.SetEnabled(raw, seeded.Revision, false)!;
            store.WriteSetting(SidebarActiveGroupDocument.Key, raw);

            // Existing independent side-chat creation is deliberately unchanged.
            var side = store.CreateLocalSideChat(source.ThreadId, project, "Side chat", Selection,
                source.RuntimeMode, source.InteractionMode)!;
            Require(side is not null && side.LocalSideChatParentId == source.ThreadId &&
                observer.ReadSetting(SidebarActiveGroupDocument.Key) == raw && Group(source.ThreadId) is null &&
                Group(side.ThreadId) is null && Group(peer.ThreadId) == peerGroup.Id,
                "existing side chat leaves parent and child ungrouped, unrelated membership unchanged");
            if (side is null) throw new InvalidOperationException("Existing side chat was not created.");
            var sourceBytes = Payload(source.ThreadId);
            var peerBytes = Payload(peer.ThreadId);
            var sideBytes = Payload(side.ThreadId);
            var sourceEvents = observer.GetEvents(source.ThreadId).ToArray();
            var sourceDraftGuard = observer.ReadComposerDraftWriteGuard(source.ThreadId);
            var peerDraftGuard = observer.ReadComposerDraftWriteGuard(peer.ThreadId);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
            try
            {
                window.Show(); window.Activate(); Pump(200);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                SelectSource();
                Require(vm.ActiveThread?.ThreadId == source.ThreadId && window.IsActive &&
                    Group(source.ThreadId) is null && Group(side.ThreadId) is null && Unchanged(),
                    "actual selected ordinary source, inert unchanged side and exact unrelated history/drafts/fold");
                if (vector == "stale")
                {
                    var staleRaw = raw;
                    var changed = SidebarActiveGroupDocument.Rename(staleRaw, seeded.Revision, project, peerGroup.Id, "Externally changed group")!;
                    Require(changed is not null, "concurrent peer document can be revised externally");
                    if (changed is null) throw new InvalidOperationException("Concurrent peer document was not revised.");
                    observer.WriteSetting(SidebarActiveGroupDocument.Key, changed);
                    raw = changed;
                    // Direct invocation of only the scoped existing fork API
                    // after OLD red, equivalent stale receipt captured earlier.
                    // Same fixture compiles against pre-feature assembly.
                    var method = typeof(SqliteOrchestrationEngine).GetMethod("ForkLocalResponseWithSidebarGroup",
                        BindingFlags.Instance | BindingFlags.Public)!;
                    object?[] args = [source, turn.TurnId, "Stale receipt ordinary fork", directory.Root.FullName, staleRaw, false];
                    var stale = (ThreadRecord)method.Invoke(store, args)!;
                    Require(args[5] is false && ExactFork(stale) && Group(stale.ThreadId) is null &&
                        Group(source.ThreadId) is null && observer.ReadSetting(SidebarActiveGroupDocument.Key) == changed,
                        "the existing durable fork transaction refuses exact stale group receipt without half-membership");
                }

                var first = Fork();
                Require(ExactFork(first) && vm.ActiveThread?.ThreadId == first.ThreadId && window.IsActive && Unchanged(),
                    "actual physical response fork has one inherited selected durable result, exact unchanged source and side");
                if (vector == "positive")
                {
                    Console.WriteLine("Native local fork group preflight: actual selected ordinary completed source and physical fork, independent durable source and side retained.");
                    if (Group(source.ThreadId) is null && Group(first.ThreadId) is null && Header(sourceTitle) is null &&
                        observer.ReadSetting(SidebarActiveGroupDocument.Key) == raw)
                        Console.WriteLine("Native local fork group OLD red: actual ordinary response fork exists but source and fork have no group.");
                    Require(Group(source.ThreadId) is { } id && id != peerGroup.Id && Group(first.ThreadId) == id &&
                        Header(sourceTitle) is { IsChecked: true } && Row(first.ThreadId) is not null && Row(source.ThreadId) is not null,
                        "native local fork group red: first ordinary response fork must atomically publish and mount both exact members");
                    var groupId = Group(source.ThreadId)!.Value;
                    var firstImage = Payload(first.ThreadId);
                    SelectSource();
                    var second = Fork();
                    Require(ExactFork(second) && second.ThreadId != first.ThreadId && Group(source.ThreadId) == groupId &&
                        Group(first.ThreadId) == groupId && Group(second.ThreadId) == groupId && Group(side.ThreadId) is null &&
                        Group(peer.ThreadId) == peerGroup.Id && Payload(first.ThreadId) == firstImage &&
                        Header(sourceTitle) is { IsChecked: true } && Row(second.ThreadId) is not null &&
                        Row(first.ThreadId) is not null && Row(source.ThreadId) is not null && Unchanged(),
                        "the actual later fork reuses exact group ID without adding a group or changing other owners");
                    Require(SidebarActiveGroupDocument.TryRead(observer.ReadSetting(SidebarActiveGroupDocument.Key), out var persisted) &&
                        persisted.Projects.Single().Groups.Length == 2 &&
                        persisted.Projects.Single().Groups.Single(g => g.Id == groupId).Name == sourceTitle &&
                        persisted.Projects.Single().Members.Where(m => m.GroupId == groupId).Select(m => m.ThreadId).ToHashSet()
                            .SetEquals([source.ThreadId, first.ThreadId, second.ThreadId]),
                        "independent group document contains precisely the source and two inherited targets");
                    Console.WriteLine("Native local fork group first and second: actual sidebar source and two inherited targets share exact durable name and group ID.");
                }
                else
                {
                    Require(Group(source.ThreadId) is null && Group(first.ThreadId) is null &&
                        observer.ReadSetting(SidebarActiveGroupDocument.Key) == raw && Group(peer.ThreadId) == peerGroup.Id &&
                        Group(side.ThreadId) is null && Unchanged(),
                        "unsupported disabled, collision or stale document leaves actual ordinary fork behavior and group bytes untouched");
                }
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var states = reopened.ReadThreadUiStates();
                Require(reopened.ReadSetting(SidebarActiveGroupDocument.Key) == observer.ReadSetting(SidebarActiveGroupDocument.Key) &&
                    reopened.ReadSetting(SidebarActiveGroupFold.Key) == folded && states[source.ThreadId].SortIndex < states[peer.ThreadId].SortIndex &&
                    reopened.ReadComposerDraft(source.ThreadId) == sourceDraft && reopened.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                    reopened.ReadComposerQueue().Count == 0 && reopened.GetThread(side.ThreadId)?.LocalSideChatParentId == source.ThreadId,
                    "fresh independent SQLite preserves existing source/peer order, folds, drafts, queue and side parent");

                void SelectSource()
                {
                    WaitFor(() => Row(source.ThreadId) is not null, "actual ordinary sidebar source is mounted");
                    ClickOwned(Row(source.ThreadId)!);
                    WaitFor(() => vm.ActiveThread?.ThreadId == source.ThreadId && vm.ActiveTurns.Any(item => item.Record.TurnId == turn.TurnId),
                        "physical sidebar source selection owns the exact completed response");
                }
                ThreadRecord Fork()
                {
                    Button? button = null;
                    WaitFor(() => (button = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(item =>
                        item.IsEffectivelyVisible && item.Content is SymbolIcon { IconKey: "ForkMessageIcon" } &&
                        item.DataContext is ChatTurnViewModel owner && owner.Record.TurnId == turn.TurnId &&
                        vm.ActiveTurns.Contains(owner) && owner.CanForkResponse)) is not null,
                        "actual current response's existing Fork button is mounted");
                    ClickOwned(button!);
                    WaitFor(() => vm.ActiveThread is { } selected && selected.ThreadId != source.ThreadId &&
                        selected.ForkedFrom is { } origin && origin.ThreadId == source.ThreadId && origin.TurnId == turn.TurnId &&
                        observer.GetThread(selected.ThreadId) is not null,
                        "physical Fork selects precisely the newly durable inherited response");
                    Pump(140);
                    return observer.GetThread(vm.ActiveThread!.ThreadId)!;
                }
                void ClickOwned(Control control)
                {
                    control.BringIntoView();
                    Point? point = null;
                    WaitFor(() =>
                    {
                        if (!window.IsActive || !control.IsAttachedToVisualTree() || !control.IsEffectivelyVisible ||
                            !control.IsEffectivelyEnabled || !control.IsArrangeValid || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
                            return false;
                        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
                        if (center is not { } at) return false;
                        window.MouseMove(at);
                        if (window.InputHitTest(at) is not Visual hit ||
                            !(ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit))) return false;
                        point = at; return true;
                    }, "actual control center owns the physical pointer");
                    window.MouseDown(point!.Value, MouseButton.Left); window.MouseUp(point.Value, MouseButton.Left);
                    Pump(160);
                }
                Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
                ToggleButton? Header(string name) => sidebar.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Name == "SidebarActiveGroupDisclosure" &&
                    button.DataContext is SidebarActiveGroupSection section && section.Name == name);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
            Guid? Group(string id)
            {
                Require(SidebarActiveGroupDocument.TryRead(observer.ReadSetting(SidebarActiveGroupDocument.Key), out var state),
                    "independent group document valid");
                return state.Projects.SelectMany(project => project.Members).SingleOrDefault(member => member.ThreadId == id)?.GroupId;
            }
            string Payload(string id) => JsonSerializer.Serialize(observer.GetThread(id), LiberCodeJsonContext.Default.ThreadRecord);
            bool ExactFork(ThreadRecord fork) => fork is { Turns: [var inherited], ForkedFrom: { } origin } &&
                origin.ThreadId == source.ThreadId && origin.TurnId == turn.TurnId &&
                inherited.IsInherited && inherited.TurnId != turn.TurnId && inherited.AssistantMarkdown == response &&
                fork.ProjectId == project && fork.LocalSideChatParentId is null;
            bool Unchanged() => Payload(source.ThreadId) == sourceBytes && Payload(peer.ThreadId) == peerBytes &&
                Payload(side.ThreadId) == sideBytes && observer.GetEvents(source.ThreadId).SequenceEqual(sourceEvents) &&
                observer.ReadComposerDraftWriteGuard(source.ThreadId) == sourceDraftGuard &&
                observer.ReadComposerDraftWriteGuard(peer.ThreadId) == peerDraftGuard &&
                observer.ReadSetting(SidebarActiveGroupFold.Key) == folded && observer.ReadComposerQueue().Count == 0;
        }
    }
}
