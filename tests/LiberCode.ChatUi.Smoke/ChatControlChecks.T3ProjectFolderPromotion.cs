using System.Reflection;
using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ProjectFolderPromotion()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-promote-folder-");
        try
        {
            var database = Path.Combine(fixture.FullName, "workspace.sqlite");
            var source = fixture.CreateSubdirectory("scratch");
            var shared = source.CreateSubdirectory("shared");
            var elsewhere = source.CreateSubdirectory("elsewhere");
            var originalFile = Path.Combine(shared.FullName, "preserve.txt");
            File.WriteAllText(originalFile, "This file stays in place.");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:scratch", source.FullName);
            var main = store.CreateThread("scratch", "Scratch", "Moves main", Selection);
            var sibling = store.CreateThread("scratch", "Scratch", "Archived sibling", Selection);
            var outside = store.CreateThread("scratch", "Scratch", "Other folder", Selection);
            var time = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);
            var initial = new ThreadUiState(false, false, false, null, true, 4, "fixture", shared.FullName);
            store.WriteThreadUiStates([
                new(main.ThreadId, initial),
                new(sibling.ThreadId, initial with { IsArchived = true, SettledAt = time }),
                new(outside.ThreadId, initial with { WorktreePath = elsewhere.FullName })
            ]);
            store.AppendTurn(sibling.ThreadId, "Original sibling prompt", "Saved sibling answer", Selection);
            store.WriteComposerDraft(main.ThreadId, "Saved draft");
            var clock = new FolderPromotionClock(new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero));
            var futureDue = new DateTimeOffset(2099, 12, 1, 12, 0, 0, TimeSpan.Zero);
            var scheduler = ScheduledTaskService.OpenLocal(database + ".schedules.db", TimeZoneInfo.Utc, clock);
            scheduler.Upsert(new("bound", "Bound task", "Keep my prompt", ScheduleTriggerKind.Interval, false,
                IntervalMs: 60_000, ProjectId: "scratch", DestinationThreadId: sibling.ThreadId));
            scheduler.Upsert(new("unrelated", "Other task", "Do not move me", ScheduleTriggerKind.Interval, false,
                IntervalMs: 60_000, ProjectId: "scratch", DestinationThreadId: outside.ThreadId));
            var future = scheduler.Upsert(new("future-bound", "Future task", "Preserve schedule", ScheduleTriggerKind.Once, true,
                RunAt: futureDue, ProjectId: "scratch", DestinationThreadId: sibling.ThreadId));
            Require(scheduler.GetNextDueAt(future.TaskId) == futureDue && scheduler.PreviewDueForClaim().Count == 0,
                "the isolated enabled task starts with one clearly future slot and no dispatch candidates");

            var workspace = new MainWindowViewModel(store, staticPreview: false) { ActiveThread = store.GetThread(main.ThreadId) };
            var type = typeof(MainWindowViewModel);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            try
            {
                var promote = type.GetMethod("PromoteThreadFolder", hidden);
                promote?.Invoke(workspace, [main]);
                var project = workspace.Projects.SingleOrDefault(item => item.Location == shared.FullName);
                Require(project is not null && project.Name == main.Title,
                    "the local folder action creates one named project rooted at the selected temporary folder");
                Require(workspace.ActiveThread?.ProjectId == project!.Id &&
                    workspace.Threads.Single(item => item.ThreadId == sibling.ThreadId).ProjectId == project.Id &&
                    workspace.Threads.Single(item => item.ThreadId == outside.ThreadId).ProjectId == "scratch",
                    "the project view updates current and archived siblings only");
                var migratedTask = scheduler.List().Single(item => item.TaskId == "bound");
                Require(migratedTask.ProjectId == project.Id && migratedTask.LastRunAt is null,
                    "normal promotion moves its bound local task without running it");
                VerifyFutureSchedule(scheduler, project.Id);
                // Model a restart where the workspace database committed but the
                // sibling schedule database still retains its previous project.
                scheduler.Upsert(migratedTask with { ProjectId = "scratch" });
                scheduler.Upsert(future);
                var again = promote!.Invoke(workspace, [main]);
                Require(Equals(again, project.Id) && workspace.Projects.Count(item => item.Location == shared.FullName) == 1,
                    "repeating the action returns the original project ID and repairs the still-bound task");

                using var reopened = new SqliteOrchestrationEngine(database);
                var saved = reopened.ReadThreadUiStates();
                Require(reopened.ReadSetting("project.location:" + project.Id) == shared.FullName &&
                    reopened.ReadSetting("project.location:scratch") == source.FullName,
                    "both project roots survive reopen");
                Require(reopened.GetThread(main.ThreadId)?.ProjectId == project.Id &&
                    reopened.GetThread(sibling.ThreadId)?.ProjectId == project.Id &&
                    reopened.GetThread(outside.ThreadId)?.ProjectId == "scratch" &&
                    saved[main.ThreadId].WorktreePath is null && saved[sibling.ThreadId].WorktreePath is null &&
                    saved[sibling.ThreadId].IsArchived && saved[sibling.ThreadId].SettledAt == time &&
                    saved[outside.ThreadId].WorktreePath == elsewhere.FullName &&
                    reopened.ReadComposerDraft(main.ThreadId) == "Saved draft" &&
                    reopened.GetThread(sibling.ThreadId)!.Turns.Single().AssistantMarkdown == "Saved sibling answer",
                    "same-folder membership is durable without moving files, changing history or losing the draft");
                var reopenedSchedules = ScheduledTaskService.OpenLocal(database + ".schedules.db", TimeZoneInfo.Utc, clock);
                VerifyFutureSchedule(reopenedSchedules, project.Id);
                var tasks = reopenedSchedules.List();
                Require(tasks.Single(item => item.TaskId == "bound") is { ProjectId: var boundProject, LastRunAt: null } &&
                    boundProject == project.Id && tasks.Single(item => item.TaskId == "unrelated").ProjectId == "scratch" &&
                    File.ReadAllText(originalFile) == "This file stays in place.",
                    "only the moved thread's task changes project; neither tasks nor files are run or moved");
            }
            finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }

            void VerifyFutureSchedule(ScheduledTaskService schedules, string projectId)
            {
                var actual = schedules.List().Single(item => item.TaskId == future.TaskId);
                Require(actual == (future with { ProjectId = projectId }) &&
                    schedules.GetNextDueAt(future.TaskId) == futureDue &&
                    schedules.PreviewDueForClaim().Count == 0 &&
                    actual.LastRunAt is null && actual.LastThreadId is null && actual.LastRunStatus is null,
                    "promotion and repeat change only the enabled future task's owner, never its cadence, claims or run history");
            }
        }
        finally { fixture.Delete(recursive: true); }
    }

    private sealed class FolderPromotionClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
