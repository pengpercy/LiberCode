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
    internal static void NativeScheduledInterval()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-schedule-minutes-");
        var path = Path.Combine(directory.FullName, "paused.sqlite");
        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc);
        var runs = 0;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var page = new ScheduledTasksPageViewModel(
            () => Task.FromResult(Open()),
            () => [new("fixture", "Fixture project")],
            () => [new("local-test", "Codex", "fixture-model", "Fixture model")],
            _ => [],
            _ => { ++runs; throw new InvalidOperationException("Editing minutes must never dispatch."); },
            _ => throw new InvalidOperationException("No navigation expected."), _ => false);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
        workspace.Settings.OpenPage("Scheduled Tasks");
        var window = new SettingsWindow { DataContext = workspace.Settings, Width = 1040, Height = 820 };
        window.Show();
        try
        {
            Pump(280);
            var view = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(v => v.IsEffectivelyVisible);
            Click(window, view.FindControl<Button>("NewScheduledTask")!);
            window.FindControl<TextBox>("ScheduledTaskName")!.Text = "Fractional minutes";
            window.FindControl<TextBox>("ScheduledTaskPrompt")!.Text = "Never run this paused task.";
            window.FindControl<ComboBox>("ScheduledTriggerType")!.SelectedIndex = 2;
            var input = window.FindControl<TextBox>("ScheduledValueInput")!;
            var save = window.FindControl<Button>("SaveScheduledTask")!;
            Pump(80);
            Require(page.EditorOpen && page.IsInterval && !page.Enabled && Open().List().Count == 0,
                "the new interval task starts paused and unsaved");

            // scheduledTaskForm.test.ts:86-105. Persist every input through the real save button.
            Enter("1.5");
            Press(save);
            Require(!page.EditorOpen, "saving 1.5 minutes must close the paused task editor");
            var id = Open().List().Single().TaskId;
            CheckAndReopen(90_000, "1.5");
            foreach (var (text, milliseconds, display) in new[]
            {
                ("2,5", 150_000L, "2.5"),
                (" 2,5 ", 150_000L, "2.5"),
                ("1.0000166666666668", 60_001L, "1.0000166666666668")
            })
            {
                Enter(text);
                Press(save);
                CheckAndReopen(milliseconds, display);
            }

            var baseline = Open().CaptureLocalDefinitionEdit(id)!;
            foreach (var text in new[] { "0,5", "2,5,0", "Infinity", "150119987580", "", "1e3", "+1", "1.2,3", "1 000", "2147483648" })
            {
                Enter(text);
                Press(save);
                Require(page.EditorOpen && page.HasFeedback && Open().IsCurrentLocalDefinition(baseline),
                    "an invalid interval must not replace the saved definition: " + text);
            }
            CheckPaused(60_001);

            void Enter(string text)
            {
                Require(page.EditorOpen && !page.Enabled && input.IsEffectivelyVisible && input.Focus(),
                    "the real interval field is editable and the task remains paused");
                input.SelectAll();
                if (text.Length == 0) input.Text = "";
                else window.KeyTextInput(text);
                Pump(30);
                Require(input.Text == text && page.ScheduleValue == text, "the editor received the exact minutes including whitespace");
            }
            void Press(Button button)
            {
                var command = button.Command as IAsyncRelayCommand ?? throw new InvalidOperationException("Missing schedule command.");
                Require(button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                    window.InputHitTest(Center(button, window)) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                    "the intended schedule action is enabled and under the pointer");
                var clicks = 0;
                void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => clicks++;
                button.Click += Count;
                try { Click(window, button, settleMs: 45); }
                finally { button.Click -= Count; }
                for (var i = 0; i < 120 && command.ExecutionTask is { IsCompleted: false }; i++) Pump(25);
                Require(clicks == 1 && command.ExecutionTask is { IsCompletedSuccessfully: true }, "the clicked schedule action completed");
                Pump(55);
            }
            void Edit()
            {
                Press(view.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, page.EditCommand) && ReferenceEquals(b.CommandParameter, page.Rows.Single())));
                Require(page.EditorOpen && page.IsInterval && !page.Enabled, "the same paused schedule opened for editing");
            }
            void CheckAndReopen(long milliseconds, string display)
            {
                CheckPaused(milliseconds);
                var row = page.Rows.Single();
                Require(!page.EditorOpen && row.Metadata.Contains(display, StringComparison.Ordinal) &&
                    view.GetVisualDescendants().OfType<TextBlock>().Any(b => b.IsEffectivelyVisible && b.Text == row.Metadata),
                    "the visible summary preserves fractional minutes");
                Edit();
                Require(input.Text == display, "the reloaded editor shows the exact interval in minutes");
                Press(save);
                Require(!page.EditorOpen, "an unchanged interval can be resaved");
                CheckPaused(milliseconds);
                Edit();
            }
            void CheckPaused(long milliseconds)
            {
                var overview = Open().ListOverview().Single();
                var task = overview.Task;
                Require(task.TaskId == id && task.TriggerKind == ScheduleTriggerKind.Interval && task.IntervalMs == milliseconds &&
                    task.ProjectId == "fixture" && task.ModelId == "fixture-model" && !task.Enabled &&
                    !task.AllowBackground && !task.AllowLinuxBackground && overview.NextAt is null && task.LastRunAt is null && runs == 0,
                    "reopened SQLite has the same paused task with exactly " + milliseconds + " milliseconds and no run");
            }
        }
        finally { window.Close(); directory.Delete(recursive: true); }
    }
}
