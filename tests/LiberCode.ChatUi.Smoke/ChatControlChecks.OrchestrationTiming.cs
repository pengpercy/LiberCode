using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void OrchestrationTiming()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var start = new DateTimeOffset(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);
        var frozen = new AgentFixtureClock(start.AddHours(1));
        var terminal = new DelegatedTaskRecord("timing-child", "timing-parent", null, "Fixture", Selection,
            DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, start, null, IsNative: true, StartedAt: start);
        var uiText = typeof(SettingsViewModel).Assembly.GetType("LiberCode.ViewModels.UiText")!;
        var language = uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = language.GetValue(null);
        var setLanguage = uiText.GetMethod("SetLanguage")!;
        var row = (AgentElapsedTextBlock)typeof(AgentElapsedTextBlock).GetConstructor(hidden, null, [typeof(TimeProvider)], null)!
            .Invoke([frozen]);
        var window = new Window { Width = 450, Height = 120, Content = row };
        setLanguage.Invoke(null, ["English"]);
        try
        {
            window.Show();
            Expect(terminal with { CompletedAt = start.AddMilliseconds(736_000) }, "12m 16s");
            Expect(terminal with { CompletedAt = start.AddMilliseconds(3_660_000) }, "1h 1m 0s");
            Expect(terminal, "");
            Expect(terminal with { CompletedAt = start.AddSeconds(10) }, "10s");
            Expect(terminal with { State = DelegatedTaskState.Running, CompletedAt = start.AddSeconds(10) }, "1h 0m 0s");
            frozen.Now = start.AddHours(1).AddMinutes(1);
            RunTimerLoop();
            Require(row.Text == "1h 1m 0s", $"active real row updates on shared tick, got '{row.Text}'");
            Expect(terminal with { State = DelegatedTaskState.Running, StartedAt = null }, "");
            Expect(terminal with { CompletedAt = start.AddSeconds(10) }, "10s");
            frozen.Now = start.AddHours(3);
            RunTimerLoop();
            Require(row.Text == "10s", "settled real row remains frozen as clock advances");

            void Expect(DelegatedTaskRecord task, string expected)
            {
                row.AgentTask = task;
                Pump(30);
                Require(row.Text == expected, $"agent elapsed expected '{expected}', got '{row.Text}'");
            }
        }
        finally
        {
            window.Close();
            setLanguage.Invoke(null, [previous]);
        }
        Console.WriteLine("Orchestration timing: exact T3 durations and live/terminal evidence through the real agent clock.");
    }

    private static void RunTimerLoop()
    {
        // Render pumping alone does not execute native dispatcher timers.
        using var expiry = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
        Dispatcher.UIThread.MainLoop(expiry.Token);
    }

    private sealed class AgentFixtureClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
