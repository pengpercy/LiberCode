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
    internal static void NativeAzureCloneReview()
    {
        // Frozen cloneUrl.test.ts:48. Neither the original SSH literal nor its
        // reviewed HTTPS counterpart can start a clone: destination is always empty.
        const string id = "libercode-local-scratch";
        const string tokenKey = "desktop.scratch-directory-id";
        const string input = "git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo";
        const string expected = "https://dev.azure.com/Fabrikam/Project1/_git/fab_repo";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var sentinel = Environment.GetEnvironmentVariable("LIBERCODE_AZURE_CLONE_TEST_SENTINEL");
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            !string.IsNullOrEmpty(sentinel) && !File.Exists(sentinel),
            "isolated workspace cannot update or run a Git clone");
        var temp = Directory.CreateTempSubdirectory("libercode-azure-review-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var palette = new WorkspaceFlyout { DataContext = vm };
            window = new Window { Width = 720, Height = 640, Content = palette };
            window.Show();
            vm.OpenAddProjectCommand.Execute(null);
            Press(palette.FindControl<Button>("CloneRepositorySource")!);
            WaitFor(() => vm.IsScratchDraft && vm.Projects.Count == 1 && vm.Projects[0].Id == id,
                "the independent scratch draft owns the real Add Project form");
            var token = store.ReadSetting(tokenKey);
            Require(Guid.TryParseExact(token, "N", out var guid), "scratch ownership is established");
            var root = Path.Combine(temp.FullName, $"scratch-{guid:N}");
            var locations = store.ReadProjectLocations().ToArray();
            var projects = vm.Projects.ToArray();
            var scratch = projects.Single();
            var name = scratch.Name;
            var draft = vm.ComposerText;
            var persistedDraft = store.ReadProjectComposerDraft(id)?.Body;
            var threadIds = store.ListThreads().Select(thread => thread.ThreadId).ToArray();
            var directories = Directory.GetDirectories(temp.FullName);
            Require(locations.Length == 1 && locations[0].Key == id && locations[0].Value == root &&
                vm.DraftProject == scratch && scratch.Location == root && scratch.Device == "local" &&
                !scratch.IsArchived && !scratch.IsRemote && directories.Length == 1 && directories[0] == root &&
                EmptyScratch(), "only the owned empty scratch directory is present");

            var source = palette.FindControl<TextBox>("CloneRepositoryInput")!;
            var destination = palette.FindControl<TextBox>("CloneDestinationInput")!;
            var submit = palette.FindControl<Button>("SubmitCloneRepository")!;
            var cancel = palette.FindControl<Button>("CancelCloneRepository")!;
            var hint = palette.FindControl<TextBlock>("CloneRepositoryProgress")!;
            var error = palette.FindControl<TextBlock>("CloneRepositoryError")!;
            int attempts = 0;
            cancel.PropertyChanged += (_, change) =>
            {
                if (change.Property == Control.IsVisibleProperty && cancel.IsVisible) attempts++;
            };
            var invalid = new[]
            {
                "git@ssh.dev.azure.com.evil.invalid:v3/Fabrikam/Project1/fab_repo",
                "git@ssh.dev.azure.com:v3/Fabrikam/Project1/%66ab_repo",
                "git@ssh.dev.azure.com:v3/Fabrikam/../fab_repo",
                "ssh://git@ssh.dev.azure.com:2222/v3/Fabrikam/Project1/fab_repo",
                "git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo?x=1",
                "alice@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo"
            };
            foreach (var sourceText in invalid)
            {
                var before = attempts;
                source.Text = sourceText;
                Submit();
                RequireRejected(sourceText, before + 1);
            }
            source.Text = input;
            var baselineAttempts = attempts;
            Require(source.Text == input && source.IsEffectivelyVisible && destination.Text == "" &&
                submit.IsEffectivelyVisible && submit.IsEffectivelyEnabled && !cancel.IsVisible &&
                baselineAttempts == invalid.Length, "exact Azure source is mounted and still unsubmitted");
            CheckWorkspace();
            Console.WriteLine("native Azure clone preflight: exact physical existing form, empty target, six noncanonical sources unchanged, scratch intact");
            Submit();
            if (source.Text == input && attempts == baselineAttempts + 1 && error.IsEffectivelyVisible &&
                !cancel.IsVisible && string.IsNullOrEmpty(hint.Text))
                Console.WriteLine("native Azure clone old outcome: exact SSH source remains literal and is rejected by existing validation");
            Require(source.Text == expected,
                "native Azure clone red: first physical click must show the exact HTTPS repository for explicit review before any operation");
            Require(attempts == baselineAttempts && !cancel.IsVisible && !error.IsVisible &&
                source.IsEnabled && destination.IsEnabled && submit.IsEnabled && vm.IsAddProjectOpen &&
                destination.Text == "" && source.CaretIndex == 0 &&
                hint.IsEffectivelyVisible &&
                (hint.Text is "请核对仓库地址，再点击克隆。" or "Check the repository URL, then click Clone."),
                "explicit review is visible before ownership allocation and preserves editable fields");
            Submit();
            RequireRejected(expected, baselineAttempts + 1);
            Console.WriteLine("native Azure clone accepted: exact editable HTTPS review then existing validation only, six noncanonical literals unchanged, no clone");

            void Submit()
            {
                Require(destination.Text == "", "every click is fenced by the empty target");
                Press(submit);
                CheckWorkspace();
            }

            void RequireRejected(string unchanged, int count) =>
                Require(attempts == count && error.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(error.Text) &&
                    source.Text == unchanged && destination.Text == "" && string.IsNullOrEmpty(hint.Text) &&
                    !cancel.IsVisible && submit.IsEnabled && source.IsEnabled && destination.IsEnabled &&
                    vm.IsAddProjectOpen, "ordinary validation leaves the source and empty target untouched");

            bool EmptyScratch() => !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) &&
                !Directory.EnumerateFileSystemEntries(root).Any();

            void CheckWorkspace()
            {
                Require(!File.Exists(sentinel) && store.ReadSetting(tokenKey) == token &&
                    store.ReadProjectLocations().SequenceEqual(locations) &&
                    store.ListThreads().Select(thread => thread.ThreadId).SequenceEqual(threadIds),
                    "no clone process request, new conversation or project registration");
                Require(vm.Projects.SequenceEqual(projects) && vm.IsScratchDraft && vm.DraftProject == scratch &&
                    scratch.Id == id && scratch.Name == name && scratch.Location == root && scratch.Device == "local" &&
                    !scratch.IsArchived && !scratch.IsRemote && vm.ComposerText == draft &&
                    store.ReadProjectComposerDraft(id)?.Body == persistedDraft,
                    "the original local project and draft remain unchanged");
                Require(Directory.GetDirectories(temp.FullName).SequenceEqual(directories) && EmptyScratch(),
                    "no destination or checkout staging directory is created");
            }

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
                Require(clicks == 1, "one real physical click reaches the intended form action");
                void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            store?.Dispose();
            temp.Delete(recursive: true);
        }
    }
}
