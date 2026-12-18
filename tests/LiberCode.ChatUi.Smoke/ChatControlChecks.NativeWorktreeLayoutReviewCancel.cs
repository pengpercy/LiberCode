using Avalonia;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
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
    internal static void NativeWorktreeLayoutReviewCancel()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "worktree-layout-review";
        const string prompt = "Keep this isolated worktree draft";
        var root = Directory.CreateTempSubdirectory("libercode-w1115-layout-");
        try
        {
            var source = root.CreateSubdirectory("source").FullName;
            var configPath = Path.Combine(source, "t3.json");
            var sentinel = Path.Combine(source, "w1115-setup-ran");
            Require(!sentinel.Contains('\''), "the isolated sentinel path is directly single-quote safe");
            var setup = "printf w1115 > '" + sentinel + "'";
            File.WriteAllText(configPath, JsonSerializer.Serialize(new { worktreeLayout = new { create = setup } }));
            Git("init", "-b", "main");
            Git("add", "t3.json");
            Git("commit", "-m", "isolated seed");
            var configBytes = File.ReadAllBytes(configPath);
            var gitHead = Git("rev-parse", "HEAD");
            var gitWorktrees = Git("worktree", "list", "--porcelain");
            var gitRefs = Git("for-each-ref", "--format=%(refname) %(objectname)");
            var gitIndex = File.ReadAllBytes(Path.Combine(source, ".git", "index"));
            Require(!File.Exists(sentinel) && Git("status", "--porcelain") == "",
                "W1115 preflight owns a clean local checkout with an absent setup sentinel.");

            var database = Path.Combine(root.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            var selection = new ModelSelection("layout-offline", ProviderDriverKind.Claude, "fixture", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Claude", "", true, true,
                [new(selection.ModelId, "Sonnet", selection.Driver, [], "")]);
            var origin = store.CreateThread(projectId, "Owned layout project", "Existing conversation", selection);
            var settingKey = ProjectConfiguration.SettingKey(projectId);
            var configuration = new ProjectConfiguration { DefaultModel = selection, Workspace = "worktree" }
                .ApproveLayout("create", "printf previous-layout", approved: true)
                .ApproveLayout("remove", "printf previous-remove", approved: true);
            var configurationBefore = configuration.Serialize();
            Require(!configuration.IsLayoutApproved("create", setup), "W1115 fixture never approves its setup command.");
            store.WriteSetting("project.location:" + projectId, source);
            store.WriteSetting(settingKey, configurationBefore);
            var vm = new MainWindowViewModel(store) { ActiveThread = origin };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var window = new MainWindow { Width = 1440, Height = 920, DataContext = vm };
            try
            {
                window.Show();
                Pump(240);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                Click(window, sidebar.FindControl<Button>("NewConversationButton")!);
                WaitFor(() => vm.IsProjectDraftOpen && vm.DraftProject?.Id == projectId && input.IsEffectivelyVisible,
                    "W1115 the real New Conversation button opens the exact local project.");
                Require(input.Focus() || input.IsFocused, "W1115 project prompt accepts real text.");
                window.KeyTextInput(prompt);
                Pump(120);
                typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft", hidden)!.Invoke(vm, null);
                var options = vm.ComposerWorktreeOptions!;
                var load = (Task)typeof(WorktreeDraftOptions).GetMethod("LoadAsync", hidden)!.Invoke(options, [CancellationToken.None])!;
                WaitFor(() => load.IsCompleted, "W1115 real worktree/project-file discovery completes.");
                Require(load.IsCompletedSuccessfully && options.UsesWorktree && options.Status.Length == 0 &&
                    input.Text == prompt && PreservedDraft(), "W1115 eligible local Worktree and exact durable prompt.");
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                WaitFor(() => window.IsActive && Hittable(window, send) && send.IsEffectivelyEnabled,
                    "W1115 real send button is ready in the active owner.");
                Require(vm.SendPromptCommand.ExecutionTask is null && !window.OwnedWindows.Any(w => w.IsVisible) &&
                    !File.Exists(sentinel), "W1115 send has not run and no approval dialog is already open.");
                Console.WriteLine("W1115 native preflight: actual Worktree draft is mounted with an unapproved local layout and no mutation.");
                Click(window, send);
                Window? Review() => window.OwnedWindows.SingleOrDefault(w => w.IsVisible && w.Name == "WorktreeLayoutReview");
                WaitFor(() => Review() is not null || vm.SendPromptCommand.ExecutionTask is { IsCompleted: true },
                    "W1115 real send route reaches review or finishes.");
                var review = Review();
                if (review is null)
                {
                    Require(vm.SendPromptCommand.ExecutionTask is { IsCompletedSuccessfully: true } &&
                        PreservedDraft() && Unchanged(), "W1115 old send stopped without executing setup or mutating the owner.");
                    Console.WriteLine("W1115 native old outcome: the actual Worktree send finished without opening its owned review.");
                }
                Require(review is not null, "W1115 red: a real send with an unapproved local worktree layout must open cancellable review.");
                var cancel = review!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "WorktreeLayoutReviewCancel");
                WaitFor(() => review.IsActive && Hittable(review, cancel) && cancel.IsEffectivelyEnabled,
                    "W1115 the actual owned Cancel button receives pointer input.");
                Require(vm.SendPromptCommand.ExecutionTask is { IsCompleted: false } && PreservedDraft() && Unchanged(),
                    "W1115 presenting review did not create any worktree, dispatch any send, or approve the command.");
                Click(review, cancel);
                WaitFor(() => !review.IsVisible && vm.SendPromptCommand.ExecutionTask is { IsCompletedSuccessfully: true },
                    "W1115 real Cancel closes only its review and completes the blocked send.");
                Require(PreservedDraft() && input.Text == prompt && options.UsesWorktree && Unchanged(),
                    "W1115 cancel preserves the visible and durable Worktree draft, config, refs, index and worktree set; setup never ran.");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                Require(reopened.ReadSetting(settingKey) == configurationBefore &&
                    reopened.ListThreads().Count == 1 && reopened.GetThread(origin.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0 && reopened.ListManagedWorktrees(projectId).Count == 0,
                    "an independent SQLite connection observes exactly the earlier approval and no send mutation");
                Console.WriteLine("W1115 native Worktree review: physical Cancel preserved the exact draft and left no project changes or send.");

                bool PreservedDraft() => vm.IsProjectDraftOpen && vm.DraftProject?.Id == projectId && vm.ActiveThread is null &&
                    store.ReadProjectComposerDraft(projectId)?.Body == prompt && store.ListThreads() is [{ Turns.Count: 0 }] &&
                    store.ReadComposerQueue().Count == 0 && store.ListManagedWorktrees(projectId).Count == 0;
                bool Unchanged() => !File.Exists(sentinel) && configBytes.SequenceEqual(File.ReadAllBytes(configPath)) &&
                    store.ReadSetting(settingKey) == configurationBefore && Git("rev-parse", "HEAD") == gitHead &&
                    Git("for-each-ref", "--format=%(refname) %(objectname)") == gitRefs &&
                    Git("worktree", "list", "--porcelain") == gitWorktrees && Git("status", "--porcelain") == "" &&
                    gitIndex.SequenceEqual(File.ReadAllBytes(Path.Combine(source, ".git", "index")));
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                Close(vm);
            }

            string Git(params string[] args)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = source };
                foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
                foreach (var arg in new[] { "-c", "user.email=fixture@example.invalid", "-c", "user.name=Fixture",
                             "-c", "commit.gpgSign=false", "-c", "core.hooksPath=.no-fixture-hooks" }.Concat(args))
                    start.ArgumentList.Add(arg);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, timeout.Token)).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, "W1115 isolated Git fixture command completed: " + result.StdErr);
                return result.StdOut;
            }
        }
        finally { root.Delete(recursive: true); }

        static bool Hittable(Window owner, Button button) => button.IsEffectivelyVisible &&
            button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
            owner.InputHitTest(Center(button, owner)) is Visual hit &&
            (ReferenceEquals(hit, button) || hit.GetVisualAncestors().Contains(button));
    }
}
