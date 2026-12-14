using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLiveRecordedEdit()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-live-recorded-edit-");
        var repo = temp.CreateSubdirectory("repo");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string relative = "src/a.ts";
        var timestamp = new DateTimeOffset(2026, 10, 28, 0, 0, 0, TimeSpan.Zero);
        try
        {
            var root = repo.CreateSubdirectory("apps").CreateSubdirectory("web");
            root.CreateSubdirectory("src");
            var file = Path.Combine(root.FullName, relative);
            File.WriteAllText(file, "base on disk\n");
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(repo.FullName, ".git", "no-hooks"));
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            File.WriteAllText(file, "actual disk\n");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(repo.FullName, ".git", "index"));

            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "workspace.db"));
            store.WriteSetting("project.location:fixture", root.FullName);
            var thread = store.CreateThread("fixture", "Fixture", "Editor", Selection);
            var peer = store.CreateThread("fixture", "Fixture", "Other thread", Selection);
            store.AppendTurn(thread.ThreadId, "Inspect", "Response", Selection, [],
                [new InlineFileReference("a.ts", file, null, "", "TS")], workLog: MakeWork(0));
            store.AppendTurn(peer.ThreadId, "Other edit", "Other response", Selection, [],
                [new InlineFileReference("a.ts", file, null, "", "TS")], workLog: MakeWork(0));
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var timeline = new MessagesTimeline { DataContext = vm };
            var panel = new RightPanelTabs { DataContext = vm };
            Grid.SetColumn(panel, 1);
            var window = new Window { Width = 1240, Height = 820, Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,530"), Children = { timeline, panel }
            } };
            try
            {
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                window.Show();
                vm.SelectInspectorTabCommand.Execute("Diff");
                Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1, "real local Git Changes loaded");
                var gitRow = vm.InspectorDiffFiles.Single();
                if (gitRow.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(gitRow);
                var turn = vm.ActiveTurns.Single();
                turn.IsLive = true;
                var projection = new ToolActivityProjection();
                var activities = new List<TurnActivityItem>();
                Feed(turn, thread.ThreadId, projection, activities, Event("edit", complete: false));
                SelectRunning("edit");
                var first = Pending();
                Require(first is not null && vm.RecordedReview is null && SourceButton() is null &&
                    vm.OpenFiles.Count == 0 && !vm.ShowsWorkspaceDiff,
                    "the live selection is mounted but has no file, staging or published difference");

                // Both a foreign thread with the same native item ID and another item in
                // this actual run can complete without replacing the selected running edit.
                var foreign = new ChatTurnViewModel(store.GetThread(peer.ThreadId)!.Turns.Single()) { IsLive = true };
                var foreignProjection = new ToolActivityProjection();
                var foreignRows = new List<TurnActivityItem>();
                Feed(foreign, peer.ThreadId, foreignProjection, foreignRows, Event("edit", complete: false));
                Feed(foreign, peer.ThreadId, foreignProjection, foreignRows, Event("edit", complete: true, line: "foreign result"));
                Feed(turn, thread.ThreadId, projection, activities, Event("another", complete: true, line: "other item"));
                Pump(90);
                Require(ReferenceEquals(Pending(), first) && vm.RecordedReview is null && SourceButton() is null,
                    "foreign thread and unrelated item completions leave the same pending target");

                Feed(turn, thread.ThreadId, projection, activities, Event("edit", complete: true));
                Wait(() => Pending() is null && vm.RecordedReview is not null && Lines().SequenceEqual(["before", "after"]),
                    "the exact completed provider item replaces its own live selection with the two actual recorded lines");
                var review = vm.RecordedReview!;
                var target = review.GetType().GetProperty("CompletionTarget", hidden)!.GetValue(review)!;
                Require((string?)target.GetType().GetProperty("Revision")!.GetValue(target) == "2026-10-28T00:00:00.000Z" &&
                    (string?)target.GetType().GetProperty("ThreadId")!.GetValue(target) == thread.ThreadId &&
                    (string?)target.GetType().GetProperty("RunId")!.GetValue(target) == turn.Record.TurnId &&
                    (string?)target.GetType().GetProperty("ItemId")!.GetValue(target) == "edit",
                    "the upgraded review retains its exact thread, run, tool item, and recorded completion revision");
                Require(vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null && vm.IsDiffTab,
                    "completion shows the authoritative difference without granting navigation on its own");
                Press(Action("ReturnToGitDiffButton"));
                Wait(() => vm.ShowsWorkspaceDiff, "the completed review can return to Git");
                Require(ReferenceEquals(vm.InspectorDiffFiles.Single(), gitRow) && !gitRow.IsExpanded,
                    "the live tool selection did not mutate the original Git accordion");

                Feed(turn, thread.ThreadId, projection, activities, Event("return", complete: false));
                SelectRunning("return");
                Press(Action("ReturnFromPendingRecordedEditButton"));
                Wait(() => Pending() is null && vm.ShowsWorkspaceDiff, "return from waiting to Git is explicit");
                Feed(turn, thread.ThreadId, projection, activities, Event("return", complete: true));
                Pump(90);
                Require(Pending() is null && vm.RecordedReview is null && vm.ShowsWorkspaceDiff,
                    "completion cannot reopen a pending view after the user returned to Git");

                Feed(turn, thread.ThreadId, projection, activities, Event("switch", complete: false));
                SelectRunning("switch");
                vm.SelectThreadCommand.Execute(peer);
                Wait(() => vm.ActiveThread?.ThreadId == peer.ThreadId && Pending() is null,
                    "switching thread closes the wait without transferring it");
                Feed(turn, thread.ThreadId, projection, activities, Event("switch", complete: true));
                vm.SelectThreadCommand.Execute(thread);
                Wait(() => vm.ActiveThread?.ThreadId == thread.ThreadId && Pending() is null && vm.RecordedReview is null,
                    "switching back does not revive the completion of a dismissed view");
                Require(head == Git("rev-parse", "HEAD") && index.SequenceEqual(File.ReadAllBytes(Path.Combine(repo.FullName, ".git", "index"))) &&
                    File.ReadAllText(file) == "actual disk\n" && !File.Exists(Path.Combine(repo.FullName, ".git", "FETCH_HEAD")),
                    "a waiting or completed tool selection writes no source, index or refs and never fetches");
                Console.WriteLine("Live recorded edit: exact completion, owner isolation, and explicit dismissal passed.");

                void SelectRunning(string id)
                {
                    var item = turn.VisibleActivities.Single(row => row.Item.Id == "fixture:" + id);
                    var group = timeline.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader") &&
                        button.DataContext is TurnActivityGroupViewModel timelineGroup &&
                        !timelineGroup.IsExpanded && timelineGroup.Entries.Contains(item));
                    if (group is not null) Press(group);
                    Button? step = null;
                    Wait(() => (step = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("workStep") && ReferenceEquals(button.DataContext, item))) is not null,
                        "the genuine running Codex file activity appears in the work log");
                    if (!item.ShowActivityDetails) Press(step!);
                    Button? pending = null;
                    Wait(() => (pending = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.Name == "AwaitRecordedEditButton" && button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, item))) is not null,
                        "a running Codex file edit must offer its live Changes selection");
                    Press(pending!);
                    Wait(() => Pending() is not null && panel.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Name == "PendingRecordedEditStatus" && text.IsEffectivelyVisible),
                        "clicking the mounted action opens the inert waiting Changes pane");
                }

                object? Pending() => vm.GetType().GetProperty("PendingRecordedReview")?.GetValue(vm);
                Button? SourceButton() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.Name == "OpenRecordedEditSourceButton" && button.IsEffectivelyVisible);
                Button Action(string name) => panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == name && button.IsEffectivelyVisible);
                string?[] Lines() => panel.GetVisualDescendants().OfType<Grid>().Where(row =>
                    row.Name == "RecordedEditLine" && row.IsEffectivelyVisible).Select(row =>
                    row.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text).ToArray();
                void Press(Button button)
                {
                    button.BringIntoView();
                    Pump(80);
                    Click(window, button, 120);
                }

                void Feed(ChatTurnViewModel model, string threadId, ToolActivityProjection projector,
                    List<TurnActivityItem> items, ProviderStreamEvent evt)
                {
                    var completed = evt.Kind == ProviderStreamEventKind.ToolCallCompleted;
                    projector.Apply(items, new("fixture:" + evt.ActivityId,
                        global::LiberCode.Contracts.ActivityKind.FileEdit, relative, "", timestamp.ToString("O"),
                        ChangedFiles: evt.ChangedFiles), evt.ActivityId, evt.ToolName, completed);
                    typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", hidden)!.Invoke(model, [items]);
                    typeof(ChatTurnViewModel).GetMethod("ObserveRecordedEdit", hidden)!.Invoke(model, [projector, evt, root.FullName]);
                    typeof(ChatTurnViewModel).GetMethod("ObservePendingRecordedEdit", hidden)?.Invoke(model, [projector, evt, root.FullName, threadId, timestamp]);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }

        static ProviderStreamEvent Event(string item, bool complete, string line = "after")
        {
            using var body = JsonDocument.Parse($$"""
                {"threadId":"local","turnId":"one","item":{"id":"{{item}}","type":"fileChange","status":"{{(complete ? "completed" : "inProgress")}}",
                 "changes":[{"path":"src/a.ts","kind":{"type":"update","move_path":null},"diff":"@@ -1 +1 @@\n-before\n+{{line}}\n"}] } }
                """);
            var method = complete ? "item/completed" : "item/started";
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var driver = typeof(CodexCliDriver);
            var projected = (ProviderStreamEvent)driver.GetMethod("ProjectNotification", flags)!
                .Invoke(null, [method, body.RootElement, new HashSet<string>()])!;
            return (ProviderStreamEvent?)driver.GetMethod("BindOwnedRecordedEdit", flags)?.Invoke(null,
                [projected, body.RootElement.GetProperty("threadId").GetString(),
                    body.RootElement.GetProperty("turnId").GetString(), "local", "one", true]) ?? projected;
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = repo.FullName, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!;
            var result = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "disposable local Git: " + error);
            return result.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string message)
        {
            for (var i = 0; i < 200 && !ready(); i++) Pump(25);
            Require(ready(), message);
        }
    }
}
