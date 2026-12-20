using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCenteredDraftWorkspaceReopen()
    {
        // Same mounted picker route as the verified V6 Details fixture. No submission.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "centered-draft-workspace", peer = "centered-draft-peer";
        const string body = "Keep this exact centered draft.", peerBody = "Keep the peer draft apart.";
        const string label = "feature", fullRef = "refs/heads/feature";
        var folder = Directory.CreateTempSubdirectory("lc-centered-draft-workspace-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var checkout = folder.CreateSubdirectory("checkout").FullName;
            var other = folder.CreateSubdirectory("peer").FullName;
            Git("init", "-b", "main");
            File.WriteAllText(Path.Combine(checkout, "fixture.txt"), "private fixture\n");
            Git("add", "--", "fixture.txt");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + Path.Combine(folder.FullName, "absent-hooks"),
                "commit", "-qm", "fixture");
            Git("branch", label);
            var headBefore = Git("symbolic-ref", "--short", "HEAD");
            var refsBefore = Git("for-each-ref", "--format=%(refname)%09%(objectname)");
            var worktreesBefore = Git("worktree", "list", "--porcelain");
            var statusBefore = Git("status", "--porcelain=v1", "--untracked-files=all");
            var indexPath = Path.Combine(checkout, ".git", "index");
            var indexBefore = File.ReadAllBytes(indexPath);
            Require(headBefore.Trim() == "main" && statusBefore.Length == 0 &&
                refsBefore.Contains(fullRef + "\t", StringComparison.Ordinal),
                "private Git starts clean on main with a genuine distinct feature ref");

            var db = Path.Combine(folder.FullName, "fixture.sqlite");
            string primaryThread, peerThread, draftId, peerDraftId, peerRevision;
            using (var store = new SqliteOrchestrationEngine(db))
            {
                store.WriteSettings([("project.location:" + project, checkout), ("project.location:" + peer, other),
                    (ProjectConfiguration.SettingKey(project), new ProjectConfiguration { Workspace = "local" }.Serialize()),
                    (ProjectConfiguration.SettingKey(peer), new ProjectConfiguration { Workspace = "local" }.Serialize()),
                    ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
                var origin = store.CreateThread(project, "Fixture", "Original local thread", Selection);
                var otherThread = store.CreateThread(peer, "Peer", "Peer local thread", Selection);
                primaryThread = origin.ThreadId;
                peerThread = otherThread.ThreadId;
                Require(store.WriteProjectComposerDraft(project, body, null) is not null &&
                    store.WriteProjectComposerDraft(peer, peerBody, null) is not null,
                    "both exact nonempty centered drafts exist before the UI opens");
                draftId = store.ReadProjectComposerDraftIdentity(project)!.DraftId;
                peerDraftId = store.ReadProjectComposerDraftIdentity(peer)!.DraftId;
                peerRevision = store.ReadProjectComposerDraft(peer)!.Value.Revision;
                using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var vm = new MainWindowViewModel(store) { ActiveThread = origin };
                var window = MakeWindow(vm);
                try
                {
                    window.Show();
                    window.Activate();
                    vm.OpenConversationStartCommand.Execute(null);
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var editor = composer.FindControl<TextBox>("MessageInput")!;
                    var workspace = composer.FindControl<Button>("DraftWorkspaceButton")!;
                    var branch = composer.FindControl<Button>("DraftBranchButton")!;
                    var detailsPane = window.FindControl<Border>("DetailsPane")!;
                    var details = detailsPane.GetVisualDescendants().OfType<ThreadDetails>().Single();
                    var picker = details.FindControl<Button>("BranchDropdownButton")!;
                    var branchFlyout = (Flyout)picker.Flyout!;
                    var rows = (StackPanel)branchFlyout.Content!;
                    WaitFor(() => IsOwner(vm, project, checkout, body, editor) && workspace.IsEffectivelyVisible &&
                        vm.ComposerWorktreeOptions is { WorkspaceMode.Value: null, UsesWorktree: false } initial &&
                        initial.WorkspaceModes.Any(mode => mode.Value == "worktree"),
                        "the saved named centered draft opens with inherited Current before a real explicit mode selection");
                    var owner = vm.DraftProject!;
                    var options = vm.ComposerWorktreeOptions!;
                    Click(window, workspace);
                    var workspaceFlyout = (Flyout)workspace.Flyout!;
                    if (!workspaceFlyout.IsOpen) { workspaceFlyout.ShowAt(workspace); Pump(160); }
                    var panel = (WorktreeDraftPanel)((ScrollViewer)workspaceFlyout.Content!).Content!;
                    Console.WriteLine($"Native centered draft workspace popup setup: open={workspaceFlyout.IsOpen}; contextOwned={ReferenceEquals(panel.DataContext, options)}; controls={panel.GetVisualDescendants().OfType<ComboBox>().Count()}.");
                    ComboBox? mountedMode = null;
                    WaitFor(() => workspaceFlyout.IsOpen && ReferenceEquals(panel.DataContext, options) &&
                        (mountedMode = panel.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(box =>
                            box.IsEffectivelyVisible && box.Bounds.Width > 0)) is not null,
                        "the centered workspace popup mounts its actual owned mode ComboBox");
                    var combo = mountedMode!;
                    ClickMounted(combo);
                    var modeIndex = Enumerable.Range(0, combo.ItemCount)
                        .Single(i => combo.Items[i] is ProjectSettingChoice { Value: "worktree" });
                    WaitFor(() => combo.IsDropDownOpen && combo.ContainerFromIndex(modeIndex) is
                        ComboBoxItem { IsEffectivelyVisible: true, Bounds.Height: > 0 },
                        "the real independent-worktree row is mounted in the dropdown");
                    ClickMounted((ComboBoxItem)combo.ContainerFromIndex(modeIndex)!);
                    WaitFor(() => !combo.IsDropDownOpen && options.WorkspaceMode?.Value == "worktree" &&
                        options.UsesWorktree && !options.WorktreeBlocked && IsOwner(vm, project, checkout, body, editor),
                        "a physical mode row click commits explicit independent worktree to this centered draft");
                    workspaceFlyout.Hide();

                    if (!vm.ShowInlineThreadDetails)
                    {
                        var open = window.FindControl<Button>("ClosedPanelDetailsButton");
                        WaitFor(() => open is { IsEffectivelyVisible: true } || branch.IsEffectivelyVisible,
                            "the real workspace can show its inline Details card");
                        Click(window, open is { IsEffectivelyVisible: true } ? open : branch);
                    }
                    WaitFor(() => details.IsAttachedToVisualTree() && details.IsEffectivelyVisible && detailsPane.Bounds.Width > 0,
                        "the real Details card is mounted before reading Git state");
                    var detailsCheckout = typeof(MainWindowViewModel).GetProperty("InspectorWorkingDirectory", hidden)?.GetValue(vm) as string;
                    Require(detailsCheckout is { Length: > 0 } && ProjectMachine.Local.SamePath(detailsCheckout, checkout),
                        "Details belongs to the original private checkout before Git refresh");
                    var refresh = (Task)typeof(MainWindowViewModel).GetMethod("RequestThreadDetailsRefreshAsync", hidden)!.Invoke(vm, null)!;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    while (!refresh.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(10)) Pump(25);
                    Require(refresh.IsCompletedSuccessfully, "the actual owned Details Git refresh completes");
                    WaitFor(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                        picker.IsEffectivelyVisible && picker.Bounds.Width > 0,
                        "the refreshed real Details card reads private checkout HEAD main");
                    Click(window, picker);
                    Button? feature = null;
                    WaitFor(() => branchFlyout.IsOpen && (feature = rows.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(button => button.Content is label && button.IsEffectivelyVisible &&
                            button.IsEffectivelyEnabled && button.Bounds.Width > 0)) is not null,
                        "the real side-card popup exposes the fixture's feature ref");
                    ClickMounted(feature!);
                    WaitFor(() => !branchFlyout.IsOpen && vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } &&
                        options.BaseBranch == label && options.SelectedBaseReference == fullRef,
                        "the physical side-card row selects the exact independent base rather than checking it out");
                    RunTimerLoop();
                    Require(ReferenceEquals(vm.DraftProject, owner) && ReferenceEquals(vm.ComposerWorktreeOptions, options) &&
                        options.WorkspaceMode?.Value == "worktree" && options.UsesWorktree && ExactDrafts(reader) &&
                        IsOwner(vm, project, checkout, body, editor) && GitUnchanged(),
                        "before close both exact real picks, both draft identities, and the untouched private Git state agree");
                    Console.WriteLine("Native centered draft workspace preflight: explicit independent mode and exact refs/heads/feature before close.");
                }
                finally { Close(window, vm); }
            }

            using (var reopened = new SqliteOrchestrationEngine(db))
            {
                var vm = new MainWindowViewModel(reopened) { ActiveThread = reopened.GetThread(peerThread)! };
                var window = MakeWindow(vm);
                try
                {
                    window.Show();
                    window.Activate();
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var editor = composer.FindControl<TextBox>("MessageInput")!;
                    vm.OpenConversationStartCommand.Execute(null);
                    WaitFor(() => IsOwner(vm, peer, other, peerBody, editor) && vm.ComposerWorktreeOptions is
                        { WorkspaceMode.Value: null, UsesWorktree: false, BaseBranch: "", SelectedBaseReference: null },
                        "a fresh independent window sees no imported workspace choice on the named peer draft");
                    vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == primaryThread);
                    vm.OpenConversationStartCommand.Execute(null);
                    WaitFor(() => IsOwner(vm, project, checkout, body, editor) && vm.ComposerWorktreeOptions is not null,
                        "the fresh window reopens the same named centered draft from SQLite");
                    Require(ExactDrafts(reopened) && GitUnchanged(),
                        "fresh reopen has the same two owned drafts, no provider turns/queue/worktrees, and unchanged Git");
                    var restored = vm.ComposerWorktreeOptions!;
                    Console.WriteLine($"Native centered draft workspace readback: explicit={restored.WorkspaceMode?.Value ?? "inherit"}; worktree={restored.UsesWorktree}; base={restored.BaseBranch}; ref={restored.SelectedBaseReference ?? "none"}.");
                    if (restored is { WorkspaceMode.Value: null, UsesWorktree: false, BaseBranch: "", SelectedBaseReference: null })
                        Console.WriteLine("Native centered draft workspace old outcome: fresh reopen dropped both mode and base.");
                    Require(restored is { WorkspaceMode.Value: "worktree", UsesWorktree: true, BaseBranch: label, SelectedBaseReference: fullRef },
                        "Native centered draft workspace red: fresh reopen must retain explicit independent mode and the exact selected base.");
                    Console.WriteLine("Native centered draft workspace accepted: same SQLite draft, explicit independent mode and exact refs/heads/feature after reopen.");
                }
                finally { Close(window, vm); }
            }

            MainWindow MakeWindow(MainWindowViewModel vm)
            {
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                return new MainWindow { Width = 1920, Height = 900, DataContext = vm };
            }

            static void Close(MainWindow window, MainWindowViewModel vm)
            {
                try { window.Close(); }
                finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null); }
            }

            static bool IsOwner(MainWindowViewModel vm, string id, string path, string text, TextBox editor) =>
                vm.ActiveThread is null && vm.IsNamedProjectDraft && !vm.IsNewThreadOpen &&
                vm.DraftProject is { IsRemote: false, IsArchived: false } project && project.Id == id &&
                ProjectMachine.Local.SamePath(project.Location, path) && editor.IsEffectivelyVisible && editor.Text == text;

            static void ClickMounted(Control target)
            {
                var host = TopLevel.GetTopLevel(target) ?? throw new InvalidOperationException("Missing native picker popup.");
                var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), host)!.Value;
                Require(host.InputHitTest(point) is Visual hit && (ReferenceEquals(target, hit) || target.IsVisualAncestorOf(hit)),
                    "the exact mounted picker control owns the physical pointer point");
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
            }

            bool ExactDrafts(SqliteOrchestrationEngine store) =>
                store.ReadProjectComposerDraftIdentity(project)?.DraftId == draftId &&
                store.ReadProjectComposerDraft(project) is { Body: body, Attachments.Count: 0 } &&
                store.ReadProjectComposerDraftIdentity(peer)?.DraftId == peerDraftId &&
                store.ReadProjectComposerDraft(peer) is { Body: peerBody, Attachments.Count: 0 } peerSaved &&
                peerSaved.Revision == peerRevision && store.ReadNewThreadDraft(project) is null &&
                store.ReadNewThreadDraft(peer) is null && store.ReadComposerQueue().Count == 0 &&
                store.ListManagedWorktrees(project).Count == 0 && store.ListManagedWorktrees(peer).Count == 0 &&
                store.ListThreads().Select(item => item.ThreadId).Order(StringComparer.Ordinal)
                    .SequenceEqual(new[] { primaryThread, peerThread }.Order(StringComparer.Ordinal)) &&
                store.ListThreads().All(item => item.Turns.Count == 0);

            bool GitUnchanged() => Git("symbolic-ref", "--short", "HEAD") == headBefore &&
                Git("for-each-ref", "--format=%(refname)%09%(objectname)") == refsBefore &&
                Git("worktree", "list", "--porcelain") == worktreesBefore &&
                Git("status", "--porcelain=v1", "--untracked-files=all") == statusBefore &&
                File.ReadAllBytes(indexPath).SequenceEqual(indexBefore) &&
                !File.Exists(Path.Combine(checkout, ".git", "FETCH_HEAD"));

            string Git(params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, deadline.Token,
                    environment: new Dictionary<string, string>
                    {
                        ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = "/dev/null",
                        ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0"
                    }), deadline.Token).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, "the private Git fixture command succeeded");
                return result.StdOut;
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
