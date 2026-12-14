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
    internal static void NativeLocalProjectConflict()
    {
        // ProjectCommands.test.ts:87–108, create only. Never browse a real home.
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-project-conflict-");
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        try
        {
            var home = fixture.CreateSubdirectory("home");
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home.FullName,
                "the local folder browser must use a private home");
            var file = Path.Combine(fixture.FullName, "fixture.db");
            var origin = home.CreateSubdirectory("Origin").FullName;
            var root = home.CreateSubdirectory("Same Project").FullName;
            using var first = new SqliteOrchestrationEngine(file);
            first.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
                ("project.location:origin", origin)]);
            using var second = new SqliteOrchestrationEngine(file);
            var owner = Open(first);
            var stale = Open(second);
            var left = new Window { Width = 760, Height = 700, Content = new WorkspaceFlyout { DataContext = owner } };
            var right = new Window { Width = 760, Height = 700, Content = new WorkspaceFlyout { DataContext = stale } };
            try
            {
                left.Show();
                WaitFor(() => owner.DraftProject?.Id == "origin" && stale.DraftProject?.Id == "origin",
                    "both independent views load the same original project before either adds a folder");
                var initial = stale.Projects.Single();
                Require(initial.Location == origin && initial == stale.DraftProject && owner.Projects.Count == 1,
                    "the second window has not yet seen the new project");
                Submit(left, owner, root);
                WaitFor(() => !owner.IsOverlayOpen && owner.DraftProject?.Location == root,
                    "the first window opens the new project");
                var target = owner.DraftProject!;
                var locations = first.ReadProjectLocations().ToArray();
                Require(locations.Length == 2 && first.ReadProjectLocations()[target.Id] == root &&
                    second.ReadProjectLocations().SequenceEqual(locations) && stale.Projects.Count == 1,
                    "both stores see the new registration but the second view is stale");
                Submit(left, owner, Path.Combine(root, "."));
                Require(!owner.IsOverlayOpen && owner.DraftProject == target && owner.Projects.Count == 2 &&
                    first.ReadProjectLocations().SequenceEqual(locations), "an explicit same-window reopen still reuses its project");
                right.Show();
                owner.ComposerText = "First window";
                stale.ComposerText = "Second window";
                RunTimerLoop(); // Pump alone does not drive the two 400 ms draft debounces.
                WaitFor(() => second.ReadProjectComposerDraft(target.Id)?.Body == "First window" &&
                    first.ReadProjectComposerDraft(initial.Id)?.Body == "Second window", "both unsent drafts have reached SQLite");
                var winner = first.ReadProjectComposerDraft(target.Id)!.Value;
                var original = second.ReadProjectComposerDraft(initial.Id)!.Value;
                var alias = Path.Combine(root, ".");
                var (field, feedback) = Submit(right, stale, alias);
                using var reopened = new SqliteOrchestrationEngine(file);
                Require(reopened.ReadProjectLocations().SequenceEqual(locations),
                    "a stale window must not register a second project for the same local folder");
                WaitFor(() => stale.IsAddProjectOpen && field.IsFocused && field.Text == alias && feedback.IsEffectivelyVisible &&
                    feedback.Text is "此文件夹已由其他窗口添加。请重新打开工作区。" or
                        "Another window already added this folder. Reopen the workspace.",
                    "the conflict is visible and focus returns to the original path");
                Require(stale.Projects.Count == 1 && stale.Projects[0] == initial && stale.DraftProject == initial &&
                    owner.DraftProject == target && stale.ComposerText == original.Body && owner.ComposerText == winner.Body &&
                    reopened.ReadProjectComposerDraft(initial.Id)?.Revision == original.Revision &&
                    reopened.ReadProjectComposerDraft(initial.Id)?.Body == original.Body &&
                    reopened.ReadProjectComposerDraft(target.Id)?.Revision == winner.Revision &&
                    reopened.ReadProjectComposerDraft(target.Id)?.Body == winner.Body &&
                    reopened.ReadProjectComposerDraftLocations().Count == 2 &&
                    reopened.ListThreads().Count == 0 && reopened.ReadComposerQueue().Count == 0,
                    "neither project, draft revision nor pending prompt changes owner or starts a conversation");
            }
            finally
            {
                right.Close();
                left.Close();
                foreach (var vm in new[] { stale, owner })
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            fixture.Delete(recursive: true);
        }

        static MainWindowViewModel Open(SqliteOrchestrationEngine store)
        {
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            return vm;
        }

        static (TextBox Field, TextBlock Feedback) Submit(Window window, MainWindowViewModel vm, string path)
        {
            var flyout = (WorkspaceFlyout)window.Content!;
            vm.OpenAddProjectCommand.Execute(null);
            Press(flyout.FindControl<Button>("LocalFolderSource")!);
            var field = flyout.FindControl<TextBox>("ProjectPathField")!;
            var feedback = flyout.FindControl<TextBlock>("ProjectFolderFeedback")!;
            var list = flyout.FindControl<ListBox>("ProjectFolderList")!;
            field.Text = path;
            WaitFor(() => list.ItemsSource is ProjectFolderChoice[] choices && choices.Length == 1 &&
                choices[0].Path == Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) && !feedback.IsVisible && field.Text == path,
                "the local picker settled on just the requested synthetic folder");
            Press(flyout.FindControl<StackPanel>("ProjectFolders")!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("primary")));
            WaitFor(() => !vm.IsAddProjectOpen || feedback.IsEffectivelyVisible, "the local folder submission settled");
            return (field, feedback);

            void Press(Button button)
            {
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    button.Bounds.Height > 0 && window.InputHitTest(Center(button, window)) is Avalonia.Visual hit &&
                    (hit == button || button.IsVisualAncestorOf(hit)), "the intended folder control receives the pointer");
                var clicks = 0;
                button.Click += Count;
                try { Click(window, button); }
                finally { button.Click -= Count; }
                Require(clicks == 1, "the actual folder control receives exactly one click");
                void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
            }
        }
    }
}
