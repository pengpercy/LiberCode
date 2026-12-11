using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTurnDetailCaption()
    {
        var turn = new ChatTurnViewModel(new ChatTurnRecord("caption-fixture", "Synthetic", "", "Codex", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        var log = new TurnWorkLogView { DataContext = turn };
        var row = log.FindControl<Grid>("LiveWorkStatusRow")!;
        var caption = row.Children.OfType<TextBlock>().Single();
        var window = new Window { Width = 600, Height = 300, Content = log };
        var changes = new List<string>();
        turn.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatTurnViewModel.LiveActivityLabel))
                changes.Add(turn.LiveActivityLabel);
        };
        window.Show();
        try
        {
            Pump(50);
            Require(!row.IsEffectivelyVisible && changes.Count == 0 &&
                    AutomationProperties.GetLiveSetting(caption) == AutomationLiveSetting.Polite,
                "the native caption starts hidden and exposes polite metadata, without requesting a screen reader");
            Apply("ConfigureLiveActivity", "Offline");
            Apply("ApplyLiveStartupPhase", "ready");
            Apply("ObserveLiveProviderOutput", "正在执行工具…");
            Pump(50);
            Require(row.IsEffectivelyVisible && caption.Text == turn.LiveActivityLabel &&
                    caption.Text is "正在执行工具…" or "Running tools…",
                "new work has a single passive native caption");

            var count = changes.Count;
            Apply("ObserveLiveProviderOutput", "正在执行工具…");
            Pump(50);
            Require(changes.Count == count && caption.Text == changes[^1],
                "an identical synthetic work frame does not raise a second caption update");

            Apply("ObserveLiveProviderOutput", "正在回复…");
            Pump(50);
            Require(changes.Count == count + 1 && caption.Text == changes[^1] &&
                    caption.Text is "正在回复…" or "Responding…",
                "the next phase updates the same caption instead of replaying the preceding work");
            Apply("StopLiveActivity");
            Pump(50);
            Require(!row.IsEffectivelyVisible && string.IsNullOrEmpty(caption.Text),
                "ending the passive native caption clears the previously visible phase");
        }
        finally { window.Close(); }

        CheckExitCaption();

        void Apply(string method, params object?[] values) => typeof(ChatTurnViewModel)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(turn, values);
    }

    private static void CheckExitCaption()
    {
        var item = new TurnActivityItem("fixture-exit", ActivityKind.Command, "fixture command", "", Time,
            CommandOutput: "hello from passive terminal", Lifecycle: TurnActivityLifecycle.Failed);
        typeof(TurnActivityItem).GetProperty("CommandExitCode")?.SetValue(item, 3);
        var terminal = new ChatTurnViewModel(new ChatTurnRecord("exit-caption-fixture", "Prompt", "Answer", "Fixture",
            "Offline", "", Time, [item], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
        var log = new TurnWorkLogView { DataContext = terminal };
        var window = new Window { Width = 610, Height = 480, Content = log };
        window.Show();
        try
        {
            Pump(125);
            Click(window, log.FindControl<Button>("TurnWorkHeader")!, 240);
            var group = log.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Classes.Contains("workGroupHeader") && button.IsEffectivelyVisible);
            if (group is not null) Click(window, group, 245);
            var command = log.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workStep") &&
                button.DataContext is TurnActivityViewModel row && row.Item.Id == item.Id);
            Click(window, command, 250);
            var text = log.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsEffectivelyVisible).Select(label => label.Text).ToArray();
            Require(text.Contains("hello from passive terminal") &&
                text.Any(label => label is "Exit code: 3" or "退出码：3"),
                "The command detail places the numeric exit status alongside the original terminal output.");
        }
        finally { window.Close(); }
    }
}
