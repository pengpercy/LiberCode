using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeScheduledWeekday()
    {
        // Frozen scheduledTaskForm.test.ts:82 rejects empty weekdays;
        // :129 adds/removes Wed between Mon and Fri. Native stores a mask.
        var directory = Directory.CreateTempSubdirectory("libercode-schedule-weekdays-");
        var path = Path.Combine(directory.FullName, "paused.sqlite");
        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc);
        var runs = 0;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var page = new ScheduledTasksPageViewModel(
            () => Task.FromResult(Open()),
            () => [new("fixture", "Fixture project")],
            () => [new("local-test", "Codex", "fixture-model", "Fixture model")],
            _ => [],
            _ => { ++runs; throw new InvalidOperationException("Editing weekdays must never dispatch."); },
            _ => throw new InvalidOperationException("No navigation expected."), _ => false);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
        workspace.Settings.OpenPage("Scheduled Tasks");
        var window = new SettingsWindow { DataContext = workspace.Settings, Width = 1040, Height = 900 };
        window.Show();
        try
        {
            Pump(280);
            var view = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(v => v.IsEffectivelyVisible);
            Click(window, view.FindControl<Button>("NewScheduledTask")!);
            window.FindControl<TextBox>("ScheduledTaskName")!.Text = "Weekday fixture";
            window.FindControl<TextBox>("ScheduledTaskPrompt")!.Text = "Never run this paused task.";
            window.FindControl<ComboBox>("ScheduledTriggerType")!.SelectedIndex = 0;
            var input = window.FindControl<TextBox>("ScheduledValueInput")!;
            var save = window.FindControl<Button>("SaveScheduledTask")!;
            Pump(80);
            Require(page.EditorOpen && page.IsCalendar && !page.Enabled && Open().List().Count == 0,
                "new fixed time schedule is mounted, paused and unsaved");
            input.BringIntoView(); Pump(80);
            Require(input.IsEffectivelyVisible && input.Focus(), "valid fixed time field can receive actual input");
            input.SelectAll(); window.KeyTextInput("09:15"); Pump(80);
            Require(input.Text == "09:15" && page.ScheduleValue == "09:15",
                "actual fixed time is valid independently of weekday selection");
            Require(SelectedDays().SequenceEqual(new[] { 1, 2, 3, 4, 5, 6, 0 }),
                "actual checkbox control order initially contains all seven days");
            foreach (var day in new[] { 1, 2, 3, 4, 5, 6, 0 }) Toggle(day, false);
            Require(SelectedDays().Length == 0, "all actual fixed-time days are now unchecked");
            Press(save);
            Require(page.EditorOpen && page.HasFeedback && input.Text == "09:15" && SelectedDays().Length == 0 &&
                Open().List().Count == 0 && runs == 0, "saving empty weekdays rejects the draft instead of saving daily or dispatching");

            // A positive save with exactly Monday and Friday proves the preceding
            // rejection was due to the empty day selection, not an invalid target.
            Toggle(1, true); Toggle(5, true);
            Require(SelectedDays().SequenceEqual(new[] { 1, 5 }), "actual checked order is Monday then Friday");
            Press(save);
            var id = Open().List().Single().TaskId;
            Require(!page.EditorOpen, "the exact nonempty day selection saves");
            CheckPaused(id, (1 << 1) | (1 << 5));
            Edit();
            Require(SelectedDays().SequenceEqual(new[] { 1, 5 }) && input.Text == "09:15",
                "real edit reopens exact two-day selection");
            Toggle(3, true);
            Require(SelectedDays().SequenceEqual(new[] { 1, 3, 5 }),
                "inserting Wednesday retains ordered checked days in native editor");
            Press(save); CheckPaused(id, (1 << 1) | (1 << 3) | (1 << 5));
            Edit();
            Require(SelectedDays().SequenceEqual(new[] { 1, 3, 5 }),
                "reopened stored day mask restores Monday Wednesday Friday in order");
            Toggle(3, false);
            Require(SelectedDays().SequenceEqual(new[] { 1, 5 }), "removing Wednesday leaves exact ordered Monday Friday");
            Press(save); CheckPaused(id, (1 << 1) | (1 << 5));
            Edit();
            Require(SelectedDays().SequenceEqual(new[] { 1, 5 }), "reopened removal remains exact");
            Console.WriteLine("native scheduled weekday ordered toggle accepted: actual Mon/Fri to Mon/Wed/Fri and back, independently reopened paused masks");

            var baseline = Open().CaptureLocalDefinitionEdit(id)!;
            Toggle(1, false); Toggle(5, false);
            Press(save);
            Require(page.EditorOpen && page.HasFeedback && SelectedDays().Length == 0 &&
                Open().IsCurrentLocalDefinition(baseline), "empty-day edit cannot replace the exact previously saved schedule");
            CheckPaused(id, (1 << 1) | (1 << 5));
            Console.WriteLine("native scheduled weekday empty guard accepted: actual all unchecked new and existing editor saves rejected, valid selection saved paused, zero dispatch");

            CheckBox[] Boxes()
            {
                var boxes = window.GetVisualDescendants().OfType<CheckBox>().Where(box =>
                    box.IsEffectivelyVisible && box.DataContext is ScheduledWeekday).ToArray();
                Require(boxes.Length == 7 && boxes.Select(box => ((ScheduledWeekday)box.DataContext!).Bit)
                    .SequenceEqual(new[] { 2, 4, 8, 16, 32, 64, 1 }) &&
                    boxes.All(box => box.DataContext is ScheduledWeekday day && page.Weekdays.Contains(day) &&
                        box.IsChecked == day.Selected && Equals(box.Content, day.Label)),
                    "exact seven visible ordered checkbox bindings belong to current mounted calendar editor");
                return boxes;
            }

            int[] SelectedDays() => Boxes().Where(box => box.IsChecked == true)
                .Select(box => System.Numerics.BitOperations.TrailingZeroCount((uint)((ScheduledWeekday)box.DataContext!).Bit)).ToArray();

            void Toggle(int day, bool selected)
            {
                var box = Boxes().Single(box => ((ScheduledWeekday)box.DataContext!).Bit == (1 << day));
                Require(box.IsChecked == !selected, "weekday toggle starts from exact opposite state");
                box.BringIntoView(); Pump(80);
                Require(box.IsEffectivelyEnabled && window.InputHitTest(Center(box, window)) is Visual hit &&
                    (ReferenceEquals(box, hit) || box.IsVisualAncestorOf(hit)), "actual checkbox owns its pointer hit");
                Click(window, box, settleMs: 80);
                Require(box.IsChecked == selected && ((ScheduledWeekday)box.DataContext!).Selected == selected,
                    "actual click updates only requested weekday checkbox binding");
            }

            void Press(Button button)
            {
                var command = button.Command as IAsyncRelayCommand ?? throw new InvalidOperationException("Missing schedule command.");
                button.BringIntoView(); Pump(80);
                Require(button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                    window.InputHitTest(Center(button, window)) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                    "the intended schedule action is enabled and owns its pointer hit");
                var clicks = 0;
                void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => clicks++;
                button.Click += Count;
                try { Click(window, button, settleMs: 45); }
                finally { button.Click -= Count; }
                for (var i = 0; i < 120 && command.ExecutionTask is { IsCompleted: false }; i++) Pump(25);
                Require(clicks == 1 && command.ExecutionTask is { IsCompletedSuccessfully: true }, "the actual schedule action completed");
                Pump(55);
            }

            void Edit()
            {
                Press(view.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, page.EditCommand) && ReferenceEquals(b.CommandParameter, page.Rows.Single())));
                Require(page.EditorOpen && page.IsCalendar && !page.Enabled, "the same paused fixed-time schedule opened for editing");
            }

            void CheckPaused(string id, int mask)
            {
                var overview = Open().ListOverview().Single();
                var task = overview.Task;
                Require(task.TaskId == id && task.TriggerKind == ScheduleTriggerKind.FixedTime && task.WeekdayMask == mask &&
                    task.TimeOfDay == "09:15" && task.ProjectId == "fixture" && task.ModelId == "fixture-model" &&
                    task.Title == "Weekday fixture" && task.Prompt == "Never run this paused task." &&
                    !task.Enabled && !task.AllowBackground && !task.AllowLinuxBackground && overview.NextAt is null &&
                    task.LastRunAt is null && runs == 0, "independent SQLite reopen has exact paused days/time and no dispatch");
            }
        }
        finally { window.Close(); directory.Delete(recursive: true); }
    }
}
