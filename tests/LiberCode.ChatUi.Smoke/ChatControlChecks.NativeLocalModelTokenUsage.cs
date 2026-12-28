using System.Collections;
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
    internal static void NativeLocalModelTokenUsage()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string tokenLabel = "本机记录的模型 Token";
        var directory = Directory.CreateTempSubdirectory("lc-local-model-token-fixture-");
        var database = Path.Combine(directory.FullName, "fixture.db");
        SettingsWindow? window = null;
        try
        {
            var codex = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "orbit-1", "");
            var claude = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "orbit-1", "");
            var oldClaude = claude with { ModelId = "orbit-2" };
            var clock = DateTimeOffset.UtcNow;
            var recent = clock.AddHours(-2);
            using var store = new SqliteOrchestrationEngine(database);
            var thread = store.CreateThread("fixture", "Fixture", "Local measured tokens", codex);
            var entries = new List<ChatTurnRecord>();

            CodexTurnUsage Codex(long? input, long? output, long? cache = null, long? write = null,
                bool completed = true, bool subagents = false) => new(new(input, cache, output, 0, write),
                    new(777_777, 111_111, 888_888, 222_222), new(999_999, 333_333, 666_666, 111_111),
                    200_000, completed, subagents);
            ClaudeTurnUsage Claude(long input, long output, long? cache = null, long? write = null,
                ClaudeUsageStatus status = ClaudeUsageStatus.Complete, bool subagents = false) =>
                new(status, subagents, input, cache, write, output, 0);
            ChatTurnRecord Append(ModelSelection selection, CodexTurnUsage? codexUsage = null,
                ClaudeTurnUsage? claudeUsage = null, bool confirmed = true, bool wake = false, string? scope = null)
            {
                var execution = new TurnExecutionInfo(selection, null, null, SessionScope: scope ?? new string('A', 64),
                    SessionId: "fixture-native", Status: ThreadStatus.Completed, IsAgentWake: wake,
                    NativeSessionConfirmed: confirmed, CodexUsage: codexUsage, ClaudeUsage: claudeUsage);
                var row = store.AppendTurn(thread.ThreadId, "fixture prompt", "fixture reply", selection,
                    execution: execution, workLog: new("", 1000, [], "fixture reply"));
                entries.Add(row);
                return row;
            }

            var first = Append(codex, Codex(100, 20, 25));
            Append(codex, Codex(0, 0, 0, 0));
            Append(claude, claudeUsage: Claude(80, 12, 0));
            var earlier = Append(oldClaude, claudeUsage: Claude(40, 6, write: 10));
            var overflowModel = codex with { ModelId = "wide-counter" };
            Append(overflowModel, Codex(long.MaxValue, 0));
            Append(overflowModel, Codex(long.MaxValue, 0));
            Append(codex with { ModelId = "partial" }, Codex(901, 902, completed: false));
            Append(codex with { ModelId = "subagents" }, Codex(903, 904, subagents: true));
            Append(codex with { ModelId = "unconfirmed" }, Codex(905, 906), confirmed: false);
            Append(codex with { ModelId = "wake" }, Codex(907, 908), wake: true);
            Append(codex with { ModelId = "invalid-scope" }, Codex(921, 922), scope: " ");
            Append(codex with { ModelId = "fake\u2028row" }, Codex(927, 928));
            Append(codex with { ModelId = "missing" }, Codex(null, 909));
            Append(codex with { ModelId = "cache-too-large" }, Codex(10, 910, 11));
            Append(claude with { ModelId = "invalid-cache-combined" }, claudeUsage: Claude(50, 911, 40, 20));
            Append(claude with { ModelId = "partial-claude" }, claudeUsage: Claude(912, 913, status: ClaudeUsageStatus.Partial));
            Append(claude with { ModelId = "unknown" });
            var duplicate = Append(codex with { ModelId = "duplicate-event" }, Codex(914, 915));
            var duplicateKey = Append(codex with { ModelId = "duplicate-key" }, Codex(33, 916));
            var malformedNumeric = Append(codex with { ModelId = "malformed-number" }, Codex(923, 924));
            var inherited = Append(codex with { ModelId = "inherited" }, Codex(917, 918));
            var malformedId = Append(codex with { ModelId = "malformed-id" }, Codex(925, 926));
            var future = Append(codex with { ModelId = "future" }, Codex(919, 920));
            // Forking must never add an observed counter for inherited source.
            var fork = store.ForkThread(thread.ThreadId, "Inherited source", first.TurnId);
            Require(fork.ThreadId != thread.ThreadId, "real fork has distinct owner");
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            raw.Open();
            Change("UPDATE events SET occurred_at = $at WHERE thread_id=$thread AND event_type='turn.completed';",
                ("$at", Stamp(recent)), ("$thread", thread.ThreadId));
            Change("UPDATE events SET occurred_at = $at WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$at", Stamp(clock.AddDays(-2))), ("$thread", thread.ThreadId), ("$turn", earlier.TurnId));
            Change("UPDATE events SET occurred_at = $at WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$at", Stamp(clock.AddHours(2))), ("$thread", thread.ThreadId), ("$turn", future.TurnId));
            Change("INSERT INTO events(thread_id,event_type,occurred_at,payload_json) SELECT thread_id,event_type,occurred_at,payload_json FROM events WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$thread", thread.ThreadId), ("$turn", duplicate.TurnId));
            Require(Change("UPDATE events SET payload_json=replace(payload_json,'\"input\":33','\"input\":33,\"input\":99') WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$thread", thread.ThreadId), ("$turn", duplicateKey.TurnId)) == 1,
                "exact synthetic duplicate counter event modified");
            Require(Change("UPDATE events SET payload_json=json_set(payload_json,'$.execution.codexUsage.observedTurn.input','923') WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$thread", thread.ThreadId), ("$turn", malformedNumeric.TurnId)) == 1,
                "exact synthetic counter changed to a numeric string");
            Require(Change("UPDATE events SET payload_json=json_set(payload_json,'$.turnId',$turn||char(0)||'tail') WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$thread", thread.ThreadId), ("$turn", malformedId.TurnId)) == 1,
                "exact synthetic turn id contains an embedded NUL tail");
            Require(Change("UPDATE events SET payload_json=json_set(payload_json,'$.isInherited',json('true')) WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$thread", thread.ThreadId), ("$turn", inherited.TurnId)) == 1,
                "exact synthetic inherited event marked");

            var original = EventSnapshot();
            using var reopened = new SqliteOrchestrationEngine(database);
            var summary = reopened.ReadLocalUsage();
            var sevenRecords = entries.Count; // Future excluded, duplicate inserted.
            Require(summary.StartedRuns == sevenRecords && summary.TimedRuns == sevenRecords &&
                summary.ProviderMilliseconds == 1000L * sevenRecords &&
                reopened.ReadLocalUsageLast24Hours(clock).StartedRuns == sevenRecords - 1 &&
                EventSnapshot().SequenceEqual(original), "real existing readers settle exact seven-day and 24-hour native records without altering SQLite");
            var settings = new SettingsViewModel([], [], new ProviderSetup(directory.FullName),
                new ProviderSecrets(Path.Combine(directory.FullName, "fixture-secrets")), []);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", hidden)!.Invoke(settings, [(Func<LocalUsageSummary>)reopened.ReadLocalUsage]);
            typeof(SettingsViewModel).GetMethod("BindLocalHourlyUsageReader", hidden)!.Invoke(settings,
                [(Func<LocalUsageSummary>)(() => reopened.ReadLocalUsageLast24Hours(clock))]);
            settings.OpenPage("Usage");
            window = new SettingsWindow { DataContext = settings, Width = 1000, Height = 950 };
            var mounted = window;
            mounted.Show();
            string Duration(int records) => records.ToString("N3", CultureInfo.CurrentCulture);
            WaitFor(() => mounted.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    block.IsEffectivelyVisible && block.Text?.Contains(Duration(sevenRecords), StringComparison.Ordinal) == true),
                "the actual mounted Usage window presents the existing local duration");
            Console.WriteLine("Native local measured tokens preflight: real persisted Codex and Claude typed observations, seven-day and 24-hour existing run summary, mounted Usage page.");

            string? TokenText() => mounted.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block =>
                block.IsEffectivelyVisible && block.DataContext is SettingRowViewModel row && row.Name == tokenLabel &&
                block.Text is { } value && value == row.Help)?.Text;
            if (TokenText() is null && typeof(LocalUsageSummary).GetProperty("MeasuredTokens") is null)
                Console.WriteLine("Native local measured tokens old outcome: mounted Usage page and local summary expose no observed model token counts.");
            Require(typeof(LocalUsageSummary).GetProperty("MeasuredTokens") is not null &&
                mounted.GetVisualDescendants().Any(control => control is TextBlock { DataContext: SettingRowViewModel row } && row.Name == tokenLabel),
                "native local measured tokens red: real Usage must expose a measured-token summary of persisted observations");

            string Group(string driver, string model, decimal input, decimal output, string read, string write) =>
                $"{driver} · {model}: {input:N0} / {output:N0} · {read} / {write}";
            var wantedCodex = Group("Codex", "orbit-1", 100, 20, "25 (2/2)", "0 (1/2)");
            var wantedClaude = Group("Claude", "orbit-1", 80, 12, "0 (1/1)", "—");
            var wantedEarlier = Group("Claude", "orbit-2", 40, 6, "—", "10 (1/1)");
            var wantedWide = Group("Codex", "wide-counter", (decimal)long.MaxValue * 2, 0, "—", "—");
            bool HasGroups(bool includeEarlier)
            {
                var text = TokenText();
                return text is not null && text.Contains(wantedCodex, StringComparison.Ordinal) &&
                    text.Contains(wantedClaude, StringComparison.Ordinal) &&
                    text.Contains(wantedWide, StringComparison.Ordinal) &&
                    text.Contains(wantedEarlier, StringComparison.Ordinal) == includeEarlier &&
                    new[] { "partial", "subagents", "unconfirmed", "wake", "missing", "cache-too-large",
                        "invalid-cache-combined", "partial-claude", "unknown", "duplicate-event", "duplicate-key",
                        "inherited", "future", "invalid-scope", "malformed-number", "malformed-id" }.All(label =>
                            !text.Contains(" · " + label + ":", StringComparison.Ordinal));
            }
            WaitFor(() => HasGroups(true), "mount exact full native model groups including explicit zero and unknown caches");
            AssertModels(reopened.ReadLocalUsage(), true);
            var picker = mounted.GetVisualDescendants().OfType<ComboBox>().Single(control =>
                control.IsEffectivelyVisible && control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
            Require(picker.SelectedIndex == 0, "seven days is the existing default");
            picker.SelectedIndex = 1;
            WaitFor(() => HasGroups(false), "selected 24-hour summary excludes precisely the earlier model");
            AssertModels(reopened.ReadLocalUsageLast24Hours(clock), false);
            picker.SelectedIndex = 0;
            WaitFor(() => HasGroups(true), "returning to seven days restores exact model grouping");
            Require(EventSnapshot().SequenceEqual(original), "both UI intervals and repeated Core reads leave exact durable events unchanged");
            // The production projection refuses an over-budget model roster
            // rather than presenting a partial total. Keep this distinct from
            // the prior unchanged fixture and use only synthetic local rows.
            for (var i = 0; i < 61; i++)
                Require(Change("INSERT INTO events(thread_id,event_type,occurred_at,payload_json) SELECT thread_id,event_type,occurred_at,json_set(payload_json,'$.turnId',$id,'$.execution.selection.modelId',$model) FROM events WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                    ("$thread", thread.ThreadId), ("$turn", first.TurnId), ("$id", $"turn:{Guid.NewGuid():N}"), ("$model", $"cap-{i:D2}")) == 1,
                    "one distinct synthetic model observation for the roster limit");
            var withCap = EventSnapshot();
            var refused = typeof(LocalUsageSummary).GetProperty("MeasuredTokens")!.GetValue(reopened.ReadLocalUsage())!;
            Require(refused.GetType().GetProperty("LimitExceeded")!.GetValue(refused) is true &&
                !((IEnumerable)refused.GetType().GetProperty("Models")!.GetValue(refused)!).Cast<object>().Any() &&
                EventSnapshot().SequenceEqual(withCap), "over-budget model roster yields no partial totals and remains read-only");
            Console.WriteLine("Native local measured token budget: 65 models refuse partial totals, all SQLite records retained.");
            Console.WriteLine("Native local measured tokens accepted: exact provider/model aggregates, no cumulative or cache double count, unavailable not zero, duplicate/partial/inherited/wake exclusions, selected interval and read-only SQLite.");

            void AssertModels(LocalUsageSummary actual, bool includeEarlier)
            {
                static object? Property(object value, string name) => value.GetType().GetProperty(name)?.GetValue(value);
                var measured = Property(actual, "MeasuredTokens")!;
                var models = ((IEnumerable)Property(measured, "Models")!).Cast<object>().Select(row =>
                    ((ProviderDriverKind)Property(row,"Driver")!, (string)Property(row,"ModelId")!, (int)Property(row,"Records")!,
                     (decimal)Property(row,"Input")!, (decimal)Property(row,"Output")!, (decimal)Property(row,"CacheRead")!,
                     (int)Property(row,"CacheReadRecords")!, (decimal)Property(row,"CacheWrite")!, (int)Property(row,"CacheWriteRecords")!)).ToArray();
                (ProviderDriverKind, string, int, decimal, decimal, decimal, int, decimal, int)[] expected =
                [
                    (ProviderDriverKind.Codex, "orbit-1", 2, 100, 20, 25, 2, 0, 1),
                    (ProviderDriverKind.Codex, "wide-counter", 2, (decimal)long.MaxValue * 2, 0, 0, 0, 0, 0),
                    (ProviderDriverKind.Claude, "orbit-1", 1, 80, 12, 0, 1, 0, 0),
                    (ProviderDriverKind.Claude, "orbit-2", 1, 40, 6, 0, 0, 10, 1),
                ];
                Require(Property(measured,"LimitExceeded") is false &&
                    models.SequenceEqual(includeEarlier ? expected : expected[..^1]),
                    "Core reader returns exactly complete model groups and original observed count semantics");
            }
            (long, string, string, string)[] EventSnapshot()
            {
                using var command = raw.CreateCommand();
                command.CommandText = "SELECT sequence,thread_id,occurred_at,payload_json FROM events ORDER BY sequence;";
                using var reader = command.ExecuteReader();
                var events = new List<(long,string,string,string)>();
                while (reader.Read()) events.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
                return events.ToArray();
            }
            int Change(string sql, params (string Name, string Value)[] parameters)
            {
                using var command = raw.CreateCommand();
                command.CommandText = sql;
                foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
                return command.ExecuteNonQuery();
            }
            static string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
        }
        finally
        {
            window?.Close();
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }
}
