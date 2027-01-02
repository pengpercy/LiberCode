using System.Globalization;
using Avalonia;
using Avalonia.Automation;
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
    // Frozen usageAggregation.test.ts:152 exact hourly request and event starts.
    // Already-admitted synthetic local root counts only. Native UTC labels are
    // retained; no upstream LA day/remote/provider/account/billing claim.
    internal static void NativeUsageExactHourly152()
    {
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated Linux local synthetic usage fixture");
        const string model = "claude-fable-5", rateKey = "desktop.usage.local-model-rates.v1";
        const string rates = """{"revision":"11111111111111111111111111111111","rates":[{"model":"claude-fable-5","input":10,"output":50,"cacheRead":1,"cacheWrite":12.5}]}""";
        static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
        var start = At("2026-08-06T04:37:00Z");
        var end = At("2026-08-07T04:37:00Z");
        var event1 = At("2026-08-07T02:40:13.944Z");
        var event2 = At("2026-08-07T03:40:13.944Z");
        var expected1 = At("2026-08-07T02:37:00Z");
        var expected2 = At("2026-08-07T03:37:00Z");
        var day = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(-2), TimeSpan.Zero);
        Require(day > end.AddDays(8), "daily UTC regression independent from exact historical frozen hour interval");
        using var fixture = new TempInspectorFindDirectory();
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"), (rateKey, rates)]);
        var claude = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, model, "");
        var codex = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "boundary-codex", "");
        var thread = store.CreateThread("fixture", "Fixture", "Exact hourly chart", claude);
        using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        sql.Open();
        Append(claude, event1, 1110, 50, 1000, 10);
        Append(claude, event2, 1110, 50, 1000, 10);
        Append(codex, start, 1, 0); // exact left boundary admitted
        Append(codex, start.AddTicks(-1), 99, 0); // strict left refusal
        Append(codex, end, 99, 0); // strict right refusal
        Append(claude, day.AddHours(12), 1110, 50, 1000, 10); // independent daily UTC sample
        var events = Events();
        var daily = observer.ReadLocalUsage();
        var hourly = observer.ReadLocalUsageLast24Hours(end);
        Require(daily.MeasuredTokens is { Chart: { Hourly: false } dailyChart } &&
            dailyChart.Periods.Count is 7 or 8 && dailyChart.Periods.Single(p => p.BucketStart == day) is
                { Claude: 1160, ClaudeRecords: 1, CodexRecords: 0 } &&
            dailyChart.Periods.All(p => p.BucketStart.Offset == TimeSpan.Zero && p.BucketStart.TimeOfDay == TimeSpan.Zero) &&
            daily.ReferenceCosts?.Rows.Single().TotalUsd == "0.004625",
            "daily unchanged existing UTC midnight buckets and precise manual reference amount");
        Require(hourly.MeasuredTokens is { Chart.Hourly: true, Models.Count: 2 } &&
            hourly.MeasuredTokens.Models.Single(m => m.ModelId == model) is
                { Records: 2, Input: 2220, Output: 100, CacheRead: 2000, CacheWrite: 20 } &&
            hourly.MeasuredTokens.Models.Single(m => m.ModelId == "boundary-codex") is { Records: 1, Input: 1, Output: 0 } &&
            hourly.ReferenceCosts?.Rows.Single(r => r.ModelId == model) is { Reason: LocalReferenceCostReason.Priced, TotalUsd: "0.00925" } &&
            hourly.ReferenceCosts.Rows.Single(r => r.ModelId == "boundary-codex").Reason == LocalReferenceCostReason.UnsupportedDriver,
            "exact frozen observed counts and current native manual rates, half-open edges exclude both controls");
        var source = hourly.MeasuredTokens!.Chart!;
        var sourceCost = hourly.ReferenceCosts!.Chart!;
        var ownSource = hourly.MeasuredTokens.ModelCharts.Single(c => c.ModelId == model).Chart;
        var ownCost = hourly.ReferenceCosts.ModelCharts.Single(c => c.ModelId == model).Chart;
        Require(source.Periods.Count is 24 or 25 && source.Periods.First().From == start &&
            source.Periods.Last().Through == end && source.Periods.All(p => !p.IncludeThrough) &&
            source.Periods.Sum(p => p.Total) == 2321 && source.Periods.Sum(p => p.Records) == 3 &&
            sourceCost.Periods.Sum(p => p.PricedRecords) == 2 && sourceCost.Periods.Sum(p => p.UnpricedRecords) == 1 &&
            sourceCost.Periods.Sum(p => decimal.Parse(p.KnownUsd ?? "0", CultureInfo.InvariantCulture)) == .00925m &&
            source.Periods.Select(Scope).SequenceEqual(ownSource.Periods.Select(Scope)) &&
            source.Periods.Select(Scope).SequenceEqual(sourceCost.Periods.Select(p => Scope(p.Scope))) &&
            source.Periods.Select(Scope).SequenceEqual(ownCost.Periods.Select(p => Scope(p.Scope))),
            "same snapshot all/model token and reference cost periods share exact interval and existing aggregate");

        var settings = new SettingsViewModel([], [], new ProviderSetup(fixture.Root.FullName),
            new ProviderSecrets(Path.Combine(fixture.Root.FullName, "fixture-secrets")), []);
        settings.ScheduledTasks = new ScheduledTasksPageViewModel(
            () => throw new InvalidOperationException("Usage fixture must not read schedule storage."),
            () => [], () => [], _ => [],
            _ => throw new InvalidOperationException("Usage fixture must not run a schedule."),
            _ => throw new InvalidOperationException("Usage fixture must not navigate a schedule."), _ => false);
        settings.StopProviderBackgroundRefresh();
        var reads = 0;
        settings.BindLocalUsageReader(() => { Interlocked.Increment(ref reads); return observer.ReadLocalUsage(); });
        settings.BindLocalHourlyUsageReader(() => { Interlocked.Increment(ref reads); return observer.ReadLocalUsageLast24Hours(end); });
        settings.BindLocalModelRateStore(store);
        settings.OpenPage("Usage");
        var mounted = new SettingsWindow { DataContext = settings, Width = 1050, Height = 980 };
        try
        {
            mounted.Show(); mounted.Activate();
            WaitFor(() => mounted.GetVisualDescendants().OfType<ListBox>().Any(c => c.Name == "LocalTokenChartPeriods" && c.IsEffectivelyVisible) &&
                mounted.GetVisualDescendants().OfType<ListBox>().Any(c => c.Name == "LocalReferenceCostChartPeriods" && c.IsEffectivelyVisible) &&
                mounted.GetVisualDescendants().OfType<ComboBox>().Any(c => c.Name == "LocalTokenModelFilter" && c.IsEffectivelyVisible),
                "actual mounted local Usage token, cost and exact model controls are realized");
            var tokenChart = Find<ListBox>("LocalTokenChartPeriods");
            var costChart = Find<ListBox>("LocalReferenceCostChartPeriods");
            var modelPicker = Find<ComboBox>("LocalTokenModelFilter");
            var intervalPicker = mounted.GetVisualDescendants().OfType<ComboBox>().Single(control =>
                control.IsEffectivelyVisible && control.DataContext is SettingRowViewModel { Name: "本机统计时段" });
            WaitFor(() => settings.LocalTokenChartBars.Count is 7 or 8 && settings.LocalTokenChartBars.Any(b =>
                b.Period.BucketStart == day && b.Period.Total == 1160) && tokenChart.IsEffectivelyVisible && costChart.IsEffectivelyVisible,
                "actual independent daily UTC chart and local reference cost mount");
            Require(settings.ScheduledTasks is { EditorOpen: false } && mounted.FindControl<Grid>("ScheduledEditorOverlay") is
                { IsEffectivelyVisible: false } && intervalPicker.SelectedIndex == 0 && Durable(),
                "real daily mounted settings owner and original durable synthetic records");
            var dailyBars = settings.LocalTokenChartBars.Select(b => b.Period).ToArray();
            Choose(intervalPicker, 1);
            WaitFor(() => settings.LocalTokenChartBars.Count == source.Periods.Count && settings.LocalTokenChartBars.All(b => b.Hourly) &&
                settings.LocalTokenChartBars.Sum(b => b.Period.Total) == 2321 && settings.LocalReferenceCostChartBars.Count == source.Periods.Count,
                "physical 24h interval mounts exact historical synthetic local counts and current rate chart");
            Require(settings.LocalTokenChartBars.Select(b => b.Period).SequenceEqual(source.Periods) &&
                settings.LocalReferenceCostChartBars.Select(b => b.Period).SequenceEqual(sourceCost.Periods) &&
                Rows<LocalTokenChartBar>(tokenChart).Length == source.Periods.Count &&
                Rows<LocalReferenceCostChartBar>(costChart).Length == source.Periods.Count && Durable(),
                "all mounted period rows match actual local read snapshot");
            var count = Volatile.Read(ref reads);
            var modelIndex = modelPicker.Items.Cast<LocalTokenModelChoice>().Select((choice, index) => (choice, index))
                .Single(pair => pair.choice.Driver == ProviderDriverKind.Claude && pair.choice.ModelId == model).index;
            Choose(modelPicker, modelIndex);
            WaitFor(() => settings.LocalTokenChartBars.Sum(b => b.Period.Total) == 2320 &&
                settings.LocalReferenceCostChartBars.Sum(b => b.Period.UnpricedRecords) == 0,
                "physical exact model filter removes control without rereading or repricing");
            Require(settings.LocalTokenChartBars.Select(b => b.Period).SequenceEqual(ownSource.Periods) &&
                settings.LocalReferenceCostChartBars.Select(b => b.Period).SequenceEqual(ownCost.Periods) &&
                Volatile.Read(ref reads) == count && Durable(), "same snapshot model period projection preserves exact scope/cost");
            var nonempty = settings.LocalTokenChartBars.Where(b => b.Period.Records > 0).ToArray();
            Require(nonempty.Length == 2 && nonempty.All(b => b.Period is { Total: 1160, Records: 1 }) &&
                nonempty[0].Period.From <= event1 && event1 < nonempty[0].Period.Through &&
                nonempty[1].Period.From <= event2 && event2 < nonempty[1].Period.Through,
                "exact two frozen events are independently mounted under their actual computed periods");
            var first = Rows<LocalTokenChartBar>(tokenChart).Single(row => ReferenceEquals(row.DataContext, nonempty[0]));
            Bring(tokenChart); first.BringIntoView(); Pump(100);
            Require(!ReferenceEquals(tokenChart.SelectedItem, nonempty[0]), "physical token scrubber starts at last observed period");
            Press(first);
            WaitFor(() => ReferenceEquals(tokenChart.SelectedItem, nonempty[0]) &&
                Find<SelectableTextBlock>("LocalTokenChartDetail").Text == nonempty[0].Detail,
                "actual physical token bucket and exact visible detail match selected period");
            var firstCost = settings.LocalReferenceCostChartBars.Single(b => b.Period.Scope.BucketStart == nonempty[0].Period.BucketStart);
            Require(firstCost.Period.KnownUsd == "0.004625" && firstCost.Period.PricedRecords == 1 && firstCost.Period.UnpricedRecords == 0,
                "selected token period has exact corresponding known manual reference estimate");
            var costRow = Rows<LocalReferenceCostChartBar>(costChart).Single(row => ReferenceEquals(row.DataContext, firstCost));
            Bring(costChart); costRow.BringIntoView(); Pump(100); Press(costRow);
            WaitFor(() => ReferenceEquals(costChart.SelectedItem, firstCost) &&
                Find<SelectableTextBlock>("LocalReferenceCostChartDetail").Text == firstCost.Detail,
                "actual physical reference cost bucket presents exact same period and known amount");
            Require(Volatile.Read(ref reads) == count && Durable(), "physical model and both scrubbers never reread or mutate synthetic source");
            var dates = nonempty.Select(b => b.Period.BucketStart).ToArray();
            var correct = source.Periods.Count == 24 && source.Periods.Select(p => p.BucketStart).SequenceEqual(
                Enumerable.Range(0, 24).Select(i => start.AddHours(i))) && source.Periods.All(p => p.BucketStart == p.From && p.Through - p.From == TimeSpan.FromHours(1)) &&
                dates.SequenceEqual(new[] { expected1, expected2 });
            Console.WriteLine("Native usage exact hourly :152 preflight: exact frozen request/events, physical mounted UTC daily/24h and model/token/cost selection, same local snapshot and aggregate, half-open edges and immutable events/rates.");
            Console.WriteLine($"Native usage exact hourly :152 measured: buckets={source.Periods.Count}, first={dates[0]:O}, second={dates[1]:O}, total=2321, filtered=2320, priced=0.00925.");
            if (!correct)
            {
                Require(source.Periods.Count == 25 && dates.SequenceEqual(new[] { expected1.AddMinutes(-37), expected2.AddMinutes(-37) }) &&
                    source.Periods.First().BucketStart == start.AddMinutes(-37) && source.Periods.First().Through == start.AddMinutes(23) &&
                    source.Periods.Last().From == end.AddMinutes(-37), "genuine preexisting 25 wall-hour partial edge design, not arbitrary failed measurement");
                Console.WriteLine("Native usage exact hourly :152 old outcome: actual 25 wall-hour partial edge buckets and frozen event starts 02:00/03:00 instead of 24 exact 04:37-anchored periods; observation and cost totals intact.");
            }
            Choose(intervalPicker, 0);
            WaitFor(() => settings.LocalTokenChartBars.Any(b => !b.Hourly && b.Period.BucketStart == day && b.Period.Total == 1160),
                "physical daily UTC return preserves independent earlier chart");
            var returnedDaily = settings.LocalTokenChartBars.Select(b => b.Period).ToArray();
            Require(returnedDaily.Select(p => (p.BucketStart, p.Codex, p.Claude, p.CodexRecords, p.ClaudeRecords, p.IncludeThrough))
                    .SequenceEqual(dailyBars.Select(p => (p.BucketStart, p.Codex, p.Claude, p.CodexRecords, p.ClaudeRecords, p.IncludeThrough))) &&
                returnedDaily.Skip(1).SkipLast(1).SequenceEqual(dailyBars.Skip(1).SkipLast(1)) && Durable(),
                "daily UTC bucket starts/counts and complete interior periods unchanged; live edge bounds remain current");
            Require(correct, "native usage exact hourly :152 regression: actual 24h chart must use 24 exact request-start hourly buckets, frozen event starts 02:37 and 03:37");
            Console.WriteLine("Native usage exact hourly :152 accepted: 24 exact request-start UTC hourly periods, frozen event starts 02:37/03:37, physical model and token/reference scrubbers, daily UTC and totals/source unchanged.");
        }
        finally { mounted.Close(); }

        void Append(ModelSelection selection, DateTimeOffset at, long input, long output, long read = 0, long write = 0)
        {
            var execution = new TurnExecutionInfo(selection, null, null, SessionScope: new string('A', 64),
                SessionId: "fixture-native", Status: ThreadStatus.Completed, IsAgentWake: false, NativeSessionConfirmed: true,
                CodexUsage: selection.Driver == ProviderDriverKind.Codex
                    ? new(new(input, 0, output, 0), new(999, 0, 999, 0), new(999, 0, 999, 0), 200000, true, false) : null,
                ClaudeUsage: selection.Driver == ProviderDriverKind.Claude
                    ? new(ClaudeUsageStatus.Complete, false, input, read, write, output, 0) : null);
            var turn = store.AppendTurn(thread.ThreadId, "fixture prompt", "fixture reply", selection,
                execution: execution, workLog: new("", 1000, [], "fixture reply"));
            using var command = sql.CreateCommand();
            command.CommandText = "UPDATE events SET occurred_at=$at WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn";
            command.Parameters.AddWithValue("$at", at.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$thread", thread.ThreadId);
            command.Parameters.AddWithValue("$turn", turn.TurnId);
            Require(command.ExecuteNonQuery() == 1, "exact isolated synthetic event timestamp");
        }
        string[] Events()
        {
            using var command = sql.CreateCommand();
            command.CommandText = "SELECT sequence || '|' || occurred_at || '|' || payload_json FROM events ORDER BY sequence";
            using var reader = command.ExecuteReader();
            var result = new List<string>();
            while (reader.Read()) result.Add(reader.GetString(0));
            return result.ToArray();
        }
        bool Durable() => Events().SequenceEqual(events) && observer.ReadSetting(rateKey) == rates &&
            observer.ReadSetting("providers.configured") == "[]";
        static (DateTimeOffset, DateTimeOffset, DateTimeOffset, bool) Scope(LocalTokenPeriod p) => (p.BucketStart, p.From, p.Through, p.IncludeThrough);
        T Find<T>(string name) where T : Control => mounted.GetVisualDescendants().OfType<T>().Single(item => item.Name == name);
        static ListBoxItem[] Rows<T>(ListBox list) => list.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(row => row.IsEffectivelyVisible && row.DataContext is T).ToArray();
        void Bring(Control control)
        {
            var scroll = mounted.FindControl<ScrollViewer>("SettingsScroll")!;
            control.BringIntoView(); Pump(100);
            if (control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), scroll) is { } point)
                scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + point.Y - scroll.Viewport.Height / 2,
                    0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
            Pump(100);
        }
        void Press(Control control)
        {
            var host = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("Missing exact pointer host.");
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
            Require(host.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                "exact actual local usage control owns physical pointer");
            host.MouseMove(point); host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left); Pump(100);
        }
        void Choose(ComboBox picker, int index)
        {
            Require(picker.SelectedIndex != index, "fixture must select a different actual option");
            Bring(picker); Press(picker);
            WaitFor(() => picker.IsDropDownOpen && picker.ContainerFromIndex(index) is
                ComboBoxItem { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 }, "actual usage option mounts in physical popup");
            Press((ComboBoxItem)picker.ContainerFromIndex(index)!);
            WaitFor(() => picker.SelectedIndex == index && !picker.IsDropDownOpen, "physical exact usage option selected");
        }
    }
}
