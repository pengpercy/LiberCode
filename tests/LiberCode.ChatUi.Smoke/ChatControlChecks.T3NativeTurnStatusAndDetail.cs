using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTurnStatusAndDetail()
    {
        const string detail = "Checking the fixture";
        var turn = new ChatTurnViewModel(new ChatTurnRecord("caption-detail-fixture", "Synthetic prompt", "", "Codex", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        var log = new TurnWorkLogView { DataContext = turn };
        var caption = log.FindControl<Grid>("LiveWorkStatusRow")!.Children.OfType<TextBlock>().Single();
        var window = new Window { Width = 680, Height = 450, Content = log };
        var first = new TurnActivityItem("first-caption-tool", ActivityKind.Command, "fixture-first", "", Time,
            Lifecycle: TurnActivityLifecycle.Completed);
        var next = new TurnActivityItem("next-caption-tool", ActivityKind.Command, "fixture-next", "", Time,
            Lifecycle: TurnActivityLifecycle.Running);
        window.Show();
        try
        {
            Apply("ConfigureLiveActivity", "Offline");
            Apply("ApplyLiveStartupPhase", "ready");
            Apply("AppendReply", detail, false);
            Apply("SetLiveActivities", (object)new[] { first });
            Apply("SetLivePauseLabel", "等待审批");
            Pump(150);
            Require(Paused() && VisibleDetail(), "the passive approval caption and preceding message coexist");
            Apply("ObserveLiveProviderOutput", "正在执行工具…");
            Apply("SetLiveActivities", (object)new[] { first, next });
            Pump(100);
            Require(Paused() && VisibleDetail(), "a newer synthetic step does not replace the pause caption or the prior authored detail");
            Apply("SetLivePauseLabel", (object?)null);
            Pump(100);
            Require(VisibleDetail() && log.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text == "fixture-next"),
                "clearing the synthetic pause permits the newest tool's native title without losing the preceding message");
        }
        finally { window.Close(); }

        bool Paused() => caption.IsEffectivelyVisible &&
            AutomationProperties.GetLiveSetting(caption) == AutomationLiveSetting.Polite &&
            caption.Text is "等待审批" or "Waiting for approval";

        bool VisibleDetail() => log.GetVisualDescendants().OfType<MarkdownBody>()
            .Any(body => body.IsEffectivelyVisible && body.SourceText == detail);

        void Apply(string method, params object?[] values) => typeof(ChatTurnViewModel)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(turn, values);
    }
}
