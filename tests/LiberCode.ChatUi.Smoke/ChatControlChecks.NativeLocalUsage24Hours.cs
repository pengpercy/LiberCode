using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLocalUsage24Hours()
    {
        var root = Directory.CreateTempSubdirectory("libercode-local-usage-24h-ui-");
        var database = Path.Combine(root.FullName, "fixture.db");
        Window? owner = null;
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var thread = store.CreateThread("fixture", "Fixture", "Local activity", model);
            var now = DateTimeOffset.UtcNow;
            var clock = DateTimeOffset.Parse("2026-08-11T12:37:42.123Z", CultureInfo.InvariantCulture).ToUniversalTime();
            var since = DateTimeOffset.Parse("2026-08-10T12:37:00.000Z", CultureInfo.InvariantCulture).ToUniversalTime();
            var until = DateTimeOffset.Parse("2026-08-11T12:37:00.000Z", CultureInfo.InvariantCulture).ToUniversalTime();
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                db.Open();
                Insert(since.AddTicks(-1), 10_000);
                Insert(since, 1_000);
                Insert(since.AddHours(12), 2_000);
                Insert(until.AddTicks(-1), 3_000);
                Insert(until, 20_000);
                Insert(clock, 30_000);
                Insert(now.AddHours(-2), 40_000);
                Insert(now.AddDays(-2), 50_000);

                void Insert(DateTimeOffset occurredAt, long milliseconds)
                {
                    using var command = db.CreateCommand();
                    command.CommandText = "INSERT INTO events(thread_id,event_type,occurred_at,payload_json) VALUES ($thread,'turn.completed',$at,$body);";
                    command.Parameters.AddWithValue("$thread", thread.ThreadId);
                    command.Parameters.AddWithValue("$at", occurredAt.ToString("O", CultureInfo.InvariantCulture));
                    command.Parameters.AddWithValue("$body", System.Text.Json.JsonSerializer.Serialize(new { execution = new { started = true }, workLog = new { durationMilliseconds = milliseconds } }));
                    Require(command.ExecuteNonQuery() == 1, "one synthetic local usage edge event inserted");
                }
            }
            Require(now.AddDays(-7) > clock, "frozen month is outside current seven-day preflight");
            Require(store.ReadLocalUsage() == new LocalUsageSummary(2, 2, 90_000), "the real native seven-day reader returned its two known rows");
            var settings = new SettingsViewModel([], [], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "fixture-secrets")), []);
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, [(Func<LocalUsageSummary>)store.ReadLocalUsage]);
            var hourly = typeof(SqliteOrchestrationEngine).GetMethod("ReadLocalUsageLast24Hours",
                BindingFlags.Instance | BindingFlags.Public, binder: null, types: [typeof(DateTimeOffset)], modifiers: null);
            var binder = typeof(SettingsViewModel).GetMethod("BindLocalHourlyUsageReader", BindingFlags.Instance | BindingFlags.NonPublic);
            var readCount = 0;
            if (hourly is not null && binder is not null)
                binder.Invoke(settings, [(Func<LocalUsageSummary>)(() =>
                {
                    Interlocked.Increment(ref readCount);
                    return (LocalUsageSummary)hourly.Invoke(store, [clock])!;
                })]);
            settings.OpenPage("Usage");
            owner = new SettingsWindow { DataContext = settings, Width = 920, Height = 800 };
            owner.Show();

            bool VisibleDuration(string dot, string comma) => owner.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.IsEffectivelyVisible && block.Text is { } text &&
                    (text.Contains(dot, StringComparison.Ordinal) || text.Contains(comma, StringComparison.Ordinal)));
            void AwaitDuration(string dot, string comma)
            {
                for (var i = 0; i < 60 && !VisibleDuration(dot, comma); i++) Pump(40);
                Require(VisibleDuration(dot, comma), "the actual mounted usage page displays the exact selected local duration");
            }
            AwaitDuration("90.000", "90,000");
            Console.WriteLine("native local usage 24h UI preflight: actual mounted Settings Usage page shows existing 7d 90000ms, no provider routing");
            var picker = owner.GetVisualDescendants().OfType<ComboBox>()
                .SingleOrDefault(control => control.IsEffectivelyVisible &&
                    control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
            if (picker is null)
                Console.WriteLine("native local usage 24h UI old outcome: real mounted Settings Usage page has no local interval selector");
            Require(picker is not null, "native local usage 24h UI red: mounted Usage settings must expose the local 24-hour interval selector");
            Require(picker!.ItemCount == 2 && picker.SelectedIndex == 0, "the existing seven-day view is the default and 24h is an explicit alternative");
            picker.SelectedIndex = 1;
            AwaitDuration("6.000", "6,000");
            Require(Volatile.Read(ref readCount) == 1, "selecting 24h invokes precisely the local fixed-clock SQLite reader");
            Require(!VisibleDuration("90.000", "90,000"), "7d duration is not mislabeled as 24h");
            picker.SelectedIndex = 0;
            AwaitDuration("90.000", "90,000");
            Require(!VisibleDuration("6.000", "6,000") && Volatile.Read(ref readCount) == 1,
                "switching back restores real seven-day data without a second hourly request");
            Console.WriteLine("native local usage 24h UI accepted: mounted selector switches between real 7d and minute-aligned 24h read-only local data");
        }
        finally
        {
            owner?.Close();
            SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }
}
