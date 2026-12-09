using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void LiveWorkDisclosure()
    {
        var turn = new ChatTurnViewModel(new ChatTurnRecord("live-work-fixture", "Prompt", "", "Codex", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        var log = new TurnWorkLogView { DataContext = turn };
        var window = new Window { Width = 600, Height = 450, Content = new StackPanel { Children = { log } } };
        var previous = new TurnActivityItem("previous", ActivityKind.Command, "Read fixture", "", Time,
            Lifecycle: TurnActivityLifecycle.Completed);
        const string script = "printf fixture\r\nprintf details\nprintf final";
        var latest = new TurnActivityItem("latest", ActivityKind.Command, script, "", Time,
            Lifecycle: TurnActivityLifecycle.Running);
        var status = log.FindControl<Grid>("LiveWorkStatusRow")!;
        window.Show();
        try
        {
            Apply("ConfigureLiveActivity", "Fixture provider");
            Pump(100);
            Require(status.IsEffectivelyVisible && HeaderOrNull() is null && !turn.LiveActivityShowsProvider &&
                turn.LiveActivityLabel is "正在准备 Fixture provider…" or "Preparing Fixture provider…",
                "a new message starts the timer but does not claim the provider launched");
            Apply("ApplyLiveStartupPhase", "resume");
            Pump(80);
            Require(status.IsEffectivelyVisible && turn.LiveActivityShowsProvider &&
                turn.LiveActivityLabel is "正在恢复 Fixture provider 会话…" or "Resuming Fixture provider session…",
                "known continuation shows resume, not startup");
            Apply("ApplyLiveStartupPhase", "recover-context");
            Pump(80);
            Require(status.IsEffectivelyVisible && turn.LiveActivityShowsProvider &&
                turn.LiveActivityLabel is "正在将上下文交接到新的 Fixture provider 会话…" or "Handing context over to a new Fixture provider session…",
                "confirmed context recovery is visibly different from resuming the original native session");
            Apply("ApplyLiveStartupPhase", "ready");
            Apply("ApplyLiveStartupPhase", "starting");
            Pump(80);
            Require(status.IsEffectivelyVisible && HeaderOrNull() is null && !turn.LiveActivityShowsProvider &&
                turn.LiveActivityLabel is "正在思考…" or "Thinking…",
                "once ready, a late startup phase cannot imply a restart");
            Apply("ObserveLiveProviderOutput", "正在执行工具…");
            Apply("SetLiveActivities", (object)new[] { previous, latest });
            Pump(80);

            var header = HeaderOrNull()!;
            var group = (TurnActivityGroupViewModel)header.DataContext!;
            Require(header.Bounds.Height <= 30, "a collapsed live command group must occupy one visual row");
            Require(!status.IsEffectivelyVisible && group.RunningProgram == "printf" && group.HeaderLabel is "正在运行 printf" or "Running printf" && !group.IsExpanded,
                "the actual active entry is the collapsed group disclosure, not a duplicate generic status");
            var presenter = header.GetVisualDescendants().OfType<ContentPresenter>().First();
            var point = Center(header, window);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            Pump(60);
            Require(header.Classes.Contains(":pressed") && Transparent(presenter.Background),
                "pointer press does not tint the live work header");
            window.MouseUp(point, MouseButton.Left);
            Pump(260);
            Require(group.IsExpanded, "clicking the active title reveals actual tool rows");

            Apply("SetLiveActivities", (object)new[] { previous, latest with { Lifecycle = TurnActivityLifecycle.Failed } });
            Pump(80);
            Require(ReferenceEquals(HeaderOrNull()!.DataContext, group) && group.IsExpanded && group.HeaderFailed,
                "same-id failure updates the real label without resetting the user's disclosure");
            Apply("SetLivePauseLabel", "等待审批");
            Pump(80);
            Require(status.IsEffectivelyVisible && !group.HasLiveHeader && group.IsExpanded,
                "explicit provider pause stays visible without changing the manual group state");
            Apply("SetLivePauseLabel", (object?)null);
            Pump(80);
            Require(!status.IsEffectivelyVisible && group.HasLiveHeader, "resuming reveals the current tool header again");

            Require(header.Focus(NavigationMethod.Tab), "live group heading is keyboard-focusable");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(245);
            Require(!group.IsExpanded, "Enter collapses the actual group");
            Apply("ObserveLiveProviderOutput", "正在回复…");
            Pump(80);
            Require(status.IsEffectivelyVisible && !group.HasLiveHeader && !group.IsExpanded,
                "reply phase preserves the collapsed selection without pretending the tool is active");
            Apply("AppendReply", "The beginning of the actual reply.", false);
            Apply("ObserveLiveProviderOutput", "正在思考…");
            Pump(80);
            Require(status.IsEffectivelyVisible && !group.HasLiveHeader &&
                turn.LiveActivityLabel is "正在回复…" or "Responding…",
                "late reasoning does not turn the status back to Thinking while authored text is visible");
            Apply("SetExecution", turn.Record.Execution! with { ProviderCompletedAt = DateTimeOffset.Parse(Time) });
            Apply("SetLivePauseLabel", "等待审批");
            Apply("ObserveLiveProviderOutput", "正在执行工具…");
            Pump(80);
            Require(status.IsEffectivelyVisible && !group.HasLiveHeader &&
                turn.LiveActivityLabel is "提供方已完成，正在收尾。" or "Provider finished; finalizing.",
                "confirmed completion retires thinking and tool headlines while preserving local settlement status");
            turn.IsLive = false;
            Pump(80);
            Require(!group.HasLiveHeader && !group.IsLiveTail && !group.IsExpanded,
                "settlement stops live group following and preserves manual selection");
        }
        finally { window.Close(); }
        T3UiLongActiveTools();
        Console.WriteLine("Live work: real phase / actual tool group / mouse+keyboard / manual fold preserved / pause and settlement");

        Button? HeaderOrNull() => log.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => button.Classes.Contains("workGroupHeader") && button.IsEffectivelyVisible);

        void Apply(string method, params object?[] values) => typeof(ChatTurnViewModel)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(turn, values);
    }
}
