using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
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
    // Frozen usageChartData :33/:53, strictly local already priced manual-rate
    // amounts only. Codex and ambiguous models remain unpriced, never guessed.
    internal static void NativeLocalReferenceCostChart()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string rateKey = "desktop.usage.local-model-rates.v1";
        const string rates = """
            {"revision":"11111111111111111111111111111111","rates":[
            {"model":"orbit","input":2,"output":4,"cacheRead":1,"cacheWrite":3},
            {"model":"zero","input":0,"output":0,"cacheRead":0,"cacheWrite":0},
            {"model":"shared","input":2,"output":4,"cacheRead":1,"cacheWrite":3}]}
            """;
        using var fixture = new TempInspectorFindDirectory();
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"), (rateKey, rates)]);
        var clock = DateTimeOffset.UtcNow;
        var first = new DateTimeOffset(clock.UtcDateTime.Date.AddDays(-3), TimeSpan.Zero);
        var third = first.AddDays(2);
        var codex = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "unpriced", "");
        var claude = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "orbit", "");
        var thread = store.CreateThread("fixture", "Fixture", "Local manual reference chart", claude);
        using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        sql.Open();
        ChatTurnRecord Append(ModelSelection selection, DateTimeOffset at, long input, long read)
        {
            var exec = new TurnExecutionInfo(selection, null, null, SessionScope: new string('A', 64),
                SessionId: "fixture-native", Status: ThreadStatus.Completed, IsAgentWake: false, NativeSessionConfirmed: true,
                CodexUsage: selection.Driver == ProviderDriverKind.Codex
                    ? new(new(input, read, 0, 0, 0), new(999, 0, 999, 0), new(999, 0, 999, 0), 200000, true, false) : null,
                ClaudeUsage: selection.Driver == ProviderDriverKind.Claude
                    ? new(ClaudeUsageStatus.Complete, false, input, read, 0, 0, 0) : null);
            var turn = store.AppendTurn(thread.ThreadId, "fixture prompt", "fixture reply", selection,
                execution: exec, workLog: new("", 1000, [], "fixture reply"));
            Stamp(turn, at.ToString("O", CultureInfo.InvariantCulture));
            return turn;
        }
        void Stamp(ChatTurnRecord turn, string at)
        {
            using var command = sql.CreateCommand();
            command.CommandText = "UPDATE events SET occurred_at=$at WHERE thread_id=$thread AND event_type='turn.completed' AND json_extract(payload_json,'$.turnId')=$turn;";
            command.Parameters.AddWithValue("$at", at);
            command.Parameters.AddWithValue("$thread", thread.ThreadId);
            command.Parameters.AddWithValue("$turn", turn.TurnId);
            Require(command.ExecuteNonQuery() == 1, "exact synthetic event timestamp");
        }
        string[] Events()
        {
            using var command = sql.CreateCommand();
            command.CommandText = "SELECT sequence || '|' || occurred_at || '|' || payload_json FROM events ORDER BY sequence;";
            using var reader = command.ExecuteReader();
            var result = new List<string>();
            while (reader.Read()) result.Add(reader.GetString(0));
            return result.ToArray();
        }
        var firstTurn = Append(claude, first.AddHours(2), 2_000_000, 1_000_000);
        Append(codex, first.AddHours(3), 300, 0);
        Append(claude, third.AddHours(2), 1_000_000, 0);
        Append(codex with { ModelId = "shared" }, first.AddDays(-1).AddHours(2), 1_000_000, 0);
        Append(claude with { ModelId = "shared" }, third.AddHours(3), 1_000_000, 0);
        // Actual measured positive tokens with explicitly zero manual rate
        // in a separate completed UTC day, never a missing observation.
        Append(claude with { ModelId = "zero" }, first.AddDays(-2).AddHours(2), 100, 0);
        var initial = Events();
        var snapshot = observer.ReadLocalUsage();
        var reference = snapshot.ReferenceCosts ?? throw new InvalidOperationException("Missing existing manual reference aggregate.");
        Require(reference.Rows.Single(row => row.ModelId == "orbit").TotalUsd == "5" &&
            reference.Rows.Single(row => row.ModelId == "unpriced").Reason == LocalReferenceCostReason.UnsupportedDriver &&
            reference.Rows.Single(row => row.Driver == ProviderDriverKind.Claude && row.ModelId == "shared").Reason ==
                LocalReferenceCostReason.AmbiguousModel && reference.Rows.Single(row => row.ModelId == "zero").TotalUsd == "0",
            "already accepted exact aggregate local rate projection and explicit unsupported/ambiguous/zero contrasts");
        var settings = new SettingsViewModel([], [], new ProviderSetup(fixture.Root.FullName),
            new ProviderSecrets(Path.Combine(fixture.Root.FullName, "fixture-secrets")), []);
        var scheduled = new ScheduledTasksPageViewModel(
            () => throw new InvalidOperationException("Usage fixture must not read schedule storage."),
            () => [], () => [], _ => [],
            _ => throw new InvalidOperationException("Usage fixture must not run a schedule."),
            _ => throw new InvalidOperationException("Usage fixture must not navigate a schedule."),
            _ => false);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(settings, scheduled);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
        var reads = 0;
        LocalUsageSummary ReadLocal() { Interlocked.Increment(ref reads); return observer.ReadLocalUsage(); }
        typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", hidden)!.Invoke(settings, [(Func<LocalUsageSummary>)ReadLocal]);
        typeof(SettingsViewModel).GetMethod("BindLocalModelRateStore", hidden)!.Invoke(settings, [store]);
        settings.OpenPage("Usage");
        var mounted = new SettingsWindow { DataContext = settings, Width = 1050, Height = 980 };
        try
        {
            mounted.Show(); mounted.Activate();
            static object? Property(object? owner, string name) => owner?.GetType().GetProperty(name)?.GetValue(owner);
            var picker = mounted.GetVisualDescendants().OfType<ComboBox>().Single(item => item.Name == "LocalTokenModelFilter");
            WaitFor(() => picker.IsEffectivelyVisible && picker.Items.Count > 1 && settings.LocalTokenChartBars.Count > 0,
                "actual existing local model selector and token chart mounted");
            Require(ReferenceEquals(picker.SelectedItem, settings.LocalTokenModelChoices.Single(choice => choice.Driver is null)) &&
                !scheduled.EditorOpen && mounted.FindControl<Grid>("ScheduledEditorOverlay") is { IsEffectivelyVisible: false } &&
                Events().SequenceEqual(initial) && observer.ReadSetting(rateKey) == rates,
                "actual all-model token projection and untouched fixture before cost chart");
            Console.WriteLine("Native local reference cost chart preflight: exact aggregate manual estimates and unpriced/ambiguous/zero observations, actual token chart mounted.");
            var chartCandidate = mounted.GetVisualDescendants().OfType<ListBox>().SingleOrDefault(item => item.Name == "LocalReferenceCostChartPeriods");
            if (chartCandidate is null && Property(snapshot.ReferenceCosts, "Chart") is null)
                Console.WriteLine("Native local reference cost chart OLD red: accepted aggregate estimates have no period projection or actual mounted cost chart.");
            Require(chartCandidate is not null && Property(snapshot.ReferenceCosts, "Chart") is not null,
                "actual native manual reference-cost chart missing");
            var chart = chartCandidate ?? throw new InvalidOperationException("Missing actual mounted cost chart.");
            ListBoxItem[] Rows() => chart.GetVisualDescendants().OfType<ListBoxItem>()
                .Where(item => item.IsEffectivelyVisible && item.DataContext is not null).ToArray();
            DateTimeOffset Date(object row) => (DateTimeOffset)Property(Property(Property(row, "Period"), "Scope"), "BucketStart")!;
            object Period(object row) => Property(row, "Period")!;
            string? Known(object row) => Property(Period(row), "KnownUsd") as string;
            int Priced(object row) => (int)Property(Period(row), "PricedRecords")!;
            int Unpriced(object row) => (int)Property(Period(row), "UnpricedRecords")!;
            double Height(object row) => (double)Property(row, "Height")!;
            ListBoxItem Row(DateTimeOffset date) => Rows().Single(row => Date(row.DataContext!) == date);
            WaitFor(() => Rows().Length is 7 or 8 && Rows().Any(row => Date(row.DataContext!) == first), "actual UTC cost period rows mounted");
            var busiest = Row(first);
            var empty = Row(first.AddDays(1));
            var later = Row(third);
            var unsupported = Row(first.AddDays(-1));
            var zero = Row(first.AddDays(-2));
            var retiredBar = busiest.DataContext!;
            Require(Known(busiest.DataContext!) == "3" && Priced(busiest.DataContext!) == 1 && Unpriced(busiest.DataContext!) == 1 &&
                Height(busiest.DataContext!) == 80 && Known(empty.DataContext!) is null && Height(empty.DataContext!) == 0 &&
                Priced(empty.DataContext!) == 0 && Unpriced(empty.DataContext!) == 0 &&
                Known(later.DataContext!) == "2" && Priced(later.DataContext!) == 1 && Unpriced(later.DataContext!) == 1 &&
                Math.Abs(Height(later.DataContext!) - 80 * 2.0 / 3) < 0.00001 &&
                Known(unsupported.DataContext!) is null && Priced(unsupported.DataContext!) == 0 && Unpriced(unsupported.DataContext!) == 1 &&
                Known(zero.DataContext!) == "0" && Priced(zero.DataContext!) == 1 && Unpriced(zero.DataContext!) == 0,
                "exact known manual reference 3/empty/2, unpriced-only and explicit known-zero, no invented Codex amount");
            var peak = busiest.GetVisualDescendants().OfType<Border>().Single(item => item.Name == "LocalKnownReferenceCostSegment");
            Require(peak.Height == 80 && Math.Abs(peak.Bounds.Height - 80) < 0.01,
                "actual mounted native cost bar reaches exact peak geometry");

            void Bring(Control control)
            {
                var outer = mounted.FindControl<ScrollViewer>("SettingsScroll")!;
                control.BringIntoView(); Pump(100);
                if (control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), outer) is { } at)
                    outer.Offset = new Vector(outer.Offset.X, Math.Clamp(outer.Offset.Y + at.Y - outer.Viewport.Height / 2,
                        0, Math.Max(0, outer.Extent.Height - outer.Viewport.Height)));
                Pump(100);
            }
            void Press(Control control)
            {
                var point = Center(control, mounted);
                Require(mounted.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)), "exact actual reference chart control owns physical hit");
                mounted.MouseMove(point); mounted.MouseDown(point, MouseButton.Left); mounted.MouseUp(point, MouseButton.Left);
                Pump(80);
            }
            var previous = chart.SelectedItem;
            Bring(chart); busiest.BringIntoView(); Pump(100);
            Require(ReferenceEquals(previous, chart.SelectedItem) && !ReferenceEquals(previous, busiest.DataContext),
                "viewport preparation preserves prior selection");
            Press(busiest);
            var detail = mounted.GetVisualDescendants().OfType<SelectableTextBlock>().Single(item => item.Name == "LocalReferenceCostChartDetail");
            Require(ReferenceEquals(chart.SelectedItem, busiest.DataContext) && detail.Text?.Contains("USD 3", StringComparison.Ordinal) == true &&
                (detail.Text?.Contains("未定价 1 条", StringComparison.Ordinal) == true ||
                 detail.Text?.Contains("1 unpriced", StringComparison.Ordinal) == true), "physical scrubber shows exact known subtotal and unpriced count");
            mounted.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            mounted.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null); Pump(100);
            Require(ReferenceEquals(chart.SelectedItem, empty.DataContext) &&
                (detail.Text?.Contains("无完整本机观测", StringComparison.Ordinal) == true ||
                 detail.Text?.Contains("No complete local observation", StringComparison.Ordinal) == true),
                "physical right key scrubs the exact empty next period, never known zero");
            Console.WriteLine("Native local reference cost chart vector: actual 3/empty/2 peak geometry and physical pointer/keyboard scrubber distinguish unpriced and zero.");

            var beforeReads = Volatile.Read(ref reads);
            void Choose(ProviderDriverKind? driver, string? id)
            {
                var old = picker.SelectedItem;
                var target = picker.Items.Cast<LocalTokenModelChoice>().Single(choice => choice.Driver == driver && choice.ModelId == id);
                Require(!ReferenceEquals(old, target), "fixture must change model choice");
                var index = picker.Items.Cast<object>().ToList().IndexOf(target);
                Bring(picker); Press(picker);
                WaitFor(() => picker.IsDropDownOpen && picker.ContainerFromIndex(index) is
                    ComboBoxItem { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 },
                    "actual model ComboBox opens and target option mounts from pointer");
                var item = (ComboBoxItem)picker.ContainerFromIndex(index)!;
                var host = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Filter option host missing.");
                var optionAt = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), host)
                    ?? throw new InvalidOperationException("Filter option has no physical pointer coordinates.");
                Require(host.InputHitTest(optionAt) is Visual optionHit &&
                    (ReferenceEquals(optionHit, item) || item.IsVisualAncestorOf(optionHit)),
                    "exact original model option owns popup pointer");
                host.MouseMove(optionAt); host.MouseDown(optionAt, MouseButton.Left); host.MouseUp(optionAt, MouseButton.Left);
                WaitFor(() => ReferenceEquals(picker.SelectedItem, target) && !picker.IsDropDownOpen,
                    "actual physically selected exact native model");
            }
            Choose(ProviderDriverKind.Claude, "shared");
            WaitFor(() => Rows().Length is 7 or 8 && Rows().Any(row => Date(row.DataContext!) == third) &&
                Unpriced(Row(third).DataContext!) == 1 && Known(Row(third).DataContext!) is null, "globally ambiguous model stays unpriced after exact filter");
            Require(priorSelectionRetired() && Events().SequenceEqual(initial) && Volatile.Read(ref reads) == beforeReads,
                "model selection uses already projected same snapshot and rejects retired period");
            bool priorSelectionRetired()
            {
                var chosen = chart.SelectedItem;
                typeof(SettingsViewModel).GetProperty("LocalReferenceCostChartSelection")!.SetValue(settings, retiredBar);
                return ReferenceEquals(chosen, chart.SelectedItem);
            }
            Choose(ProviderDriverKind.Claude, "orbit");
            WaitFor(() => Rows().Length is 7 or 8 && Known(Row(first).DataContext!) == "3" && Unpriced(Row(first).DataContext!) == 0,
                "exact model filters known chart with no rescan or different rate context");

            var rateField = mounted.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "LocalRateInput" &&
                item.DataContext is LocalModelRateDraft row && row.ModelId == "orbit");
            Bring(rateField); Press(rateField); Require(rateField.IsFocused, "actual owned local rate field focus");
            rateField.SelectAll(); mounted.KeyTextInput("3");
            WaitFor(() => rateField.DataContext is LocalModelRateDraft { Input: "3" }, "actual local manual rate edit");
            var save = mounted.GetVisualDescendants().OfType<Button>().Single(item => item.Name == "SaveLocalRates");
            Bring(save); Press(save);
            WaitFor(() => Volatile.Read(ref reads) > beforeReads && picker.SelectedItem is LocalTokenModelChoice { ModelId: "orbit" } &&
                Rows().Length is 7 or 8 && Rows().Any(row => Date(row.DataContext!) == first) &&
                Known(Row(first).DataContext!) == "4" && Known(Row(third).DataContext!) == "3",
                "same-owner actual Save refresh uses new exact current rate and retains model filter");
            Require(Events().SequenceEqual(initial) && observer.ReadSetting(rateKey) != rates,
                "only isolated rate setting changes, recorded events remain exact");

            // A lexical timestamp still accepted by the SQL scan but without
            // exact UTC bucket ownership suppresses every cost chart.
            Stamp(firstTurn, first.AddHours(2).ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "+01:00");
            var malformed = Events();
            var malformedRead = observer.ReadLocalUsage();
            Require(malformedRead.MeasuredTokens is { Chart: null } &&
                malformedRead.ReferenceCosts?.Rows.Single(row => row.ModelId == "orbit").TotalUsd == "7" &&
                Property(malformedRead.ReferenceCosts, "Chart") is null, "global malformed UTC suppresses chart without changing exact aggregate");
            var reload = mounted.GetVisualDescendants().OfType<Button>().Single(item => item.Name == "ReloadLocalRates");
            Bring(reload); Press(reload);
            WaitFor(() => !chart.IsEffectivelyVisible && chart.Items.Count == 0, "actual same-owner malformed chart retirement clears mounted list");
            Require(Events().SequenceEqual(malformed), "malformed chart refusal never mutates observations");
            Console.WriteLine("Native local reference cost chart accepted: same-snapshot exact manual rates, model ambiguity and refresh preserved, malformed UTC retires chart; no billing or remote claim.");
        }
        finally { mounted.Close(); }
    }
}
