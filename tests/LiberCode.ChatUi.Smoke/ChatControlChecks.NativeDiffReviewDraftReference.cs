using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffReviewDraftReference()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-review-draft-owner";
        const string authored = "look";
        const string unrelatedText = "another thread's unsent draft";
        const string firstNote = "Was this change expected?";
        const string secondNote = "Independent second line group.";
        const string editedNote = "Please explain the visible transition.";
        const string noUpdates = "LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES";
        var priorUpdates = Environment.GetEnvironmentVariable(noUpdates);
        var temporary = Directory.CreateTempSubdirectory("libercode-review-draft-native-");
        var checkout = temporary.CreateSubdirectory("repository").FullName;
        var database = Path.Combine(temporary.FullName, "local.sqlite");
        MainWindowViewModel? liveWorkspace = null;
        MainWindow? window = null;
        try
        {
            Environment.SetEnvironmentVariable(noUpdates, "1");
            Git("init", "-qb", "fixture");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(checkout, ".git", "no-hooks"));
            var file = Path.Combine(checkout, "notes.txt");
            var contents = Enumerable.Range(1, 35).Select(i => $"Line {i}").ToArray();
            File.WriteAllLines(file, contents);
            Git("add", "--", "notes.txt");
            Git("commit", "-qm", "Initial fixture");
            var head = Git("rev-parse", "HEAD");
            var refs = Git("for-each-ref", "--format=%(refname) %(objectname)");
            var indexPath = Path.Combine(checkout, ".git", "index");
            var index = File.ReadAllBytes(indexPath);
            contents[3] = "First owned change";
            contents[23] = "Second owned change";
            File.WriteAllLines(file, contents);
            var workingBytes = File.ReadAllBytes(file);

            using var seed = new SqliteOrchestrationEngine(database);
            seed.WriteSetting("project.location:" + projectId, checkout);
            var owner = seed.CreateThread(projectId, "Local fixture", "Review owner", Selection);
            var unrelated = seed.CreateThread(projectId, "Local fixture", "Other owner", Selection);
            seed.AppendTurn(owner.ThreadId, "Existing recorded question", "Existing settled reply.", Selection);
            var priorTurn = seed.GetThread(owner.ThreadId)!.Turns.Single().TurnId;
            var bytes = "authored draft attachment\n"u8.ToArray();
            var attachment = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)),
                "attachment.txt", "text/plain", bytes.Length);
            Task.Run(async () =>
            {
                using var input = new MemoryStream(bytes, writable: false);
                await seed.QueuedFiles.SaveAsync(attachment, input, CancellationToken.None);
            }).GetAwaiter().GetResult();
            seed.WriteComposerDraft(owner.ThreadId, authored, priorTurn, [attachment]);
            seed.WriteComposerDraft(unrelated.ThreadId, unrelatedText);
            var originalMetadata = seed.ReadComposerDraftWriteGuard(owner.ThreadId);
            var attachmentPath = seed.QueuedFiles.PathFor(attachment);

            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var workspace = liveWorkspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            workspace.ActiveThread = null;
            workspace.ActiveThread = workspace.Threads.Single(thread => thread.ThreadId == owner.ThreadId);
            window = new MainWindow { Width = 1260, Height = 800, DataContext = workspace };
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Await(() => workspace.ComposerText == authored && workspace.ReplyDraft?.TurnId == priorTurn &&
                workspace.Attachments.Count == 1 && workspace.IsRightPanelOpen && workspace.IsDiffTab &&
                !workspace.IsDiffLoading && workspace.InspectorDiffFiles.Count == 1,
                "the real MainWindow loads the authored SQLite draft, reply, attachment and actual Git change");
            ClickVisible(ButtonFor("OpenDiffHunksButton"));
            Await(() => workspace.InspectorHunks?.Rows.Count == 2, "the actual Git hunk overlay opens both separated edits");
            var rows = workspace.InspectorHunks!.Rows;

            Add(rows[0], firstNote);
            Require(workspace.ComposerText.StartsWith(authored, StringComparison.Ordinal) &&
                workspace.ActiveThread?.Turns.Count == 1,
                "the original Add entry completed without sending or replacing the authored draft");
            var markerA = SingleMarker(workspace.ComposerText);
            Require(markerA is not null && workspace.ComposerText == authored + " " + markerA + " ",
                "the actual Add appends one typed review-comment marker rather than flattening the note into the prompt");
            var firstBody = authored + " " + markerA + " ";
            Check(firstBody, (markerA!, firstNote));

            Add(rows[1], secondNote);
            var matches = Markers(workspace.ComposerText);
            Require(matches.Length == 2 && matches[0] == markerA && matches[1] != markerA,
                "adding the second real hunk gives it its own stable marker");
            var markerB = matches[1];
            var twoBody = firstBody + markerB + " ";
            Check(twoBody, (markerA!, firstNote), (markerB, secondNote));

            ClickVisible(ButtonFor("EditDiffHunkReview", rows[0], automation: true));
            Await(() => rows[0].IsReviewOpen && NoteFor(rows[0]).Text == firstNote,
                "the actual Edit action restores the first hunk's persisted note into its original editor");
            NoteFor(rows[0]).Text = "Discard only this edit";
            Pump(70);
            Require(NoteFor(rows[0]).Focus(), "the live note editor receives focus before Escape");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Await(() => !rows[0].IsReviewOpen && workspace.IsRightPanelOpen,
                "Escape cancels only the unsaved edit, not the durable reference or inspector");
            Check(twoBody, (markerA!, firstNote), (markerB, secondNote));

            ClickVisible(ButtonFor("EditDiffHunkReview", rows[0], automation: true));
            Await(() => rows[0].IsReviewOpen && NoteFor(rows[0]).Text == firstNote,
                "reopening after Cancel still shows the original durable note");
            NoteFor(rows[0]).Text = editedNote;
            Pump(70);
            ClickVisible(ButtonFor("AddDiffHunkReviewButton", rows[0]));
            Await(() => !rows[0].IsReviewOpen && !workspace.IsDiffHunkBusy,
                "the existing native Save control completes the exact hunk edit");
            Check(twoBody, (markerA!, editedNote), (markerB, secondNote));

            ClickVisible(ButtonFor("RemoveDiffHunkReview", rows[0], automation: true));
            Await(() => workspace.ComposerText == authored + " " + markerB + " ",
                "the real Remove action strips only its marker and preserves separation before the other one");
            Check(authored + " " + markerB + " ", (markerB, secondNote));

            ClickVisible(ButtonFor("RemoveDiffHunkReview", rows[1], automation: true));
            Await(() => workspace.ComposerText == authored && !workspace.IsDiffHunkBusy,
                "removing the last review restores the exact original authored draft");
            Check(authored);

            void Add(DiffHunkRow row, string note)
            {
                ClickVisible(ButtonFor("DiffHunkReviewToggle", row));
                Await(() => row.IsReviewOpen, "the existing native review control opens the requested hunk editor");
                NoteFor(row).Text = note;
                Pump(70);
                var before = workspace.ComposerText;
                ClickVisible(ButtonFor("AddDiffHunkReviewButton", row));
                Await(() => workspace.ComposerText != before && !row.IsReviewOpen && !workspace.IsDiffHunkBusy,
                    "the existing native Add action commits the draft change and closes only that note editor");
            }

            TextBox NoteFor(DiffHunkRow row) => inspector.GetVisualDescendants().OfType<TextBox>().Single(input =>
                input.Name == "DiffHunkReviewNote" && ReferenceEquals(input.DataContext, row));

            Button ButtonFor(string name, DiffHunkRow? row = null, bool automation = false)
            {
                Button? button = null;
                Await(() => (button = inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(candidate =>
                    (automation ? AutomationProperties.GetAutomationId(candidate) : candidate.Name) == name &&
                    candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled &&
                    (row is null || ReferenceEquals(candidate.DataContext, row)))) is not null,
                    "the actual visible inspector action is available: " + name);
                return button!;
            }

            void ClickVisible(Button button)
            {
                button.BringIntoView();
                Pump(90);
                Click(window!, button, settleMs: 0);
            }

            void Check(string body, params (string Marker, string Note)[] refsExpected)
            {
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var saved = reopened.ReadComposerDraftWriteGuard(owner.ThreadId);
                Require(workspace.ComposerText == body && saved.Body == body && saved.ReplyTurnId == originalMetadata.ReplyTurnId &&
                    saved.AttachmentsJson == originalMetadata.AttachmentsJson && File.ReadAllBytes(attachmentPath).SequenceEqual(bytes),
                    "the reopened SQLite body, reply key and real attachment bytes remain exact");
                // Reflection is only for the new row API: old code must compile and
                // reach the real Add marker assertion before checking this contract.
                var read = typeof(SqliteOrchestrationEngine).GetMethod("ReadReviewDraftReferences", [typeof(string)])!;
                var returned = (System.Collections.IEnumerable)read.Invoke(reopened, [owner.ThreadId])!;
                var found = returned.Cast<object>().Select(record =>
                    ((string)record.GetType().GetProperty("Marker")!.GetValue(record)!,
                    (string)record.GetType().GetProperty("Note")!.GetValue(record)!)).ToDictionary(x => x.Item1, x => x.Item2, StringComparer.Ordinal);
                Require(found.Count == refsExpected.Length && refsExpected.All(x => found.GetValueOrDefault(x.Marker) == x.Note) &&
                    !((System.Collections.IEnumerable)read.Invoke(reopened, [unrelated.ThreadId])!).Cast<object>().Any(),
                    "the restarted SQLite reader sees each independently owned marker and updated note exactly once");
                Require(reopened.ReadComposerDraft(unrelated.ThreadId) == unrelatedText && reopened.ReadComposerQueue().Count == 0 &&
                    reopened.GetThread(owner.ThreadId)!.Turns.Count == 1 && reopened.GetThread(unrelated.ThreadId)!.Turns.Count == 0 &&
                    Git("rev-parse", "HEAD") == head && Git("for-each-ref", "--format=%(refname) %(objectname)") == refs &&
                    File.ReadAllBytes(indexPath).SequenceEqual(index) && File.ReadAllBytes(file).SequenceEqual(workingBytes),
                    "Add, edit and remove never send/queue, mutate Git, or change any other conversation draft");
            }
        }
        finally
        {
            window?.Close();
            if (liveWorkspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!
                .Invoke(liveWorkspace, null);
            Environment.SetEnvironmentVariable(noUpdates, priorUpdates);
            temporary.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = checkout, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = child.StandardError.ReadToEndAsync(timeout.Token);
            child.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            Require(child.ExitCode == 0, error.GetAwaiter().GetResult());
            return output.GetAwaiter().GetResult().TrimEnd('\r', '\n');
        }

        static string[] Markers(string text) => Regex.Matches(text,
            @"\[[^\[\]\r\n]+\]\(t3-context://v1/review-comment/review-comment_[a-f0-9]{32}\)",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)).Select(m => m.Value).ToArray();

        static string? SingleMarker(string text) => Markers(text) is [var marker] ? marker : null;
        static void Await(Func<bool> condition, string message)
        {
            for (var i = 0; i < 350 && !condition(); i++) Pump(20);
            Require(condition(), message);
        }
    }
}
