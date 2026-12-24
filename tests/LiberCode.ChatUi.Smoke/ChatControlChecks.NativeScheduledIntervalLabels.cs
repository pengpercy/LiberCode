using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeScheduledIntervalLabels()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-schedule-labels-");
        var ui = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var preference = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var setLanguage = ui.GetMethod("SetLanguage")!;
        var priorLanguage = (string)preference.GetValue(null)!;
        SettingsWindow? window = null;
        try
        {
            setLanguage.Invoke(null, ["English"]);
            var path = Path.Combine(fixture.FullName, "paused.sqlite");
            ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc);
            // Frozen scheduledTaskForm.test.ts:118, exactly the three interval examples.
            // The fourth row proves fractional minutes are not rounded by presentation.
            var cases = new[]
            {
                (Id: "hour-two", Title: "A. Two hours", Milliseconds: 7_200_000L, Editor: "120", Old: "Every 120 minutes", New: "Every 2 hours"),
                (Id: "hour-mixed", Title: "B. Hour and half", Milliseconds: 5_400_000L, Editor: "90", Old: "Every 90 minutes", New: "Every 1 hour 30 minutes"),
                (Id: "minute", Title: "C. A minute", Milliseconds: 60_000L, Editor: "1", Old: "Every 1 minutes", New: "Every minute"),
                (Id: "fraction", Title: "D. Fraction", Milliseconds: 90_000L, Editor: "1.5", Old: "Every 1.5 minutes", New: "Every 1.5 minutes")
            };
            var store = Open();
            foreach (var c in cases)
                store.Upsert(new ScheduledTaskRecord(c.Id, c.Title, "Paused synthetic fixture only",
                    ScheduleTriggerKind.Interval, false, IntervalMs: c.Milliseconds,
                    ProjectId: "fixture", ProviderId: "local-test", ModelId: "fixture-model", ProviderDriver: "Codex"));
            var baseline = Open().List().ToArray();
            var runs = 0;
            var navigations = 0;
            var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
            var page = new ScheduledTasksPageViewModel(
                () => Task.FromResult(Open()),
                () => [new("fixture", "Fixture project")],
                () => [new("local-test", "Codex", "fixture-model", "Fixture model")],
                _ => [],
                _ => { ++runs; throw new InvalidOperationException("Paused label rendering must never dispatch."); },
                _ => { ++navigations; throw new InvalidOperationException("No conversation navigation expected."); },
                _ => false);
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
            setLanguage.Invoke(null, ["English"]);
            workspace.Settings.OpenPage("Scheduled Tasks");
            window = new SettingsWindow { DataContext = workspace.Settings, Width = 1100, Height = 1050 };
            window.Show();
            Pump(180);
            WaitFor(() => !page.Loading && page.Rows.Count == cases.Length, "loaded all four paused schedule rows");
            var view = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(v =>
                v.IsEffectivelyVisible && ReferenceEquals(v.DataContext, page));
            WaitFor(() => cases.All(c => view.GetVisualDescendants().OfType<TextBlock>().Any(b =>
                b.IsEffectivelyVisible && b.Text == c.Title && b.Bounds.Width > 0 && b.Bounds.Height > 0)),
                "all four real native schedule title controls mounted and measured");
            var actual = cases.Select(c => ReadSummary(c.Id, c.Title)).ToArray();
            Require(actual[3] == cases[3].Old, "display preserves exact nonintegral minutes");
            CheckUnchanged();

            // Reopen a whole-hour task and a fractional-minute task from the actual
            // list controls, then Escape without saving. The minute editor and
            // persisted milliseconds must remain exact independently of summary text.
            foreach (var c in new[] { cases[0], cases[3] })
            {
                var row = page.Rows.Single(r => r.Overview.Task.TaskId == c.Id);
                var edit = view.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, page.EditCommand) && ReferenceEquals(b.CommandParameter, row));
                Require(edit.IsEffectivelyEnabled && window.InputHitTest(Center(edit, window)) is Visual hit &&
                    (edit == hit || edit.IsVisualAncestorOf(hit)), "the intended paused row edit is at the actual pointer target");
                var clicks = 0;
                void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => clicks++;
                edit.Click += Count;
                try { Click(window, edit, settleMs: 45); }
                finally { edit.Click -= Count; }
                var command = (IAsyncRelayCommand)edit.Command!;
                WaitFor(() => command.ExecutionTask is { IsCompletedSuccessfully: true } && page.EditorOpen,
                    "actual row edit completed");
                var input = window.FindControl<TextBox>("ScheduledValueInput")!;
                Require(clicks == 1 && input.IsEffectivelyVisible && page.IsInterval && !page.Enabled &&
                    window.FindControl<TextBox>("ScheduledTaskName")!.Text == c.Title &&
                    input.Text == c.Editor && page.ScheduleValue == c.Editor,
                    "the exact paused row editor reopens in original minutes");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !page.EditorOpen && view.IsEffectivelyVisible, "Escape returns from the actual editor");
                Pump(35);
                CheckUnchanged();
            }
            Require(cases.Select(c => ReadSummary(c.Id, c.Title)).SequenceEqual(actual),
                "the same mounted summaries survive reopening and cancelling the editor");
            Console.WriteLine("native scheduled interval labels preflight: four exact measured current paused rows, physical row edit/cancel retains original minutes and durable milliseconds, zero dispatch/navigation");
            Console.WriteLine("native scheduled interval labels observed: " + string.Join(" | ", actual));
            if (actual.SequenceEqual(cases.Select(c => c.Old)))
                throw new InvalidOperationException("native scheduled interval labels red: whole-minute schedules lack natural hour and singular minute summaries");
            Require(actual.SequenceEqual(cases.Select(c => c.New)), "three exact frozen interval labels plus unchanged fractional minutes");
            CheckUnchanged();
            Console.WriteLine("native scheduled interval labels accepted: Every 2 hours | Every 1 hour 30 minutes | Every minute | Every 1.5 minutes");

            string ReadSummary(string id, string title)
            {
                var row = page.Rows.Single(r => r.Overview.Task.TaskId == id && r.Title == title);
                var blocks = view.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible &&
                    b.Bounds.Width > 0 && b.Bounds.Height > 0 && ReferenceEquals(b.DataContext, row)).ToArray();
                Require(blocks.Any(b => b.Text == title), "exact current row title mounted");
                var metadata = blocks.Single(b => b.Text == row.Metadata);
                Require(metadata.Text is { } full && full.Contains("Fixture project · Fixture model · ", StringComparison.Ordinal),
                    "same mounted metadata contains expected synthetic project/model labels");
                return metadata.Text![(metadata.Text.LastIndexOf(" · ", StringComparison.Ordinal) + 3)..];
            }

            void CheckUnchanged()
            {
                var persisted = Open().ListOverview();
                Require(Open().List().SequenceEqual(baseline) && persisted.Count == cases.Length &&
                    persisted.All(r => !r.Task.Enabled && !r.Task.AllowBackground && !r.Task.AllowLinuxBackground &&
                        r.NextAt is null && r.Task.LastRunAt is null &&
                        cases.Any(c => c.Id == r.Task.TaskId && c.Milliseconds == r.Task.IntervalMs)) &&
                    runs == 0 && navigations == 0,
                    "all four definitions remain identical, paused and unclaimed, with no run or conversation action");
            }
        }
        finally
        {
            window?.Close();
            setLanguage.Invoke(null, [priorLanguage]);
            fixture.Delete(recursive: true);
        }
    }
}
