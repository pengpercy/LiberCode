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
    // Frozen usageFormat.test.ts:26, local explicitly inspected typed
    // candidates only. No claim about SQL-filtered or external usage records.
    internal static void NativeLocalTokenInvalidWarning()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string tokenLabel = "本机记录的模型 Token", estimateLabel = "本机手动费率参考估算";
        const string rateKey = "desktop.usage.local-model-rates.v1";
        const string rates = """{"revision":"11111111111111111111111111111111","rates":[{"model":"fixture-claude","input":2,"output":8,"cacheRead":0,"cacheWrite":0}]}""";
        var directory = Directory.CreateTempSubdirectory("lc-local-token-invalid-warning-");
        var database = Path.Combine(directory.FullName, "fixture.sqlite");
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:fixture", directory.CreateSubdirectory("checkout").FullName);
            store.WriteSetting(rateKey, rates);
            var codex = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "fixture-codex", "");
            var claude = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "fixture-claude", "");
            var thread = store.CreateThread("fixture", "Fixture", "Local token quality", codex);
            var clock = DateTimeOffset.UtcNow;
            var recent = clock.AddHours(-2);
            var earlier = clock.AddDays(-2);
            var outside = clock.AddDays(-20);
            var invalid = new List<(ChatTurnRecord Turn, DateTimeOffset At)>();
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            raw.Open();

            ChatTurnRecord Append(ModelSelection selection, DateTimeOffset at, long input, long output, long? read, long? write,
                bool partial = false, bool wake = false, bool subagent = false, bool confirmed = true, string session = "fixture-native")
            {
                var exec = new TurnExecutionInfo(selection, null, null, SessionScope: new string('A', 64),
                    SessionId: session, Status: ThreadStatus.Completed, IsAgentWake: wake, NativeSessionConfirmed: confirmed,
                    CodexUsage: selection.Driver == ProviderDriverKind.Codex ? new(new(input, read, output, 0, write),
                        new(999, 0, 999, 0), new(9999, 0, 9999, 0), 200000, !partial, subagent) : null,
                    ClaudeUsage: selection.Driver == ProviderDriverKind.Claude ? new(partial ? ClaudeUsageStatus.Partial : ClaudeUsageStatus.Complete,
                        subagent, input, read, write, output, 0) : null);
                var row = store.AppendTurn(thread.ThreadId, "Local fixture prompt", "Local fixture reply", selection,
                    execution: exec, workLog: new("", 1000, [], "fixture reply"));
                Stamp(row, at);
                return row;
            }
            void Stamp(ChatTurnRecord row, DateTimeOffset at)
            {
                Require(Change("UPDATE events SET occurred_at=$at WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                    ("$at", at.ToString("O", CultureInfo.InvariantCulture)), ("$thread", thread.ThreadId), ("$turn", row.TurnId)) == 1,
                    "exact fixture completion timestamp");
            }
            int Change(string sql, params (string Name, string Value)[] args)
            {
                using var command = raw.CreateCommand();
                command.CommandText = sql;
                foreach (var arg in args) command.Parameters.AddWithValue(arg.Name, arg.Value);
                return command.ExecuteNonQuery();
            }
            string[] Snapshot()
            {
                using var command = raw.CreateCommand();
                command.CommandText = "SELECT sequence || '|' || thread_id || '|' || occurred_at || '|' || payload_json FROM events ORDER BY sequence;";
                using var reader = command.ExecuteReader();
                var result = new List<string>();
                while (reader.Read()) result.Add(reader.GetString(0));
                return result.ToArray();
            }

            var goodCodex = Append(codex, recent, 100, 20, 25, 0);
            var goodClaude = Append(claude, recent, 80, 12, 0, 0);
            var badCodex = Append(codex with { ModelId = "invalid-codex" }, recent, 42, 5, 0, 0);
            invalid.Add((badCodex, recent));
            Require(Change("UPDATE events SET payload_json=json_set(payload_json,'$.execution.codexUsage.observedTurn.input','42') WHERE event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$turn", badCodex.TurnId)) == 1, "real typed Codex candidate has numeric-string input, not a measured number");
            for (var i = 0; i < 11; i++)
            {
                var at = i < 6 ? recent : earlier;
                var bad = Append(claude with { ModelId = "invalid-claude" }, at, 50, 5, 40, 20);
                invalid.Add((bad, at));
                if (i == 9)
                    Require(Change("UPDATE events SET payload_json=json_remove(payload_json,'$.execution.claudeUsage.inputTokens') WHERE event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                        ("$turn", bad.TurnId)) == 1, "one typed candidate has missing required input; others overlap cache counts or have invalid session");
                if (i == 10)
                    Require(Change("UPDATE events SET payload_json=json_set(payload_json,'$.execution.sessionId','bad session') WHERE event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                        ("$turn", bad.TurnId)) == 1, "one typed candidate has exact invalid native session identity");
            }
            // These are filtered by the existing SQL before inspection and
            // must not be included in the new explicit rejected count.
            Append(codex with { ModelId = "excluded-partial" }, recent, 1, 2, 0, 0, partial: true);
            Append(claude with { ModelId = "excluded-subagent" }, recent, 3, 4, 0, 0, subagent: true);
            Append(codex with { ModelId = "excluded-wake" }, recent, 5, 6, 0, 0, wake: true);
            Append(codex with { ModelId = "excluded-unconfirmed" }, recent, 7, 8, 0, 0, confirmed: false);
            var duplicate = Append(claude with { ModelId = "excluded-duplicate" }, recent, 9, 10, 0, 0);
            Require(Change("INSERT INTO events(thread_id,event_type,occurred_at,payload_json) SELECT thread_id,event_type,occurred_at,payload_json FROM events WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                ("$thread", thread.ThreadId), ("$turn", duplicate.TurnId)) == 1, "exact duplicate turn id excluded by SQL, not counted as a rejected inspected row");
            Append(claude with { ModelId = "outside-future" }, clock.AddHours(2), 50, 5, 40, 20);

            var initial = Snapshot();
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var baseline = observer.ReadLocalUsage();
            AssertValid(baseline, false);
            Require(baseline.MalformedEvents == 0 && baseline.StartedRuns == 20 &&
                observer.ReadSetting(rateKey) == rates && Snapshot().SequenceEqual(initial),
                "twenty real started local rows, valid native groups and manual reference, no malformed JSON or mutation");
            // Mount ordinary native settings with an actual initialized,
            // closed scheduled editor owner. Do not materialize malformed
            // fixture transcripts in the main conversation view.
            var settings = new SettingsViewModel([], [], new ProviderSetup(directory.FullName),
                new ProviderSecrets(Path.Combine(directory.FullName, "fixture-secrets")), []);
            var scheduled = new ScheduledTasksPageViewModel(
                () => throw new InvalidOperationException("Usage fixture must not read scheduling storage."),
                () => [], () => [], _ => [],
                _ => throw new InvalidOperationException("Usage fixture must not run a schedule."),
                _ => throw new InvalidOperationException("Usage fixture must not navigate a schedule."),
                _ => false);
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(settings, scheduled);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            Bind();
            var window = new SettingsWindow { Width = 1120, Height = 950, DataContext = settings };
            window.Show(); window.Activate();
            try
            {
                settings.OpenPage("Usage");
                WaitFor(() => window.IsActive && settings.SelectedPage?.Name == "Usage" &&
                    VisibleText(tokenLabel).Contains("fixture-codex", StringComparison.Ordinal) &&
                    VisibleText(tokenLabel).Contains("fixture-claude", StringComparison.Ordinal) &&
                    VisibleText(estimateLabel).Contains("USD 0.000256", StringComparison.Ordinal),
                    "actual native Usage shows existing exact valid observed groups and manual estimate");
                Require(!scheduled.EditorOpen && window.FindControl<Grid>("ScheduledEditorOverlay") is { IsEffectivelyVisible: false } &&
                    observer.ReadSetting("providers.configured") == "[]" && invalid.Count == 12 &&
                    Snapshot().SequenceEqual(initial) && observer.ReadSetting(rateKey) == rates,
                    "one Codex and eleven Claude invalid typed candidate rows exist in same read-only local source; no provider/account");
                Console.WriteLine("Native local token invalid warning preflight: actual local 1 Codex + 11 Claude invalid typed observations, valid groups and manual reference unchanged, mounted Usage.");
                var property = typeof(LocalUsageSummary).GetProperty("RejectedMeasuredTokenRows");
                if (property is null && !Warning(12))
                    Console.WriteLine("Native local token invalid warning old outcome: valid groups are visible but inspected invalid typed records have no combined count warning.");
                Require(property is not null && Count(baseline) == 12 && Warning(12),
                    "native local token invalid warning red: twelve inspected invalid typed candidates must produce one honest combined warning");
                Require(VisibleText(tokenLabel).Split('\n').Count(line => IsWarning(line)) == 1,
                    "one combined warning rather than per-provider or per-record warning spam");
                AssertValid(baseline, false);
                Require(Snapshot().SequenceEqual(initial), "warning projection does not change original persistence");
                Console.WriteLine("Native local token invalid warning vector: exact combined 12 warning, valid groups, chart and manual reference unchanged, SQL exclusions not counted.");

                var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(control => control.IsEffectivelyVisible &&
                    control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
                Require(picker.SelectedIndex == 0, "actual default seven-day choice");
                picker.SelectedIndex = 1;
                WaitFor(() => Warning(7) && !Warning(12), "actual 24h selector recomputes only seven recent rejected inspected candidates");
                var hourly = observer.ReadLocalUsageLast24Hours(clock);
                Require(Count(hourly) == 7 && hourly.MalformedEvents == 0, "exact left/right interval count independent of malformed JSON events");
                AssertValid(hourly, true);
                picker.SelectedIndex = 0;
                WaitFor(() => Warning(12) && !Warning(7), "returning to seven days restores exact combined warning");
                Require(Snapshot().SequenceEqual(initial) && observer.ReadSetting(rateKey) == rates,
                    "UI interval changes and reads preserve exact stored rows and rates");

                // With no valid observation, retain the rejected observation
                // warning without inventing a group, zero chart or estimate.
                Stamp(goodCodex, outside); Stamp(goodClaude, outside);
                var invalidOnly = Snapshot();
                Bind();
                WaitFor(() => Warning(12) && !VisibleText(tokenLabel).Contains("fixture-codex", StringComparison.Ordinal) &&
                    !VisibleText(tokenLabel).Contains("fixture-claude", StringComparison.Ordinal) &&
                    (VisibleText(tokenLabel).Contains("No complete local token observations", StringComparison.Ordinal) ||
                    VisibleText(tokenLabel).Contains("没有完整的本机 Token 观测", StringComparison.Ordinal)),
                    "actual invalid-only local interval retains warning but no complete-observation claim");
                var noValid = observer.ReadLocalUsage();
                Require(Count(noValid) == 12 && noValid.MeasuredTokens is null && noValid.ReferenceCosts is null &&
                    Snapshot().SequenceEqual(invalidOnly), "invalid-only event set has no measured or price projection, no write");
                Stamp(goodCodex, recent); Stamp(goodClaude, recent);
                foreach (var row in invalid) Stamp(row.Turn, outside);
                var validOnly = Snapshot();
                Bind();
                WaitFor(() => !IsWarning(VisibleText(tokenLabel)) && VisibleText(tokenLabel).Contains("fixture-codex", StringComparison.Ordinal) &&
                    VisibleText(tokenLabel).Contains("fixture-claude", StringComparison.Ordinal) &&
                    VisibleText(estimateLabel).Contains("USD 0.000256", StringComparison.Ordinal),
                    "fresh clean measured interval clears old warning while retaining actual valid observations and reference");
                Require(Count(observer.ReadLocalUsage()) == 0 && Snapshot().SequenceEqual(validOnly),
                    "zero rejected value has no warning and no changed valid counts");
                AssertValid(observer.ReadLocalUsage(), false);
                foreach (var row in invalid) Stamp(row.Turn, row.At);
                Require(Snapshot().SequenceEqual(initial), "fixture restores all exact event bytes and timestamps");

                // An incomplete bounded scan cannot publish its provisional
                // rejected count. Distinct model cap already refuses totals.
                for (var i = 0; i < 63; i++)
                    Require(Change("INSERT INTO events(thread_id,event_type,occurred_at,payload_json) SELECT thread_id,event_type,occurred_at,json_set(payload_json,'$.turnId',$id,'$.execution.selection.modelId',$model) FROM events WHERE event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;",
                        ("$turn", goodCodex.TurnId), ("$id", $"turn:{Guid.NewGuid():N}"), ("$model", $"cap-{i:D2}")) == 1,
                        "exact synthetic extra model reaches original roster bound");
                var cappedRows = Snapshot();
                var capped = observer.ReadLocalUsage();
                Require(capped.MeasuredTokens is { LimitExceeded: true, Models.Count: 0, Chart: null } &&
                    Count(capped) == 0 && capped.ReferenceCosts?.Status == LocalReferenceCostStatus.ObservationLimit &&
                    Snapshot().SequenceEqual(cappedRows), "bounded rejected count is suppressed when scan cannot complete; prior no-partial totals policy preserved");
                Console.WriteLine("Native local token invalid warning controls: exact 24h seven, invalid-only no zero/price/chart, clean clears warning, cap refuses provisional count and all reads preserve source.");
                Console.WriteLine("Native local token invalid warning accepted: one combined inspected-rows warning with exact local counts and honest exclusions, no provider or billing claim.");
            }
            finally
            {
                window.Close();
            }

            void Bind()
            {
                typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", hidden)!.Invoke(settings, [(Func<LocalUsageSummary>)observer.ReadLocalUsage]);
                typeof(SettingsViewModel).GetMethod("BindLocalHourlyUsageReader", hidden)!.Invoke(settings,
                    [(Func<LocalUsageSummary>)(() => observer.ReadLocalUsageLast24Hours(clock))]);
            }
            string VisibleText(string label) => window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block =>
                block.IsEffectivelyVisible && block.DataContext is SettingRowViewModel row && row.Name == label &&
                block.Text == row.Help)?.Text ?? "";
            bool Warning(int count)
            {
                var text = VisibleText(tokenLabel);
                return text.Contains($"Skipped {count:N0} inspected complete native token candidates", StringComparison.Ordinal) ||
                    text.Contains($"在已检查的完整原生 Token 候选中，有 {count:N0} 条", StringComparison.Ordinal);
            }
            static bool IsWarning(string text) => text.Contains("inspected complete native token candidates", StringComparison.Ordinal) ||
                text.Contains("在已检查的完整原生 Token 候选中", StringComparison.Ordinal);
            static int? Count(LocalUsageSummary summary) => typeof(LocalUsageSummary).GetProperty("RejectedMeasuredTokenRows")?.GetValue(summary) as int?;
            static void AssertValid(LocalUsageSummary summary, bool hourly)
            {
                Require(summary.MeasuredTokens is { LimitExceeded: false, Models.Count: 2, Chart: { } } measured &&
                    measured.Chart!.Hourly == hourly && measured.Chart.Periods.Sum(period => period.Total) == 212m &&
                    measured.Chart.Periods.Sum(period => period.Records) == 2 &&
                    measured.Models.Single(model => model.Driver == ProviderDriverKind.Codex) is
                        { ModelId: "fixture-codex", Records: 1, Input: 100, Output: 20, CacheRead: 25 } &&
                    measured.Models.Single(model => model.Driver == ProviderDriverKind.Claude) is
                        { ModelId: "fixture-claude", Records: 1, Input: 80, Output: 12, CacheRead: 0, CacheWrite: 0 } &&
                    summary.ReferenceCosts is { Status: LocalReferenceCostStatus.Ready, Rows.Count: 2 } reference &&
                    reference.Rows.Single(row => row.Driver == ProviderDriverKind.Claude) is
                        { Reason: LocalReferenceCostReason.Priced, TotalUsd: "0.000256" } &&
                    reference.Rows.Single(row => row.Driver == ProviderDriverKind.Codex).Reason == LocalReferenceCostReason.UnsupportedDriver,
                    "exact independent valid native counters, chart and manual reference unchanged, no malformed model aggregate");
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
