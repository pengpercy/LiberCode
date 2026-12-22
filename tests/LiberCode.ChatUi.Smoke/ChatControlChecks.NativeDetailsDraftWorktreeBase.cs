using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDetailsDraftWorktreeBase(bool checkFooterCaption = false)
    {
        // Frozen ThreadDetailsPanel.browser.test.tsx:335, native local independent draft only.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "details-base-fixture", body = "Keep this exact unsent worktree draft.";
        var folder = Directory.CreateTempSubdirectory("lc-details-base-fixture-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var checkout = folder.CreateSubdirectory("checkout").FullName;
            Git("init", "-b", "main");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "core.hooksPath=" + Path.Combine(folder.FullName, "absent-hooks"),
                "commit", "--allow-empty", "-qm", "fixture");
            Git("branch", "feature");
            var worktreesBefore = Git("worktree", "list", "--porcelain");
            Require(Git("symbolic-ref", "--short", "HEAD").Trim() == "main", "the exact private checkout starts on main");

            var db = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSettings([("project.location:" + project, checkout),
                ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            var thread = store.CreateThread(project, "Fixture", "Original local thread", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1920, Height = 900, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                vm.OpenConversationStartCommand.Execute(null);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var branchButton = composer.FindControl<Button>("DraftBranchButton")!;
                var detailsPane = window.FindControl<Border>("DetailsPane")!;
                var details = detailsPane.GetVisualDescendants().OfType<ThreadDetails>().Single();
                var picker = details.FindControl<Button>("BranchDropdownButton")!;
                var flyout = (Flyout)picker.Flyout!;
                var rows = (StackPanel)flyout.Content!;
                WaitFor(() => vm.ActiveThread is null && vm.IsNamedProjectDraft && vm.DraftProject?.Id == project &&
                    vm.ComposerWorktreeOptions?.WorkspaceModes.Any(mode => mode.Value == "worktree") == true,
                    "the real named start screen owns the ready local project and independent worktree option");
                if (!vm.ShowInlineThreadDetails)
                {
                    var open = window.FindControl<Button>("ClosedPanelDetailsButton");
                    WaitFor(() => open is { IsEffectivelyVisible: true } || branchButton.IsEffectivelyVisible,
                        "the actual workspace can show its inline Details card");
                    Click(window, open is { IsEffectivelyVisible: true } ? open : branchButton);
                }
                WaitFor(() => details.IsAttachedToVisualTree() && details.IsEffectivelyVisible && detailsPane.Bounds.Width > 0,
                    "the real Details card is mounted before reading Git state");
                var detailsCheckout = typeof(MainWindowViewModel).GetProperty("InspectorWorkingDirectory", hidden)?.GetValue(vm) as string;
                Require(detailsCheckout is { Length: > 0 } && ProjectMachine.Local.SamePath(detailsCheckout, checkout),
                    "Details belongs to this private named draft checkout before refreshing Git");
                var refresh = (Task)typeof(MainWindowViewModel).GetMethod("RequestThreadDetailsRefreshAsync", hidden)!.Invoke(vm, null)!;
                var start = System.Diagnostics.Stopwatch.StartNew();
                while (!refresh.IsCompleted && start.Elapsed < TimeSpan.FromSeconds(10)) Pump(25);
                Require(refresh.IsCompletedSuccessfully, "the actual owned Details Git refresh completes");
                Console.WriteLine($"Native Details draft base diagnostics: inline={vm.ShowInlineThreadDetails}, git={vm.IsDetailsGitAvailable}, branch={vm.DetailsBranchName}, rowWidth={picker.Bounds.Width:F0}.");
                WaitFor(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" && picker.IsEffectivelyVisible && picker.Bounds.Width > 0,
                    "the refreshed real Details card reads private checkout HEAD main");
                var owner = vm.DraftProject!;
                var options = vm.ComposerWorktreeOptions!;
                options.WorkspaceMode = options.WorkspaceModes.Single(mode => mode.Value == "worktree");
                Require(options.UsesWorktree && !options.WorktreeBlocked && editor.Focus(),
                    "independent worktree mode is ready and the actual draft editor owns input");
                window.KeyTextInput(body);
                RunTimerLoop();
                WaitFor(() => editor.Text == body && reader.ReadProjectComposerDraft(project)?.Body == body,
                    "the existing unsent draft is saved under the exact local owner");
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 5;
                string? Footer() => branchButton.GetVisualDescendants().OfType<TextBlock>()
                    .SingleOrDefault(label => label.IsEffectivelyVisible)?.Text;
                if (checkFooterCaption)
                    WaitFor(() => Footer() == "main", "without an explicit base the real footer displays checkout main");
                WaitFor(() => vm.ShowInlineThreadDetails && picker.IsEffectivelyVisible && picker.Bounds.Width > 0,
                    "the real side-card branch trigger is mounted");
                Click(window, picker);
                Button? feature = null;
                WaitFor(() => flyout.IsOpen && (feature = rows.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.Content is "feature" && button.IsEffectivelyVisible &&
                        button.IsEffectivelyEnabled && button.Bounds.Width > 0)) is not null,
                    "the existing branch menu exposes the real unoccupied local feature branch");
                Require(ReferenceEquals(vm.DraftProject, owner) && ReferenceEquals(vm.ComposerWorktreeOptions, options) &&
                    options.UsesWorktree && options.BaseBranch != "feature" && Git("symbolic-ref", "--short", "HEAD").Trim() == "main",
                    "the independent local draft and unchanged private main checkout are observed before selection");
                Console.WriteLine("Native Details draft base preflight: owned independent draft, real feature picker row, private HEAD main.");

                var host = TopLevel.GetTopLevel(feature!) ?? throw new InvalidOperationException("Missing native branch popup.");
                var point = feature!.TranslatePoint(new Point(feature.Bounds.Width / 2, feature.Bounds.Height / 2), host)!.Value;
                Require(host.InputHitTest(point) is Visual hit && (ReferenceEquals(feature, hit) || feature.IsVisualAncestorOf(hit)),
                    "the real feature row owns the physical pointer point");
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                WaitFor(() => !flyout.IsOpen && vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true },
                    "the exact branch row invokes and completes the real branch command");
                var head = Git("symbolic-ref", "--short", "HEAD").Trim();
                if (head == "feature" && options.BaseBranch != "feature")
                    Console.WriteLine("Native Details draft base old outcome: real branch action changed the checkout instead of the draft.");
                Require(head == "main" && options.BaseBranch == "feature" && options.SelectedBaseReference == "refs/heads/feature",
                    "Native Details draft base red: the worktree draft must retain HEAD and select the exact local base ref.");
                Require(ReferenceEquals(vm.DraftProject, owner) && ReferenceEquals(vm.ComposerWorktreeOptions, options) &&
                    options.UsesWorktree && editor.Text == body && editor.CaretIndex == 5 &&
                    reader.ReadProjectComposerDraft(project)?.Body == body && reader.ListThreads() is [{ Turns.Count: 0 }] &&
                    reader.ReadComposerQueue().Count == 0 && Git("worktree", "list", "--porcelain") == worktreesBefore,
                    "selecting the base never creates a worktree, starts a turn or changes the owned draft");
                Console.WriteLine("Native Details draft base accepted: exact refs/heads/feature, HEAD main, same draft and worktree count.");
                if (checkFooterCaption)
                {
                    Pump(100);
                    Require(Footer() is "main" or "feature" && branchButton.IsEffectivelyVisible &&
                        AutomationProperties.GetName(picker) == "main",
                        "the actual footer and unchanged checkout card each have a mounted branch label");
                    Console.WriteLine("Native draft footer base preflight: physical selection set exact feature, checkout and Details stay main.");
                    if (Footer() == "main")
                        Console.WriteLine("Native draft footer base old outcome: the real footer still displays checkout main.");
                    Require(Footer() == "feature" && AutomationProperties.GetName(branchButton) == "feature",
                        "Native draft footer base red: show the explicit independent-draft base, including its accessible label.");
                    var independent = options.WorkspaceMode;
                    options.WorkspaceMode = options.WorkspaceModes.Single(mode => mode.Value == "local");
                    WaitFor(() => Footer() == "main" && AutomationProperties.GetName(branchButton) == "main" &&
                        AutomationProperties.GetName(picker) == "main",
                        "the same footer falls back to real HEAD in current-checkout mode without clearing the exact base");
                    Require(options.SelectedBaseReference == "refs/heads/feature", "switching mode retains the exact draft choice");
                    options.WorkspaceMode = independent;
                    WaitFor(() => Footer() == "feature", "returning to independent mode shows the still-owned exact base");
                    options.BaseBranch = "manual-not-selected";
                    WaitFor(() => options.SelectedBaseReference is null && Footer() == "main" &&
                        AutomationProperties.GetName(branchButton) == "main",
                        "unverified manually typed text is not presented as the exact branch selection");
                    Require(ReferenceEquals(vm.DraftProject, owner) && editor.Text == body &&
                        reader.ReadProjectComposerDraft(project)?.Body == body && reader.ReadComposerQueue().Count == 0 &&
                        Git("symbolic-ref", "--short", "HEAD").Trim() == "main" &&
                        Git("worktree", "list", "--porcelain") == worktreesBefore,
                        "caption and mode presentation leave the project, existing draft, checkout and worktrees unchanged");
                    Console.WriteLine("Native draft footer base accepted: exact feature and accessible label, checkout main, fallback without a checkout.");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            string Git(params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, deadline.Token,
                    environment: new Dictionary<string, string>
                    {
                        ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null"
                    }), deadline.Token).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, "the private Git fixture command succeeded");
                return result.StdOut;
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
