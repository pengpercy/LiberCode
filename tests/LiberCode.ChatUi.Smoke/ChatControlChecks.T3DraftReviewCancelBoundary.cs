using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeDraftReviewCancelBoundary()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("draft-cancel-fixture", "Fixture", "Draft cancellation", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = workspace };
        var owner = new Window { Width = 650, Height = 460, Content = composer };
        owner.Show();
        try
        {
            Pump(160);
            var reader = typeof(Composer).GetMethod("ConfirmDraftPackageAsync",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var review = new ComposerDraftExchangePackage(
                1, thread.ProjectId, thread.ThreadId, "Earlier plain draft\n  Exact preview", []);
            var accepted = (Task<bool>)reader.Invoke(null, [owner, review])!;
            for (var attempts = 0; attempts < 20 && !owner.OwnedWindows.Any(window => window.IsVisible); attempts++)
                Pump(25);
            var dialog = owner.OwnedWindows.Single(window => window.IsVisible);
            Require(dialog.GetVisualDescendants().OfType<TextBox>()
                    .Any(text => text.IsReadOnly && text.Text == review.Body),
                "draft preview is literal and read-only until explicit consent");

            // Model another in-memory update while review is pending. This does not
            // invoke the import command, file picker, disk store, or any provider.
            workspace.ComposerText = "Newer draft remains\n  exact";
            Pump(120);
            Require(editor.Text == workspace.ComposerText &&
                    dialog.GetVisualDescendants().OfType<TextBox>().Any(text => text.Text == review.Body),
                "updating the composer does not rewrite the separate review snapshot");
            Click(dialog, dialog.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "CancelDraftImport"));
            for (var attempts = 0; attempts < 20 && !accepted.IsCompleted; attempts++) Pump(25);
            Require(accepted.IsCompletedSuccessfully && !accepted.Result &&
                    workspace.ComposerText == "Newer draft remains\n  exact" && editor.Text == workspace.ComposerText &&
                    engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "canceling the stale text preview leaves the newer draft untouched and unsent");
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
            owner.Close();
        }
    }
}
