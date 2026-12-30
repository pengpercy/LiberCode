using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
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
    // Frozen UsageService.test.ts:1866 native subset: exact driver and
    // original ID, single existing SQLite snapshot, no alias or repricing.
    internal static void NativeLocalTokenModelFilter() => CheckNativeLocalTokenModelFilter(reload: false);
    internal static void NativeLocalTokenModelFilterReload() => CheckNativeLocalTokenModelFilter(reload: true);

    private static void CheckNativeLocalTokenModelFilter(bool reload)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string tokenLabel = "本机记录的模型 Token", estimateLabel = "本机手动费率参考估算";
        const string rateKey = "desktop.usage.local-model-rates.v1";
        const string rates = """{"revision":"11111111111111111111111111111111","rates":[{"model":"orbit-1","input":2,"output":8,"cacheRead":0,"cacheWrite":0},{"model":"orbit-2","input":2,"output":8,"cacheRead":0,"cacheWrite":0}]}""";
        var directory = Directory.CreateTempSubdirectory("lc-local-token-model-filter-");
        var database = Path.Combine(directory.FullName, "fixture.sqlite");
        SettingsWindow? window = null;
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(rateKey, rates);
            var codex = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "orbit-1", "");
            var claude = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "orbit-1", "");
            var thread = store.CreateThread("fixture", "Fixture", "Model filter", codex);
            var clock = DateTimeOffset.UtcNow;
            var recent = clock.AddHours(-2);
            var earlier = clock.AddDays(-2);
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            raw.Open();
            ChatTurnRecord Append(ModelSelection selection, DateTimeOffset at, long input, long output, long? read = 0, long? write = 0)
            {
                var exec = new TurnExecutionInfo(selection, null, null, SessionScope: new string('A', 64),
                    SessionId: "fixture-native", Status: ThreadStatus.Completed, IsAgentWake: false, NativeSessionConfirmed: true,
                    CodexUsage: selection.Driver == ProviderDriverKind.Codex
                        ? new(new(input, read, output, 0, write), new(999, 0, 999, 0), new(999, 0, 999, 0), 200000, true, false) : null,
                    ClaudeUsage: selection.Driver == ProviderDriverKind.Claude
                        ? new(ClaudeUsageStatus.Complete, false, input, read, write, output, 0) : null);
                var turn = store.AppendTurn(thread.ThreadId, "fixture prompt", "fixture reply", selection,
                    execution: exec, workLog: new("", 1000, [], "fixture reply"));
                Stamp(turn, at.ToString("O", CultureInfo.InvariantCulture));
                return turn;
            }
            void Stamp(ChatTurnRecord turn, string at)
            {
                using var command = raw.CreateCommand();
                command.CommandText = "UPDATE events SET occurred_at=$at WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;";
                command.Parameters.AddWithValue("$at", at);
                command.Parameters.AddWithValue("$thread", thread.ThreadId);
                command.Parameters.AddWithValue("$turn", turn.TurnId);
                Require(command.ExecuteNonQuery() == 1, "exact synthetic completed fixture timestamp");
            }
            string[] Events()
            {
                using var command = raw.CreateCommand();
                command.CommandText = "SELECT sequence || '|' || occurred_at || '|' || payload_json FROM events ORDER BY sequence;";
                using var reader = command.ExecuteReader();
                var items = new List<string>();
                while (reader.Read()) items.Add(reader.GetString(0));
                return items.ToArray();
            }
            var codexTurn = Append(codex, recent, 100, 20);
            Append(claude, recent, 50, 3);
            var orbitTwo = Append(claude with { ModelId = "orbit-2" }, recent, 80, 5);
            Append(claude with { ModelId = "drift-9" }, recent, 40, 7);
            Append(claude with { ModelId = "drift-9" }, earlier, 50, 11);
            Append(claude with { ModelId = "invalid" }, earlier, 3, 2, 2, 2);
            var initial = Events();
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var baseline = observer.ReadLocalUsage();
            Require(baseline.StartedRuns == 6 && baseline.RejectedMeasuredTokenRows == 1 &&
                baseline.MeasuredTokens is { Models.Count: 4, Chart: { } } measured &&
                measured.Chart!.Periods.Sum(row => row.Total) == 366 &&
                baseline.ReferenceCosts?.Rows.Single(row => row.Driver == ProviderDriverKind.Claude && row.ModelId == "orbit-1").Reason == LocalReferenceCostReason.AmbiguousModel &&
                baseline.ReferenceCosts?.Rows.Single(row => row.ModelId == "orbit-2").TotalUsd == "0.0002",
                "actual persisted original driver and model groups, global invalid count, identical cross-driver ID ambiguity, independent exact manual rate");
            var settings = new SettingsViewModel([], [], new ProviderSetup(directory.FullName),
                new ProviderSecrets(Path.Combine(directory.FullName, "fixture-secrets")), []);
            var scheduled = new ScheduledTasksPageViewModel(
                () => throw new InvalidOperationException("Usage fixture must not read schedule storage."),
                () => [], () => [], _ => [],
                _ => throw new InvalidOperationException("Usage fixture must not run a schedule."),
                _ => throw new InvalidOperationException("Usage fixture must not navigate a schedule."),
                _ => false);
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(settings, scheduled);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var reads = 0;
            var holdNext = 0;
            var heldCompleted = 0;
            using var holdEntered = new ManualResetEventSlim();
            using var holdRelease = new ManualResetEventSlim();
            LocalUsageSummary ReadLocal()
            {
                Interlocked.Increment(ref reads);
                var result = observer.ReadLocalUsage();
                if (Interlocked.Exchange(ref holdNext, 0) != 0)
                {
                    holdEntered.Set();
                    if (!holdRelease.Wait(TimeSpan.FromSeconds(12)))
                        throw new InvalidOperationException("Exact synthetic usage read hold expired.");
                    Interlocked.Exchange(ref heldCompleted, 1);
                }
                return result;
            }
            void Bind()
            {
                typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", hidden)!.Invoke(settings,
                    [(Func<LocalUsageSummary>)ReadLocal]);
                typeof(SettingsViewModel).GetMethod("BindLocalHourlyUsageReader", hidden)!.Invoke(settings,
                    [(Func<LocalUsageSummary>)(() => { Interlocked.Increment(ref reads); return observer.ReadLocalUsageLast24Hours(clock); })]);
            }
            Bind();
            if (reload)
                typeof(SettingsViewModel).GetMethod("BindLocalModelRateStore", hidden)!.Invoke(settings, [store]);
            settings.OpenPage("Usage");
            window = new SettingsWindow { DataContext = settings, Width = 1050, Height = 980 };
            var mounted = window;
            mounted.Show(); mounted.Activate();
            string Help(string label) => mounted.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block =>
                block.IsEffectivelyVisible && block.DataContext is SettingRowViewModel row && row.Name == label &&
                block.Text == row.Help)?.Text ?? "";
            string Tokens() => Help(tokenLabel);
            string Reference() => Help(estimateLabel);
            bool Has(string text, string value) => text.Contains(value, StringComparison.Ordinal);
            WaitFor(() => Has(Tokens(), "Codex · orbit-1:") && Has(Tokens(), "Claude · orbit-1:") &&
                Has(Tokens(), "Claude · orbit-2:") && Has(Tokens(), "Claude · drift-9:") &&
                Has(Reference(), "0.0002"), "actual native all-model totals and precomputed rate rows mounted");
            Require(!scheduled.EditorOpen && mounted.FindControl<Grid>("ScheduledEditorOverlay") is { IsEffectivelyVisible: false },
                "actual closed scheduled settings owner and unobscured Usage");
            Console.WriteLine("Native local model filter preflight: mounted all-model counts, exact cross-driver ID and rate ambiguity, global invalid observation, untouched SQLite.");
            var picker = mounted.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(control => control.Name == "LocalTokenModelFilter");
            if (picker is null)
            {
                Console.WriteLine("Native local model filter old outcome: mounted all-model Usage has no exact original-model filter.");
                Require(false, "native exact original model filter missing");
                return;
            }
            static object? Property(object? target, string name) => target?.GetType().GetProperty(name)?.GetValue(target);
            object Choice(ProviderDriverKind? driver, string? id) => picker.Items.Cast<object>().Single(item =>
                Equals(Property(item, "Driver"), driver) && Equals(Property(item, "ModelId"), id));
            void Choose(ProviderDriverKind? driver, string? id)
            {
                var desired = Choice(driver, id);
                var index = picker.Items.Cast<object>().ToList().IndexOf(desired);
                Require(!ReferenceEquals(picker.SelectedItem, desired), "physical filter action must change selected choice");
                var scroll = mounted.FindControl<ScrollViewer>("SettingsScroll")!;
                picker.BringIntoView();
                Pump(100);
                if (picker.TranslatePoint(new Point(picker.Bounds.Width / 2, picker.Bounds.Height / 2), scroll) is { } center)
                    scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + center.Y - scroll.Viewport.Height / 2,
                        0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
                Pump(100);
                var point = picker.TranslatePoint(new Point(picker.Bounds.Width / 2, picker.Bounds.Height / 2), mounted)!.Value;
                var hit = mounted.InputHitTest(point) as Visual;
                Require(hit is not null && (ReferenceEquals(hit, picker) || picker.IsVisualAncestorOf(hit)),
                    "exact mounted filter owns actual pointer hit");
                mounted.MouseMove(point); mounted.MouseDown(point, MouseButton.Left); mounted.MouseUp(point, MouseButton.Left);
                WaitFor(() => picker.IsDropDownOpen && picker.ContainerFromIndex(index) is
                    ComboBoxItem { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 },
                    "actual model ComboBox opens and target option mounts from pointer");
                var item = (ComboBoxItem)picker.ContainerFromIndex(index)!;
                var host = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Filter option host missing.");
                var optionAt = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), host)
                    ?? throw new InvalidOperationException("Filter option has no physical pointer coordinates.");
                Require(host.InputHitTest(optionAt) is Visual optionHit &&
                    (ReferenceEquals(optionHit, item) || item.IsVisualAncestorOf(optionHit)), "exact original model option owns popup pointer");
                host.MouseMove(optionAt); host.MouseDown(optionAt, MouseButton.Left); host.MouseUp(optionAt, MouseButton.Left);
                WaitFor(() => ReferenceEquals(picker.SelectedItem, desired) && !picker.IsDropDownOpen,
                    "physical pointer selects exact original model within actual ComboBox");
            }
            decimal ChartTotal()
            {
                var chart = mounted.GetVisualDescendants().OfType<ListBox>().SingleOrDefault(control =>
                    control.Name == "LocalTokenChartPeriods" && control.IsEffectivelyVisible);
                if (chart is null) return settings.LocalTokenChartBars.Count == 0 ? 0 : -1;
                var bars = chart.Items.Cast<object>().OfType<LocalTokenChartBar>().ToArray();
                return bars.Length == settings.LocalTokenChartBars.Count &&
                    bars.Zip(settings.LocalTokenChartBars).All(pair => ReferenceEquals(pair.First, pair.Second))
                    ? bars.Sum(bar => bar.Period.Total) : -1;
            }
            bool Warning() => Has(Tokens(), "Skipped 1 inspected complete native token candidates") ||
                Has(Tokens(), "在已检查的完整原生 Token 候选中，有 1 条");
            var beforeReads = Volatile.Read(ref reads);
            Require(picker.Items.Count == 5 && ReferenceEquals(picker.SelectedItem, Choice(null, null)) && ChartTotal() == 366,
                "exact four-model roster plus default all choice and matching chart");
            Choose(ProviderDriverKind.Claude, "orbit-1");
            WaitFor(() => Has(Tokens(), "Claude · orbit-1:") && !Has(Tokens(), "Codex · orbit-1:") &&
                !Has(Tokens(), "orbit-2:") && !Has(Tokens(), "drift-9:") && ChartTotal() == 53 &&
                Has(Reference(), "Claude · orbit-1:") && !Has(Reference(), "orbit-2:") &&
                !Has(Reference(), "USD 0."), "exact Claude original ID only; globally ambiguous rate remains unpriced");
            Require(Warning() && Has(Help("本机执行记录"), "6"), "invalid count and run counts remain whole-interval");
            Choose(ProviderDriverKind.Codex, "orbit-1");
            WaitFor(() => Has(Tokens(), "Codex · orbit-1:") && !Has(Tokens(), "Claude · orbit-1:") &&
                ChartTotal() == 120 && Has(Reference(), "Codex · orbit-1:"), "same literal exact other driver counts and own chart");
            Choose(ProviderDriverKind.Claude, "orbit-2");
            WaitFor(() => Has(Tokens(), "Claude · orbit-2:") && !Has(Tokens(), "orbit-1:") && ChartTotal() == 85 &&
                Has(Reference(), "USD 0.0002"), "same snapshot independent exact precomputed rate row");
            var staleChoice = picker.SelectedItem;
            if (reload)
            {
                // Frozen state/usage.test.ts:122 native local-only slice:
                // physical refresh of rates must retain this explicit model
                // identity, not the previous projection/old choice object.
                Control RateControl<T>(string name, Func<T, bool>? match = null) where T : Control =>
                    mounted.GetVisualDescendants().OfType<T>().Single(control =>
                        control.Name == name && control.IsEffectivelyVisible && (match is null || match(control)));
                void PressRate(Control control)
                {
                    var scroll = mounted.FindControl<ScrollViewer>("SettingsScroll")!;
                    control.BringIntoView(); Pump(100);
                    if (control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), scroll) is { } at)
                        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + at.Y - scroll.Viewport.Height / 2,
                            0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
                    Pump(100);
                    var point = Center(control, mounted);
                    Require(mounted.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                        "exact mounted rate control owns actual pointer hit");
                    mounted.MouseMove(point); mounted.MouseDown(point, MouseButton.Left); mounted.MouseUp(point, MouseButton.Left);
                }
                void ReloadRate() => PressRate(RateControl<Button>("ReloadLocalRates"));
                bool SelectedOrbitTwo(decimal total, string cost) => picker.SelectedItem is LocalTokenModelChoice selected &&
                    selected.Driver == ProviderDriverKind.Claude && selected.ModelId == "orbit-2" &&
                    ReferenceEquals(settings.LocalTokenModelChoiceSelection, selected) && ChartTotal() == total &&
                    Has(Tokens(), "Claude · orbit-2:") && !Has(Tokens(), "orbit-1:") && !Has(Tokens(), "drift-9:") &&
                    Has(Reference(), "USD " + cost) && !Has(Reference(), "orbit-1:");
                bool FreshChoice(object? previous, int previousReads) => Volatile.Read(ref reads) > previousReads &&
                    picker.IsEffectivelyVisible && picker.SelectedItem is not null && !ReferenceEquals(picker.SelectedItem, previous) &&
                    settings.LocalTokenChartBars.Count > 0;
                Require(SelectedOrbitTwo(85, "0.0002") && Events().SequenceEqual(initial) &&
                    observer.ReadSetting(rateKey) == rates, "exact physically chosen local model and original current rate");
                Console.WriteLine("Native local Usage filter reload preflight: physically selected Claude orbit-2, exact chart 85 and original reference estimate, untouched SQLite.");
                var priorReads = Volatile.Read(ref reads);
                var feedbackSeenOnReload = false;
                System.ComponentModel.PropertyChangedEventHandler feedbackOnReload = (_, args) =>
                {
                    if (feedbackSeenOnReload || args.PropertyName != nameof(SettingsViewModel.LocalTokenModelChoices)) return;
                    var other = settings.LocalTokenModelChoices.SingleOrDefault(choice =>
                        choice.Driver == ProviderDriverKind.Codex && choice.ModelId == "orbit-1");
                    if (other is null) return;
                    feedbackSeenOnReload = true;
                    settings.LocalTokenModelChoiceSelection = other;
                };
                settings.PropertyChanged += feedbackOnReload;
                try
                {
                    ReloadRate();
                    WaitFor(() => feedbackSeenOnReload && FreshChoice(staleChoice, priorReads),
                        "physical rate reload publishes a newly owned complete snapshot without competing synchronous choice feedback");
                }
                finally { settings.PropertyChanged -= feedbackOnReload; }
                if (ReferenceEquals(picker.SelectedItem, Choice(null, null)) && ChartTotal() == 366 &&
                    Has(Tokens(), "Codex · orbit-1:") && Events().SequenceEqual(initial) && observer.ReadSetting(rateKey) == rates)
                    Console.WriteLine("Native local Usage filter reload OLD red: physical same-owner rate reload reset explicit model to all.");
                Require(SelectedOrbitTwo(85, "0.0002") && !ReferenceEquals(picker.SelectedItem, staleChoice) &&
                    Events().SequenceEqual(initial) && observer.ReadSetting(rateKey) == rates,
                    "same exact current local rate reload must preserve selected model with a new owned choice and no repricing");

                var prior = picker.SelectedItem;
                priorReads = Volatile.Read(ref reads);
                var inputRate = (TextBox)RateControl<TextBox>("LocalRateInput", control =>
                    control.DataContext is LocalModelRateDraft row && row.ModelId == "orbit-2");
                PressRate(inputRate);
                Require(inputRate.IsFocused, "physical rate field owns focus");
                inputRate.SelectAll(); mounted.KeyTextInput("3");
                WaitFor(() => inputRate.Text == "3" && inputRate.DataContext is LocalModelRateDraft { Input: "3" },
                    "actual isolated model rate edit is authored");
                PressRate(RateControl<Button>("SaveLocalRates"));
                WaitFor(() => FreshChoice(prior, priorReads) && SelectedOrbitTwo(85, "0.00028"),
                    "actual rate save refresh retains filter and uses newly computed exact reference row");
                var savedRates = observer.ReadSetting(rateKey);
                Require(savedRates != rates && LocalModelRateTable.TryRead(savedRates, out var currentRates) &&
                    currentRates.Single(rate => rate.ModelId == "orbit-2").Input == 3m &&
                    currentRates.Single(rate => rate.ModelId == "orbit-1").Input == 2m &&
                    Events().SequenceEqual(initial), "actual isolated rate edit only changes requested rate, no events");
                Console.WriteLine("Native local Usage filter reload saved rate: exact selection survives new owned estimate, no external price source or event change.");

                // An older read captures real SQLite bytes before its hold.
                // The newer rate refresh wins; do not restore the older
                // choice, aggregate, or reference estimate after release.
                Interlocked.Exchange(ref holdNext, 1);
                try
                {
                    prior = picker.SelectedItem;
                    ReloadRate();
                    WaitFor(() => holdEntered.IsSet && settings.LocalTokenModelChoiceSelection is null &&
                        settings.LocalTokenChartBars.Count == 0, "actual earlier read captured snapshot and retired stale choice");
                    var extra = Append(claude with { ModelId = "orbit-2" }, recent, 20, 0);
                    var expanded = Events();
                    priorReads = Volatile.Read(ref reads);
                    ReloadRate();
                    WaitFor(() => FreshChoice(prior, priorReads) && SelectedOrbitTwo(105, "0.00034"),
                        "superseding actual rate reload preserves identity across hidden pending choices");
                    var winning = picker.SelectedItem;
                    holdRelease.Set();
                    WaitFor(() => Volatile.Read(ref heldCompleted) == 1, "retired earlier actual read released");
                    Pump(150);
                    Require(ReferenceEquals(picker.SelectedItem, winning) && SelectedOrbitTwo(105, "0.00034") &&
                        Events().SequenceEqual(expanded) && observer.ReadSetting(rateKey) == savedRates,
                        "late earlier result does not override winning model or current estimate");

                    // Remove eligibility from the selected interval using only
                    // the synthetic fixture's exact event timestamps.
                    Stamp(orbitTwo, clock.AddDays(-9).ToString("O", CultureInfo.InvariantCulture));
                    Stamp(extra, clock.AddDays(-9).ToString("O", CultureInfo.InvariantCulture));
                    var withoutModel = Events();
                    priorReads = Volatile.Read(ref reads);
                    ReloadRate();
                    WaitFor(() => FreshChoice(winning, priorReads) && ReferenceEquals(picker.SelectedItem, Choice(null, null)) &&
                        ChartTotal() == 281 && !Has(Tokens(), "orbit-2:"),
                        "actual same-owner refresh with no exact selected model resets to fresh All");
                    settings.LocalTokenModelChoiceSelection = (LocalTokenModelChoice?)winning;
                    Require(ReferenceEquals(picker.SelectedItem, Choice(null, null)) && ChartTotal() == 281 &&
                        Events().SequenceEqual(withoutModel) && observer.ReadSetting(rateKey) == savedRates,
                        "retired model choice cannot reappear or change fixture events");
                }
                finally { holdRelease.Set(); }
                Console.WriteLine("Native local Usage filter reload accepted: actual same-owner reload and save retain fresh exact choice, superseded read cannot overwrite, missing model resets to All.");
                return;
            }
            Choose(null, null);
            WaitFor(() => ChartTotal() == 366 && Has(Tokens(), "drift-9:") && Has(Tokens(), "orbit-1:"), "all reset restores exact snapshot");
            Require(Volatile.Read(ref reads) == beforeReads && Events().SequenceEqual(initial) && observer.ReadSetting(rateKey) == rates,
                "actual model selection projects same snapshot without rescans or persistent mutations");
            Console.WriteLine("Native local model filter vector: actual physical exact driver and original model choices, 53/120/85 and all 366 chart totals, no repricing or rescan.");

            var interval = mounted.GetVisualDescendants().OfType<ComboBox>().Single(control => control.IsEffectivelyVisible &&
                control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
            interval.SelectedIndex = 1;
            WaitFor(() => ChartTotal() == 305 && settings.LocalTokenChartBars.All(bar => bar.Hourly) &&
                ReferenceEquals(picker.SelectedItem, Choice(null, null)), "fresh 24h exact all-model snapshot");
            var choiceProperty = typeof(SettingsViewModel).GetProperty("LocalTokenModelChoiceSelection")!;
            choiceProperty.SetValue(settings, staleChoice);
            Require(ReferenceEquals(picker.SelectedItem, Choice(null, null)) && ChartTotal() == 305,
                "stale previous snapshot choice cannot drive fresh selection");
            // The binding may try preserving a previous index while the
            // source emits a new choices collection. Exercise an explicit
            // synchronous owned-choice observer (not an old-object refusal).
            var choiceListProperty = typeof(SettingsViewModel).GetProperty("LocalTokenModelChoices")!;
            var feedbackSeen = false;
            System.ComponentModel.PropertyChangedEventHandler feedback = (_, args) =>
            {
                if (feedbackSeen || args.PropertyName != "LocalTokenModelChoices" ||
                    choiceListProperty.GetValue(settings) is not System.Collections.IEnumerable newChoices) return;
                var owned = newChoices.Cast<object>().SingleOrDefault(item =>
                    Equals(Property(item, "Driver"), ProviderDriverKind.Claude) &&
                    Equals(Property(item, "ModelId"), "orbit-2"));
                if (owned is null) return;
                feedbackSeen = true;
                choiceProperty.SetValue(settings, owned);
            };
            settings.PropertyChanged += feedback;
            try
            {
                interval.SelectedIndex = 0;
                WaitFor(() => feedbackSeen && ChartTotal() == 366 && !settings.LocalTokenChartBars[0].Hourly &&
                    ReferenceEquals(picker.SelectedItem, Choice(null, null)),
                    "new owned choice emitted synchronously during publication cannot override all reset or mounted chart");
            }
            finally { settings.PropertyChanged -= feedback; }
            Console.WriteLine("Native local model filter publication: mounted ListBox tracks exact selected chart, synchronous newly owned choice feedback cannot override fresh all reset.");

            var normal = recent.ToString("O", CultureInfo.InvariantCulture);
            Stamp(codexTurn, normal.Replace("+00:00", "+01:00", StringComparison.Ordinal));
            Bind();
            WaitFor(() => picker.IsEffectivelyVisible && settings.LocalTokenChartBars.Count == 0 &&
                Has(Tokens(), "Claude · orbit-2:"), "malformed global timestamp suppresses chart but permits exact raw filter");
            Choose(ProviderDriverKind.Claude, "orbit-2");
            WaitFor(() => Has(Tokens(), "Claude · orbit-2:") && !Has(Tokens(), "orbit-1:") &&
                settings.LocalTokenChartBars.Count == 0 && ChartTotal() == 0 && Has(Reference(), "0.0002"), "selected valid model cannot resurrect globally suppressed chart");
            Stamp(codexTurn, normal);

            var status = mounted.GetVisualDescendants().OfType<TextBlock>()
                .Select(block => block.DataContext).OfType<SettingRowViewModel>().First(row => row.Name == "本机记录状态");
            var switched = false;
            System.ComponentModel.PropertyChangedEventHandler leave = (_, args) =>
            {
                if (!switched && args.PropertyName == nameof(SettingRowViewModel.Help) &&
                    status.Help.Contains('·') && settings.SelectedPage?.Name == "Usage")
                { switched = true; settings.OpenPage("General"); }
            };
            status.PropertyChanged += leave;
            Bind();
            WaitFor(() => switched && settings.SelectedPage?.Name == "General", "actual synchronous completed-status observer retires Usage owner");
            status.PropertyChanged -= leave;
            Require(!settings.HasLocalTokenChart && choiceProperty.GetValue(settings) is null,
                "retired Usage owner cannot publish model selection or chart after synchronous status notification");
            settings.OpenPage("Usage");
            WaitFor(() => mounted.GetVisualDescendants().OfType<ComboBox>().Any(control =>
                control.Name == "LocalTokenModelFilter" && control.IsEffectivelyVisible), "fresh mounted filter");
            picker = mounted.GetVisualDescendants().OfType<ComboBox>().Single(control =>
                control.Name == "LocalTokenModelFilter" && control.IsEffectivelyVisible);
            WaitFor(() => ChartTotal() == 366 && picker.IsEffectivelyVisible &&
                ReferenceEquals(picker.SelectedItem, Choice(null, null)), "fresh visit gets new complete all-model snapshot");
            Require(Events().SequenceEqual(initial) && observer.ReadSetting(rateKey) == rates && observer.ReadSetting("providers.configured") == "[]",
                "all filter/page/interval selections and reads leave exact synthetic source untouched");
            Console.WriteLine("Native local model filter controls: interval reset and stale choice refusal, globally malformed chart stays suppressed, synchronous page retirement and fresh recovery.");
            Console.WriteLine("Native local model filter accepted: exact original driver and literal model projection of existing bounded local snapshot; no alias, provider or billing claim.");
        }
        finally
        {
            window?.Close();
            SqliteConnection.ClearAllPools();
            directory.Delete(true);
        }
    }
}
