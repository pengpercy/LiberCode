using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void SideChatInheritance()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-side-chat-inheritance-");
        try
        {
            var db = Path.Combine(root.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture", root.FullName);
            var selection = new ModelSelection("inheritance-fixture", ProviderDriverKind.Claude, "fixture-model", "");
            var parents = Enum.GetValues<RuntimeMode>().Select(mode => store.CreateThread("fixture", "Fixture",
                mode.ToString(), selection, mode)).ToArray();
            var sides = parents.Select(parent => store.CreateLocalSideChat(parent.ThreadId, parent.ProjectId,
                "Side", selection, parent.RuntimeMode, parent.InteractionMode)!).ToArray();
            Require(sides.All(side => side is not null), "an ordinary root can start a local side conversation");
            using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db))
            {
                foreach (var (parent, side) in parents.Zip(sides))
                    Require(reopened.GetThread(side.ThreadId) is { } saved && saved.RuntimeMode == parent.RuntimeMode &&
                        saved.LocalSideChatParentId == parent.ThreadId,
                        "all four parent permission modes persist on explicitly related side chats");
            }
            var ordinaryFork = store.ForkThread(sides[3].ThreadId, "Ordinary fork of side");
            Require(ordinaryFork.LocalSideChatParentId is null && ordinaryFork.RuntimeMode == RuntimeMode.FullAccess,
                "an ordinary fork of a side conversation keeps permissions without the side marker");

            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var delegated = store.CreateThread("fixture", "Fixture", "Existing local delegated child", selection);
            var now = DateTimeOffset.UtcNow;
            var task = new DelegatedTaskRecord("fixture-delegation", parents[0].ThreadId, delegated.ThreadId, "Synthetic task",
                selection, DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, now, now);
            typeof(SqliteOrchestrationEngine).GetMethod("WriteDelegatedTask", hidden)!.Invoke(store, [task, false]);
            var count = store.ListThreads().Count;
            foreach (var source in new[] { sides[0], delegated })
                Require(store.CreateLocalSideChat(source.ThreadId, source.ProjectId, "Must not be created", selection,
                    source.RuntimeMode, source.InteractionMode) is null,
                    "the durable side-chat API rejects nested and explicitly delegated local sources");
            Require(store.ListThreads().Count == count, "declined sources write no additional conversation");

            var executable = Path.Combine(root.FullName, "must-not-launch");
            File.WriteAllText(executable, "#!/bin/sh\nexit 17\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var workspace = new MainWindowViewModel(store, staticPreview: false);
            var type = typeof(MainWindowViewModel);
            try
            {
                var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                    [new(selection.ModelId, "Fixture", selection.Driver, [], "")],
                    new ProviderConfiguration(BinaryPath: executable, HomePath: root.FullName));
                type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new[] { provider });
                var driver = new LocalSideChatFixtureDriver();
                var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(workspace)!;
                ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter).GetField("_drivers", hidden)!
                    .GetValue(router)!)[driver.Kind] = driver;
                var confirm = type.GetProperty("ConfirmComposerSideChat", hidden)!;
                var confirmations = 0;
                var revokeRoute = false;
                confirm.SetValue(workspace, (Func<ThreadRecord, Task<bool>>)(parent =>
                {
                    confirmations++;
                    using var otherWindow = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                    if (revokeRoute)
                        otherWindow.WriteSetting(ProjectConfiguration.SettingKey(parent.ProjectId),
                            new ProjectConfiguration { DisabledProviderInstances = [selection.InstanceId] }.Serialize());
                    else
                        otherWindow.SetRuntimeMode(parent.ThreadId, RuntimeMode.ApprovalRequired);
                    return Task.FromResult(true);
                }));

                foreach (var source in new[] { sides[0], delegated })
                {
                    Send(source, "/side leave this unchanged");
                    Require(confirmations == 0 && driver.Requests.Count == 0 && store.ListThreads().Count == count,
                        "nested/delegated drafts never reach confirmation, creation or the offline provider");
                }
                Send(parents[3], "/side leave this after permissions change");
                Require(confirmations == 1 && driver.Requests.Count == 0 && store.ListThreads().Count == count &&
                    store.GetThread(parents[3].ThreadId)?.RuntimeMode == RuntimeMode.ApprovalRequired,
                    "a permission change during confirmation requires another attempt and never dispatches the old authority");
                revokeRoute = true;
                Send(parents[1], "/side leave this after the project changes");
                Require(confirmations == 2 && driver.Requests.Count == 0 && store.ListThreads().Count == count,
                    "a provider disabled by the project during confirmation cannot create an empty side thread");
                Send(parents[1], "/side do not reconfirm a project-disabled provider");
                Require(confirmations == 2 && driver.Requests.Count == 0 && store.ListThreads().Count == count,
                    "an already disabled provider is refused before prompting again");
            }
            finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }

            void Send(ThreadRecord source, string draft)
            {
                workspace.ActiveThread = store.GetThread(source.ThreadId);
                workspace.ComposerText = draft;
                var sent = workspace.SendPromptCommand.ExecuteAsync(null);
                for (var tick = 0; tick < 100 && !sent.IsCompleted; tick++) Pump(15);
                type.GetMethod("FlushComposerTextDraft", hidden)!.Invoke(workspace, []);
                Require(sent.IsCompletedSuccessfully && workspace.ComposerText == draft &&
                    store.ReadComposerDraft(source.ThreadId) == draft,
                    "refusal leaves the authored draft both visible and in SQLite");
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
