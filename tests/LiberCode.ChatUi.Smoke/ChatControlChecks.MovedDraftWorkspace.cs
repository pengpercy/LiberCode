using System.Reflection;
using System.Windows.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void MovedDraftWorkspace()
    {
        if (OperatingSystem.IsWindows()) return;
        Check(newerLocal: false);
        Check(newerLocal: true);
        Check(newerLocal: false, changeDuringPreparation: true);

        static void Check(bool newerLocal, bool changeDuringPreparation = false)
        {
            var root = Directory.CreateTempSubdirectory("libercode-moved-draft-workspace-");
            try
            {
                var db = Path.Combine(root.FullName, "workspace.sqlite");
                var sourcePath = root.CreateSubdirectory("source").FullName;
                var destinationPath = root.CreateSubdirectory("target").FullName;
                var fakeWorktree = root.CreateSubdirectory("target-worktree").FullName;
                var stub = Path.Combine(root.FullName, "not-a-live-provider");
                File.WriteAllText(stub, "#!/bin/sh\nexit 19\n");
                File.SetUnixFileMode(stub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                using var store = new SqliteOrchestrationEngine(db);
                var model = new ModelSelection("moved-workspace-fixture", ProviderDriverKind.Claude, "fixture", "");
                var origin = store.CreateThread("source", "Source", "Unchanged source", model);
                store.WriteSetting("project.location:source", sourcePath);
                store.WriteSetting("project.location:target", destinationPath);
                store.WriteSetting(ProjectConfiguration.SettingKey("source"), new ProjectConfiguration { DefaultModel = model }.Serialize());
                store.WriteSetting(ProjectConfiguration.SettingKey("target"), new ProjectConfiguration { DefaultModel = model }.Serialize());
                const string text = "Plan the destination project";
                store.WriteProjectComposerDraft("source", text, null);
                var type = typeof(MainWindowViewModel);
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                var view = new MainWindowViewModel(store, staticPreview: false);
                var released = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var prepareEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var prepareReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    var provider = new ProviderInstanceInfo(model.InstanceId, model.Driver, "Offline fake", "", true, true,
                        [new(model.ModelId, "Fixture", model.Driver, [], "")],
                        new ProviderConfiguration(BinaryPath: stub, HomePath: root.FullName));
                    type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(view, new[] { provider });
                    var driver = new LocalSideChatFixtureDriver();
                    var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(view)!;
                    ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                        .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;

                    var source = view.Projects.Single(project => project.Id == "source");
                    var target = view.Projects.Single(project => project.Id == "target");
                    var open = type.GetMethod("OpenProjectDraft", hidden)!;
                    open.Invoke(view, [target]);
                    var abandonedTarget = view.ComposerWorktreeOptions!;
                    abandonedTarget.WorkspaceMode = abandonedTarget.WorkspaceModes.Single(item => item.Value == "local");
                    open.Invoke(view, [source]);
                    var sourceOptions = view.ComposerWorktreeOptions!;
                    sourceOptions.WorkspaceMode = sourceOptions.WorkspaceModes.Single(item => item.Value == "local");
                    ((ICommand)type.GetProperty("MoveProjectComposerDraftCommand")!.GetValue(view)!).Execute(target);
                    var movedOptions = view.ComposerWorktreeOptions!;
                    Require(!ReferenceEquals(abandonedTarget, movedOptions) && movedOptions.WorkspaceMode?.Value is null &&
                        view.DraftProject?.Id == "target" && view.ComposerText == text,
                        "the moved draft gets a fresh destination workspace choice, not an editor setting abandoned there earlier");

                    ProjectOption? readFor = null;
                    type.GetProperty("ResolveMovedDraftWorkspaceOverride", hidden)!.SetValue(view,
                        (Func<ProjectOption, Task<bool>>)(async project => { readFor = project; return await released.Task; }));
                    var preparations = 0;
                    type.GetProperty("PrepareMovedDraftWorktreeOverride", hidden)!.SetValue(view,
                        (Func<ProjectOption, Func<bool>, Task<ManagedProjectWorktree?>>)(async (project, canStart) =>
                        {
                            Require(project.Id == "target" && project.Location == destinationPath,
                                "worktree preparation is scoped only to the destination");
                            prepareEntered.TrySetResult();
                            if (changeDuringPreparation) await prepareReleased.Task;
                            if (!canStart()) return null;
                            preparations++;
                            return new(fakeWorktree, destinationPath, fakeWorktree, "fixture", "HEAD", [], []);
                        }));
                    var send = view.SendPromptCommand.ExecuteAsync(null);
                    Require(!send.IsCompleted && readFor == target && preparations == 0 && driver.Requests.Count == 0 &&
                        store.ListThreads().Count == 1 && store.ReadProjectComposerDraft("target")?.Body == text,
                        "first send waits for the destination default without creating a thread, preparing a worktree or consuming the draft");
                    if (newerLocal)
                        movedOptions.WorkspaceMode = movedOptions.WorkspaceModes.Single(item => item.Value == "local");
                    released.TrySetResult(true);
                    if (changeDuringPreparation)
                    {
                        for (var tick = 0; tick < 100 && !prepareEntered.Task.IsCompleted; tick++) Pump(15);
                        Require(prepareEntered.Task.IsCompletedSuccessfully && !send.IsCompleted && preparations == 0,
                            "the target default was accepted but workspace preparation is still awaiting its manager");
                        movedOptions.WorkspaceMode = movedOptions.WorkspaceModes.Single(item => item.Value == "local");
                        prepareReleased.TrySetResult();
                        for (var tick = 0; tick < 100 && !send.IsCompleted; tick++) Pump(15);
                        using var stillUnsent = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                        Require(send.IsCompletedSuccessfully && preparations == 0 && driver.Requests.Count == 0 &&
                            stillUnsent.ListThreads().Count == 1 && stillUnsent.ReadProjectComposerDraft("target")?.Body == text &&
                            stillUnsent.ReadProjectComposerDraft("source") is null && view.ComposerText == text,
                            "a choice change after preparation starts vetoes actual creation and leaves the moved draft available to retry");
                        return;
                    }
                    for (var tick = 0; tick < 200 && (!send.IsCompleted ||
                        !store.ListThreads().Any(thread => thread.ProjectId == "target" &&
                            thread.Turns.Any(turn => turn.AssistantMarkdown == "side answer"))); tick++) Pump(15);
                    Require(send.IsCompletedSuccessfully && preparations == (newerLocal ? 0 : 1) && driver.Requests.Count == 1 &&
                        driver.Requests[0].WorkingDirectory == (newerLocal ? destinationPath : fakeWorktree),
                        "target worktree is used unless an explicit newer destination selection requests the local checkout");
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                    Require(reopened.GetThread(origin.ThreadId)?.Turns.Count == 0 &&
                        reopened.ListThreads().Single(thread => thread.ProjectId == "target").Turns.Single().UserMessage == text &&
                        reopened.ReadProjectComposerDraft("source") is null && reopened.ReadProjectComposerDraft("target") is null,
                        "after reopen exactly the destination first turn uses the moved draft, and the source remains untouched");
                }
                finally
                {
                    released.TrySetResult(false);
                    prepareReleased.TrySetResult();
                    type.GetMethod("CloseOrchestration", hidden)!.Invoke(view, []);
                }
            }
            finally { root.Delete(recursive: true); }
        }
    }
}
