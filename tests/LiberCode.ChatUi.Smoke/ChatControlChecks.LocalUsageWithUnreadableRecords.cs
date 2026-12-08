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
    internal static void LocalUsageWithUnreadableRecords()
    {
        var root = Directory.CreateTempSubdirectory("libercode-local-usage-corrupt-event-");
        var database = Path.Combine(root.FullName, "fixture.db");
        Window? owner = null;
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var thread = store.CreateThread("fixture", "Fixture", "Partial local usage", model);
            store.AppendTurn(thread.ThreadId, "recorded", "response", model,
                execution: new(model, null, null), workLog: new("", 1250, [], "response"));

            using (var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                raw.Open();
                using var insert = raw.CreateCommand();
                insert.CommandText = "INSERT INTO events(thread_id, event_type, occurred_at, payload_json) VALUES ($thread, 'turn.completed', $now, '{');";
                insert.Parameters.AddWithValue("$thread", thread.ThreadId);
                insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.AddSeconds(-20).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                Require(insert.ExecuteNonQuery() == 1, "one malformed local event exists in the test interval");
            }

            var settings = new SettingsViewModel([], [], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "fixture-secrets")), []);
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, [(Func<LocalUsageSummary>)store.ReadLocalUsage]);
            settings.OpenPage("Usage");
            owner = new SettingsWindow { DataContext = settings, Width = 920, Height = 800 };
            owner.Show();

            bool VisibleText(Func<string, bool> matches) => owner.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.IsEffectivelyVisible && block.Text is { } content && matches(content));
            static bool ReadsPartial(string text) => text.Contains("1 unreadable records skipped", StringComparison.Ordinal) ||
                text.Contains("跳过 1 条无法读取的记录", StringComparison.Ordinal);
            for (var i = 0; i < 60 && !VisibleText(ReadsPartial); i++) Pump(40);
            Require(VisibleText(ReadsPartial), "the real usage page reports its partial local read");
            Require(VisibleText(text => text.Contains("1.250", StringComparison.Ordinal) || text.Contains("1,250", StringComparison.Ordinal)),
                "the real usage page still displays valid saved elapsed time");
            Console.WriteLine("Local usage: a bad SQLite event is disclosed without hiding valid data or loading account usage.");
        }
        finally
        {
            owner?.Close();
            SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }
}
