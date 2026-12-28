using System.Collections;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLocalReferenceCost()
    {
        const string key = "desktop.usage.local-model-rates.v1";
        const string estimateLabel = "本机手动费率参考估算";
        const string initialRates = """
            {"revision":"11111111111111111111111111111111","rates":[
            {"model":"example-model","input":2,"output":8,"cacheRead":0.5,"cacheWrite":3},
            {"model":"earlier-model","input":1,"output":1,"cacheRead":0,"cacheWrite":0},
            {"model":"zero-model","input":0,"output":0,"cacheRead":0,"cacheWrite":0},
            {"model":"missing-cache-count","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"missing-cache-rate","input":2,"output":8,"cacheRead":null,"cacheWrite":0},
            {"model":"exact-case","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"ambiguous-model","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"codex-only","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"wide-counter","input":999999.999999999999,"output":0,"cacheRead":0,"cacheWrite":0},
            {"model":"out-of-range","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"negative-difference","input":2,"output":8,"cacheRead":3,"cacheWrite":0},
            {"model":"steered-model","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"legacy-steer","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"malformed-steer","input":2,"output":8,"cacheRead":0,"cacheWrite":0},
            {"model":"empty-steer","input":2,"output":8,"cacheRead":0,"cacheWrite":0}]}
            """;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var directory = Directory.CreateTempSubdirectory("native-local-reference-cost-");
        var database = Path.Combine(directory.FullName, "fixture.sqlite");
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(key, initialRates);
            store.WriteSetting("project.location:fixture", directory.CreateSubdirectory("checkout").FullName);
            var claude = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "example-model", "");
            var codex = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "ambiguous-model", "");
            var thread = store.CreateThread("fixture", "Fixture", "Reference cost observations", claude);
            var clock = DateTimeOffset.UtcNow;
            ChatTurnRecord Add(string model, long input, long output, long? read, long? write,
                long? reasoning = null, bool wake = false, bool partial = false, bool subagents = false,
                bool useCodex = false, bool steer = false, bool legacy = false, bool emptySteer = false)
            {
                var selection = (useCodex ? codex : claude) with { ModelId = model };
                var execution = new TurnExecutionInfo(selection, null, null, SessionScope: new string('A', 64),
                    SessionId: "fixture-native", Status: ThreadStatus.Completed, IsAgentWake: wake,
                    NativeFollowUps: legacy ? ["legacy steering"] : emptySteer ? [] : null,
                    NativeSteerMessages: steer ? [new("native steering", 0, 0, clock.ToString("O", CultureInfo.InvariantCulture))] :
                        emptySteer ? [] : null,
                    NativeSessionConfirmed: true,
                    CodexUsage: useCodex ? new(new(input, read, output, reasoning, write),
                        new(999, 999, 999, 999), new(9999, 9999, 9999, 9999), 200_000, true) : null,
                    ClaudeUsage: !useCodex ? new(partial ? ClaudeUsageStatus.Partial : ClaudeUsageStatus.Complete,
                        subagents, input, read, write, output, reasoning) : null);
                return store.AppendTurn(thread.ThreadId, "fixture prompt", "fixture reply", selection,
                    execution: execution, workLog: new("", 1000, [], "fixture reply"));
            }

            // Frozen usagePricing.test.ts:36: 1m of each category. The
            // native Claude input includes the two cache subsets; reasoning
            // is already part of output and must not be charged again.
            Add("example-model", 3_000_000, 1_000_000, 1_000_000, 1_000_000, 500_000);
            // Frozen UsageService :1971 has 10 input + 5 output; require
            // native explicit measured zero caches rather than infer absence.
            Add("reprice-model", 10, 5, 0, 0);
            var earlier = Add("earlier-model", 1_000_000, 1_000_000, 0, 0);
            Add("zero-model", 10, 5, 0, 0);
            Add("missing-cache-count", 100, 20, null, 0);
            Add("missing-cache-count", 100, 20, 0, 0);
            Add("missing-cache-rate", 100, 20, 0, 0);
            Add("missing-rate", 100, 20, 0, 0);
            Add("exact-Case", 100, 20, 0, 0);
            Add("ambiguous-model", 100, 20, 0, 0);
            Add("ambiguous-model", 100, 20, 0, 0, useCodex: true);
            Add("codex-only", 100, 20, 0, 0, useCodex: true);
            Add("wide-counter", 9_007_199_254_740_991, 0, 0, 0);
            Add("out-of-range", long.MaxValue, 0, 0, 0);
            Add("negative-difference", 1_000_000, 0, 1_000_000, 0);
            Add("steered-model", 10, 5, 0, 0, steer: true);
            Add("legacy-steer", 10, 5, 0, 0, legacy: true);
            var malformedSteer = Add("malformed-steer", 10, 5, 0, 0);
            Add("empty-steer", 10, 5, 0, 0, emptySteer: true);
            Add("excluded-partial", 10, 5, 0, 0, partial: true);
            Add("excluded-wake", 10, 5, 0, 0, wake: true);
            Add("excluded-subagent", 10, 5, 0, 0, subagents: true);
            Add("excluded-overlap", 50, 5, 40, 20);

            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            raw.Open();
            using (var shift = raw.CreateCommand())
            {
                shift.CommandText = """
                    UPDATE events SET occurred_at=$recent WHERE event_type='turn.completed';
                    UPDATE events SET occurred_at=$earlier WHERE event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;
                    """;
                shift.Parameters.AddWithValue("$recent", clock.AddHours(-2).ToString("O", CultureInfo.InvariantCulture));
                shift.Parameters.AddWithValue("$earlier", clock.AddDays(-2).ToString("O", CultureInfo.InvariantCulture));
                shift.Parameters.AddWithValue("$turn", earlier.TurnId);
                shift.ExecuteNonQuery();
            }
            using (var mutate = raw.CreateCommand())
            {
                mutate.CommandText = """
                    UPDATE events SET payload_json=json_set(payload_json,'$.execution.nativeSteerMessages','bad')
                    WHERE event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;
                    """;
                mutate.Parameters.AddWithValue("$turn", malformedSteer.TurnId);
                Require(mutate.ExecuteNonQuery() == 1, "exact synthetic malformed steering marker persisted");
            }
            var original = EventSnapshot();
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var before = observer.ReadLocalUsage();
            Require(before.StartedRuns == 23 && before.MeasuredTokens is { Models.Count: > 0 } &&
                EventSnapshot().SequenceEqual(original), "actual local recorded observations are present and read-only before pricing");
            var workspace = new MainWindowViewModel(store);
            var settings = workspace.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var main = new MainWindow { Width = 1120, Height = 860, DataContext = workspace };
            var window = new SettingsWindow { Width = 1120, Height = 860, DataContext = settings };
            main.Show(); window.Show(main); window.Activate();
            try
            {
                settings.OpenPage("Usage");
                WaitFor(() => window.IsActive && settings.SelectedPage?.Name == "Usage" &&
                    Named<Button>("AddLocalRate") is not null &&
                    window.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                        block.DataContext is SettingRowViewModel row && row.Name == "本机记录的模型 Token" &&
                        block.Text == row.Help && row.Help.Contains("example-model", StringComparison.Ordinal)),
                    "actual mounted Usage measured observations and manual rate editor");
                Require(observer.ReadSetting(key) == initialRates && workspace.Providers.Count == 0 &&
                    EventSnapshot().SequenceEqual(original), "only local reference seed, no provider account or event mutation");
                Console.WriteLine("Native local reference estimate preflight: actual Usage measured root observations and saved manual rates, no provider.");
                if (typeof(LocalUsageSummary).GetProperty("ReferenceCosts") is null && EstimateText() is null)
                    Console.WriteLine("Native local reference estimate old outcome: mounted Usage exposes rates and counters but no local reference estimate.");
                Require(typeof(LocalUsageSummary).GetProperty("ReferenceCosts") is not null && EstimateText() is not null,
                    "native local reference estimate red: Usage must display a bounded local committed-rate estimate");

                AssertCosts(observer.ReadLocalUsage(), true);
                WaitFor(() => Line("example-model").Contains("USD 13.5", StringComparison.Ordinal) &&
                    Line("example-model").Contains("1.5", StringComparison.Ordinal) &&
                    Line("zero-model").Contains("USD 0", StringComparison.Ordinal) &&
                    Line("wide-counter").Contains("USD 9007199254740990.990992800745259009", StringComparison.Ordinal) &&
                    !Line("missing-cache-count").Contains("USD ", StringComparison.Ordinal),
                    "actual mounted native estimate contains exact category cost, explicit zero and unpriced unknowns");
                Console.WriteLine("Native local reference estimate vector: frozen 13.5 USD and 1.5 cache-read difference, exact wide decimal and explicit zero, unknown/ambiguous/Codex unpriced.");
                Console.WriteLine("Native local reference estimate vector: mixed cache coverage, native/legacy/malformed steer unpriced, empty steer permitted and original raw counts retained.");
                var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(control =>
                    control.IsEffectivelyVisible && control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
                Require(picker.SelectedIndex == 0 && Line("earlier-model").Contains("USD 2", StringComparison.Ordinal),
                    "seven-day estimate includes exact earlier observation");
                picker.SelectedIndex = 1;
                WaitFor(() => Line("earlier-model") == "" && Line("example-model").Contains("USD 13.5", StringComparison.Ordinal),
                    "actual selected 24-hour view excludes only earlier group");
                AssertCosts(observer.ReadLocalUsageLast24Hours(clock), false);
                picker.SelectedIndex = 0;
                WaitFor(() => Line("earlier-model").Contains("USD 2", StringComparison.Ordinal), "seven-day restores earlier group");

                // Frozen :1971 local counterpart, actual editor: no rate ->
                // 0.00006 -> 0.00012 -> no rate, unchanged underlying events.
                Require(!Line("reprice-model").Contains("USD ", StringComparison.Ordinal), "missing rate is unpriced, not zero");
                Press(Named<Button>("AddLocalRate")!);
                WaitFor(() => ModelBoxes().Any(field => field.Text == ""), "actual new manual rate row mounted");
                var model = ModelBoxes().Single(field => field.Text == "");
                var rowOwner = model.DataContext;
                Set(model, "reprice-model"); Set(Field(rowOwner, "LocalRateInput"), "2");
                Set(Field(rowOwner, "LocalRateOutput"), "8"); Set(Field(rowOwner, "LocalRateCacheRead"), "0");
                Set(Field(rowOwner, "LocalRateCacheWrite"), "0");
                Require(observer.ReadSetting(key) == initialRates && !Line("reprice-model").Contains("USD ", StringComparison.Ordinal),
                    "unsaved manual draft cannot price local observations");
                Press(Named<Button>("SaveLocalRates")!);
                WaitFor(() => Line("reprice-model").Contains("USD 0.00006", StringComparison.Ordinal),
                    "actual saved override reprices unchanged local observations");
                Require(Property(CostRow(observer.ReadLocalUsage(), "Claude", "reprice-model"), "TotalUsd") as string == "0.00006" &&
                    EventSnapshot().SequenceEqual(original), "Core committed estimate and raw source unchanged");
                rowOwner = ModelBoxes().Single(field => field.Text == "reprice-model").DataContext;
                Set(Field(rowOwner, "LocalRateInput"), "4"); Set(Field(rowOwner, "LocalRateOutput"), "16");
                Require(Line("reprice-model").Contains("USD 0.00006", StringComparison.Ordinal),
                    "pending changed rates do not reprice until Save");
                Press(Named<Button>("SaveLocalRates")!);
                WaitFor(() => Line("reprice-model").Contains("USD 0.00012", StringComparison.Ordinal),
                    "actual saved changed rate doubles the frozen reference vector");
                rowOwner = ModelBoxes().Single(field => field.Text == "reprice-model").DataContext;
                Press(window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == "ResetLocalRateRow" && ReferenceEquals(button.DataContext, rowOwner) && button.IsEffectivelyVisible));
                Require(Line("reprice-model").Contains("USD 0.00012", StringComparison.Ordinal), "pending reset is not saved rate removal");
                Press(Named<Button>("SaveLocalRates")!);
                WaitFor(() => Line("reprice-model") != "" && !Line("reprice-model").Contains("USD ", StringComparison.Ordinal),
                    "actual committed removal returns the observation to unpriced");
                Require(Property(CostRow(observer.ReadLocalUsage(), "Claude", "reprice-model"), "Reason")?.ToString() == "MissingRate" &&
                    EventSnapshot().SequenceEqual(original), "rate add/edit/remove leaves all recorded observations unchanged");
                Console.WriteLine("Native local reference estimate vector: physical committed add/edit/reset reprices unchanged 10/5 observation 0.00006 then 0.00012 then unpriced; unsaved drafts do not.");

                var savedRates = observer.ReadSetting(key)!;
                var malformed = savedRates.Replace("\"input\":2", "\"input\":1e-100", StringComparison.Ordinal);
                Require(malformed != savedRates, "synthetic saved rate token changed to exact subnormal literal");
                observer.WriteSetting(key, malformed);
                Press(Named<Button>("ReloadLocalRates")!);
                WaitFor(() => EstimateText() is { } text && !text.Contains("USD ", StringComparison.Ordinal) &&
                    (text.Contains("本机已保存费率无法读取", StringComparison.Ordinal) ||
                     text.Contains("Could not read saved local rates", StringComparison.Ordinal)),
                    "malformed committed rates remove reference estimates rather than showing stale or zero cost");
                Require(Property(Reference(observer.ReadLocalUsage()), "Status")?.ToString() == "RatesUnreadable" &&
                    observer.ReadSetting(key) == malformed && EventSnapshot().SequenceEqual(original) &&
                    observer.ReadComposerQueue().Count == 0 && workspace.Providers.Count == 0,
                    "unreadable rate snapshot is preserved; no provider, queue or event side effect");
                Console.WriteLine("Native local reference estimate accepted: exact committed manual Claude category arithmetic, selected interval, incomplete/unknown unpriced, pending edits excluded, no invoice or account total.");
            }
            finally
            {
                window.Close(); main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }

            void AssertCosts(LocalUsageSummary usage, bool includeEarlier)
            {
                var reference = Reference(usage);
                Require(Property(reference, "Status")?.ToString() == "Ready", "actual Core reference projection ready from same snapshot");
                var example = CostRow(usage, "Claude", "example-model");
                Require(Property(example, "Reason")?.ToString() == "Priced" &&
                    (string?)Property(example, "TotalUsd") == "13.5" &&
                    (string?)Property(example, "UncachedInputUsd") == "2" &&
                    (string?)Property(example, "CacheReadUsd") == "0.5" &&
                    (string?)Property(example, "CacheWriteUsd") == "3" &&
                    (string?)Property(example, "OutputUsd") == "8" &&
                    (string?)Property(example, "CacheReadDifferenceUsd") == "1.5", "exact frozen manual rate/category vector, no reasoning double charge");
                Require((string?)Property(CostRow(usage, "Claude", "zero-model"), "TotalUsd") == "0" &&
                    (string?)Property(CostRow(usage, "Claude", "wide-counter"), "TotalUsd") == "9007199254740990.990992800745259009" &&
                    (string?)Property(CostRow(usage, "Claude", "negative-difference"), "CacheReadDifferenceUsd") == "-1",
                    "exact zero, extreme decimal coefficient and signed reference difference");
                foreach (var (driver, model, reason) in new[] {
                    ("Claude","reprice-model","MissingRate"), ("Claude","missing-cache-count","IncompleteCounts"),
                    ("Claude","missing-cache-rate","MissingCacheRates"), ("Claude","missing-rate","MissingRate"),
                    ("Claude","exact-Case","MissingRate"), ("Claude","ambiguous-model","AmbiguousModel"),
                    ("Codex","ambiguous-model","UnsupportedDriver"), ("Codex","codex-only","UnsupportedDriver"),
                    ("Claude","out-of-range","IncompleteCounts"), ("Claude","steered-model","IncompleteCounts"),
                    ("Claude","legacy-steer","IncompleteCounts"), ("Claude","malformed-steer","IncompleteCounts") })
                {
                    var row = CostRow(usage, driver, model);
                    Require(Property(row, "Reason")?.ToString() == reason && Property(row, "TotalUsd") is null,
                        "unpriced reason is explicit, never zero or an inferred category");
                }
                Require((string?)Property(CostRow(usage, "Claude", "empty-steer"), "TotalUsd") == "0.00006",
                    "explicit empty steering arrays do not exclude an otherwise complete observation");
                var measuredSteer = usage.MeasuredTokens!.Models.Single(model => model.ModelId == "steered-model");
                Require(measuredSteer.Input == 10 && measuredSteer.Output == 5 && measuredSteer.CacheReadRecords == 1 &&
                    measuredSteer.CacheWriteRecords == 1,
                    "raw counter summary retains complete aggregate steered observation without pricing it");
                var names = Rows(reference).Select(row => (string)Property(row, "ModelId")!).ToArray();
                Require(names.Contains("earlier-model") == includeEarlier &&
                    !names.Any(name => name.StartsWith("excluded-", StringComparison.Ordinal)),
                    "only selected, complete confirmed native root observations admitted");
            }
            static object? Property(object value, string name) => value.GetType().GetProperty(name)?.GetValue(value);
            static object Reference(LocalUsageSummary usage) => Property(usage, "ReferenceCosts")!;
            static object[] Rows(object reference) => ((IEnumerable)Property(reference, "Rows")!).Cast<object>().ToArray();
            static object CostRow(LocalUsageSummary usage, string driver, string model) => Rows(Reference(usage)).Single(row =>
                Property(row, "Driver")?.ToString() == driver && (string?)Property(row, "ModelId") == model);
            string? EstimateText() => window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block =>
                block.IsEffectivelyVisible && block.DataContext is SettingRowViewModel row && row.Name == estimateLabel &&
                block.Text == row.Help)?.Text;
            string Line(string model) => EstimateText()?.Split('\n').FirstOrDefault(line =>
                line.Contains(" · " + model + ":", StringComparison.Ordinal)) ?? "";
            T? Named<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
                .SingleOrDefault(item => item.Name == name && item.IsEffectivelyVisible);
            TextBox[] ModelBoxes() => window.GetVisualDescendants().OfType<TextBox>()
                .Where(item => item.Name == "LocalRateModelId" && item.IsEffectivelyVisible).ToArray();
            TextBox Field(object? row, string name) => window.GetVisualDescendants().OfType<TextBox>()
                .Single(item => item.Name == name && ReferenceEquals(item.DataContext, row) && item.IsEffectivelyVisible);
            void Set(TextBox input, string text)
            {
                Press(input);
                WaitFor(() => input.IsFocused, "actual local rate field focused");
                input.SelectAll(); window.Clipboard!.SetTextAsync(text).GetAwaiter().GetResult();
                var modifier = ClipboardModifier(Key.V);
                window.KeyPress(Key.V, modifier, PhysicalKey.V, null); window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                WaitFor(() => input.Text == text, "physical clipboard paste owns exact manual rate field");
            }
            void Press(Control control)
            {
                window.Activate(); control.BringIntoView(); Point? target = null;
                WaitFor(() =>
                {
                    if (!control.IsEffectivelyEnabled || !control.IsEffectivelyVisible || !window.IsActive) return false;
                    foreach (var y in new[] { .5, .25, .75 }) foreach (var x in new[] { .5, .25, .75 })
                    {
                        if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is not { } point ||
                            point.X < 0 || point.Y < 0 || point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height) continue;
                        if (window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                        { target = point; return true; }
                    }
                    return false;
                }, "actual mounted native reference control owns pointer");
                var point = target ?? throw new InvalidOperationException("Expected mounted reference control.");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(90);
            }

            (long, string, string, string)[] EventSnapshot()
            {
                using var command = raw.CreateCommand();
                command.CommandText = "SELECT sequence,thread_id,occurred_at,payload_json FROM events ORDER BY sequence;";
                using var reader = command.ExecuteReader();
                var events = new List<(long, string, string, string)>();
                while (reader.Read()) events.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
                return events.ToArray();
            }
        }
        finally { SqliteConnection.ClearAllPools(); directory.Delete(recursive: true); }
    }
}
