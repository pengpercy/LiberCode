using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Preview;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSourcePatchReview(bool frozen60 = false)
    {
        // Frozen MessagesTimeline.browser.test.tsx:1555 / 6ed732edbb72023f.
        // This mount authors an actual file-range note, unlike the seeded sent-review test.
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string project = "source-patch-review", relative = "patches/fix.diff", note = "Is this still needed?";
        const string lines = "-const retries = 1;\n+const retries = 3;";
        const string standard = "diff --git a/settings.ts b/settings.ts\n--- a/settings.ts\n+++ b/settings.ts\n@@ -1 +1 @@\n" + lines + "\n";
        const string frozen = "diff --git a/a.ts b/a.ts\n--- a/a.ts\n+++ b/a.ts\n@@ -1 +1 @@\n" + lines + "\n";
        var source = frozen60 ? frozen : standard;
        if (frozen60)
        {
            var comment = FileReviewComment.Create(relative, source, 5, 6, note);
            Require(comment is not null && comment.Source == lines && comment.FilePath == relative &&
                comment.Range == "L5 to L6" && comment.Text == note,
                "frozen :60 actual file review selects exact literal minus/plus rows, not a generated hunk");
        }
        const string draft = "Please check";
        var folder = Directory.CreateTempSubdirectory("lc-source-patch-review-");
        try
        {
            var checkout = folder.CreateSubdirectory("checkout");
            var patches = checkout.CreateSubdirectory("patches");
            var file = Path.Combine(patches.FullName, "fix.diff");
            File.WriteAllText(file, source);
            var database = Path.Combine(folder.FullName, "fixture.sqlite");
            var selection = new ModelSelection("source-patch-fixture", ProviderDriverKind.Claude, "offline", "");
            var driver = new LocalSideChatFixtureDriver();
            string owner;
            using (var store = new SqliteOrchestrationEngine(database))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                store.WriteSetting("project.location:" + project, checkout.FullName);
                owner = store.CreateThread(project, "Fixture", "File-range review", selection, RuntimeMode.ApprovalRequired).ThreadId;
                store.WriteComposerDraft(owner, draft);
                using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var vm = Open(store);
                var inspector = new RightPanelTabs { DataContext = vm };
                var window = new Window { Width = 1000, Height = 880, Content = inspector };
                window.Show();
                window.Activate();
                try
                {
                    vm.SelectInspectorTabCommand.Execute("Files");
                    Button? Row(string relativePath) => inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                        button.CommandParameter is FileTreeNode row && row.RelativePath.Replace('\\', '/') == relativePath);
                    WaitFor(() => Row("patches") is { IsEffectivelyEnabled: true }, "the mounted Files tree owns the patches folder");
                    Press(Row("patches")!);
                    WaitFor(() => Row(relative) is { IsEffectivelyEnabled: true }, "the mounted Files tree lists the exact local .diff source");
                    Press(Row(relative)!);
                    WaitFor(() => vm.ActiveInspectorFile?.FullPath == file && vm.IsFileViewerVisible &&
                        vm.InspectorFileLines.Any(row => row.Number == 6 && row.Text == "+const retries = 3;"),
                        "the actual source preview includes both literal diff lines");
                    var pane = Visible<Expander>("SourceRangeReviewPanel")!;
                    WaitFor(() => pane.GetVisualDescendants().OfType<ToggleButton>().Any(button => button.IsEffectivelyVisible),
                        "source range review accordion is mounted");
                    Press(pane.GetVisualDescendants().OfType<ToggleButton>().Single(button => button.IsEffectivelyVisible));
                    PrepareNote();
                    Require(vm.ComposerText == draft && vm.SourceRangeReviewText == note &&
                        store.ReadReviewDraftReferences(owner).Count == 0 && driver.Requests.Count == 0 &&
                        File.ReadAllText(file) == source, "the authored note and exact file range are mounted before explicit attachment");
                    Console.WriteLine("W1133 native preflight: actual local .diff L5 to L6 and an unsent review note are mounted.");
                    if (Visible<Button>("AttachSourcePatchReview") is null)
                        Console.WriteLine("W1133 native old outcome: the source range only offered clipboard copy.");
                    Require(Visible<Button>("AttachSourcePatchReview") is { IsEffectivelyEnabled: true },
                        "W1133 red: an owned .diff source range must be attachable to this composer draft.");
                    Press(Visible<Button>("AttachSourcePatchReview")!);
                    WaitFor(() => store.ReadReviewDraftReferences(owner).Count == 1 &&
                        vm.ComposerText.Contains("review-comment_", StringComparison.Ordinal), "the mounted attachment action persists one owned reference");
                    var item = store.ReadReviewDraftReferences(owner).Single();
                    Require(item.Path == relative && item.Header == "file-lines L5 to L6" && item.Note == note &&
                        item.Diff == lines && vm.ComposerText == draft + " " + item.Marker + " " &&
                        store.ReadComposerDraft(owner) == vm.ComposerText && driver.Requests.Count == 0,
                        "only the actual visible literal source and note are persisted, without sending");

                    // A different range has a different scope key: only the
                    // competing draft guard can prevent a second reference.
                    PrepareNote("4", "5");
                    var firstBody = vm.ComposerText;
                    peer.WriteComposerDraft(owner, firstBody + "peer edit");
                    Press(Visible<Button>("AttachSourcePatchReview")!);
                    WaitFor(() => Visible<TextBlock>("SourceRangeReviewStatus")?.Text is { } status &&
                        (status.StartsWith("未保存备注", StringComparison.Ordinal) ||
                         status.StartsWith("The note was not saved", StringComparison.Ordinal)),
                        "the actual button refuses a competing draft while the source note remains mounted");
                    Require(store.ReadComposerDraft(owner) == firstBody + "peer edit" &&
                        store.ReadReviewDraftReferences(owner).Single() == item && vm.SourceRangeReviewText == note &&
                        File.ReadAllText(file) == source && driver.Requests.Count == 0,
                        "stale attachment cannot rewrite the peer draft, add a second note, or edit/apply the patch");
                }
                finally { window.Close(); Close(vm); }

                // Reopen the true persisted owning draft and send only through the inert in-process recorder.
                var sending = Open(store);
                try
                {
                    Require(sending.ComposerText.EndsWith("peer edit", StringComparison.Ordinal) &&
                        store.ReadReviewDraftReferences(owner).Count == 1, "rehydration retained the original owned source comment and the peer edit");
                    var sent = sending.SendPromptCommand.ExecuteAsync(null);
                    for (var i = 0; i < 300 && (!sent.IsCompleted || sending.IsActiveThreadRunning); i++) Pump(20);
                    Require(sent.IsCompletedSuccessfully && driver.Requests.Count == 1 &&
                        driver.Requests.Single().Prompt.Contains("> Lines: L5 to L6\n> Note: " + note +
                            "\n> Diff: -const retries = 1;\n> +const retries = 3;", StringComparison.Ordinal) &&
                        store.GetThread(owner)!.Turns.Count == 1 && store.ReadReviewDraftReferences(owner).Count == 0 &&
                        store.ReadComposerQueue().Count == 0 && File.ReadAllText(file) == source,
                        "one fake-driver send consumes the durable reference and quotes literal file lines, without writing the .diff");
                }
                finally { Close(sending); }

                void PrepareNote(string first = "5", string last = "6")
                {
                    WaitFor(() => Visible<TextBox>("SourceRangeReviewFirst") is not null &&
                        Visible<TextBox>("SourceRangeReviewLast") is not null, "mounted range inputs are ready");
                    Type(Visible<TextBox>("SourceRangeReviewFirst")!, first);
                    Type(Visible<TextBox>("SourceRangeReviewLast")!, last);
                    Press(Visible<Button>("StartSourceRangeReview")!);
                    WaitFor(() => Visible<TextBlock>("SourceRangeReviewLabel")?.Text == $"L{first} to L{last}" &&
                        Visible<TextBox>("SourceRangeReviewEditor") is not null, "the exact editor owns the L5 to L6 range");
                    Type(Visible<TextBox>("SourceRangeReviewEditor")!, note);
                }

                T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(control => control.Name == name && control.IsEffectivelyVisible && control.Bounds.Height > 0);
                void Type(TextBox box, string text)
                {
                    box.BringIntoView();
                    Pump(100);
                    Require(box.Focus(), "actual mounted review editor owns focus");
                    box.SelectAll();
                    window.KeyTextInput(text);
                    Pump(90);
                }
                void Press(Button button)
                {
                    button.BringIntoView();
                    Pump(100);
                    Require(window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "review button owns physical hit");
                    Click(window, button);
                }
            }

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var history = Open(reopened);
            var timeline = new MessagesTimeline { DataContext = history };
            var historyWindow = new Window { Width = 980, Height = 850, Content = timeline };
            historyWindow.Show();
            historyWindow.Activate();
            try
            {
                Button? Chip() => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.Name == "SentReviewChip" && button.IsEffectivelyVisible && button.Bounds.Height > 0);
                WaitFor(() => Chip() is not null, "restored native history displays one file-range review chip");
                Require(Chip()!.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "patches/fix.diff:L5–L6"),
                    "the restored note identifies the exact original .diff source and line range");
                Click(historyWindow, Chip()!);
                WaitFor(() => historyWindow.OwnedWindows.Any(item => item.Name == "SentReviewDialog" && item.IsVisible),
                    "actual history chip opens the owned read-only dialog");
                var dialog = historyWindow.OwnedWindows.Single(item => item.Name == "SentReviewDialog" && item.IsVisible);
                var display = dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Where(text => text.IsEffectivelyVisible && text.Bounds.Height > 0).Select(text => text.Text).ToArray();
                Require(display.Contains(note) && display.Contains(lines) &&
                    !dialog.GetVisualDescendants().OfType<TextBox>().Any() && File.ReadAllText(file) == source,
                    "the read-only review shows exact plain comment and original minus/plus lines");
                if (frozen60)
                {
                    var literalRows = dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
                        .Where(text => text.IsEffectivelyVisible && text.Bounds.Height > 0).ToArray();
                    Require(literalRows.Length == 2 && literalRows.All(text => text.GetType() == typeof(SelectableTextBlock)) &&
                        literalRows[0].Text == note && literalRows[1].Text == lines &&
                        !dialog.GetVisualDescendants().OfType<MarkdownBody>().Any() &&
                        !dialog.GetVisualDescendants().OfType<FindTextBlock>().Any(),
                        "actual file review read-only dialog contains exactly two plain selectable text surfaces; no rendered patch rows or Markdown");
                }
                Click(dialog, dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CloseSentReview"));
            }
            finally { historyWindow.Close(); Close(history); }
            Console.WriteLine("W1133 native .diff review: mounted exact source note, peer edit survived, and sent lines reopened literally.");
            if (frozen60)
                Console.WriteLine("Native file review frozen :60 accepted: exact a.ts .diff source file L5-L6, literal minus/plus lines in owned plain read-only review dialog, no patch rendering or file mutation.");

            MainWindowViewModel Open(SqliteOrchestrationEngine db)
            {
                var vm = new MainWindowViewModel(db);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
                ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] {
                    new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Offline source fixture", "", true, true,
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
