using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void UsageLimitComposer()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-usage-limit-banner-");
        Window? window = null;
        MainWindowViewModel? vm = null;
        SqliteOrchestrationEngine? engine = null;
        try
        {
            engine = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "chat.db"));
            var now = DateTimeOffset.UtcNow;
            // The far-future deadline allows real button commands without starting a provider.
            var reset = now.AddHours(3);
            const string projectId = "quota-banner-project";
            engine.WriteSetting($"project.location:{projectId}", fixture.FullName);
            var known = engine.CreateThread(projectId, "Fixture", "Known reset", Selection);
            engine.AppendTurn(known.ThreadId, "Request", "", Selection,
                execution: new(Selection, null, null, Status: ThreadStatus.Failed,
                    SessionId: "fixture-native-thread", SessionScope: "fixture-scope", NativeSessionConfirmed: true,
                    UsageLimit: new(reset), UsageLimitAnchor: new("fixture-native-thread", "fixture-scope", now,
                        RuntimeMode.ApprovalRequired, InteractionMode.Default, new string('A', 64))));
            var unknown = engine.CreateThread(projectId, "Fixture", "Unknown reset", Selection);
            engine.AppendTurn(unknown.ThreadId, "Request", "", Selection,
                execution: new(Selection, null, null, Status: ThreadStatus.Failed, UsageLimit: new(null)));
            var running = engine.CreateThread(projectId, "Fixture", "Unrelated", Selection);
            var initial = engine.GetThread(known.ThreadId)!;
            var candidate = UsageLimitRecoveryPolicy.GetCandidate(initial, now);
            Require(candidate is not null, "compiled policy identifies a real latest SQLite candidate");

            var claimed = engine.CreateThread(projectId, "Fixture", "Unconfirmed continuation", Selection);
            var claimedFailure = now.AddMinutes(-2);
            engine.AppendTurn(claimed.ThreadId, "Request", "", Selection,
                execution: new(Selection, null, null, Status: ThreadStatus.Failed,
                    SessionId: "fixture-native-claimed", SessionScope: "fixture-scope", NativeSessionConfirmed: true,
                    UsageLimit: new(now.AddMinutes(-1)), UsageLimitAnchor: new("fixture-native-claimed", "fixture-scope", claimedFailure,
                        RuntimeMode.ApprovalRequired, InteractionMode.Default, new string('B', 64))));
            claimed = engine.GetThread(claimed.ThreadId)!;
            var claim = UsageLimitRecoveryPolicy.GetCandidate(claimed, now)!;
            Require(engine.TryClaimUsageLimitRecovery(claim, now, globalAutoResume: true),
                "a synthetic claim has no provider delivery receipt");

            vm = new MainWindowViewModel(engine) { ActiveThread = initial };
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 910, Height = 390, Content = composer };
            window.Show();
            Pump(235);
            var banner = composer.FindControl<Border>("UsageLimitRecoveryBanner")!;
            var notice = composer.FindControl<TextBlock>("UsageLimitRecoveryNotice")!;
            var resume = composer.FindControl<Button>("UsageLimitResumeButton")!;
            var snooze = composer.FindControl<Button>("UsageLimitSnoozeButton")!;
            Require(banner.IsEffectivelyVisible && notice.IsEffectivelyVisible &&
                resume.IsEffectivelyVisible && snooze.IsEffectivelyVisible && resume.IsEnabled && snooze.IsEnabled,
                "known reset renders both usable composer actions");
            var resumeLabel = AutomationProperties.GetName(resume);
            var snoozeLabel = AutomationProperties.GetName(snooze);
            Require(resumeLabel is "限额重置后继续" or "Resume at reset" &&
                snoozeLabel is "休眠至限额重置" or "Snooze until limits reset",
                "both visible action buttons have distinct, translated automation names");
            Click(window, resume);
            Require(engine.ReadUsageLimitRecovery(candidate!).AutoResume == true &&
                AutomationProperties.GetName(resume) is "取消自动续跑" or "Cancel auto-resume",
                "mouse activation stores arm and offers cancellation without a premature retry");
            Require(resume.Focus(NavigationMethod.Tab) && resume.IsFocused, "resume control stays keyboard focusable after arming");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(130);
            Require(engine.ReadUsageLimitRecovery(candidate!).AutoResume == false &&
                AutomationProperties.GetName(resume) == resumeLabel,
                "keyboard activation cancels the stored arm and returns to its original label");

            Click(window, snooze);
            Require(engine.ReadThreadUiStates().GetValueOrDefault(known.ThreadId)?.SnoozedUntil == reset &&
                AutomationProperties.GetName(snooze) is "立即唤醒" or "Wake now",
                "snooze stores the exact target and exposes wake");
            Require(snooze.Focus(NavigationMethod.Tab) && snooze.IsFocused, "wake control stays keyboard accessible");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(130);
            Require(engine.ReadThreadUiStates().GetValueOrDefault(known.ThreadId)?.SnoozedUntil is null &&
                AutomationProperties.GetName(snooze) == snoozeLabel,
                "keyboard wake clears snooze without rearming auto-resume");
            Require(engine.GetThread(known.ThreadId)!.Turns.Count == 1 &&
                !engine.ReadUsageLimitRecovery(candidate!).Consumed,
                "neither arming, cancelling, snoozing nor waking before reset dispatches a new turn");

            vm.ActiveThread = engine.GetThread(unknown.ThreadId)!;
            Pump(145);
            Require(banner.IsEffectivelyVisible && !resume.IsEffectivelyVisible && !snooze.IsEffectivelyVisible,
                "unknown reset shows explanation but makes no continuation or snooze promise");
            vm.ActiveThread = claimed;
            Pump(135);
            Require(banner.IsEffectivelyVisible && notice.Text is "未确认续跑消息已发送。为避免重复，请手动继续。" or
                "Could not confirm the continuation was sent. Continue manually to avoid sending it twice.",
                "a consumed claim without accepted delivery shows a manual-continue warning, not a sent prompt");
            Require(!resume.IsEffectivelyVisible && !snooze.IsEffectivelyVisible &&
                engine.GetThread(claimed.ThreadId)!.Turns.Count == 1 &&
                !engine.TryClaimUsageLimitRecovery(claim, now, globalAutoResume: true),
                "ambiguous delivery leaves only the original request and never rearms or repeats");
            vm.ActiveThread = running;
            Pump(120);
            Require(!banner.IsEffectivelyVisible, "ordinary chat does not retain the previous conversation's banner");
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            engine?.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("Usage limit composer: real SQLite buttons / mouse+keyboard / arm/cancel / snooze/wake / no early dispatch");
    }
}
