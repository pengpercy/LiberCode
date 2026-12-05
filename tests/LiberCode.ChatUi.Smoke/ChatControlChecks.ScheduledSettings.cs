using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ScheduledSettings()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-scheduled-settings-").FullName;
        var path = Path.Combine(directory, "test.db");
        var store = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc);
        var runs = 0;
        Task<ScheduledTaskService>? delayedStore = null;
        string? opened = null;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var page = new ScheduledTasksPageViewModel(
            () => delayedStore ?? Task.FromResult(store),
            () => [new("fixture-project", "Fixture project"), new("other", "Other project")],
            () => [new("local-test", "Codex", "fixture-model", "Fixture model")],
            id => id == "fixture-project" ? [new("existing-thread", "Existing conversation", "local-test", "Codex", "fixture-model")] : [],
            task =>
            {
                Require(task.ProjectId == "fixture-project" && task.DestinationThreadId == "existing-thread",
                    "manual action uses the reviewed project and destination");
                var now = DateTimeOffset.UtcNow;
                Require(store.TryStartLocalRun(store.CaptureLocalDefinitionEdit(task.TaskId)!, "existing-thread", now),
                    "synthetic provider starts the durable run marker");
                Require(store.FinishLocalRun(task.TaskId, "existing-thread", now, "completed"),
                    "synthetic provider records completion");
                runs++;
                return Task.FromResult<string?>(null);
            },
            value => opened = value,
            _ => false);
        var explicitWebhookStarts = 0;
        var explicitWebhookStops = 0;
        var webhookListening = false;
        var webhook = new ScheduledWebhookPanelViewModel(
            () => { explicitWebhookStarts++; webhookListening = true; return Task.FromResult(true); },
            () => { explicitWebhookStops++; webhookListening = false; return Task.CompletedTask; },
            () => webhookListening, (_, _, _, _) => Task.FromResult<ScheduledWebhookEnrollment?>(null),
            _ => Task.FromResult(false),
            _ => Task.FromResult<IReadOnlyList<ScheduledWebhookEndpoint>>([]),
            _ => Task.FromResult<IReadOnlyList<ScheduledWebhookDelivery>>([]));
        typeof(ScheduledTasksPageViewModel).GetProperty(nameof(ScheduledTasksPageViewModel.WebhookPanel))!.SetValue(page, webhook);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
        workspace.Settings.OpenPage("Scheduled Tasks");
        var window = new SettingsWindow { DataContext = workspace.Settings, Width = 920, Height = 700 };
        window.Show();
        try
        {
            Pump(310);
            var settings = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(v => v.IsEffectivelyVisible);
            Require(ReferenceEquals(settings.DataContext, page), "the real Settings navigation opens the scheduled task page");
            Require(NativeMenu.GetMenu(Application.Current!)?.Items.OfType<NativeMenuItem>()
                .Any(item => item.Header == "检查更新") == true, "the native application menu uses the short exact label");
            Capture("list");
            var hookPanel = settings.GetVisualDescendants().OfType<ScheduledWebhookPanel>().Single();
            var hookButton = hookPanel.FindControl<Button>("ToggleWebhookListener")!;
            Require(!hookPanel.IsEffectivelyVisible && !webhook.IsListening && explicitWebhookStarts == 0,
                "advanced settings are collapsed and no listener starts on navigation");
            Click(settings.FindControl<Button>("ScheduledAdvancedButton")!);
            Require(hookPanel.IsEffectivelyVisible, "advanced settings are reachable by an actual click");
            Execute(hookButton.Command);
            Require(webhook.IsListening && explicitWebhookStarts == 1, "explicit start activates the listener UI");
            Execute(hookButton.Command);
            Require(!webhook.IsListening && explicitWebhookStops == 1, "explicit stop returns to inert state");
            Click(settings.FindControl<Button>("ScheduledAdvancedButton")!);
            window.Height = 480;
            Pump(80);

            Require(workspace.Settings.SelectedPage?.Cards.Count == 0, "the former Webhook and default-preferences placebo is gone");

            var storageGate = new TaskCompletionSource<ScheduledTaskService>(TaskCreationOptions.RunContinuationsAsynchronously);
            delayedStore = storageGate.Task;
            Click(settings.FindControl<Button>("NewScheduledTask")!);
            Require(window.FindControl<Grid>("ScheduledEditorOverlay")!.IsEffectivelyVisible &&
                window.FindControl<TextBox>("ScheduledTaskName")!.IsFocused, "pointer click opens the visible modal and focuses its first input");
            Require(!storageGate.Task.IsCompleted, "creating the draft did not wait for storage");
            Capture("editor");
            delayedStore = null;
            storageGate.SetResult(store);
            Require(page.EditorOpen && !page.Enabled && store.List().Count == 0, "new editor starts paused without writing or running");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(100);
            Require(!page.EditorOpen && window.IsVisible && settings.FindControl<Button>("NewScheduledTask")!.IsFocused,
                "Escape closes only the task editor and restores focus to the invoked button");
            Click(settings.FindControl<Button>("NewScheduledTask")!);
            Require(page.EditorOpen, "the editor reopens on the next actual click");

            window.FindControl<TextBox>("ScheduledTaskName")!.Text = "Fixture audit";
            window.FindControl<TextBox>("ScheduledTaskPrompt")!.Text = "Summarize the fixture";
            window.FindControl<ComboBox>("ScheduledTriggerType")!.SelectedIndex = 2;
            window.FindControl<TextBox>("ScheduledValueInput")!.Text = "0";
            page.Destination = page.Destinations.Single(d => d.Id == "existing-thread");
            Require(!page.CanSelectModel && page.SelectedModel?.ModelId == "fixture-model",
                "existing destination uses its current model without an incompatible picker");
            Execute(window.FindControl<Button>("SaveScheduledTask")!.Command);
            Require(page.HasFeedback && page.EditorOpen && store.List().Count == 0, "invalid interval is not saved");
            window.FindControl<TextBox>("ScheduledValueInput")!.Text = "15";
            Execute(window.FindControl<Button>("SaveScheduledTask")!.Command);
            var initial = store.ListOverview().Single();
            Require(!initial.Task.Enabled && initial.NextAt is null && initial.Task.IntervalMs == 900_000 &&
                    initial.Task.Prompt == "Summarize the fixture" && initial.Task.ProviderId == "local-test" &&
                    initial.Task.DestinationThreadId == "existing-thread" && runs == 0,
                "the Settings form saves a real paused SQLite definition without running it");

            page.ProjectFilter = page.ProjectFilters.Single(p => p.Id == "other");
            Require(page.Rows.Count == 0, "project filter excludes tasks from another project");
            page.ProjectFilter = page.ProjectFilters.Single(p => p.Id == "fixture-project");
            Execute(page.ToggleCommand, page.Rows.Single());
            Require(store.ListOverview().Single().NextAt is not null, "enable updates the real schedule");
            Execute(page.RunNowCommand, page.Rows.Single());
            var latest = page.Rows.Single();
            Require(runs == 1 && latest.HasConversation && store.ListOverview().Single().Task.LastRunStatus == "completed",
                "run now uses explicit dispatch and displays real run history");
            page.OpenRunCommand.Execute(latest);
            Require(opened == "existing-thread", "last run opens the recorded conversation");
            page.RequestDeleteCommand.Execute(latest);
            Require(page.DeleteConfirmation && store.List().Count == 1, "delete requires explicit confirmation");
            Execute(page.DeleteCommand);
            Require(store.List().Count == 0 && runs == 1, "confirmed deletion does not run the task");

            Click(settings.FindControl<Button>("NewScheduledTask")!);
            Require(window.FindControl<Grid>("ScheduledEditorOverlay")!.IsEffectivelyVisible &&
                window.FindControl<TextBox>("ScheduledTaskName")!.IsFocused, "pointer click opens the visible modal and focuses its first input");
            window.FindControl<TextBox>("ScheduledTaskName")!.Text = "One-time fixture";
            window.FindControl<TextBox>("ScheduledTaskPrompt")!.Text = "Only once";
            window.FindControl<ComboBox>("ScheduledTriggerType")!.SelectedIndex = 1;
            window.FindControl<TextBox>("ScheduledValueInput")!.Text = "2000-01-01 09:30";
            Execute(window.FindControl<Button>("SaveScheduledTask")!.Command);
            Require(page.EditorOpen && page.HasFeedback && store.List().Count == 0,
                "an expired one-off is rejected even when creating a paused task");
            window.FindControl<TextBox>("ScheduledValueInput")!.Text = "2099-01-01 09:30";
            Execute(window.FindControl<Button>("SaveScheduledTask")!.Command);
            Require(store.List().Single().RunAt == new DateTimeOffset(2099, 1, 1, 9, 30, 0, TimeSpan.Zero),
                "one-time local input stores the actual UTC instant");
        }
        finally
        {
            window.Close();
            Directory.Delete(directory, recursive: true);
        }
        Console.WriteLine("Scheduled settings: native page / create validation / durable paused task / filter / enable / explicit run / history / confirmed delete.");

        void Capture(string state)
        {
            if (Environment.GetEnvironmentVariable("LIBERCODE_SCHEDULED_SMOKE_SCREENSHOTS") is not { Length: > 0 } directory) return;
            Directory.CreateDirectory(directory);
            using var frame = window.CaptureRenderedFrame();
            frame?.Save(Path.Combine(directory, $"scheduled-{state}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }

        void Click(Button button)
        {
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)
                ?? throw new InvalidOperationException("Scheduled button must be in the visible window.");
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(100);
        }

        static void Execute(System.Windows.Input.ICommand? candidate, object? argument = null)
        {
            var command = candidate as IAsyncRelayCommand ?? throw new InvalidOperationException("Missing scheduled command.");
            command.Execute(argument);
            for (var i = 0; command.ExecutionTask is { IsCompleted: false } && i < 25; i++) Pump(45);
            Require(command.ExecutionTask?.IsCompleted == true, "scheduled command completed");
            command.ExecutionTask!.GetAwaiter().GetResult();
            Pump(55);
        }
    }
}
