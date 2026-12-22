using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeSidebarGroupDraft()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "fixture-local-group-draft", ordinaryBody = "Ordinary unsent draft";
        var root = Directory.CreateTempSubdirectory("libercode-native-group-draft-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var model = new ModelSelection("fixture-group-start", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(model.InstanceId, model.Driver, "Offline fixture", "", true, true,
                [new(model.ModelId, "Fixture model", model.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{projectId}", root.FullName);
            var a = store.CreateThread(projectId, "Fixture checkout", "Existing member A", model);
            var b = store.CreateThread(projectId, "Fixture checkout", "Existing member B", model);
            var groupSetting = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true);
            Require(SidebarActiveGroupDocument.TryRead(groupSetting, out var enabled), "valid group fixture");
            groupSetting = SidebarActiveGroupDocument.Move(groupSetting, enabled.Revision, projectId, a.ThreadId, null, "Launch", null);
            Require(SidebarActiveGroupDocument.TryRead(groupSetting, out var single), "valid first group fixture");
            groupSetting = SidebarActiveGroupDocument.Move(groupSetting, single.Revision, projectId, b.ThreadId, null, "Follow-up", null);
            Require(SidebarActiveGroupDocument.TryRead(groupSetting, out var grouped) && grouped.Projects.Single().Groups.Length == 2,
                "valid two-group fixture");
            store.WriteSetting(SidebarActiveGroupDocument.Key, groupSetting!);
            Require(store.WriteProjectComposerDraft(projectId, ordinaryBody, previousRevision: null) is not null,
                "the unrelated ordinary project draft already exists");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(root.FullName, "fixture.sqlite"));
            var vm = new MainWindowViewModel(store) { ActiveThread = a };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var driver = new SidebarDraftPromotionFixture();
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                Require(vm.ActiveThread?.ThreadId == a.ThreadId && observer.ReadProjectComposerDraft(projectId)?.Body == ordinaryBody &&
                    observer.GetThread(a.ThreadId)?.Turns.Count == 0 && observer.GetThread(b.ThreadId)?.Turns.Count == 0,
                    "the ordinary draft, selected real thread and zero-turn witnesses are intact");
                const string launchBody = "Review this work in Launch.", otherBody = "Follow up in a separate group.";
                var owned = Open("Launch");
                Require(Input(owned).Text == "", "group A never opens the existing ordinary draft");
                TypeAndClose(owned, launchBody);
                owned = Open("Follow-up");
                Require(Input(owned).Text == "", "group B never opens group A's text");
                TypeAndClose(owned, otherBody);
                owned = Open("Launch");
                Require(Input(owned).Text == launchBody && driver.Requests.Count == 0 &&
                    observer.ReadProjectComposerDraft(projectId)?.Body == ordinaryBody, "group A reuses its own draft without sending");
                var send = owned.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "SendSidebarGroupedDraft");
                WaitFor(() => send.IsEffectivelyEnabled, "the real dialog has the inert model and enables explicit Send");
                var remote = provider with { Configuration = provider.Configuration! with { RemoteHost = "offline-test-only" } };
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { remote });
                PointerClick(owned, send, MouseButton.Left);
                WaitFor(() => owned.GetVisualDescendants().OfType<TextBlock>().Any(x =>
                    x.Name == "SidebarGroupedDraftStatus" && x.IsEffectivelyVisible),
                    "switching the same selected instance to SSH before send leaves the dialog open");
                Require(driver.Requests.Count == 0 && observer.ListThreads().Count == 2 && Input(owned).Text == launchBody,
                    "the late SSH change produces no thread or request and keeps the isolated first draft");
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
                vm.SelectedProvider = provider;
                vm.SelectedModel = provider.Models[0];
                PointerClick(owned, send, MouseButton.Left);
                WaitFor(() => !owned.IsVisible && driver.Requests.Count == 1 && vm.ActiveThread?.ThreadId != a.ThreadId &&
                    vm.ActiveThread?.ThreadId != b.ThreadId, "explicit Send opens the new conversation and makes exactly one inert request");
                var created = vm.ActiveThread!;
                var launchGroup = grouped.Projects.Single().Groups.Single(x => x.Name == "Launch").Id;
                var followupGroup = grouped.Projects.Single().Groups.Single(x => x.Name == "Follow-up").Id;
                Require(SidebarActiveGroupDocument.TryRead(observer.ReadSetting(SidebarActiveGroupDocument.Key), out var final) &&
                    final.Projects.Single().Members.Single(x => x.ThreadId == created.ThreadId).GroupId == launchGroup &&
                    observer.ReadSidebarGroupDraft(projectId, launchGroup, root.FullName)?.Body == "" &&
                    observer.ReadSidebarGroupDraft(projectId, followupGroup, root.FullName)?.Body == otherBody &&
                    observer.ReadProjectComposerDraft(projectId)?.Body == ordinaryBody &&
                    driver.Requests[0].ConversationOwnerId == created.ThreadId && driver.Requests[0].Prompt.Contains(launchBody, StringComparison.Ordinal) &&
                    driver.Requests[0].WorkingDirectory == root.FullName && driver.Requests[0].Launch?.Remote is null &&
                    driver.Requests[0].RuntimeMode == RuntimeMode.ApprovalRequired && driver.Requests[0].InteractionMode == InteractionMode.Default &&
                    (driver.Requests[0].AdditionalWorkingDirectories?.Count ?? 0) == 0,
                    "the durable owned group, draft consumption, other drafts and exact provider request agree before provider completion");
                driver.Release.TrySetResult();
                WaitFor(() => observer.GetThread(created.ThreadId)?.Turns.SingleOrDefault()?.Execution?.Status == ThreadStatus.Completed,
                    "the isolated run completed and persisted exactly one turn");

                var stale = Open("Follow-up");
                Require(Input(stale).Text == otherBody && SidebarActiveGroupDocument.TryRead(
                    observer.ReadSetting(SidebarActiveGroupDocument.Key), out _), "the previously saved peer group draft is still exact");
                Require(observer.TryTransformSetting(SidebarActiveGroupDocument.Key, raw =>
                {
                    if (!SidebarActiveGroupDocument.TryRead(raw, out var groupsBefore)) return null;
                    return SidebarActiveGroupDocument.Dissolve(raw, groupsBefore.Revision, projectId, followupGroup);
                }), "the second handle dissolves only the open group using its exact revision");
                var staleSend = stale.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "SendSidebarGroupedDraft");
                PointerClick(stale, staleSend, MouseButton.Left);
                WaitFor(() => stale.GetVisualDescendants().OfType<TextBlock>().Any(x =>
                    x.IsEffectivelyVisible && x.Name == "SidebarGroupedDraftStatus"),
                    "a group dissolved after the dialog opened reports refusal without closing the editor");
                Require(Input(stale).Text == otherBody && driver.Requests.Count == 1 &&
                    observer.ListThreads().Count == 3 && observer.ReadProjectComposerDraft(projectId)?.Body == ordinaryBody,
                    "the stale group is not recreated, no ghost conversation or request is emitted, and ordinary input is untouched");
                PointerClick(stale, stale.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "SaveAndCloseSidebarGroupedDraft"),
                    MouseButton.Left);
                WaitFor(() => !stale.IsVisible, "closing the unchanged refused editor preserves its recoverable text");

                MenuItem? recover = null;
                for (var attempt = 0; attempt < 3 && recover is null; attempt++)
                {
                    var anchor = sidebar.GetVisualDescendants().OfType<Button>().First(x =>
                        x.IsEffectivelyVisible && x.Classes.Contains("threadRow") &&
                        x.DataContext is ThreadRow row && row.Thread.ThreadId == b.ThreadId);
                    PointerClick(window, anchor, MouseButton.Right);
                    Pump(60);
                    recover = window.OpenedPopups.Select(x => x.Child).OfType<ContextMenu>().Where(x => x.IsOpen)
                        .SelectMany(x => x.Items.OfType<MenuItem>()).SingleOrDefault(x => x.Name == "SidebarRecoverGroupedDrafts");
                }
                Require(recover is { IsEffectivelyEnabled: true }, "a project conversation offers explicit retired draft recovery");
                PointerClick(TopLevel.GetTopLevel(recover!)!, recover!, MouseButton.Left);
                Window? recovery = null;
                WaitFor(() => (recovery = window.OwnedWindows.SingleOrDefault(x => x is
                    { Name: "SidebarGroupedDraftRecovery", IsVisible: true })) is not null, "recovery opens the project's own read-only draft");
                var recovered = recovery!.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "SidebarGroupedDraftRecoveryText");
                Require(recovered.IsReadOnly && recovered.Text == otherBody && driver.Requests.Count == 1,
                    "recovery preserves exact authored bytes and cannot send the retired group draft");
                recovery.Close();

                Window Open(string name)
                {
                    ToggleButton? header = null;
                    WaitFor(() => (header = sidebar.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(x =>
                        x is { Name: "SidebarActiveGroupDisclosure", IsEffectivelyVisible: true } &&
                        x.DataContext is SidebarActiveGroupSection section && section.Name == name)) is not null,
                        "the named header is mounted for the exact local group");
                    PointerClick(window, header!, MouseButton.Right);
                    MenuItem[] items = [];
                    WaitFor(() => (items = window.OpenedPopups.Select(x => x.Child).OfType<ContextMenu>().Where(x => x.IsOpen)
                        .SelectMany(x => x.Items.OfType<MenuItem>()).ToArray())
                        .Count(x => x.IsEffectivelyEnabled && x.Name is ("SidebarRenameActiveGroup" or "SidebarDissolveActiveGroup")) == 2,
                        "the exact native popup has enabled rename and dissolve actions");
                    var create = items.SingleOrDefault(x => x is
                        { Name: "SidebarNewConversationInActiveGroup", IsEffectivelyVisible: true, IsEffectivelyEnabled: true });
                    Require(create is not null,
                        "native group draft old red: the physically opened group menu cannot create a conversation in that group");
                    PointerClick(TopLevel.GetTopLevel(create!)!, create!, MouseButton.Left);
                    Window? dialog = null;
                    WaitFor(() => (dialog = window.OwnedWindows.SingleOrDefault(x => x is
                        { Name: "SidebarGroupedDraftDialog", IsVisible: true })) is not null,
                        "the exact group opens an owned text editor");
                    Require(dialog!.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "SidebarGroupedDraftIdentity")
                        .Text?.EndsWith(" / " + name, StringComparison.Ordinal) == true, "editor identifies the exact group");
                    return dialog;
                }

                static TextBox Input(Window dialog) =>
                    dialog.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "SidebarGroupedDraftInput");

                static void TypeAndClose(Window dialog, string text)
                {
                    var input = Input(dialog);
                    Require(input.Focus(), "the actual editor can receive input");
                    input.SelectAll();
                    dialog.KeyTextInput(text);
                    WaitFor(() => input.Text == text, "the dialog has the exact authored body");
                    PointerClick(dialog, dialog.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "SaveAndCloseSidebarGroupedDraft"), MouseButton.Left);
                    WaitFor(() => !dialog.IsVisible, "save and close persisted without sending");
                }
            }
            finally
            {
                driver.Release.TrySetResult();
                foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static void PointerClick(TopLevel host, Control control, MouseButton button)
        {
            Point? click = null;
            WaitFor(() =>
            {
                foreach (var x in new[] { .5, .25, .75, .12, .88 })
                foreach (var y in new[] { .5, .25, .75 })
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), host) is { } p &&
                        host.InputHitTest(p) is Visual hit && (ReferenceEquals(control, hit) || control.IsVisualAncestorOf(hit)))
                    {
                        click = p;
                        return true;
                    }
                return false;
            }, "the cursor physically hits the exact group control");
            var point = click!.Value;
            host.MouseMove(point);
            host.MouseDown(point, button);
            host.MouseUp(point, button);
        }

        static void WaitFor(Func<bool> predicate, string reason)
        {
            for (var attempt = 0; attempt < 120 && !predicate(); attempt++) Pump(20);
            Require(predicate(), reason);
        }
    }
}
