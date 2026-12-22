using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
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
    internal static void NativeProjectProviderOverrideCheckouts()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string primaryId = "fixture-project-a", worktreeId = "fixture-project-a-worktree", independentId = "fixture-clone";
        const string targetId = "codex_work", otherId = "codex_other";
        const string worktreeDraft = "Keep this unsent in the sibling.";
        const string sharedOrigin = "https://example.invalid/offline/fixture.git";
        const string initialPrimary = """{"checkoutGrouping":"repository"}""";
        const string initialSibling = """{"checkoutGrouping":"repository","worktreeIdleDays":15,"newWorktreesStartFromOrigin":true}""";
        const string initialClone = """{"checkoutGrouping":"repository","worktreeIdleDays":33}""";
        var scratch = Directory.CreateTempSubdirectory("libercode-project-provider-checkouts-");
        try
        {
            var a = scratch.CreateSubdirectory("primary").FullName;
            var b = Path.Combine(scratch.FullName, "linked-worktree");
            var c = scratch.CreateSubdirectory("independent").FullName;
            Init(a);
            Git(a, "worktree", "add", "-b", "linked", b);
            Init(c);
            var db = Path.Combine(scratch.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var target = new ModelSelection(targetId, ProviderDriverKind.Codex, "fixture-model", "");
            var alternative = target with { InstanceId = otherId };
            ProviderInstanceInfo Offline(ModelSelection model) => new(model.InstanceId, model.Driver, model.InstanceId,
                "", true, true, [new(model.ModelId, "Fixture local model", model.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: Path.Combine(scratch.FullName, "nonexistent-provider"), HomePath: scratch.FullName));
            var providers = new[] { Offline(target), Offline(alternative) };
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(providers.ToList(),
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            foreach (var (id, path, json) in new[] { (primaryId, a, initialPrimary), (worktreeId, b, initialSibling), (independentId, c, initialClone) })
            {
                store.WriteSetting("project.location:" + id, path);
                store.WriteSetting(ProjectConfiguration.SettingKey(id), json);
            }
            var primary = store.CreateThread(primaryId, "Fixture", "Primary", alternative);
            var sibling = store.CreateThread(worktreeId, "Fixture", "Worktree", alternative);
            var independent = store.CreateThread(independentId, "Fixture", "Independent same-origin clone", alternative);
            store.WriteComposerDraft(sibling.ThreadId, worktreeDraft);
            var vm = new MainWindowViewModel(store) { ActiveThread = sibling };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, providers);
            var view = new ProjectSettingsView { DataContext = vm.Settings };
            var window = new Window { Width = 990, Height = 810, Content = new ScrollViewer { Content = view } };
            window.Show();
            window.Activate();
            try
            {
                vm.Settings.SelectedProject = vm.Projects.Single(project => project.Id == primaryId);
                WaitFor(() => vm.Settings.RegisteredProjectCheckouts.Select(project => project.Id).ToHashSet(StringComparer.Ordinal)
                    .SetEquals([primaryId, worktreeId, independentId]), "real local Git worktrees and disjoint same-origin clone are grouped for display");
                WaitFor(() => vm.Settings.ProjectProviderOverrideChoices.Any(choice => choice.Value == targetId) &&
                    vm.Settings.ProjectProviderOverrideChoices.Any(choice => choice.Value == otherId),
                    "the actual settings provider catalog contains the exact two same-driver instances");
                var combo = view.GetVisualDescendants().OfType<ComboBox>().Single(control =>
                    ReferenceEquals(control.ItemsSource, vm.Settings.ProjectProviderOverrideChoices));
                combo.SetCurrentValue(ComboBox.SelectedItemProperty, vm.Settings.ProjectProviderOverrideChoices.Single(choice => choice.Value == targetId));
                WaitFor(() => vm.Settings.ProjectProviderOverrideChoice?.Value == targetId &&
                    vm.SessionProviders.Any(provider => provider.InstanceId == targetId) &&
                    vm.SessionProviders.Any(provider => provider.InstanceId == otherId),
                    "the real settings binding selects the exact instance, while both offline instances are available on active sibling");
                var checkbox = view.GetVisualDescendants().OfType<CheckBox>().Single(control =>
                    control.Content?.ToString() is "在此项目停用该提供方" or "Disable this provider for this project");
                checkbox.BringIntoView();
                WaitFor(() => checkbox is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsChecked: false } &&
                    checkbox.Bounds is { Width: > 0, Height: > 0 } &&
                    window.InputHitTest(Center(checkbox, window)) is Visual hit &&
                    (ReferenceEquals(checkbox, hit) || checkbox.IsVisualAncestorOf(hit)),
                    "physical pointer reaches the exact enabled provider disable checkbox");
                Click(window, checkbox);
                using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                string Raw(string id) => peer.ReadSetting(ProjectConfiguration.SettingKey(id))!;
                WaitFor(() => checkbox.IsChecked == true && ProjectConfiguration.Read(Raw(primaryId)).IsProviderDisabled(targetId),
                    "mounted checkbox persists the exact disabled ID on the selected primary checkout");
                Console.WriteLine("Native provider group preflight: mounted exact checkbox, selected row persisted, linked worktree and same-origin independent clone registered.");
                Require(ProjectConfiguration.Read(Raw(worktreeId)).IsProviderDisabled(targetId),
                    "W1176 red: disabling the exact local instance must persist on the linked registered checkout");
                using var siblingJson = JsonDocument.Parse(Raw(worktreeId));
                Require(siblingJson.RootElement.GetProperty("newWorktreesStartFromOrigin").GetBoolean() &&
                    ProjectConfiguration.Read(Raw(worktreeId)).WorktreeIdleDays == 15 &&
                    !ProjectConfiguration.Read(Raw(worktreeId)).IsProviderDisabled(otherId) &&
                    !ProjectConfiguration.Read(Raw(primaryId)).IsProviderDisabled(otherId) && Raw(independentId) == initialClone,
                    "the related row retains independent known and unknown settings, same-driver peer and same-origin other clone untouched");
                WaitFor(() => vm.ActiveThread?.ThreadId == sibling.ThreadId &&
                    vm.SessionProviders.All(provider => provider.InstanceId != targetId) &&
                    vm.SessionProviders.Any(provider => provider.InstanceId == otherId),
                    "the already active sibling loses only this instance from its live session picker options");
                vm.Settings.SelectedProject = vm.Projects.Single(project => project.Id == worktreeId);
                WaitFor(() => ReferenceEquals(vm.Settings.SelectedProject, vm.Projects.Single(project => project.Id == worktreeId)) &&
                    vm.Settings.ProjectProviderOverrideDisabled,
                    "reselecting the sibling in real settings reflects the durable disabled instance");
                Require(peer.ReadComposerDraft(sibling.ThreadId) == worktreeDraft && peer.ReadComposerQueue().Count == 0 &&
                    new[] { primary, sibling, independent }.All(row => peer.GetThread(row.ThreadId)!.Turns.Count == 0),
                    "the settings policy does not start a provider, dispatch work, or change the existing draft");
                Console.WriteLine("Native provider group accepted: linked exact checkout disabled, independent clone and sibling fields retained.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }

        static void Init(string directory)
        {
            Git(directory, "init", "-b", "main");
            Git(directory, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "seed");
            Git(directory, "remote", "add", "origin", sharedOrigin);
        }

        static void Git(string directory, params string[] arguments)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = directory, UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true
            };
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var argument in new[] { "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgsign=false" }.Concat(arguments))
                info.ArgumentList.Add(argument);
            using var process = Process.Start(info)!;
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(8000))
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("Offline checkout fixture did not complete.");
            }
            Require(process.ExitCode == 0, error.GetAwaiter().GetResult());
        }
    }
}
