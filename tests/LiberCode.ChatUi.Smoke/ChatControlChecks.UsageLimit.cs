using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Providers;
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
        AccountUsageSettings();
    }

    private static void AccountUsageSettings()
    {
        var root = Directory.CreateTempSubdirectory("libercode-account-usage-ui-");
        Window? owner = null;
        var previousCulture = CultureInfo.CurrentCulture;
        var uiText = typeof(SettingsViewModel).Assembly.GetType("LiberCode.ViewModels.UiText")!;
        var previousLanguage = (string)uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;
        void SetLanguage(string language) => uiText.GetMethod("SetLanguage")!.Invoke(null, [language]);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            SetLanguage("跟随系统");
            var a = new ProviderInstanceInfo("route-a", ProviderDriverKind.Codex, "Local Codex", "", false, false, []);
            var b = a with { InstanceId = "route-b" };
            var other = a with { InstanceId = "other", Driver = ProviderDriverKind.Claude };
            var settings = new SettingsViewModel([a,b,other], [a,b,other], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "fixture-secrets")), []);
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, [(Func<LocalUsageSummary>)(() => new(0,0,0))]);
            var first = new TaskCompletionSource<AccountUsageReading>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource<AccountUsageReading>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requested = new System.Collections.Concurrent.ConcurrentQueue<string>();
            Func<ProviderInstanceInfo, CancellationToken, Task<AccountUsageReading>> read = (provider, _) =>
            {
                requested.Enqueue(provider.InstanceId);
                if (requested.Count == 4 && provider.InstanceId == "route-b")
                {
                    var frozenAt = new DateTimeOffset(2026, 9, 3, 12, 0, 0, TimeSpan.Zero);
                    return Task.FromResult(new AccountUsageReading(AccountUsageReadStatus.Ready, frozenAt, "•••@second.invalid",
                        [new(AccountUsageWindowKind.Primary, 40, 300, frozenAt.AddHours(2)),
                         new(AccountUsageWindowKind.Secondary, 62, 300, frozenAt.AddHours(2)),
                         new(AccountUsageWindowKind.Individual, 20, 300, frozenAt.AddHours(2))]));
                }
                return provider.InstanceId == "route-a" ? first.Task : second.Task;
            };
            typeof(SettingsViewModel).GetMethod("BindAccountUsageFixture", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, [read]);
            settings.OpenPage("Usage");
            var window = new SettingsWindow { DataContext = settings, Width = 920, Height = 800 };
            owner = window;
            window.Show();
            Pump(240);
            T Visible<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
                .Single(control => control.Name == name && control.IsEffectivelyVisible);
            var refresh = Visible<Button>("RefreshAccountUsageButton");
            Require(requested.IsEmpty && !refresh.IsEnabled, "opening Settings > Usage does not access any account");
            Visible<ComboBox>("AccountUsageProviderPicker").SelectedItem = settings.AccountUsageProviders.Single(x => x.InstanceId == "route-a");
            Pump(100);
            Require(settings.SelectedAccountUsageProvider?.InstanceId == "route-a" && refresh.IsEnabled,
                $"selection is wired bidirectionally (selected {settings.SelectedAccountUsageProvider?.InstanceId}, enabled {refresh.IsEnabled}, status {settings.AccountUsageStatus})");
            ActivateRead();
            for (var i = 0; requested.IsEmpty && i < 20; i++) Pump(20);
            Require(requested.SequenceEqual(["route-a"]) && settings.AccountUsageBusy,
                $"click reads only the chosen Codex registration (reads {string.Join(',', requested)}, busy {settings.AccountUsageBusy}, status {settings.AccountUsageStatus}, focus {refresh.IsFocused}, bounds {refresh.Bounds})");
            Visible<ComboBox>("AccountUsageProviderPicker").SelectedItem = settings.AccountUsageProviders.Single(x => x.InstanceId == "route-b");
            Pump(100);
            ActivateRead();
            for (var i = 0; requested.Count < 2 && i < 20; i++) Pump(20);
            var at = DateTimeOffset.UtcNow;
            second.SetResult(new(AccountUsageReadStatus.Ready, at, "•••@second.invalid",
                [new(AccountUsageWindowKind.Primary, 0, 300, at.AddHours(2)),
                 new(AccountUsageWindowKind.Secondary, null, null, null),
                 new(AccountUsageWindowKind.Individual, 12.5m, null, at.AddMinutes(-1))]));
            for (var i = 0; settings.AccountUsageBusy && i < 20; i++) Pump(20);
            first.SetResult(new(AccountUsageReadStatus.Ready, at, "•••@first.invalid",
                [new(AccountUsageWindowKind.Primary, 88, null, null)]));
            Pump(150);
            var status = Visible<TextBlock>("AccountUsageStatus");
            Require(requested.SequenceEqual(["route-a","route-b"]) && status.Text is { } text &&
                text.Contains("second.invalid", StringComparison.Ordinal) && !text.Contains("first.invalid", StringComparison.Ordinal),
                "a cancelled older account read cannot overwrite the newer one");
            Require(settings.AccountUsageRows.Count == 3 && settings.AccountUsageRows[0].Value.Contains("0%", StringComparison.Ordinal) &&
                !settings.AccountUsageRows[1].Value.Contains('%'),
                "the actual settings panel distinguishes reported zero from unknown");
            Require(settings.AccountUsageRows[2].Value.Contains("12,5%", StringComparison.Ordinal) &&
                window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == settings.AccountUsageRows[2].Value),
                "Settings > Usage follows the system decimal separator in system language mode");
            SetLanguage("English");
            ActivateRead();
            for (var i = 0; settings.AccountUsageBusy && i < 20; i++) Pump(20);
            Require(settings.AccountUsageRows.Count == 3 && settings.AccountUsageRows[2].Value == "12.5% remaining" &&
                window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "12.5% remaining"),
                "explicit English quota formatting stays English when the operating-system decimal separator is a comma");
            Require(settings.AccountUsageRows[0].Detail.Contains("40% of window time left at refresh (Usage is below pace)", StringComparison.Ordinal) &&
                window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == settings.AccountUsageRows[0].Detail) &&
                !settings.AccountUsageRows[1].Detail.Contains("pace", StringComparison.Ordinal) &&
                !settings.AccountUsageRows[2].Detail.Contains("pace", StringComparison.Ordinal),
                "an observed five-hour window with two hours left shows 40%, without extrapolating missing or expired windows");
            const string missingReset = "No verified reset time reported";
            Require(settings.AccountUsageRows[0].Detail.Contains("Resets at", StringComparison.Ordinal) &&
                settings.AccountUsageRows[1].Detail.EndsWith(missingReset, StringComparison.Ordinal) &&
                settings.AccountUsageRows[2].Detail.EndsWith(missingReset, StringComparison.Ordinal),
                "future reset is displayed, whereas unavailable and already-passed resets are not presented as valid");
            ActivateRead();
            for (var i = 0; settings.AccountUsageBusy && i < 20; i++) Pump(20);
            foreach (var (index, expectedPace) in new[] { (0, "below pace"), (1, "on pace"), (2, "ahead of pace") })
            {
                var row = settings.AccountUsageRows[index];
                Require(row.Detail.Contains($"40% of window time left at refresh (Usage is {expectedPace})",
                    StringComparison.Ordinal) &&
                    window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == row.Detail),
                    $"verified five-hour window pace: {expectedPace}");
            }
            Visible<ComboBox>("AccountUsageProviderPicker").SelectedItem = settings.AccountUsageProviders.Single(x => x.InstanceId == "other");
            Pump(80);
            Require(!refresh.IsEnabled && settings.AccountUsageRows.Count == 0 && requested.Count == 4,
                "unsupported providers are visible but no call is sent and no old balance leaks");
            void ActivateRead()
            {
                // Settings scrolls its page content; focus the actual rendered
                // button and use its keyboard activation rather than a point
                // offscreen during page-transition layout.
                refresh.BringIntoView();
                Pump(140);
                Require(refresh.Focus(NavigationMethod.Tab), "account read button accepts keyboard focus");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(80);
            }
            settings.OpenPage("General");
            Pump(70);
            Require(settings.AccountUsageRows.Count == 0, "leaving the page does not retain account windows");
        }
        finally
        {
            owner?.Close();
            CultureInfo.CurrentCulture = previousCulture;
            SetLanguage(previousLanguage);
            root.Delete(recursive: true);
        }
        Console.WriteLine("Account usage settings: selected account / stale response / unknown vs zero / reset visibility / pace / locale decimal.");
    }
}
