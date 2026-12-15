using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen BranchToolbar.logic.test.ts:142–169 (4ef5e2668a7a44fc).
    // Native opens the already-existing conversation; it does not rebind a draft or run git switch.
    internal static void NativeReturnToMainCheckout()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "main-checkout-fixture";
        const string branch = "feature/linked";
        const string mainDraft = "Preserve the existing main checkout draft.";
        const string linkedDraft = "Preserve the existing linked checkout draft.";
        const string note = "keep.txt";
        var fixture = Directory.CreateTempSubdirectory("libercode-native-return-main-");
        var root = fixture.CreateSubdirectory("main checkout").FullName;
        var linked = Path.Combine(fixture.FullName, "linked checkout");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git(root, "init", "-qb", "main");
            Git(root, "config", "user.name", "Fixture");
            Git(root, "config", "user.email", "fixture@example.invalid");
            Git(root, "config", "commit.gpgsign", "false");
            Git(root, "config", "core.hooksPath", Path.Combine(root, ".git", "no-hooks"));
            var rootNote = Path.Combine(root, note);
            File.WriteAllText(rootNote, "base\n");
            Git(root, "add", "--", note);
            Git(root, "commit", "-qm", "main baseline");
            Git(root, "branch", "feature/available");
            Git(root, "worktree", "add", "-qb", branch, "--", linked);
            var linkedNote = Path.Combine(linked, note);
            File.AppendAllText(linkedNote, "linked commit\n");
            Git(linked, "add", "--", note);
            Git(linked, "commit", "-qm", "linked baseline");
            File.AppendAllText(rootNote, "uncommitted main bytes\n");
            File.AppendAllText(linkedNote, "uncommitted linked bytes\n");
            var mainBytes = File.ReadAllBytes(rootNote);
            var linkedBytes = File.ReadAllBytes(linkedNote);
            var mainHead = Git(root, "rev-parse", "HEAD");
            var linkedHead = Git(linked, "rev-parse", "HEAD");
            var refs = Git(root, "show-ref");
            var mainIndex = Git(root, "ls-files", "--stage");
            var linkedIndex = Git(linked, "ls-files", "--stage");
            Require(mainHead != linkedHead, "the two real checkouts have distinct commits");

            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:" + project, root);
            var mainThread = store.CreateThread(project, "Fixture Git", "Existing Main", Selection);
            var linkedThread = store.CreateThread(project, "Fixture Git", "Existing Linked", Selection);
            var mainState = new ThreadUiState(false, false, false, null, true, null, "main", null);
            var linkedState = mainState with { Branch = branch, WorktreePath = linked };
            store.WriteThreadUiStates([new(mainThread.ThreadId, mainState), new(linkedThread.ThreadId, linkedState)]);
            store.AppendTurn(mainThread.ThreadId, "Original main message", "Existing main answer", Selection);
            store.AppendTurn(linkedThread.ThreadId, "Original linked message", "Existing linked answer", Selection);
            store.WriteComposerDraft(mainThread.ThreadId, mainDraft);
            store.WriteComposerDraft(linkedThread.ThreadId, linkedDraft);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);

            var vm = workspace = new MainWindowViewModel(store)
            {
                ActiveThread = store.GetThread(mainThread.ThreadId), IsThreadDetailsOpen = true
            };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var checkout = typeof(MainWindowViewModel).GetProperty("InspectorViewportCheckout", hidden)!;
            var details = new ThreadDetails { DataContext = vm };
            var surface = new Window { Width = 480, Height = 755, Content = details };
            window = surface;
            surface.Show();
            surface.Activate();
            WaitFor(() => vm.ActiveThread?.ThreadId == mainThread.ThreadId && vm.DetailsBranchName == "main" &&
                vm.ComposerText == mainDraft && Equals(root, checkout.GetValue(vm)),
                "the one explicitly bound main conversation is already open on the primary workspace");

            vm.SelectThreadCommand.Execute(store.GetThread(linkedThread.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == linkedThread.ThreadId && vm.ComposerText == linkedDraft &&
                Equals(linked, checkout.GetValue(vm)) && vm.DetailsBranchName == branch,
                "native navigation binds the branch menu to the real linked checkout");
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;
            OpenMainRow();
            // This is a distinct navigation action: main stays checked out in
            // its existing worktree, and the ordinary checkout button remains disabled.
            WaitFor(() => MainRow() is { IsEffectivelyEnabled: false } &&
                vm.DetailsLocalBranchOccupancy.GetValueOrDefault("main") == DetailsBranchOccupancy.OtherCheckout,
                "the real native main branch is shown occupied in the other checkout");
            Pump(240);
            var action = MainAction() ??
                throw new InvalidOperationException("W1027 red: the linked branch menu must offer the uniquely owned main workspace conversation.");
            Require(action.IsEffectivelyEnabled && MainRow() is { IsEffectivelyEnabled: false },
                "only the main conversation action opens the occupied primary workspace");

            // This owner appears from another SQLite connection after the real
            // menu is already mounted; a stale visible offer must be rechecked.
            var duplicate = peer.CreateThread(project, "Fixture Git", "Another main owner", Selection);
            peer.WriteThreadUiStates([new(duplicate.ThreadId, mainState)]);
            peer.WriteComposerDraft(duplicate.ThreadId, "Independent ambiguous draft.");
            Press(action);
            WaitFor(() => vm.DetailsGitFeedback is "无法确认现有工作树的会话归属。未变更文件。" or
                "Could not confirm a conversation for this worktree. No files were changed.",
                "a second eligible main owner appearing in storage refuses the mounted navigation");
            Require(flyout.IsOpen && vm.ActiveThread?.ThreadId == linkedThread.ThreadId &&
                vm.ComposerText == linkedDraft && Equals(linked, checkout.GetValue(vm)),
                "owner ambiguity neither moves checkout nor replaces the linked draft");
            VerifyGitUnchanged();

            flyout.Hide();
            WaitFor(() => !flyout.IsOpen, "dismiss the old branch picker");
            peer.WriteThreadUiStates([new(duplicate.ThreadId, mainState with { IsArchived = true })]);
            OpenMainRow(requireFreshOccupancy: true);
            WaitFor(() => MainAction() is { IsEffectivelyEnabled: true }, "only the one live main owner is offered again");

            // This seam runs only after a successful off-thread SQLite proof
            // and before the initiating UI can switch workspaces. Both writes
            // commit on a separate connection; the visible owner state ends A
            // again, so comparing final row values cannot detect the change.
            var hook = typeof(MainWindowViewModel).GetProperty("MainCheckoutNavigationProbeCompletedForFixture", hidden)
                ?? throw new InvalidOperationException("Missing after-proof checkout fixture seam.");
            var callbacks = 0;
            var sawIntermediate = false;
            var sawRestored = false;
            var mainDraftGuard = peer.ReadComposerDraftWriteGuard(mainThread.ThreadId);
            var linkedDraftGuard = peer.ReadComposerDraftWriteGuard(linkedThread.ThreadId);
            var mountedAction = MainAction()!;
            vm.DetailsGitFeedback = "";
            try
            {
                hook.SetValue(vm, (Action)(() =>
                {
                    callbacks++;
                    peer.WriteThreadUiStates([new(mainThread.ThreadId, mainState with { IsArchived = true })]);
                    sawIntermediate = peer.ReadThreadUiStates()[mainThread.ThreadId].IsArchived;
                    peer.WriteThreadUiStates([new(mainThread.ThreadId, mainState)]);
                    sawRestored = peer.ReadThreadUiStates()[mainThread.ThreadId] == mainState;
                }));
                var nativeClicks = 0;
                EventHandler<Avalonia.Interactivity.RoutedEventArgs> countClick = (_, args) =>
                {
                    if (ReferenceEquals(args.Source, mountedAction)) nativeClicks++;
                };
                mountedAction.AddHandler(Button.ClickEvent, countClick, handledEventsToo: true);
                try
                {
                    Require(mountedAction.Focus() && mountedAction.IsFocused,
                        "the current native branch action accepts keyboard focus");
                    var popupHost = TopLevel.GetTopLevel(mountedAction)!;
                    popupHost.KeyPress(Key.Space, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Space, " ");
                    popupHost.KeyRelease(Key.Space, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Space, " ");
                    WaitFor(() => nativeClicks == 1 && callbacks == 1 && sawIntermediate && sawRestored &&
                        vm.DetailsGitFeedback is "无法确认现有工作树的会话归属。未变更文件。" or
                            "Could not confirm a conversation for this worktree. No files were changed.",
                        "an archive-and-restore committed after SQLite proof retires the live action before navigation");
                }
                catch (InvalidOperationException)
                {
                    var current = MainAction();
                    Console.Error.WriteLine(
                        $"W1027 post-proof: nativeClicks={nativeClicks}; callbacks={callbacks}; intermediate={sawIntermediate}; restored={sawRestored}; " +
                        $"feedback={vm.DetailsGitFeedback}; active={vm.ActiveThread?.ThreadId}; linked={linkedThread.ThreadId}; " +
                        $"flyout={flyout.IsOpen}; mounted={mountedAction.IsAttachedToVisualTree()}/{mountedAction.IsEffectivelyEnabled}; " +
                        $"current={current?.IsAttachedToVisualTree()}/{current?.IsEffectivelyEnabled}");
                    throw;
                }
                finally { mountedAction.RemoveHandler(Button.ClickEvent, countClick); }
                Require(sawIntermediate && sawRestored && flyout.IsOpen &&
                    vm.ActiveThread?.ThreadId == linkedThread.ThreadId && Equals(linked, checkout.GetValue(vm)) &&
                    vm.ComposerText == linkedDraft && peer.ReadComposerDraft(mainThread.ThreadId) == mainDraft &&
                    peer.ReadComposerDraft(linkedThread.ThreadId) == linkedDraft &&
                    peer.ReadComposerDraftWriteGuard(mainThread.ThreadId) == mainDraftGuard &&
                    peer.ReadComposerDraftWriteGuard(linkedThread.ThreadId) == linkedDraftGuard,
                    "the stale authorization cannot navigate, save either draft, or lose its current workspace");
                VerifyGitUnchanged();
            }
            finally { hook.SetValue(vm, null); }

            flyout.Hide();
            WaitFor(() => !flyout.IsOpen, "close the retired after-proof menu");
            OpenMainRow(requireFreshOccupancy: true);
            WaitFor(() => MainAction() is { IsEffectivelyEnabled: true },
                "a newly checked menu can recover after the isolated peer commits");
            Press(MainAction()!);
            WaitFor(() => !flyout.IsOpen && vm.ActiveThread?.ThreadId == mainThread.ThreadId &&
                vm.DetailsBranchName == "main" && Equals(root, checkout.GetValue(vm)),
                "the command reopens that exact existing main conversation and switches to its primary workspace");
            Require(vm.ComposerText == mainDraft && peer.ReadComposerDraft(mainThread.ThreadId) == mainDraft &&
                peer.ReadComposerDraft(linkedThread.ThreadId) == linkedDraft &&
                peer.ReadComposerDraft(duplicate.ThreadId) == "Independent ambiguous draft." &&
                peer.ListThreads().Count == 3 && peer.GetThread(mainThread.ThreadId)!.Turns.Count == 1 &&
                peer.GetThread(linkedThread.ThreadId)!.Turns.Count == 1 && peer.ReadComposerQueue().Count == 0 &&
                peer.ReadThreadUiStates()[mainThread.ThreadId] is { Branch: "main", WorktreePath: null } &&
                peer.ReadThreadUiStates()[linkedThread.ThreadId] is { Branch: branch, WorktreePath: var path } && path == linked,
                "navigation keeps all drafts, histories and workspace bindings; no new conversation, queued turn or message");
            VerifyGitUnchanged();
            Console.WriteLine("Native branch menu reopens the existing main workspace conversation and refuses an ambiguous owner.");

            void OpenMainRow(bool requireFreshOccupancy = false)
            {
                var previous = vm.DetailsLocalBranchOccupancy;
                WaitFor(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == branch &&
                    vm.DetailsBranches.Contains("main"), "the linked checkout has a native view of main");
                flyout.ShowAt(picker);
                WaitFor(() => flyout.IsOpen && MainRow() is not null, "open the actual branch menu showing main");
                if (requireFreshOccupancy)
                    WaitFor(() => !ReferenceEquals(previous, vm.DetailsLocalBranchOccupancy) &&
                        vm.DetailsLocalBranchOccupancy.GetValueOrDefault("main") == DetailsBranchOccupancy.OtherCheckout &&
                        MainRow() is { IsEffectivelyEnabled: false } &&
                        MainAction() is { IsEffectivelyEnabled: true } current && current.IsAttachedToVisualTree(),
                        "the reopened menu has applied fresh occupied-main data and mounted its live navigation action");
            }

            Button? MainAction() => content.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "OpenDetailsWorktreeThread" && button.DataContext is "main" && button.IsEffectivelyVisible);

            Button? MainRow() => content.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Content is "main" && button.IsEffectivelyVisible);

            void VerifyGitUnchanged()
            {
                Require(Git(root, "symbolic-ref", "HEAD") == "refs/heads/main" &&
                    Git(linked, "symbolic-ref", "HEAD") == "refs/heads/" + branch &&
                    Git(root, "rev-parse", "HEAD") == mainHead && Git(linked, "rev-parse", "HEAD") == linkedHead &&
                    Git(root, "show-ref") == refs && Git(root, "ls-files", "--stage") == mainIndex &&
                    Git(linked, "ls-files", "--stage") == linkedIndex &&
                    File.ReadAllBytes(rootNote).SequenceEqual(mainBytes) &&
                    File.ReadAllBytes(linkedNote).SequenceEqual(linkedBytes) &&
                    !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")),
                    "the two symbolic HEADs, object IDs, refs, staging, dirty file bytes and no-fetch boundary remain intact");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        static void Press(Button button)
        {
            Point point = default;
            WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                TopLevel.GetTopLevel(button) is { } host &&
                button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } target &&
                host.InputHitTest(point = target) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                "the real existing conversation action owns the pointer hit in the flyout");
            var surface = TopLevel.GetTopLevel(button)!;
            surface.MouseMove(point);
            surface.MouseDown(point, MouseButton.Left);
            surface.MouseUp(point, MouseButton.Left);
            Pump(90);
        }

        static string Git(string directory, params string[] args)
        {
            var info = new ProcessStartInfo("git")
            { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var result = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable Git fixture: " + error);
            return result.TrimEnd('\r', '\n');
        }
    }
}
