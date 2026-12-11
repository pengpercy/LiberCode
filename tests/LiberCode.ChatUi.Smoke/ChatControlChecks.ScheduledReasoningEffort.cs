using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ScheduledReasoningEffort()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-schedule-effort-fixture-");
        var path = Path.Combine(directory.FullName, "tasks.sqlite");
        var store = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc);
        var runs = 0;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var page = new ScheduledTasksPageViewModel(
            () => Task.FromResult(store),
            () => [new("fixture-project", "Fixture project")],
            () =>
            {
                var primary = new ScheduledModelChoice("local-test", "Codex", "fixture-model", "Fixture model");
                var alternate = new ScheduledModelChoice("local-test", "Codex", "alternate-model", "Alternate model");
                var options = typeof(ScheduledModelChoice).GetProperty("EffortOptions");
                options?.SetValue(primary, new ModelEffortOption[] { new("low", "Low"), new("high", "High") });
                options?.SetValue(alternate, new ModelEffortOption[] { new("low", "Low") });
                return [primary, alternate];
            },
            _ => [],
            _ => { ++runs; throw new InvalidOperationException("Authoring must never run a schedule."); },
            _ => { },
            _ => false);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
        workspace.Settings.OpenPage("Scheduled Tasks");
        var window = new SettingsWindow { DataContext = workspace.Settings, Width = 920, Height = 700 };
        window.Show();
        try
        {
            Pump(260);
            var view = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(item => item.IsEffectivelyVisible);
            Click(window, view.FindControl<Button>("NewScheduledTask")!);
            window.FindControl<TextBox>("ScheduledTaskName")!.Text = "Reasoning effort fixture";
            window.FindControl<TextBox>("ScheduledTaskPrompt")!.Text = "Keep this task paused.";
            window.FindControl<ComboBox>("ScheduledTriggerType")!.SelectedIndex = 2;
            window.FindControl<TextBox>("ScheduledValueInput")!.Text = "15";
            var model = window.FindControl<ComboBox>("ScheduledModelPicker")!;
            model.SelectedItem = page.Models.Single(option => option.ModelId == "fixture-model");
            var effort = window.FindControl<ComboBox>("ScheduledReasoningEffort");
            Require(effort is { IsEffectivelyVisible: true },
                "scheduled settings exposes reasoning effort for the selected configured model");
            var input = effort!;
            input.SelectedItem = input.Items.OfType<ModelEffortOption>().Single(option => option.Id == "high");
            Require(model.Focus(), "the actual model picker accepts keyboard focus");
            model.IsDropDownOpen = true;
            Pump(40);
            Require(model.IsDropDownOpen, "the real model picker dropdown is open for reselection");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(40);
            Require(!model.IsDropDownOpen && model.SelectedItem is ScheduledModelChoice { ModelId: "fixture-model" } &&
                input.SelectedItem is ModelEffortOption { Id: "high" },
                "reselecting the same provider/model route preserves High");
            Run(window.FindControl<Button>("SaveScheduledTask")?.Command);
            var saved = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc).List().Single();
            Require(!saved.Enabled && runs == 0 && saved.ProviderId == "local-test" && saved.ProviderDriver == "Codex" &&
                saved.ModelId == "fixture-model" &&
                typeof(ScheduledTaskRecord).GetProperty("ReasoningEffort")?.GetValue(saved) is "high",
                "saving from the real editor persists the exact route and High in a paused SQLite task without dispatch");
            Run(page.EditCommand, page.Rows.Single());
            Require(input.SelectedItem is ModelEffortOption { Id: "high" }, "edit reload restores the saved choice");
            model.SelectedItem = page.Models.Single(option => option.ModelId == "alternate-model");
            Pump(40);
            Require(input.SelectedItem is not ModelEffortOption { Id: "high" }, "switching models drops the stale model option");
        }
        finally { window.Close(); directory.Delete(recursive: true); }

        static void Run(System.Windows.Input.ICommand? candidate, object? argument = null)
        {
            var command = candidate as IAsyncRelayCommand ?? throw new InvalidOperationException("Missing scheduled command.");
            command.Execute(argument);
            for (var tick = 0; tick < 80 && command.ExecutionTask is { IsCompleted: false }; tick++) Pump(25);
            Require(command.ExecutionTask is { IsCompletedSuccessfully: true }, "the native schedule authoring command settles");
            Pump(40);
        }
    }
}
