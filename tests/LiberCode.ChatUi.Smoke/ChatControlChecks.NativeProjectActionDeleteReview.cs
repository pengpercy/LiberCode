using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectActionDeleteReview()
    {
        // Frozen T3 projectScriptEditor.browser.test.tsx:94.
        var folder = Directory.CreateTempSubdirectory("libercode-project-action-delete-review-");
        var type = typeof(SettingsViewModel);
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var settings = new SettingsViewModel([], [], new ProviderSetup(folder.FullName), new ProviderSecrets(folder.FullName), []);
        type.GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
        var target = new ProjectAction("saved", "Test", "never run this");
        var peer = new ProjectAction("another", "Lint", "never run this either");
        var initial = new ProjectConfiguration { Actions = [target, peer] };
        type.GetMethod("InitializeGlobalProjectActions", hidden)!.Invoke(settings, [initial]);
        var view = new ProjectSettingsView { DataContext = settings };
        var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        window.Show();
        try
        {
            Pump(120);
            Click(window, RowButton(settings.EditProjectActionCommand));
            var field = view.GetVisualDescendants().OfType<TextBox>().Single(t =>
                t.IsEffectivelyVisible && t.PlaceholderText is ("操作名称" or "Action name"));
            Require(field.Text == "Test" && field.Focus(), "the actual project action editor loads the persisted name");
            field.SelectAll();
            window.KeyTextInput("Lint");
            Pump(80);
            Require(settings.ActionName == "Lint", "the actual editor contains an unsaved replacement name");
            var editorDelete = view.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.ReviewEditedProjectActionDeletionCommand));
            Click(window, editorDelete);
            var review = view.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
                text.IsEffectivelyVisible && (text.Text is "Delete action \"Test\"?" or "删除操作“Test”？"));
            Require(review is not null && settings.ProjectActions.SequenceEqual([target, peer]),
                "native delete review names the exact saved action, not the unsaved edited name, and writes nothing before confirmation");
            Click(window, ReviewButton("CancelProjectActionDeletionButton"));
            Require(!view.GetVisualDescendants().Contains(review!) && settings.ActionName == "Lint" && settings.IsProjectActionEditorOpen &&
                settings.ProjectActions.SequenceEqual([target, peer]), "cancel preserves both the unsaved editor and saved actions");
            Click(window, RowButton(settings.DeleteProjectActionCommand));
            var stale = ReviewButton("ConfirmProjectActionDeletionButton");
            var staleCommand = stale.Command!;
            var staleClaim = stale.CommandParameter;
            Require(staleClaim is not null, "the rendered confirmation owns its exact request identity");
            Click(window, RowButton(settings.DeleteProjectActionCommand, peer));
            var current = ReviewButton("ConfirmProjectActionDeletionButton");
            Require(!ReferenceEquals(stale, current) && current.CommandParameter is not null &&
                !ReferenceEquals(staleClaim, current.CommandParameter),
                "a new review mounts its own confirmation instead of retargeting the stale button");
            staleCommand.Execute(staleClaim);
            Pump(80);
            Require(ReviewButton("ConfirmProjectActionDeletionButton") == current &&
                settings.ProjectActions.SequenceEqual([target, peer]) &&
                settings.ActionName == "Lint" && settings.IsProjectActionEditorOpen,
                "delayed confirmation from the previous review cannot delete a replacement action or lose unsaved edits");
            Click(window, ReviewButton("CancelProjectActionDeletionButton"));
            Click(window, RowButton(settings.DeleteProjectActionCommand));
            Click(window, ReviewButton("ConfirmProjectActionDeletionButton"));
            Require(settings.ProjectActions.SequenceEqual([peer]) && !settings.IsProjectActionEditorOpen &&
                !settings.IsProjectActionDeleteReviewOpen, "confirmed deletion removes only the exact original saved action and closes its editor");

            var duplicate = new ProjectAction(target.Id, "Different persisted action", "this must never run");
            var malformed = initial with { Actions = [target, duplicate, peer] };
            type.GetMethod("InitializeGlobalProjectActions", hidden)!.Invoke(settings, [malformed]);
            type.GetMethod("UpdateProjectDetails", hidden)!.Invoke(settings, null);
            Pump(100);
            Click(window, RowButton(settings.EditProjectActionCommand));
            field = view.GetVisualDescendants().OfType<TextBox>().Single(t =>
                t.IsEffectivelyVisible && t.PlaceholderText is ("操作名称" or "Action name"));
            Require(field.Focus(), "ambiguous fixture still permits viewing the non-destructive editor");
            field.SelectAll();
            window.KeyTextInput("keep this draft");
            Pump(70);
            Click(window, RowButton(settings.DeleteProjectActionCommand));
            Require(!settings.IsProjectActionDeleteReviewOpen && settings.ProjectActions.SequenceEqual([target, duplicate, peer]) &&
                settings.IsProjectActionEditorOpen && settings.ActionName == "keep this draft" && settings.HasProjectSettingsFeedback,
                "two saved actions sharing a malformed ID fail closed without deleting either or clearing unsaved changes");
        }
        finally
        {
            window.Close();
            folder.Delete(recursive: true);
        }

        Button RowButton(System.Windows.Input.ICommand command, ProjectAction? action = null) =>
            view.GetVisualDescendants().OfType<Button>().Single(btn => btn.IsEffectivelyVisible &&
                ReferenceEquals(btn.Command, command) && Equals(btn.CommandParameter, action ?? target));
        Button ReviewButton(string name) => view.GetVisualDescendants().OfType<Button>().Single(btn =>
            btn.IsEffectivelyVisible && btn.Name == name);
    }
}
