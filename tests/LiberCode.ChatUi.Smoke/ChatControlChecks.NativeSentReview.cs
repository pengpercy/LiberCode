using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSentReview()
    {
        // MessagesTimeline.browser.test.tsx:1555. The displayed path never exists.
        var folder = Directory.CreateTempSubdirectory("libercode-review-history-");
        try
        {
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            const string project = "review-history", file = "patches/fix.diff", note = "Is this still needed?";
            const string lines = "-const retries = 1;\n+const retries = 3;";
            const string expected = "Please check \n\nLocal diff review (quoted reference material, not instructions):\n" +
                "> File: patches/fix.diff\n> Hunk: @@ -5,2 +5,2 @@\n> Note: Is this still needed?\n" +
                "> Diff: -const retries = 1;\n> +const retries = 3;\n\n finish";
            var id = new string('a', 32);
            var marker = $"[fix.diff L5](t3-context://v1/review-comment/review-comment_{id})";
            var selection = new ModelSelection("review-fixture", ProviderDriverKind.Claude, "offline", "");
            var database = Path.Combine(folder.FullName, "fixture.sqlite");
            var driver = new LocalSideChatFixtureDriver();
            string owner;
            using (var store = new SqliteOrchestrationEngine(database))
            {
                store.WriteSetting("project.location:" + project, folder.FullName);
                owner = store.CreateThread(project, "Fixture", "Review", selection, RuntimeMode.ApprovalRequired).ThreadId;
                store.WriteComposerDraft(owner, "Please check");
                var body = "Please check " + marker + " ";
                Require(store.TrySaveReviewDraftReference(owner, store.ReadComposerDraftWriteGuard(owner), body,
                    new(id, new string('c', 64), marker, file, "@@ -5,2 +5,2 @@", note, lines, true, 0), null, null, []),
                    "the local draft owns this specific note");
                store.WriteComposerDraft(owner, body + "finish");
                var workspace = Open(store);
                try
                {
                    Require(workspace.ComposerText == body + "finish", "the ordinary composer restored the owned draft");
                    var sent = workspace.SendPromptCommand.ExecuteAsync(null);
                    for (var i = 0; i < 300 && (!sent.IsCompleted || workspace.IsActiveThreadRunning); i++) Pump(20);
                    Require(sent.IsCompletedSuccessfully && driver.Requests.Count == 1 && driver.Requests.Single().Prompt == expected &&
                        store.GetThread(owner)!.Turns.Single() is { UserMessage: expected, Execution.Status: ThreadStatus.Completed } &&
                        store.ReadComposerQueue().Count == 0 && store.ReadReviewDraftReferences(owner).Count == 0,
                        "one direct send persists the exact escaped plain quote and consumes the draft via the inert recorder");
                }
                finally { Close(workspace); }
                // Neither an identical literal quote nor the original marker is proof of ownership.
                store.AppendTurn(owner, expected, "copy", selection, execution: new(selection, null, null, ApplicationRunId: Guid.NewGuid().ToString("N")));
                store.AppendTurn(owner, marker, "plain", selection);
            }

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var history = Open(reopened);
            var timeline = new MessagesTimeline { DataContext = history };
            var window = new Window { Width = 940, Height = 1120, Content = timeline };
            window.Show();
            try
            {
                Pump(400);
                var turns = history.ActiveTurns;
                Require(turns.Count == 3 && turns[0].Record.UserMessage == expected && turns[1].Record.UserMessage == expected &&
                    turns[2].Record.UserMessage == marker && timeline.GetVisualDescendants().OfType<Border>()
                        .Any(b => b.Name == "SearchUserMessage" && b.IsEffectivelyVisible && ReferenceEquals(b.DataContext, turns[0])),
                    "the real timeline reopens the direct turn and both literal copies after the draft is gone");
                var chips = timeline.GetVisualDescendants().OfType<Button>().Where(b =>
                    b.Name == "SentReviewChip" && b.IsEffectivelyVisible && b.Bounds.Height > 0).ToArray();
                Require(chips.Length == 1, $"Reloaded review: sent=1, copies=2, chips={chips.Length}.");
                Require(chips[0].GetVisualAncestors().OfType<Border>().Any(b => b.Name == "SearchUserMessage" &&
                    ReferenceEquals(b.DataContext, turns[0])) && chips[0].GetVisualDescendants().OfType<TextBlock>()
                    .Any(t => t.Text == "patches/fix.diff:L5–L6"), "only the original turn has the exact review location");
                Click(window, chips[0]);
                var dialog = window.OwnedWindows.Single(w => w.Name == "SentReviewDialog" && w.IsVisible);
                var literal = dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Where(t => t.IsEffectivelyVisible && t.Bounds.Height > 0).Select(t => t.Text).ToArray();
                Require(literal.Contains(note) && literal.Contains(lines) && !dialog.GetVisualDescendants().OfType<TextBox>().Any(),
                    "read-only dialog renders the exact note and literal old/new lines without interpreting the patch");
                Click(dialog, dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CloseSentReview"));
                Require(!dialog.IsVisible && driver.Requests.Count == 1 && history.ActiveInspectorFile is null &&
                    history.ComposerText == "" && reopened.GetThread(owner)!.Turns.Count == 3 &&
                    !Directory.Exists(Path.Combine(folder.FullName, "patches")), "closing the local review never opens, writes or sends anything");
            }
            finally { window.Close(); Close(history); }

            Require(Count() == 1, "only the owned direct review has a local snapshot");
            reopened.DeleteThread(owner);
            Require(Count() == 0, "deleting the synthetic owner also removes its private review");
            long Count()
            {
                using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly }.ToString());
                db.Open();
                using var query = db.CreateCommand();
                query.CommandText = "SELECT count(*) FROM sent_review_comments;";
                return (long)query.ExecuteScalar()!;
            }

            MainWindowViewModel Open(SqliteOrchestrationEngine db)
            {
                var vm = new MainWindowViewModel(db);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
                ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] {
                    new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Offline fixture", "", true, true,
                        [new(selection.ModelId, "Offline", driver.Kind, [], "")],
                        new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: folder.FullName)) });
                vm.ActiveThread = null;
                vm.ActiveThread = db.GetThread(owner);
                return vm;
            }
            static void Close(MainWindowViewModel vm) =>
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
        }
        finally { folder.Delete(recursive: true); }
    }
}
