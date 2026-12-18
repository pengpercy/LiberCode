using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCheckoutRemovalPreview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-checkout-removal-preview-");
        try
        {
            const string aId = "checkout-a", bId = "checkout-b";
            var aPath = fixture.CreateSubdirectory("primary").FullName;
            var bPath = Path.Combine(fixture.FullName, "sibling");
            Git("init", "-b", "main");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "seed");
            Git("worktree", "add", "-b", "sibling", bPath);
            var aMarker = Path.Combine(aPath, "keep-a.txt");
            var bMarker = Path.Combine(bPath, "keep-b.txt");
            File.WriteAllText(aMarker, "primary marker");
            File.WriteAllText(bMarker, "sibling marker");

            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:" + aId, aPath);
            store.WriteSetting("project.location:" + bId, bPath);
            store.WriteSetting("project.settings:" + aId, """{"checkoutGrouping":"repository"}""");
            store.WriteSetting("project.settings:" + bId, """{"checkoutGrouping":"repository"}""");
            var primary = store.CreateThread(aId, "Repository", "Listed primary", Selection);
            var archived = store.CreateThread(aId, "Repository", "Archived primary", Selection);
            store.WriteThreadUiStates([new(archived.ThreadId, new(false, false, true, null, true, null, null, null))]);
            var side = store.CreateLocalSideChat(primary.ThreadId, aId, "Side child", Selection,
                primary.RuntimeMode, primary.InteractionMode)!;
            var child = store.CreateThread(aId, "Repository", "Delegated child", Selection);
            var start = DateTimeOffset.UtcNow;
            var owned = new DelegatedTaskRecord("removal-preview-delegated", primary.ThreadId, child.ThreadId,
                "Delegated child", Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Completed,
                null, start, start);
            typeof(SqliteOrchestrationEngine).GetMethod("WriteDelegatedTask", hidden)!.Invoke(store, [owned, false]);
            var sibling = store.CreateThread(bId, "Repository", "Listed sibling", Selection);
            store.WriteComposerDraft(primary.ThreadId, "Do not delete the primary draft");
            store.WriteComposerDraft(sibling.ThreadId, "Do not delete the sibling draft");

            var vm = new MainWindowViewModel(store) { ActiveThread = primary };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var view = new ProjectSettingsView { DataContext = vm.Settings };
            var window = new Window { Width = 1080, Height = 850, Content = new ScrollViewer { Content = view } };
            window.Show();
            window.Activate();
            try
            {
                vm.Settings.SelectedProject = vm.Projects.Single(project => project.Id == aId);
                WaitFor(() => vm.Settings.RegisteredProjectCheckouts.Select(project => project.Id)
                    .ToHashSet(StringComparer.Ordinal).SetEquals([aId, bId]), "both real local Git worktrees register in one project group");
                Press(button => ReferenceEquals(button.Command, vm.Settings.RequestCheckoutRemovalCommand) &&
                    button.CommandParameter is ProjectOption { Id: aId } project &&
                    ReferenceEquals(project, vm.Settings.SelectedProject),
                    "the currently mounted selected checkout removal button owns the actual pointer hit");
                WaitFor(() => vm.Settings.IsProjectRemovalPending && view.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.IsEffectivelyVisible && text.Text?.Contains(aPath, StringComparison.Ordinal) == true &&
                        text.Text == vm.Settings.ProjectRemovalDescription),
                    "the actual mounted one-checkout review names the exact primary checkout");
                Console.WriteLine("W1127 native preflight: grouped real checkouts and one-checkout confirmation path are mounted.");
                var confirmation = vm.Settings.ProjectRemovalDescription;
                var hasScopedCount = confirmation.Contains("1 listed conversation?", StringComparison.Ordinal) ||
                    confirmation.Contains("1 个主会话？", StringComparison.Ordinal);
                if (!hasScopedCount)
                    Console.WriteLine("W1127 native old outcome: confirmation names a path but presents no listed-conversation count.");
                Require(hasScopedCount && !confirmation.Contains(bPath, StringComparison.Ordinal) &&
                    (confirmation.Contains("Other checkouts and files on disk are unaffected", StringComparison.Ordinal) ||
                     confirmation.Contains("其他检出和磁盘文件不受影响", StringComparison.Ordinal)) &&
                    (confirmation.Contains("Archived and related child conversations", StringComparison.Ordinal) ||
                     confirmation.Contains("归档会话和关联的子会话", StringComparison.Ordinal)),
                    "W1127 red: single checkout removal names one listed conversation without counting sibling, archived, or child rows.");

                Press(button => ReferenceEquals(button.Command, vm.Settings.CancelProjectRemovalCommand),
                    "the currently mounted cancellation button owns the actual pointer hit");
                WaitFor(() => !vm.Settings.IsProjectRemovalPending, "Cancel dismisses the real confirmation");
                using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "fixture.db"));
                Require(new[] { primary, side, child, archived, sibling }.All(thread => peer.GetThread(thread.ThreadId) is not null) &&
                    peer.ReadComposerDraft(primary.ThreadId) == "Do not delete the primary draft" &&
                    peer.ReadComposerDraft(sibling.ThreadId) == "Do not delete the sibling draft" &&
                    peer.ReadSetting("project.location:" + aId) == aPath && peer.ReadSetting("project.location:" + bId) == bPath &&
                    File.ReadAllText(aMarker) == "primary marker" && File.ReadAllText(bMarker) == "sibling marker",
                    "Cancel leaves both checkouts, every thread, both drafts and both disk markers unchanged");
                Console.WriteLine("W1127 native checkout removal: exact grouped scope and a no-deletion cancel passed.");

                void Press(Func<Button, bool> matches, string description)
                {
                    Button? Find() => view.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled && matches(button));
                    Button? button = null;
                    WaitFor(() =>
                    {
                        var current = Find();
                        if (current is null || current.Bounds.Width <= 0 || current.Bounds.Height <= 0) return false;
                        if (!ReferenceEquals(button, current))
                        {
                            button = current;
                            current.BringIntoView();
                            return false;
                        }
                        return window.InputHitTest(Center(current, window)) is Visual hit &&
                            (ReferenceEquals(current, hit) || current.IsVisualAncestorOf(hit));
                    }, description);
                    Require(button is not null && ReferenceEquals(button, Find()), description);
                    Click(window, button!);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            void Git(params string[] arguments)
            {
                var info = new ProcessStartInfo("git")
                {
                    WorkingDirectory = aPath, UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true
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
                    throw new InvalidOperationException("Fixture git command timed out.");
                }
                Require(process.ExitCode == 0, error.GetAwaiter().GetResult());
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
