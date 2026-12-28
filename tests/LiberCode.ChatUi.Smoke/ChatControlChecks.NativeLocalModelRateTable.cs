using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen usagePriceTable.test.ts:26/:47. Local user-entered reference
    // rates only, no remote environment fanout or provider bill semantics.
    internal static void NativeLocalModelRateTable()
    {
        const string key = "desktop.usage.local-model-rates.v1";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string initial = """
            {"revision":"11111111111111111111111111111111","rates":[{"model":"example","input":2,"output":8,"cacheRead":0,"cacheWrite":null},{"model":"untouched","input":2,"output":8,"cacheRead":null,"cacheWrite":null}]}
            """;
        var root = Directory.CreateTempSubdirectory("native-local-model-rates-");
        var database = Path.Combine(root.FullName, "fixture.sqlite");
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(key, initial);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var workspace = new MainWindowViewModel(store);
            var settings = workspace.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var main = new MainWindow { Width = 1120, Height = 800, DataContext = workspace };
            var window = new SettingsWindow { Width = 1120, Height = 840, DataContext = settings };
            main.Show(); window.Show(main); window.Activate();
            try
            {
                settings.OpenPage("Usage");
                WaitFor(() => window.IsActive && settings.SelectedPage?.Name == "Usage" &&
                    Named<ComboBox>("AccountUsageProviderPicker") is not null, "actual native Usage page mounted");
                Require(observer.ReadSetting(key) == initial && workspace.Providers.Count == 0,
                    "disposable local reference seed unchanged, no provider account");
                Console.WriteLine("Native local model rates preflight: actual Usage page, exact independent local registry, no providers.");
                if (Named<Button>("AddLocalRate") is null && observer.ReadSetting(key) == initial)
                    Console.WriteLine("Native local model rates old outcome: actual Usage has no local rate editor or per-row Save/reset controls.");
                Require(Named<Button>("AddLocalRate") is not null && Named<Button>("SaveLocalRates") is not null &&
                    Named<Button>("ReloadLocalRates") is not null,
                    "native local model rates red: Usage must mount editable local model rate table");
                WaitFor(() => RowText("example", "LocalRateInput")?.Text == "2" &&
                    RowText("example", "LocalRateOutput")?.Text == "8" &&
                    RowText("example", "LocalRateCacheRead")?.Text == "0" &&
                    RowText("example", "LocalRateCacheWrite")?.Text == "" &&
                    RowText("untouched", "LocalRateInput")?.Text == "2", "exact seeded model fields mounted");
                Press(Named<Button>("SaveLocalRates")!);
                Require(observer.ReadSetting(key) == initial, "no-op save preserves exact raw revision");
                Set(RowText("example", "LocalRateInput")!, "3");
                Press(Named<Button>("SaveLocalRates")!);
                WaitFor(() => Read().Rows.GetValueOrDefault("example") == (3m, 8m, (decimal?)0m, (decimal?)null) &&
                    Read().Rows.GetValueOrDefault("untouched") == (2m, 8m, (decimal?)null, (decimal?)null),
                    "changing only input preserves explicit zero cache and untouched row");
                var afterEdit = observer.ReadSetting(key)!;
                Require(afterEdit != initial && Read().Revision != "11111111111111111111111111111111",
                    "actual edited registry has a fresh revision");
                Console.WriteLine("Native local model rates vector: physical input-only edit, exact other columns and untouched model preserved, no-op raw unchanged.");

                Press(RowButton("example"));
                Press(Named<Button>("AddLocalRate")!);
                WaitFor(() => ModelBoxes().Any(item => item.Text == ""), "new local rate draft mounted");
                var fresh = ModelBoxes().Single(item => item.Text == "");
                var row = fresh.DataContext;
                Set(fresh, "  vendor/Model  ");
                Set(Field(row, "LocalRateInput"), "2");
                Set(Field(row, "LocalRateOutput"), "8");
                Set(Field(row, "LocalRateCacheRead"), "0");
                Require(Field(row, "LocalRateCacheWrite").Text == "", "blank optional write rate remains unknown");
                Require(observer.ReadSetting(key) == afterEdit, "reset and addition stay pending until explicit Save");
                Press(Named<Button>("SaveLocalRates")!);
                WaitFor(() => Read().Rows.Count == 2 && !Read().Rows.ContainsKey("example") &&
                    Read().Rows.GetValueOrDefault("vendor/Model") == (2m, 8m, (decimal?)0m, (decimal?)null) &&
                    Read().Rows.GetValueOrDefault("untouched") == (2m, 8m, (decimal?)null, (decimal?)null),
                    "batch reset/add commits exact trimmed model and distinguishes blank cache from zero");
                var afterBatch = observer.ReadSetting(key)!;
                Console.WriteLine("Native local model rates vector: actual batch reset/add Save, exact trimmed ID, zero versus blank cache, independent durable rows.");

                // Exact frozen usagePriceForm.test.ts:6/:22, through the real
                // mounted form and durable SQLite readback, not a parallel parser.
                Press(Named<Button>("AddLocalRate")!);
                fresh = ModelBoxes().Single(item => item.Text == "");
                row = fresh.DataContext;
                Set(fresh, "example-model");
                Set(Field(row, "LocalRateInput"), "2");
                Set(Field(row, "LocalRateOutput"), "8");
                Set(Field(row, "LocalRateCacheRead"), "0");
                Set(Field(row, "LocalRateCacheWrite"), " ");
                Require(observer.ReadSetting(key) == afterBatch && Field(row, "LocalRateCacheWrite").Text == " ",
                    "exact frozen whitespace stays pending until the explicit Save");
                Press(Named<Button>("SaveLocalRates")!);
                WaitFor(() => Read().Rows.Count == 3 &&
                    Read().Rows.GetValueOrDefault("example-model") == (2m, 8m, (decimal?)0m, (decimal?)null),
                    "exact frozen free cache read versus whitespace cache write persisted distinctly");
                var frozenRaw = observer.ReadSetting(key)!;
                Console.WriteLine("Native frozen rate form :6: actual 2/8/0/whitespace fields commit exact zero and absent optional cache rate.");
                foreach (var invalid in new[] { "", "$2" })
                {
                    var required = RowText("example-model", "LocalRateInput")!;
                    if (invalid.Length == 0)
                    {
                        Press(required);
                        WaitFor(() => required.IsFocused, "actual required rate input owns focus before clearing");
                        required.SelectAll();
                        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                        window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                        WaitFor(() => required.Text == "", "actual physical Backspace clears the required input");
                    }
                    else Set(required, invalid);
                    Press(Named<Button>("SaveLocalRates")!);
                    Require(observer.ReadSetting(key) == frozenRaw && required.Text == invalid &&
                        HasFeedback("模型名称必须唯一", "Model IDs must be unique"),
                        "exact frozen invalid required input is visibly refused without any registry change");
                    Press(Named<Button>("ReloadLocalRates")!);
                    WaitFor(() => RowText("example-model", "LocalRateInput")?.Text == "2" &&
                        RowText("example-model", "LocalRateOutput")?.Text == "8" &&
                        RowText("example-model", "LocalRateCacheRead")?.Text == "0" &&
                        RowText("example-model", "LocalRateCacheWrite")?.Text == "" &&
                        observer.ReadSetting(key) == frozenRaw,
                        "explicit Reload recovers exact previously committed fields");
                }
                Console.WriteLine("Native frozen rate form :22: actual empty and dollar-prefixed required inputs refused atomically; durable row recovered.");
                Press(RowButton("example-model"));
                Press(Named<Button>("SaveLocalRates")!);
                WaitFor(() => Read().Rows.Count == 2 && !Read().Rows.ContainsKey("example-model") &&
                    Read().Rows.GetValueOrDefault("vendor/Model") == (2m, 8m, (decimal?)0m, (decimal?)null) &&
                    Read().Rows.GetValueOrDefault("untouched") == (2m, 8m, (decimal?)null, (decimal?)null),
                    "exact frozen-only row reset leaves original regression fixture intact");
                afterBatch = observer.ReadSetting(key)!;

                // Invalid values and duplicate IDs cannot replace any row.
                Set(RowText("vendor/Model", "LocalRateInput")!, "-1");
                Press(Named<Button>("SaveLocalRates")!);
                Require(observer.ReadSetting(key) == afterBatch && HasFeedback("模型名称必须唯一", "Model IDs must be unique"),
                    "negative rate refused without changing registry");
                Press(Named<Button>("ReloadLocalRates")!);
                Press(Named<Button>("AddLocalRate")!);
                fresh = ModelBoxes().Single(item => item.Text == "");
                row = fresh.DataContext;
                Set(fresh, "vendor/Model"); Set(Field(row, "LocalRateInput"), "2"); Set(Field(row, "LocalRateOutput"), "8");
                Press(Named<Button>("SaveLocalRates")!);
                Require(observer.ReadSetting(key) == afterBatch && HasFeedback("模型名称必须唯一", "Model IDs must be unique"),
                    "duplicate row refused atomically");
                Press(Named<Button>("ReloadLocalRates")!);
                // A paste beyond the input bound must not be silently clipped
                // and trimmed into a different valid rate or model ID.
                var oversizedRate = "3" + new string(' ', 24) + "X";
                Set(RowText("vendor/Model", "LocalRateInput")!, oversizedRate, 25);
                Press(Named<Button>("SaveLocalRates")!);
                Require(observer.ReadSetting(key) == afterBatch && HasFeedback("模型名称必须唯一", "Model IDs must be unique"),
                    "oversized physical rate paste cannot become its valid prefix");
                Press(Named<Button>("ReloadLocalRates")!);
                Press(Named<Button>("AddLocalRate")!);
                fresh = ModelBoxes().Single(item => item.Text == "");
                row = fresh.DataContext;
                Set(fresh, "v" + new string('x', 256) + "Y", 257);
                Set(Field(row, "LocalRateInput"), "2"); Set(Field(row, "LocalRateOutput"), "8");
                Press(Named<Button>("SaveLocalRates")!);
                Require(observer.ReadSetting(key) == afterBatch && HasFeedback("模型名称必须唯一", "Model IDs must be unique"),
                    "oversized physical model paste cannot save a truncated distinct key");
                Press(Named<Button>("ReloadLocalRates")!);
                Require(RowText("vendor/Model", "LocalRateInput")?.Text == "2" && ModelBoxes().Length == 2,
                    "explicit Reload recovers exact durable rows after overflow refusal");
                Console.WriteLine("Native local model rates vector: physical oversized model and rate pastes cannot save clipped valid prefixes; Reload recovers.");
                // An independent writer advances the exact raw revision while
                // the mounted UI owns a pending edit. No stale Save can erase it.
                Set(RowText("vendor/Model", "LocalRateInput")!, "4");
                var external = afterBatch.Replace(Read().Revision, "22222222222222222222222222222222",
                    StringComparison.Ordinal).Replace("\"output\":8", "\"output\":11", StringComparison.Ordinal);
                observer.WriteSetting(key, external);
                Press(Named<Button>("SaveLocalRates")!);
                Require(observer.ReadSetting(key) == external && HasFeedback("费率记录已变更", "Rates changed"),
                    "stale editor Save refuses exact external revision and retains unsaved text");
                Require(RowText("vendor/Model", "LocalRateInput")?.Text == "4", "stale editable draft is not silently discarded");
                Press(Named<Button>("ReloadLocalRates")!);
                WaitFor(() => RowText("vendor/Model", "LocalRateInput")?.Text == "2" &&
                    RowText("vendor/Model", "LocalRateOutput")?.Text == "11", "explicit Reload restores independent writer values");
                // Same values with a different raw revision are also a stale
                // writer (ABA); equality of visible values is not write authority.
                Set(RowText("vendor/Model", "LocalRateInput")!, "4");
                var sameValuesNewRevision = external.Replace("22222222222222222222222222222222",
                    "33333333333333333333333333333333", StringComparison.Ordinal);
                observer.WriteSetting(key, sameValuesNewRevision);
                Press(Named<Button>("SaveLocalRates")!);
                Require(observer.ReadSetting(key) == sameValuesNewRevision &&
                    HasFeedback("费率记录已变更", "Rates changed") &&
                    RowText("vendor/Model", "LocalRateInput")?.Text == "4",
                    "same visible values under a new revision refuse stale Save");
                Press(Named<Button>("ReloadLocalRates")!);
                // Direct Core parser rejects malformed and duplicate keys; UI
                // then visibly fails closed without touching the raw registry.
                var core = typeof(SqliteOrchestrationEngine).Assembly.GetType("LiberCode.Core.Persistence.LocalModelRateTable")!;
                var parse = core.GetMethod("TryRate")!;
                foreach (var vector in new[] { ("0", true, true), ("", true, true), ("", false, false),
                    ("0" + new string(' ', 24), false, false),
                    ("-1", false, false), ("1e2", false, false), ("1,000", false, false),
                    ("0.0000000000001", false, false), ("1000001", false, false) })
                {
                    object?[] args = [vector.Item1, vector.Item2, null];
                    Require((bool)parse.Invoke(null, args)! == vector.Item3, "exact bounded decimal Core vector");
                    if (vector.Item1 == "0") Require(args[2] is decimal number && number == 0m, "explicit zero is measured");
                    if (vector.Item1 == "" && vector.Item2) Require(args[2] is null, "optional blank is not zero");
                }
                var readCore = core.GetMethod("TryRead")!;
                foreach (var literal in new[] { "1e-100", "0.00000000000000000000000000001", "1.0000000000001" })
                {
                    object?[] bad = [initial.Replace("\"input\":2", "\"input\":" + literal, StringComparison.Ordinal), null];
                    Require(readCore.Invoke(null, bad) is false,
                        "raw decimal exponent or excess precision is refused, never rounded to an explicit zero");
                }
                // Exact clear-all remains a new revisioned empty receipt, not
                // deletion; ordinary pre-feature targeted settings writes do
                // not rewrite unknown keys. No stale original can recreate it.
                using (var emptyStore = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "empty-rates.sqlite")))
                {
                    emptyStore.WriteSetting(key, initial);
                    var rateType = core.Assembly.GetType("LiberCode.Core.Persistence.LocalModelRate")!;
                    var emptyRows = Array.CreateInstance(rateType, 0);
                    var save = core.GetMethod("TrySave")!;
                    object?[] original = [initial, null];
                    Require(readCore.Invoke(null, original) is true && original[1] is not null,
                        "actual Core decoded original rate rows");
                    var different = initial.Replace("\"input\":2", "\"input\":3", StringComparison.Ordinal);
                    object?[] changedRows = [different, null];
                    Require(readCore.Invoke(null, changedRows) is true && changedRows[1] is not null,
                        "actual Core decoded changed rate rows");
                    object?[] change = [emptyStore, initial, changedRows[1], null];
                    Require(save.Invoke(null, change) is true && change[3] is string changed && changed != initial,
                        "independent Core writer changes A to B with a fresh revision");
                    object?[] restore = [emptyStore, change[3], original[1], null];
                    Require(save.Invoke(null, restore) is true && restore[3] is string restored &&
                        restored != initial && restored != (string)change[3]!,
                        "independent Core writer restores A values with a different revision");
                    object?[] staleA = [emptyStore, initial, changedRows[1], null];
                    Require(save.Invoke(null, staleA) is false && emptyStore.ReadSetting(key) == (string)restore[3]!,
                        "actual Core A-to-B-to-A stale raw compare refuses");
                    object?[] clear = [emptyStore, restore[3], emptyRows, null];
                    Require(save.Invoke(null, clear) is true && clear[3] is string committed &&
                        committed != (string)restore[3]! && emptyStore.ReadSetting(key) == committed,
                        "actual Core clearing all rows persists a fresh empty receipt");
                    var cleared = emptyStore.ReadSetting(key)!;
                    using var clearedDocument = JsonDocument.Parse(cleared);
                    Require(clearedDocument.RootElement.GetProperty("rates").GetArrayLength() == 0 &&
                        clearedDocument.RootElement.GetProperty("revision").GetString() !=
                            "11111111111111111111111111111111", "empty registry has its own non-reused revision");
                    emptyStore.WriteSettings([("providers.enableUpdateChecks", "false"), ("fixture.legacy-setting", "value")]);
                    object?[] staleClear = [emptyStore, initial, emptyRows, null];
                    Require(save.Invoke(null, staleClear) is false && emptyStore.ReadSetting(key) == cleared,
                        "ordinary targeted settings write preserves independent empty receipt and stale original is refused");
                }
                Console.WriteLine("Native local model rates vector: exact raw decimal refusal, actual Core A-B-A revision CAS, clear-all keeps fresh empty receipt and ordinary targeted settings writes preserve it.");
                var malformed = sameValuesNewRevision.Replace("\"input\":2", "\"input\":2,\"input\":9", StringComparison.Ordinal);
                observer.WriteSetting(key, malformed);
                Press(Named<Button>("ReloadLocalRates")!);
                WaitFor(() => Named<Button>("SaveLocalRates") is { IsEffectivelyEnabled: false } &&
                    HasFeedback("本机模型费率记录无法读取", "Could not read local model rates"),
                    "malformed raw registry disables native editing");
                Require(observer.ReadSetting(key) == malformed && observer.ListThreads().Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && workspace.Providers.Count == 0,
                    "malformed registry preserved, no provider, turn or dispatch");
                Console.WriteLine("Native local model rates accepted: exact decimal/blank/zero, native edit/reset/add, raw CAS refusal, malformed preservation, no provider or invoice.");
            }
            finally
            {
                window.Close(); main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }

            T? Named<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
                .SingleOrDefault(item => item.Name == name && item.IsEffectivelyVisible);
            TextBox[] ModelBoxes() => window.GetVisualDescendants().OfType<TextBox>()
                .Where(item => item.Name == "LocalRateModelId" && item.IsEffectivelyVisible).ToArray();
            TextBox Field(object? row, string name) => window.GetVisualDescendants().OfType<TextBox>()
                .Single(item => item.Name == name && ReferenceEquals(item.DataContext, row) && item.IsEffectivelyVisible);
            TextBox? RowText(string id, string name) => ModelBoxes().SingleOrDefault(box => box.Text == id) is { } model
                ? Field(model.DataContext, name) : null;
            Button RowButton(string id) => window.GetVisualDescendants().OfType<Button>()
                .Single(item => item.Name == "ResetLocalRateRow" && item.IsEffectivelyVisible &&
                    ReferenceEquals(item.DataContext, ModelBoxes().Single(box => box.Text == id).DataContext));
            bool HasFeedback(string chinese, string english) => Named<TextBlock>("LocalRateFeedback")?.Text is { } feedback &&
                (feedback.StartsWith(chinese, StringComparison.Ordinal) || feedback.StartsWith(english, StringComparison.Ordinal));
            void Set(TextBox input, string value, int? overflowSentinel = null)
            {
                Press(input);
                WaitFor(() => input.IsFocused, "actual native rate field takes focus");
                input.SelectAll();
                window.Clipboard!.SetTextAsync(value).GetAwaiter().GetResult();
                var modifier = ClipboardModifier(Key.V);
                window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
                window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                WaitFor(() => input.Text == value || overflowSentinel is { } cap && input.Text == value[..cap],
                    "actual physical paste updates owned rate field, retaining overflow sentinel");
                if (overflowSentinel is { } bound)
                    Require(input.Text is { } actual && actual.Length >= bound, "native field retains overflow, never a valid clipped prefix");
            }
            void Press(Control control)
            {
                window.Activate(); control.BringIntoView();
                Point? target = null;
                WaitFor(() =>
                {
                    if (!control.IsEffectivelyEnabled || !control.IsEffectivelyVisible || !window.IsActive) return false;
                    foreach (var y in new[] { .5, .25, .75 })
                    foreach (var x in new[] { .5, .25, .75 })
                    {
                        if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is not { } point ||
                            point.X < 0 || point.Y < 0 || point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height) continue;
                        if (window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                        { target = point; return true; }
                    }
                    return false;
                }, "actual mounted native rate control owns pointer");
                var point = target ?? throw new InvalidOperationException("Expected mounted rate control.");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(80);
            }

            (string Revision, Dictionary<string, (decimal Input, decimal Output, decimal? Read, decimal? Write)> Rows) Read()
            {
                using var document = JsonDocument.Parse(observer.ReadSetting(key)!);
                var root = document.RootElement;
                return (root.GetProperty("revision").GetString()!, root.GetProperty("rates").EnumerateArray().ToDictionary(
                    row => row.GetProperty("model").GetString()!,
                    row => (row.GetProperty("input").GetDecimal(), row.GetProperty("output").GetDecimal(),
                        Optional(row.GetProperty("cacheRead")), Optional(row.GetProperty("cacheWrite"))), StringComparer.Ordinal));
                static decimal? Optional(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetDecimal();
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
