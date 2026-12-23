using System.Reflection;
using System.Globalization;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLocalUsageIntervalOwnership()
    {
        var root = Directory.CreateTempSubdirectory("libercode-local-usage-interval-owner-");
        Window? owner = null;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var completed = new ManualResetEventSlim();
        try
        {
            var settings = new SettingsViewModel([], [], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "fixture-secrets")), []);
            var bindWeekly = typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var bindHourly = typeof(SettingsViewModel).GetMethod("BindLocalHourlyUsageReader", BindingFlags.Instance | BindingFlags.NonPublic)!;
            bindWeekly.Invoke(settings, [(Func<LocalUsageSummary>)(() => new(2, 2, 90_000))]);
            bindHourly.Invoke(settings, [(Func<LocalUsageSummary>)(() =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("synthetic read release");
                completed.Set();
                return new(3, 3, 6_000);
            })]);
            settings.OpenPage("Usage");
            owner = new SettingsWindow { DataContext = settings, Width = 920, Height = 800 };
            owner.Show();
            bool Duration(string dot, string comma) => owner.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.IsEffectivelyVisible && block.Text is { } text &&
                    (text.Contains(dot, StringComparison.Ordinal) || text.Contains(comma, StringComparison.Ordinal)));
            void WaitFor(Func<bool> predicate, string message)
            {
                for (var i = 0; i < 100 && !predicate(); i++) Pump(30);
                Require(predicate(), message);
            }
            WaitFor(() => Duration("90.000", "90,000"), "mounted existing weekly data");
            var picker = owner.GetVisualDescendants().OfType<ComboBox>().Single(control => control.IsEffectivelyVisible &&
                control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
            picker.SelectedIndex = 1;
            WaitFor(() => entered.IsSet, "hourly reader started but remains unresolved");
            Require(!Duration("90.000", "90,000"), "previous interval data is cleared before another interval resolves");
            // New workspace binding while the older hourly result is blocked; the
            // old hourly delegate is detached and must not populate the new owner.
            bindWeekly.Invoke(settings, [(Func<LocalUsageSummary>)(() => new(1, 1, 70_000))]);
            picker.SelectedIndex = 0;
            WaitFor(() => Duration("70.000", "70,000"), "new workspace weekly data owns the current view");
            release.Set();
            WaitFor(() => completed.IsSet, "old hourly delegate completed");
            Pump(180);
            Require(Duration("70.000", "70,000") && !Duration("6.000", "6,000") && !Duration("90.000", "90,000"),
                "late old workspace/interval result never replaces current selected data");
            picker.SelectedIndex = 1;
            Pump(100);
            Require(!Duration("70.000", "70,000") && !Duration("6.000", "6,000"),
                "unbound hourly reader never substitutes weekly or another workspace data");
            Console.WriteLine("native local usage interval ownership accepted: late old hourly result, workspace rebind and missing hourly reader cannot populate selected range");
        }
        finally
        {
            release.Set();
            owner?.Close();
            if (entered.IsSet) completed.Wait(TimeSpan.FromSeconds(2));
            root.Delete(recursive: true);
        }
    }


    internal static void NativeLocalUsageCloseReopen()
    {
        var root = Directory.CreateTempSubdirectory("libercode-local-usage-window-owner-");
        var database = Path.Combine(root.FullName, "fixture.db");
        Window? owner = null;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var completed = new ManualResetEventSlim();
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var thread = store.CreateThread("fixture", "Fixture", "Window ownership", model);
            var firstClock = DateTimeOffset.Parse("2026-08-11T12:37:42.123Z", CultureInfo.InvariantCulture).ToUniversalTime();
            var nextClock = firstClock.AddDays(2);
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                db.Open();
                Insert(firstClock.AddHours(-12), 6_000);
                Insert(nextClock.AddHours(-12), 8_000);
                Insert(DateTimeOffset.UtcNow.AddHours(-1), 90_000);
                void Insert(DateTimeOffset at, long ms)
                {
                    using var command = db.CreateCommand();
                    command.CommandText = "INSERT INTO events(thread_id,event_type,occurred_at,payload_json) VALUES ($thread,'turn.completed',$at,$body);";
                    command.Parameters.AddWithValue("$thread", thread.ThreadId);
                    command.Parameters.AddWithValue("$at", at.ToString("O", CultureInfo.InvariantCulture));
                    command.Parameters.AddWithValue("$body", System.Text.Json.JsonSerializer.Serialize(new { execution = new { started = true }, workLog = new { durationMilliseconds = ms } }));
                    Require(command.ExecuteNonQuery() == 1, "synthetic local window event inserted");
                }
            }
            var settings = new SettingsViewModel([], [], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "fixture-secrets")), []);
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, [(Func<LocalUsageSummary>)store.ReadLocalUsage]);
            var readCount = 0;
            typeof(SettingsViewModel).GetMethod("BindLocalHourlyUsageReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, [(Func<LocalUsageSummary>)(() =>
                {
                    if (Interlocked.Increment(ref readCount) == 1)
                    {
                        entered.Set();
                        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("synthetic old window release");
                        var old = store.ReadLocalUsageLast24Hours(firstClock);
                        completed.Set();
                        return old;
                    }
                    return store.ReadLocalUsageLast24Hours(nextClock);
                })]);
            settings.OpenPage("Usage");
            owner = new SettingsWindow { DataContext = settings, Width = 920, Height = 800 };
            owner.Show();
            bool Duration(string dot, string comma) => owner!.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.IsEffectivelyVisible && block.Text is { } text &&
                    (text.Contains(dot, StringComparison.Ordinal) || text.Contains(comma, StringComparison.Ordinal)));
            ComboBox Picker() => owner!.GetVisualDescendants().OfType<ComboBox>().Single(control => control.IsEffectivelyVisible &&
                control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
            void WaitFor(Func<bool> predicate, string message)
            {
                for (var i = 0; i < 100 && !predicate(); i++) Pump(30);
                Require(predicate(), message);
            }
            WaitFor(() => Duration("90.000", "90,000"), "initial actual weekly data is visible");
            Picker().SelectedIndex = 1;
            WaitFor(() => entered.IsSet, "old hourly workspace read is delayed");
            owner.Close();
            owner = new SettingsWindow { DataContext = settings, Width = 920, Height = 800 };
            owner.Show();
            Require(Picker().SelectedIndex == 1, "the actual reopened Usage window preserves the selected 24h range");
            WaitFor(() => Duration("8.000", "8,000"), "reopening same viewmodel performs a fresh exact local 24h query");
            Require(Volatile.Read(ref readCount) == 2, "exactly one fresh hourly request after reopening");
            release.Set();
            WaitFor(() => completed.IsSet, "late prior-window query returned its actual old result");
            Pump(180);
            Require(Duration("8.000", "8,000") && !Duration("6.000", "6,000") && Volatile.Read(ref readCount) == 2,
                "a late closed-window result never replaces the fresh result from the reopened window");
            Console.WriteLine("native local usage close reopen accepted: selected 24h retained, one fresh exact SQLite query, prior window result suppressed");
        }
        finally
        {
            release.Set();
            owner?.Close();
            if (entered.IsSet) completed.Wait(TimeSpan.FromSeconds(2));
            SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }
}
