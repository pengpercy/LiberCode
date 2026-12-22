using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeScheduledWebhookTriggerPlacement(bool dark)
    {
        var directory = Directory.CreateTempSubdirectory("lc-scheduled-trigger-placement-");
        var store = ScheduledTaskService.OpenLocal(Path.Combine(directory.FullName, "fixture.db"), TimeZoneInfo.Utc);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var attemptedAction = 0;
        var page = new ScheduledTasksPageViewModel(
            () => Task.FromResult(store),
            () => [new("local", "Fixture project")],
            () => [new("local-test", "Codex", "fixture-model", "Fixture model")],
            _ => [],
            _ => Block<string?>(null),
            _ => { attemptedAction++; },
            _ => false);
        var webhook = new ScheduledWebhookPanelViewModel(
            () => Block(false), () => Block(false), () => false,
            (_, _, _, _) => Block<ScheduledWebhookEnrollment?>(null), _ => Block(false),
            _ => Task.FromResult<IReadOnlyList<ScheduledWebhookEndpoint>>([]),
            _ => Task.FromResult<IReadOnlyList<ScheduledWebhookDelivery>>([]));
        typeof(ScheduledTasksPageViewModel).GetProperty(nameof(ScheduledTasksPageViewModel.WebhookPanel))!.SetValue(page, webhook);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
        workspace.Settings.OpenPage("Scheduled Tasks");
        var window = new SettingsWindow
        {
            DataContext = workspace.Settings, Width = 920, Height = 770,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        window.Show();
        window.Activate();
        try
        {
            ScheduledTasksSettingsView SettingsPage() => window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>()
                .Single(view => view.IsEffectivelyVisible);
            WaitFor(() => window.IsActive && window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>()
                .Any(view => view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, page)),
                "the real scheduled tasks settings page is mounted");
            var settings = SettingsPage();
            var open = settings.FindControl<Button>("NewScheduledTask")!;
            var listener = settings.FindControl<Button>("ToggleWebhookListener")!;
            var editor = window.FindControl<Grid>("ScheduledEditorOverlay")!;
            var panel = window.FindControl<ScheduledWebhookPanel>("ScheduledEditorWebhook")!;
            var scroll = window.FindControl<ScrollViewer>("ScheduledEditorScroll")!;
            WaitFor(() => open.IsEffectivelyVisible && open.Bounds.Width > 0 && listener.IsEffectivelyVisible,
                "new-task button and separate global listener switch are installed in the real page");
            var point = open.TranslatePoint(new Point(open.Bounds.Width / 2, open.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            WaitFor(() => page.EditorOpen && editor.IsEffectivelyVisible && scroll.Bounds.Height > 0,
                "actual pointer opens the real task editor");
            var trigger = window.FindControl<ComboBox>("ScheduledTriggerType")!;
            var value = window.FindControl<TextBox>("ScheduledValueInput")!;
            var enable = editor.GetVisualDescendants().OfType<CheckBox>().Single(check =>
                check.Content is "启用定时运行" or "Enable scheduled runs");
            var section = (StackPanel)((Border)panel.Parent!).Parent!;
            var heading = section.Children.OfType<TextBlock>().First();
            var help = section.Children.OfType<TextBlock>().Skip(1).First();
            WaitFor(() => trigger.IsEffectivelyVisible && heading.IsEffectivelyVisible && help.IsEffectivelyVisible &&
                heading.Bounds.Height > 0 && enable.Bounds.Height > 0,
                "trigger, enable checkbox and guarded Webhook help all have real arranged geometry");
            Require(page.ShowWebhookHelp && !panel.IsEffectivelyVisible && webhook.SelectedTask is null &&
                !webhook.IsListening && attemptedAction == 0 && !page.Enabled && store.List().Count == 0,
                "unsaved task has no protected Webhook or execution actions");
            Require(trigger.ItemCount == 3 && trigger.SelectedIndex == 0 && !editor.IsVisualAncestorOf(listener),
                "three original schedule modes remain and global listening stays outside the editor");
            Console.WriteLine("Scheduled trigger placement preflight: actual editor, schedule inputs, inert Webhook help and separate listener.");

            double Top(Control control) => control.TranslatePoint(default, scroll)?.Y
                ?? throw new InvalidOperationException("The actual editor control must share scroll coordinates.");
            var order = Top(trigger) < Top(value) && Top(value) < Top(heading) && Top(heading) < Top(enable);
            var group = window.FindControl<StackPanel>("ScheduledTriggerOptions");
            if (Top(enable) < Top(heading) && group is null)
                Console.WriteLine("Scheduled trigger placement old: task Webhook appears below Enable scheduled runs.");
            Require(order && group is not null && group.IsVisualAncestorOf(trigger) && group.IsVisualAncestorOf(heading),
                "Scheduled trigger placement red: task Webhook must appear inside trigger options before Enable scheduled runs.");
            Require(heading.Text is "附加触发：本机 Webhook" or "Additional trigger: Local Webhook",
                "the real heading explicitly describes an additional local trigger");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            WaitFor(() => !page.EditorOpen && open.IsFocused, "closing the real editor restores its invoking button");
            Require(attemptedAction == 0 && !webhook.IsListening && webhook.SelectedTask is null &&
                store.List().Count == 0,
                "presentation changes do not listen, enroll, revoke, open a workflow or run a task");
            Console.WriteLine("Scheduled trigger placement green: additional item in trigger group; no listener or task action.");
        }
        finally
        {
            window.Close();
            directory.Delete(recursive: true);
        }

        Task<T> Block<T>(T value)
        {
            attemptedAction++;
            return Task.FromResult(value);
        }
    }
}
