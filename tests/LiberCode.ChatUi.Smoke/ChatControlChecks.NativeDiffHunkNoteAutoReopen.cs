using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffHunkNoteAutoReopen()
    {
        Require(OperatingSystem.IsLinux(), "W1130 requires the Linux native Git fixture");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-hidden-review-note";
        const string note = "Keep this unsaved comment";
        const string ownerDraft = "Primary unrelated draft";
        const string peerDraft = "Peer unrelated draft";
        const string traceKey = "LIBERCODE_W1130_HIDDEN_GIT_TRACE";
        const string holdKey = "LIBERCODE_W1130_HELD_HUNK_GATE";
        const string holdArgumentKey = "LIBERCODE_W1130_HELD_GIT_ARGUMENT";
        const string startedKey = "LIBERCODE_W1130_HELD_HUNK_ENTERED";
        const string noUpdates = "LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES";
        var previous = new[] { "PATH", traceKey, holdKey, holdArgumentKey, startedKey, noUpdates }
            .ToDictionary(name => name, Environment.GetEnvironmentVariable);
        var fixture = Directory.CreateTempSubdirectory("libercode-hidden-hunk-note-");
        var root = fixture.CreateSubdirectory("repository").FullName;
        var bin = fixture.CreateSubdirectory("bin").FullName;
        var trace = Path.Combine(fixture.FullName, "hidden-diff-ran");
        var hold = Path.Combine(fixture.FullName, "hold-hunk-inspection");
        var started = Path.Combine(fixture.FullName, "held-hunk-entered");
        var database = Path.Combine(fixture.FullName, "fixture.sqlite");
        MainWindowViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            Environment.SetEnvironmentVariable(noUpdates, "1");
            Git("init", "-qb", "fixture");
            var file = Path.Combine(root, "note.txt");
            var lines = Enumerable.Range(1, 36).Select(i => $"Baseline {i}").ToArray();
            File.WriteAllLines(file, lines);
            Git("add", "--", "note.txt");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "-c", $"core.hooksPath={Path.Combine(root, ".git", "no-hooks")}", "commit", "-qm", "fixture");
            lines[3] = "First local change";
            lines[25] = "Second local change";
            File.WriteAllLines(file, lines);
            var workBytes = File.ReadAllBytes(file);
            var indexPath = Path.Combine(root, ".git", "index");
            var gitHead = Git("rev-parse", "HEAD");

            var shim = Path.Combine(bin, "git");
            File.WriteAllText(shim, """
                #!/bin/sh
                for argument do
                    if [ "$argument" = diff ] && [ -n "$LIBERCODE_W1130_HIDDEN_GIT_TRACE" ]; then
                        printf 'diff\n' >> "$LIBERCODE_W1130_HIDDEN_GIT_TRACE"
                    fi
                    if [ "$argument" = "$LIBERCODE_W1130_HELD_GIT_ARGUMENT" ] && [ -f "$LIBERCODE_W1130_HELD_HUNK_GATE" ]; then
                        if (set -C; printf '%s\n' "$$" > "$LIBERCODE_W1130_HELD_HUNK_ENTERED") 2>/dev/null; then
                            while [ -f "$LIBERCODE_W1130_HELD_HUNK_GATE" ]; do /bin/sleep 0.025; done
                        fi
                    fi
                done
                export GIT_ALLOW_PROTOCOL=file GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
                exec /usr/bin/git "$@"
                """ + "\n");
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + previous["PATH"]);
            // Positive control: the same wrapper/marker captures a real local diff.
            Environment.SetEnvironmentVariable(traceKey, trace);
            GitProcess("git", ["diff", "--", "note.txt"]);
            Require(File.Exists(trace), "the shim records an actual Git diff before the hidden observation");
            Environment.SetEnvironmentVariable(traceKey, null);
            File.Delete(trace);
            var indexBytes = File.ReadAllBytes(indexPath);

            using var seed = new SqliteOrchestrationEngine(database);
            seed.WriteSetting("providers.enableUpdateChecks", "false");
            seed.WriteSetting("providers.configured", "[]");
            seed.WriteSetting("project.location:" + projectId, root);
            var owner = seed.CreateThread(projectId, "Fixture", "Review owner", Selection);
            var peer = seed.CreateThread(projectId, "Fixture", "Peer same checkout", Selection);
            seed.WriteComposerDraft(owner.ThreadId, ownerDraft);
            seed.WriteComposerDraft(peer.ThreadId, peerDraft);
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var workspace = vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            workspace.ActiveThread = workspace.Threads.Single(thread => thread.ThreadId == owner.ThreadId);
            window = new MainWindow { Width = 1380, Height = 900, DataContext = workspace };
            window.Show();
            window.Activate();
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Await(Ready, "the project owner and real unstaged working tree are mounted");
            var initial = OpenHunks();
            Fill(initial.Rows[0], note);
            Require(initial.Rows[1].Note.Length == 0 && !initial.Rows[1].IsReviewOpen,
                "the sibling hunk starts empty");
            var loadedRequest = CurrentDiffFrame();
            SuspendAndCheckHidden();
            Toggle(open: true);
            Await(() => Ready() && CurrentDiffFrame() > loadedRequest && CurrentDiffFrame() == CurrentWorkspaceRequest(),
                "the newly reconciled final visible Diff frame loads for the same exact source without a hunk click");
            Require(workspace.ActiveThread?.ThreadId == owner.ThreadId && File.ReadAllBytes(file).AsSpan().SequenceEqual(workBytes) &&
                seed.ReadComposerDraft(owner.ThreadId) == ownerDraft,
                "the visible fresh Git scope is owned by the original thread and source bytes are unchanged");
            Console.WriteLine("W1130 native preflight: hidden Changes made no Git diff read; the final owned frame reopened.");
            for (var i = 0; i < 250 && (workspace.IsDiffHunkBusy || workspace.InspectorHunks is null); i++) Pump(20);
            if (workspace.InspectorHunks is null && !workspace.IsDiffHunkBusy)
                Console.WriteLine("W1130 native old outcome: the final reopened Diff frame did not automatically restore the note.");
            Require(workspace.InspectorHunks is { } restored && restored.Rows[0].IsReviewOpen && restored.Rows[0].Note == note,
                "W1130 red: the same final local Diff frame must automatically restore the unsaved note after reveal.");
            var reopened = workspace.InspectorHunks!;
            Await(() => inspector.GetVisualDescendants().OfType<TextBox>().Any(box =>
                box.Name == "DiffHunkReviewNote" && ReferenceEquals(reopened.Rows[0], box.DataContext) && box.IsEffectivelyVisible),
                "the automatically restored editor is actually mounted");
            var editor = NoteFor(reopened.Rows[0]);
            Require(!ReferenceEquals(initial, reopened) && reopened.Rows.Count == 2 &&
                reopened.Rows[0].Header == initial.Rows[0].Header && reopened.Rows[0].Text == initial.Rows[0].Text &&
                reopened.Rows[1].Header == initial.Rows[1].Header && editor.Text == note && !editor.IsFocused &&
                !reopened.Rows[0].IsSelected && !reopened.Rows[1].IsReviewOpen && reopened.Rows[1].Note.Length == 0,
                "automatic restore mounts the exact hunk editor, without moving focus, selecting staging or changing the sibling");

            // Supersede the reveal before its first full workspace diff frame, using the actual Refresh control.
            SuspendAndCheckHidden();
            WithHeldGit("--find-renames", () =>
            {
                Toggle(open: true);
                Await(() => File.Exists(started) && workspace.IsDiffLoading &&
                    CurrentDiffFrame() != CurrentWorkspaceRequest() && workspace.InspectorHunks is null,
                    "the revealed workspace frame is held before the automatic hunk request can start");
                var revealRequest = CurrentWorkspaceRequest();
                var refresh = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.RefreshDiffFilesCommand));
                ShowAndClick(refresh);
                Await(() => Ready() && CurrentDiffFrame() == CurrentWorkspaceRequest() && CurrentDiffFrame() > revealRequest,
                    "manual Refresh publishes a different exact final visible frame");
            });
            Pump(650);
            Require(workspace.IsRightPanelOpen && workspace.InspectorHunks is null && !workspace.IsDiffHunkBusy,
                "a user refresh superseding automatic restoration cannot restore the note from a different request");

            // Establish another unsent note, then hold the genuine hunk-specific read, not the workspace diff.
            var beforeRehide = OpenHunks();
            Require(beforeRehide.Rows.All(row => !row.IsReviewOpen && row.Note.Length == 0),
                "the explicitly opened panel after manual refresh contains no retired note");
            Fill(beforeRehide.Rows[0], note);
            SuspendAndCheckHidden();
            WithHeldGit("--inter-hunk-context=0", () =>
            {
                Toggle(open: true);
                Await(() => File.Exists(started) && workspace.IsDiffHunkBusy && workspace.InspectorHunks is null,
                    "the revealed final frame starts fresh hunk verification but mounts no unverified editor");
                Toggle(open: false);
            });
            Pump(460);
            Require(!workspace.IsRightPanelOpen && workspace.InspectorHunks is null && !workspace.IsDiffHunkBusy,
                "an actual hunk verification held across rehide cannot mount its retired editor");

            // Switch to another thread in the exact same checkout while the inspector remains hidden.
            workspace.SelectThreadCommand.Execute(workspace.Threads.Single(row => row.ThreadId == peer.ThreadId));
            Await(() => workspace.ActiveThread?.ThreadId == peer.ThreadId && workspace.ComposerText == peerDraft && !workspace.IsRightPanelOpen,
                "same-checkout peer owns the hidden inspector visit");
            Toggle(open: true);
            Await(() => Ready() && CurrentDiffFrame() == CurrentWorkspaceRequest(), "the peer's final fresh local diff is mounted");
            Pump(800);
            Require(workspace.InspectorHunks is null && !workspace.IsDiffHunkBusy,
                "the peer's visible frame never automatically reopens the original owner's hunk panel");
            var peerHunks = OpenHunks();
            Require(peerHunks.Rows.All(row => !row.IsReviewOpen && row.Note.Length == 0 && !row.IsSelected),
                "the original owner's unsaved note cannot migrate to the identical hunk in a different visit");
            workspace.SelectThreadCommand.Execute(workspace.Threads.Single(row => row.ThreadId == owner.ThreadId));
            Await(() => workspace.ActiveThread?.ThreadId == owner.ThreadId && workspace.ComposerText == ownerDraft &&
                Ready() && CurrentDiffFrame() == CurrentWorkspaceRequest(), "the original user returns in a distinct owner visit");
            Pump(800);
            Require(workspace.InspectorHunks is null && !workspace.IsDiffHunkBusy,
                "the retired note cannot reopen automatically on a later visit");
            var retired = OpenHunks();
            Require(retired.Rows.All(row => !row.IsReviewOpen && row.Note.Length == 0),
                "the retired note is not implicitly resurrected by returning to a previous owner");
            Require(seed.ReadComposerDraft(owner.ThreadId) == ownerDraft && seed.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                seed.ReadComposerQueue().Count == 0 && seed.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                seed.GetThread(peer.ThreadId)!.Turns.Count == 0 && File.ReadAllBytes(indexPath).AsSpan().SequenceEqual(indexBytes) &&
                File.ReadAllBytes(file).AsSpan().SequenceEqual(workBytes) && Git("rev-parse", "HEAD") == gitHead,
                "the hidden note path never submit, persist a draft, stage or modify a file");
            Console.WriteLine("W1130 native hidden hunk note: the exact final frame restored one unsaved note automatically; owner switch retired it.");

            int CurrentDiffFrame() =>
                (int)typeof(MainWindowViewModel).GetField("_diffRowsRequest", hidden)!.GetValue(workspace)!;
            int CurrentWorkspaceRequest() =>
                (int)typeof(MainWindowViewModel).GetField("_workspaceRequest", hidden)!.GetValue(workspace)!;
            bool Ready() => workspace.IsRightPanelOpen && workspace.IsDiffTab &&
                !workspace.IsDiffLoading && workspace.InspectorDiffFiles.Count == 1 &&
                workspace.InspectorDiffFiles[0].RelativePath == "note.txt" &&
                inspector.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.Name == "OpenDiffHunksButton" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            DiffHunkPanel OpenHunks()
            {
                var open = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == "OpenDiffHunksButton" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                ShowAndClick(open);
                Await(() => !workspace.IsDiffHunkBusy && workspace.InspectorHunks?.Rows.Count == 2,
                    "the real trusted hunk action opens two tracked nonadjacent edits");
                return workspace.InspectorHunks!;
            }
            TextBox NoteFor(DiffHunkRow row) => inspector.GetVisualDescendants().OfType<TextBox>().Single(box =>
                box.Name == "DiffHunkReviewNote" && ReferenceEquals(row, box.DataContext) && box.IsEffectivelyVisible);
            void Fill(DiffHunkRow row, string text)
            {
                var toggle = inspector.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
                    button.Name == "DiffHunkReviewToggle" && ReferenceEquals(row, button.DataContext) && button.IsEffectivelyVisible);
                ShowAndClick(toggle);
                Await(() => row.IsReviewOpen, "the actual hunk note editor opens");
                var input = NoteFor(row);
                Require(input.Focus(), "the real hunk textbox owns focused input");
                window!.KeyTextInput(text);
                Await(() => row.Note == text && input.Text == text, "literal unsaved input arrived through the real textbox");
            }
            void Toggle(bool open)
            {
                var buttons = window!.GetVisualDescendants().OfType<Button>().Where(button =>
                    ReferenceEquals(button.Command, workspace.ToggleRightPanelCommand) &&
                    button.IsEffectivelyVisible && (open ? button.Name != "CloseInspectorButton" :
                    button.Name == "CloseInspectorButton")).ToArray();
                Require(buttons.Length == 1, "the actual one visible workspace inspector toolbar action is present");
                ShowAndClick(buttons[0]);
                Await(() => workspace.IsRightPanelOpen == open, "the toolbar toggled the actual inspector visibility");
            }
            void ShowAndClick(Button button)
            {
                button.BringIntoView();
                Pump(100);
                Click(window!, button);
            }
            void WithHeldGit(string argument, Action whileHeld)
            {
                File.Delete(started);
                Environment.SetEnvironmentVariable(holdKey, hold);
                Environment.SetEnvironmentVariable(holdArgumentKey, argument);
                Environment.SetEnvironmentVariable(startedKey, started);
                File.WriteAllText(hold, "hold first matching real Git process");
                try { whileHeld(); }
                finally
                {
                    File.Delete(hold);
                    Environment.SetEnvironmentVariable(holdKey, null);
                    Environment.SetEnvironmentVariable(holdArgumentKey, null);
                    Environment.SetEnvironmentVariable(startedKey, null);
                }
            }
            void SuspendAndCheckHidden()
            {
                Toggle(open: false);
                Require(workspace.InspectorHunks is null, "hiding retires the live mounted hunk panel and request");
                Environment.SetEnvironmentVariable(traceKey, trace);
                try
                {
                    workspace.RefreshDiffFilesCommand.Execute(null);
                    Pump(300);
                    workspace.RefreshDiffFilesCommand.Execute(null);
                    Pump(690);
                    Require(!File.Exists(trace) && !workspace.IsDiffLoading && workspace.InspectorHunks is null,
                        "both ordinary hidden Changes refresh attempts make no Git diff call and mount no notes");
                }
                finally { Environment.SetEnvironmentVariable(traceKey, null); }
            }
        }
        finally
        {
            File.Delete(hold);
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            fixture.Delete(recursive: true);
        }
        string Git(params string[] args) => GitProcess("/usr/bin/git", args);
        string GitProcess(string executable, string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(root, executable, args, timeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
        static void Await(Func<bool> condition, string description)
        {
            for (var i = 0; i < 375 && !condition(); i++) Pump(20);
            Require(condition(), description);
        }
    }
}
