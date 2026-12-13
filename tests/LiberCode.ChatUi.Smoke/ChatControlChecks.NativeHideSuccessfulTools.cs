using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // MessagesTimeline.logic.test.ts:1453, the hideSuccessful slice only.
    internal static void NativeHideSuccessfulTools()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-work-visibility-");
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "work.sqlite"));
            var thread = db.CreateThread("fixture", "Fixture", "Visibility", Selection);
            var other = db.CreateThread("fixture", "Fixture", "Other statuses", Selection);
            var passed = new TurnActivityItem("passed", ActivityKind.Command, "Passed fixture", "Recorded", Time,
                Lifecycle: TurnActivityLifecycle.Completed);
            var failed = passed with { Id = "failed", Title = "Failed fixture", Lifecycle = TurnActivityLifecycle.Failed };
            var step = new TurnProgressMessage(0, "Earlier assistant update", Time);
            const string prompt = "Visibility fixture";
            const string answer = "Final assistant reply";
            db.AppendTurn(thread.ThreadId, prompt, answer, Selection, [passed, failed],
                execution: new(Selection, null, null), workLog: new(Time, 800, [step], answer));
            TurnActivityItem[] mixed =
            [
                passed with { Id = "ok", CommandExitCode = 0 },
                passed with { Id = "nonzero", CommandExitCode = 3 },
                passed with { Id = "running", Lifecycle = TurnActivityLifecycle.Running },
                passed with { Id = "permission", Kind = ActivityKind.Tool, Title = "Permission", Lifecycle = TurnActivityLifecycle.Unknown },
                passed with { Id = "reasoning", Kind = ActivityKind.Reasoning },
                passed with { Id = "lookup", Kind = ActivityKind.Search },
            ];
            db.AppendTurn(other.ThreadId, prompt, answer, Selection, mixed,
                execution: new(Selection, null, null), workLog: new(Time, 800, [new(3, "Middle update", Time)], answer));

            // Static preview prevents any provider or checkout work. Bind just the normal
            // local preference adapter to our disposable store; no desktop startup.
            var vm = new MainWindowViewModel(db, staticPreview: true);
            // A preview has no scheduler. Bind an inert page, as in the scheduled-settings
            // fixture, so the scheduled editor scrim has its normal closed state.
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(vm.Settings,
                new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(), () => [], () => [], _ => [],
                    _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => false));
            var saves = 0;
            Action<ComposerPreferences> save = preferences => { saves++; db.WriteSettings(preferences.StorageEntries()); };
            typeof(SettingsViewModel).GetMethod("BindComposerPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, [ComposerPreferences.Read(db.ReadSetting), save]);
            vm.ActiveThread = db.GetThread(thread.ThreadId);
            var turn = vm.ActiveTurns.Single();
            var original = turn.VisibleActivities.ToArray();
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 860, Height = 740, Content = timeline };
            var settings = new SettingsWindow { Width = 940, Height = 760, DataContext = vm.Settings };
            try
            {
                window.Show();
                Pump(260);
                Click(window, VisibleWorkHeader(timeline), 300);
                var group = timeline.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("workGroupHeader"));
                Click(window, group, 300);
                CheckRows("passed", "failed");
                vm.Settings.OpenPage("Chat");
                settings.Show();
                Pump(250);
                Require(vm.Settings.SelectedPage?.Name == "Chat" && settings.GetVisualDescendants().OfType<ComboBox>()
                    .Any(c => c.IsEffectivelyVisible && c.DataContext is SettingRowViewModel { Name: "工具调用详情" }),
                    "the Chat preferences page and real work disclosure control are mounted");
                var toggle = settings.GetVisualDescendants().OfType<ToggleSwitch>().SingleOrDefault(c =>
                    c.IsEffectivelyVisible && c.DataContext is SettingRowViewModel { Name: "隐藏成功的工具调用" });
                Require(toggle is { IsChecked: false, IsEffectivelyEnabled: true },
                    "expanded passed and failed rows need a default-off hide-successful control in Chat settings");
                ToggleByPointer(toggle!, true, 1);
                Require(toggle!.IsChecked == true && db.ReadSetting("client.composer.hideSuccessfulTools") == "true",
                    "the device preference persists after a real click");
                CheckRows("failed");
                Require(turn.PresentedWorkRows.OfType<TurnProgressViewModel>().Single().Message == step &&
                    turn.PresentedWorkRows[0] is TurnProgressViewModel && turn.VisibleActivities.SequenceEqual(original),
                    "the presentation filter retains activity identities and the exact progress anchor");

                vm.OpenReplySourceCommand.Execute(ToolStepCitation.Create(thread.ThreadId, turn.Record, passed.Id));
                Pump(320);
                CheckRows("passed", "failed");
                Require(toggle!.IsChecked == true, "jumping to a cited step does not change the preference");
                turn.IsWorkExpanded = false;
                Pump(260);
                turn.IsWorkExpanded = true;
                Pump(260);
                CheckRows("failed");

                vm.ActiveThread = db.GetThread(other.ThreadId);
                var boundary = vm.ActiveTurns.Single();
                boundary.IsWorkExpanded = true;
                Require(boundary.PresentedWorkRows is [TurnActivityGroupViewModel first, TurnProgressViewModel middle,
                        TurnActivityGroupViewModel last] && middle.Message.AfterActivityCount == 3 &&
                    first.Entries.Select(row => row.Item.Id).SequenceEqual(["nonzero", "running"]) &&
                    last.Entries.Select(row => row.Item.Id).SequenceEqual(["permission", "reasoning"]) &&
                    boundary.VisibleActivities.Select(row => row.Item).SequenceEqual(mixed),
                    "newly opened work keeps failures, active or unconfirmed tools and reasoning on their original sides of progress");
                vm.ActiveThread = db.GetThread(thread.ThreadId);
                Pump(300);
                Require(ReferenceEquals(vm.ActiveTurns.Single(), turn), "return to the original loaded conversation");
                ToggleByPointer(toggle!, false, 2);
                Require(toggle!.IsChecked == false && db.ReadSetting("client.composer.hideSuccessfulTools") == "false",
                    "turning off the filter restores the ordinary display policy");
                CheckRows("passed", "failed");
                var saved = db.GetThread(thread.ThreadId)!.Turns.Single();
                Require(saved.Activities.SequenceEqual([passed, failed]) && saved.WorkLog!.ProgressMessages.Single() == step &&
                    saved.UserMessage == prompt && saved.AssistantMarkdown == answer && saved.WorkLog!.FinalMarkdown == answer,
                    "filtering never rewrites stored activities, progress or either message");
            }
            finally
            {
                if (settings.IsVisible) settings.Close();
                window.Close();
            }

            void ToggleByPointer(ToggleSwitch target, bool next, int expectedWrites)
            {
                target.BringIntoView();
                Pump(150);
                var hit = settings.InputHitTest(Center(target, settings)) as Visual;
                Require(!settings.FindControl<Grid>("ScheduledEditorOverlay")!.IsEffectivelyVisible &&
                    hit is not null && (target == hit || target.IsVisualAncestorOf(hit)),
                    $"the visible preference owns its pointer hit, not {hit?.GetType().Name}/{(hit as Control)?.Name}");
                Click(settings, target, 300);
                var row = (SettingRowViewModel)target.DataContext!;
                var stored = db.ReadSetting("client.composer.hideSuccessfulTools");
                Require(target.IsChecked == next && row.IsEnabled == next && saves == expectedWrites &&
                    stored == (next ? "true" : "false"),
                    $"switch={target.IsChecked}, row={row.IsEnabled}, saves={saves}, stored={stored}");
            }

            void CheckRows(params string[] ids)
            {
                var visible = timeline.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("workStep"))
                    // Realized containers may be recycled in insertion order. Check display order.
                    .OrderBy(b => b.TranslatePoint(default, timeline)!.Value.Y)
                    .Select(b => ((TurnActivityViewModel)b.DataContext!).Item.Id).ToArray();
                Require(turn.PresentedWorkRows.OfType<TurnActivityGroupViewModel>().Single().Entries
                    .Select(row => row.Item.Id).SequenceEqual(ids), "the open group matches the intended row order");
                Require(visible.SequenceEqual(ids) && turn.IsWorkExpanded && turn.ShowWorkDetails,
                    $"expanded native work rows: expected {string.Join(",", ids)}, saw {string.Join(",", visible)}");
                Require(timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(t => t.IsEffectivelyVisible && t.ChatPlainText == prompt) &&
                    timeline.GetVisualDescendants().OfType<MarkdownBody>().Where(body => body.IsEffectivelyVisible)
                        .Select(body => body.SourceText).SequenceEqual([step.Markdown, answer]),
                    "the actual user, assistant progress and final reply remain visible and ordered");
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
