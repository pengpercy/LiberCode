using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCloneShorthand(bool padded)
    {
        // T3 projects.test.ts:17–24. Never supply a destination: even on the old
        // implementation, source validation cannot proceed to the filesystem or Git.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var temp = Directory.CreateTempSubdirectory("libercode-clone-input-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var palette = new WorkspaceFlyout { DataContext = vm };
            window = new Window { Width = 720, Height = 640, Content = palette };
            window.Show();
            vm.OpenAddProjectCommand.Execute(null);
            Press(palette.FindControl<Button>("CloneRepositorySource")!);
            var checkWorkspace = CaptureScratchBaseline(vm, store, temp);
            var source = palette.FindControl<TextBox>("CloneRepositoryInput")!;
            var destination = palette.FindControl<TextBox>("CloneDestinationInput")!;
            var submit = palette.FindControl<Button>("SubmitCloneRepository")!;
            var cancel = palette.FindControl<Button>("CancelCloneRepository")!;
            var hint = palette.FindControl<TextBlock>("CloneRepositoryProgress")!;
            var error = palette.FindControl<TextBlock>("CloneRepositoryError")!;
            var attempts = 0;
            cancel.PropertyChanged += (_, change) =>
            {
                if (change.Property == Control.IsVisibleProperty && cancel.IsVisible) attempts++;
            };

            var input = padded ? "  pingdotgg/t3code  " : "imputnet/helium";
            var expected = padded ? "https://github.com/pingdotgg/t3code.git" : "https://github.com/imputnet/helium.git";
            source.Text = input;
            Require(source.Text == input && source.IsEffectivelyVisible, "unsubmitted shorthand stays editable");
            Submit();
            Require(source.Text == expected, "first click must expand the GitHub shorthand to its exact HTTPS URL for review");
            Require(attempts == 0 && !cancel.IsVisible && !error.IsVisible && hint.IsEffectivelyVisible &&
                (hint.Text is "请核对 GitHub 地址，再点击克隆。" or "Check the GitHub URL, then click Clone.") &&
                source.IsEnabled && destination.IsEnabled && submit.IsEnabled && vm.IsAddProjectOpen,
                "review is visible before any attempt and keeps both fields editable");

            Submit();
            RequireRejected(expected, 1);
            source.Text = "acme/Project.git";
            Submit();
            Require(source.Text == "https://github.com/acme/Project.git" && !error.IsVisible && attempts == 1,
                "another shorthand clears the old validation error and never appends a second suffix");
            source.Text = "https://gitlab.com/group/project.git";
            Require(string.IsNullOrEmpty(hint.Text), "editing the expanded URL clears the GitHub review hint");
            Submit();
            RequireRejected("https://gitlab.com/group/project.git", 2);
            source.Text = temp.FullName;
            Submit();
            RequireRejected(temp.FullName, 3);
            source.Text = "group/subgroup/project";
            Submit();
            RequireRejected("group/subgroup/project", 4);

            static Action CaptureScratchBaseline(MainWindowViewModel vm, SqliteOrchestrationEngine store, DirectoryInfo temp)
            {
                // A fresh desktop registers its own scratch project before the clone form opens.
                const string id = "libercode-local-scratch";
                const string tokenKey = "desktop.scratch-directory-id";
                WaitFor(() => vm.IsScratchDraft && vm.Projects.Count == 1 && vm.Projects[0].Id == id,
                    "the fresh desktop has opened its reserved scratch draft");
                var token = store.ReadSetting(tokenKey);
                Require(Guid.TryParseExact(token, "N", out var guid), "scratch ownership token is present");
                var root = Path.Combine(temp.FullName, $"scratch-{guid:N}");
                var locations = store.ReadProjectLocations().ToArray();
                var projects = vm.Projects.ToArray();
                var scratch = projects.Single();
                var name = scratch.Name;
                var directories = Directory.GetDirectories(temp.FullName);
                Require(locations.Length == 1 && locations[0].Key == id && locations[0].Value == root &&
                    vm.DraftProject == scratch && scratch.Location == root && scratch.Device == "local" &&
                    !scratch.IsArchived && !scratch.IsRemote && directories.Length == 1 && directories[0] == root &&
                    EmptyScratch(), "only the owned empty scratch directory is present before submitting");

                return () =>
                {
                    Require(store.ReadSetting(tokenKey) == token && store.ReadProjectLocations().SequenceEqual(locations),
                        "an empty target never adds, removes or rewrites any project registration");
                    Require(vm.Projects.SequenceEqual(projects) && vm.IsScratchDraft && vm.DraftProject == scratch &&
                        scratch.Id == id && scratch.Name == name && scratch.Location == root && scratch.Device == "local" &&
                        !scratch.IsArchived && !scratch.IsRemote, "the original scratch project still owns the draft");
                    Require(Directory.GetDirectories(temp.FullName).SequenceEqual(directories) && EmptyScratch(),
                        "an empty target never creates a checkout or staging directory");
                };

                bool EmptyScratch() => !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) &&
                    !Directory.EnumerateFileSystemEntries(root).Any();
            }

            void Submit()
            {
                Require(string.IsNullOrEmpty(destination.Text), "every click is fenced by an empty clone target");
                Press(submit);
                checkWorkspace();
            }
            void RequireRejected(string unchanged, int count) =>
                Require(attempts == count && error.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(error.Text) &&
                    source.Text == unchanged && string.IsNullOrEmpty(destination.Text) && string.IsNullOrEmpty(hint.Text) &&
                    !cancel.IsVisible && submit.IsEnabled && vm.IsAddProjectOpen,
                    "explicit input reaches only the existing empty-destination validation");
            void Press(Button button)
            {
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    window!.InputHitTest(Center(button, window!)) is Avalonia.Visual hit &&
                    (hit == button || button.IsVisualAncestorOf(hit)), "the actual Add Project button receives the pointer");
                var clicks = 0;
                button.Click += Count;
                try { Click(window!, button); }
                finally { button.Click -= Count; }
                Require(clicks == 1, "one physical click reaches the intended form action");
                void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            store?.Dispose();
            temp.Delete(recursive: true);
        }
    }
}
