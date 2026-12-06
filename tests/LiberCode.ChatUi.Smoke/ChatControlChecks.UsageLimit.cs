using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void UsageLimitHistory()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-usage-limit-ui-");
        var previousTimeZone = Environment.GetEnvironmentVariable("TZ");
        Window? window = null;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                Environment.SetEnvironmentVariable("TZ", "Asia/Shanghai");
                TimeZoneInfo.ClearCachedData();
            }

            var now = DateTimeOffset.UtcNow;
            var stop = now.AddMinutes(-3);
            var reset = now.AddMinutes(18);
            var originZone = TimeZoneInfo.Local.Id == "America/Los_Angeles" ? "Europe/London" : "America/Los_Angeles";
            const string originalError = "Individual quota reached. Resets in 2m3s.";
            var db = Path.Combine(fixture.FullName, "chat.db");
            string threadId, failedId, unknownId, recoveryId, humanId, ordinaryId;
            using (var store = new SqliteOrchestrationEngine(db))
            {
                threadId = store.CreateThread("quota-fixture", "Fixture", "Usage limit", Selection).ThreadId;
                failedId = store.AppendTurn(threadId, "Prior request", originalError, Selection,
                    activities: [new("quota-command", ActivityKind.Command, "printf quota-work", "", stop.ToString("O"), Lifecycle: TurnActivityLifecycle.Completed)],
                    execution: new(Selection, null, null, Status: ThreadStatus.Failed, LocalSettlementStartedAt: stop,
                        UsageLimit: new(reset, originZone)),
                    workLog: new(stop.AddMinutes(-1).ToString("O"), 60_000, [], originalError)).TurnId;
                unknownId = store.AppendTurn(threadId, "Another request", "", Selection,
                    execution: new(Selection, null, null, Status: ThreadStatus.Failed, LocalSettlementStartedAt: stop,
                        UsageLimit: new(null))).TurnId;
                recoveryId = store.AppendTurn(threadId, UsageLimitRecoveryPolicy.ContinuationPrompt, "", Selection,
                    execution: new(Selection, null, null, UsageLimitRecoveryOf: failedId)).TurnId;
                humanId = store.AppendTurn(threadId, UsageLimitRecoveryPolicy.ContinuationPrompt, "", Selection,
                    execution: new(Selection, null, null)).TurnId;
                ordinaryId = store.AppendTurn(threadId, "Unrelated request", "Transport failed", Selection,
                    execution: new(Selection, null, null, Status: ThreadStatus.Failed)).TurnId;
            }

            using var engine = new SqliteOrchestrationEngine(db);
            var restored = engine.GetThread(threadId) ?? throw new InvalidOperationException("SQLite did not reopen the history.");
            Require(restored.Turns.Single(t => t.TurnId == recoveryId).Execution?.UsageLimitRecoveryOf == failedId &&
                restored.Turns.Single(t => t.TurnId == humanId).Execution?.UsageLimitRecoveryOf is null,
                "SQLite restores explicit application attribution, not the matching prose");

            var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = restored };
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 1100, Height = 1050, Content = timeline };
            window.Show();
            Pump(320);

            T ForTurn<T>(string name, string id) where T : Control => timeline.GetVisualDescendants().OfType<T>().Single(c =>
                c.Name == name && c.DataContext is ChatTurnViewModel context && context.Record.TurnId == id);
            var warning = ForTurn<Grid>("UsageLimitWarningRow", failedId);
            var label = ForTurn<TextBlock>("UsageLimitWarningText", failedId);
            var timestamp = ForTurn<TextBlock>("UsageLimitWarningTime", failedId);
            var raw = ForTurn<Border>("SearchAssistantMessage", failedId);
            var work = ForTurn<Button>("TurnWorkHeader", failedId);
            var viewTurn = (ChatTurnViewModel)warning.DataContext!;
            var zoneId = TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) ? iana : TimeZoneInfo.Local.Id;
            var resetClock = reset.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
            var stopClock = stop.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);

            Require(raw.IsEffectivelyVisible && raw.GetVisualDescendants().OfType<MarkdownBody>().Single().SourceText == originalError &&
                warning.IsEffectivelyVisible && warning.TranslatePoint(default, timeline)!.Value.Y > raw.TranslatePoint(default, timeline)!.Value.Y,
                "the provider's verbatim error is retained above the distinct quota warning");
            Require(label.Text?.Contains(resetClock, StringComparison.Ordinal) == true &&
                label.Text.Contains("(" + zoneId + ")", StringComparison.Ordinal) &&
                !label.Text.Contains(originZone, StringComparison.Ordinal),
                "the visible reset uses the viewer timezone, not the provider timezone");
            Require(timestamp.IsEffectivelyVisible && timestamp.Text == stopClock && Grid.GetColumn(timestamp) == 2,
                "the failure timestamp remains visible in the right-hand column without hover");
            var alert = warning.GetVisualDescendants().OfType<SymbolIcon>().Single(icon => icon.IconKey == "CircleAlertIcon");
            Require(alert.IsEffectivelyVisible && alert.Child is Avalonia.Controls.Shapes.Path { Data: not null } &&
                label.Foreground is ISolidColorBrush warningBrush && alert.Stroke is ISolidColorBrush ink && ink.Color == warningBrush.Color,
                $"warning uses the warning-colored circled exclamation icon (label {label.Foreground}, stroke {alert.Stroke}, glyph {(alert.Child as Avalonia.Controls.Shapes.Path)?.Data})");
            Require(work.IsEffectivelyVisible && !viewTurn.ShowWorkDetails,
                "quota failure preserves the existing collapsed work group");
            Click(window, work, 280);
            Require(viewTurn.ShowWorkDetails && warning.IsEffectivelyVisible,
                "open work preserves the warning outside the disclosure");
            Click(window, work, 280);
            Require(!viewTurn.ShowWorkDetails && warning.IsEffectivelyVisible,
                "reclosing work preserves the warning outside the disclosure");

            var unknown = ForTurn<TextBlock>("UsageLimitWarningText", unknownId);
            Require(unknown.IsEffectivelyVisible && unknown.Text is "已达到用量限制。" or "Usage limit reached.",
                "limit without a verified reset is still visible without invented time");
            Require(!ForTurn<Grid>("UsageLimitWarningRow", ordinaryId).IsEffectivelyVisible,
                "unrelated failures never render quota warnings");
            var author = ForTurn<TextBlock>("UsageLimitRecoveryAuthor", recoveryId);
            var bubble = ForTurn<Border>("SearchUserMessage", recoveryId);
            Require(author.IsEffectivelyVisible && author.Text?.Contains("LiberCode", StringComparison.Ordinal) == true &&
                author.HorizontalAlignment == HorizontalAlignment.Right && bubble.HorizontalAlignment == HorizontalAlignment.Right &&
                author.TranslatePoint(default, timeline)!.Value.Y < bubble.TranslatePoint(default, timeline)!.Value.Y,
                "application attribution appears above a right-aligned ordinary conversation bubble");
            Require(!ForTurn<TextBlock>("UsageLimitRecoveryAuthor", humanId).IsEffectivelyVisible,
                "identical text manually sent by a user does not get application attribution");
        }
        finally
        {
            window?.Close();
            Environment.SetEnvironmentVariable("TZ", previousTimeZone);
            TimeZoneInfo.ClearCachedData();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("Usage limit history: real SQLite reopen / original error / local reset+timestamp / disclosure / exact app attribution");
    }

    internal static void UsageLimitSettings()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var settings = workspace.Settings;
        Require(!settings.AutoResumeLimitedThreads && !settings.SnoozeLimitedThreads, "both quota behaviors are separately off by default");
        var bind = typeof(SettingsViewModel).GetMethod("BindUsageLimitRecoveryPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var saved = new Dictionary<string, string>();
        Func<string, string?> read = key => key switch { "autoResumeLimitedThreads" => "true", _ => null };
        Action<string, string> write = (key, value) => saved[key] = value;
        bind.Invoke(settings, [read, write]);
        Require(settings.AutoResumeLimitedThreads && !settings.SnoozeLimitedThreads && saved.Count == 0,
            "reading preferences initializes only the selected toggle without saving again");
        settings.SnoozeLimitedThreads = true;
        Require(settings.AutoResumeLimitedThreads && settings.SnoozeLimitedThreads &&
            saved.Count == 1 && saved.GetValueOrDefault("snoozeLimitedThreads") == "true",
            "changing snooze persists only the snooze setting");
        settings.AutoResumeLimitedThreads = false;
        Require(!settings.AutoResumeLimitedThreads && settings.SnoozeLimitedThreads &&
            saved.GetValueOrDefault("autoResumeLimitedThreads") == "false", "auto-resume can be disabled without unsnoozing");
        Console.WriteLine("Usage limit settings: independent defaults, hydration and persistence writes");
    }
}
