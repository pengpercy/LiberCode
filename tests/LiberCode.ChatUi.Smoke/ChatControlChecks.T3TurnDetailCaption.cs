using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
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

        void Apply(string method, params object?[] values) => typeof(ChatTurnViewModel)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(turn, values);
    }
}
