using System.Collections;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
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
    internal static void NativeLocalTokenChart()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var directory = Directory.CreateTempSubdirectory("lc-local-token-chart-");
        var database = Path.Combine(directory.FullName, "fixture.db");
        SettingsWindow? window = null;
        try
        {
            var codex = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "chart-codex", "");
            var claude = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "chart-claude", "");
            var first = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero).AddDays(-3);
            var third = first.AddDays(2);
            var hourReference = first.AddDays(3).AddHours(12).AddMinutes(37).AddSeconds(42);
            var hourEnd = hourReference.AddSeconds(-42);
            var hourStart = hourEnd.AddHours(-24);
            using var store = new SqliteOrchestrationEngine(database);
            var thread = store.CreateThread("fixture", "Fixture", "Token chart", codex);
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            raw.Open();

            ChatTurnRecord Append(ModelSelection selection, DateTimeOffset at, long input, long output, bool completed = true)
            {
                var exec = new TurnExecutionInfo(selection, null, null, SessionScope: new string('A', 64),
                    SessionId: "fixture-native", Status: ThreadStatus.Completed, IsAgentWake: false, NativeSessionConfirmed: true,
                    CodexUsage: selection.Driver == ProviderDriverKind.Codex
                        ? new(new(input, 0, output, 0), new(9000, 0, 9000, 0), new(9000, 0, 9000, 0), 200000, completed, false) : null,
                    ClaudeUsage: selection.Driver == ProviderDriverKind.Claude
                        ? new(completed ? ClaudeUsageStatus.Complete : ClaudeUsageStatus.Partial, false, input, 0, 0, output, 0) : null);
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
                Require(command.ExecuteNonQuery() == 1, "exact local synthetic completion timestamp");
            }
            string[] Events()
            {
                using var command = raw.CreateCommand();
                command.CommandText = "SELECT occurred_at || '|' || payload_json FROM events ORDER BY sequence;";
                using var reader = command.ExecuteReader();
                var result = new List<string>();
                while (reader.Read()) result.Add(reader.GetString(0));
                return result.ToArray();
            }

            var firstCodex = Append(codex, first.AddHours(1), 250, 50);
            Append(claude, first.AddHours(2), 75, 25);
            Append(claude, hourStart, 0, 0);
            Append(codex, hourEnd, 0, 0); // exact exclusive 24h right edge
            Append(codex, first.AddDays(1).AddHours(1), 900, 900, completed: false);
            var initial = Events();
            using var reopened = new SqliteOrchestrationEngine(database);
            var summary = reopened.ReadLocalUsage();
            Require(summary.MeasuredTokens is { } observed &&
                observed.Models.Sum(row => row.Input + row.Output) == 400m &&
                reopened.ReadLocalUsageLast24Hours(hourReference).MeasuredTokens?.Models.Single().Records == 1,
                "actual local observed root counts 300 Codex plus 100 Claude; partial ignored; exact 24h boundary keeps one zero record");
            var settings = new SettingsViewModel([], [], new ProviderSetup(directory.FullName),
                new ProviderSecrets(Path.Combine(directory.FullName, "fixture-secrets")), []);
            // Settings normally receives its ScheduledTasks owner from
            // MainWindowViewModel before opening the window. Supply the real
            // closed owner here rather than leaving its modal binding unresolved.
            var scheduled = new ScheduledTasksPageViewModel(
                () => throw new InvalidOperationException("Usage fixture must not read scheduling storage."),
                () => [], () => [], _ => [],
                _ => throw new InvalidOperationException("Usage fixture must not run a scheduled task."),
                _ => throw new InvalidOperationException("Usage fixture must not navigate a scheduled task."),
                _ => false);
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(settings, scheduled);
            Require(ReferenceEquals(settings.ScheduledTasks, scheduled) && !scheduled.EditorOpen,
                "real scheduled settings owner is initialized and closed");
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", hidden)!.Invoke(settings, [(Func<LocalUsageSummary>)reopened.ReadLocalUsage]);
            typeof(SettingsViewModel).GetMethod("BindLocalHourlyUsageReader", hidden)!.Invoke(settings,
                [(Func<LocalUsageSummary>)(() => reopened.ReadLocalUsageLast24Hours(hourReference))]);
            settings.OpenPage("Usage");
            window = new SettingsWindow { DataContext = settings, Width = 1050, Height = 980 };
            var mounted = window;
            mounted.Show(); mounted.Activate();
            WaitFor(() => mounted.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                block.Text?.Contains("chart-codex", StringComparison.Ordinal) == true &&
                block.Text.Contains("chart-claude", StringComparison.Ordinal)), "actual mounted existing measured token totals");
            var scheduledOverlay = mounted.FindControl<Grid>("ScheduledEditorOverlay") ??
                throw new InvalidOperationException("Actual scheduled editor overlay missing.");
            Require(!scheduled.EditorOpen && !scheduledOverlay.IsEffectivelyVisible,
                "normal initialized closed scheduled owner leaves actual Usage pointer surface unobscured");
            Console.WriteLine("Native token chart settings owner: genuine closed scheduled editor binding leaves actual Usage visible.");
            Console.WriteLine("Native token chart preflight: actual local persisted model totals 300 Codex and 100 Claude, explicit zero and exclusive hour edge.");
            var chart = mounted.GetVisualDescendants().OfType<ListBox>().SingleOrDefault(control => control.Name == "LocalTokenChartPeriods");
            if (chart is null)
            {
                Console.WriteLine("Native token chart red: mounted Usage shows model totals but no per-period token stack.");
                Require(false, "native token chart missing from mounted Usage");
                return;
            }

            static object? Property(object? target, string name) => target?.GetType().GetProperty(name)?.GetValue(target);
            ListBoxItem[] Rows() => chart.GetVisualDescendants().OfType<ListBoxItem>()
                .Where(row => row.DataContext is not null && row.IsEffectivelyVisible &&
                    Property(row.DataContext, "Period") is not null).ToArray();
            DateTimeOffset Date(object bar) => (DateTimeOffset)Property(Property(bar, "Period"), "BucketStart")!;
            decimal Total(object bar) => (decimal)Property(Property(bar, "Period"), "Total")!;
            int Records(object bar) => (int)Property(Property(bar, "Period"), "Records")!;
            double Height(object bar) => (double)Property(bar, "TotalHeight")!;
            ListBoxItem Row(DateTimeOffset day) => Rows().Single(row => Date(row.DataContext!) == day);
            WaitFor(() => Rows().Length is 7 or 8 && Rows().Any(row => Date(row.DataContext!) == first), "UTC daily chart mounted");
            var bars = Rows();
            var busiest = Row(first); var empty = Row(first.AddDays(1)); var zero = Row(third);
            Require(Total(busiest.DataContext!) == 400m && Height(busiest.DataContext!) == 80 &&
                Total(empty.DataContext!) == 0 && Height(empty.DataContext!) == 0 && Records(empty.DataContext!) == 0 &&
                Total(zero.DataContext!) == 0 && Height(zero.DataContext!) == 0 && Records(zero.DataContext!) == 1,
                "frozen token daily activity vector 80, 0, 0; empty and observed zero remain distinct");
            var codexSegment = busiest.GetVisualDescendants().OfType<Border>().Single(row => row.Name == "LocalCodexTokenSegment");
            var claudeSegment = busiest.GetVisualDescendants().OfType<Border>().Single(row => row.Name == "LocalClaudeTokenSegment");
            Require(codexSegment.Height == 60 && claudeSegment.Height == 20 &&
                Math.Abs(codexSegment.Bounds.Height - 60) < 0.01 && Math.Abs(claudeSegment.Bounds.Height - 20) < 0.01 &&
                codexSegment.TranslatePoint(default, busiest)!.Value.Y > claudeSegment.TranslatePoint(default, busiest)!.Value.Y,
                "actual mounted Codex bottom 60 and Claude top 20 segments; cost is not involved");
            Require(bars.Where(row => !ReferenceEquals(row, busiest)).All(row => Height(row.DataContext!) == 0),
                "no chart height from partial, missing or zero rows");

            void Press(ListBoxItem row)
            {
                mounted.Activate();
                Require(!scheduled.EditorOpen && !scheduledOverlay.IsEffectivelyVisible,
                    "each physical chart interaction retains closed scheduled editor owner");
                var priorSelection = chart.SelectedItem;
                Require(!ReferenceEquals(priorSelection, row.DataContext), "physical press must choose a different period");
                var outer = mounted.FindControl<ScrollViewer>("SettingsScroll") ??
                    throw new InvalidOperationException("Actual Settings scroll viewport missing.");
                // A period lives inside its own horizontal ListBox scroll
                // viewer. Bring the *outer* chart into the real Settings
                // viewport first, then bring only the exact period into its
                // horizontal viewport. These scroll adjustments are setup;
                // the subsequent pointer event must perform the selection.
                chart.BringIntoView();
                Pump(100);
                if (chart.TranslatePoint(new Point(chart.Bounds.Width / 2, chart.Bounds.Height / 2), outer) is { } center)
                {
                    var desired = Math.Clamp(outer.Offset.Y + center.Y - outer.Viewport.Height / 2,
                        0, Math.Max(0, outer.Extent.Height - outer.Viewport.Height));
                    outer.Offset = new Vector(outer.Offset.X, desired);
                }
                Pump(100);
                row.BringIntoView();
                Pump(100);
                Require(ReferenceEquals(chart.SelectedItem, priorSelection), "actual viewport preparation does not select a period");
                Point? target = null;
                string diagnostic = "";
                bool OwnsHit()
                {
                    var attempts = new List<string>();
                    var painted = row.GetVisualDescendants().OfType<Control>().Where(control =>
                        control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        (control is TextBlock || control.Name is "LocalCodexTokenSegment" or "LocalClaudeTokenSegment"));
                    var hitSamples = painted.Select(control => (Control: control, X: .5, Y: .5)).Concat(
                        from y in new[] { .5, .25, .75 } from x in new[] { .5, .25, .75 }
                        select (Control: (Control)row, X: x, Y: y));
                    foreach (var sample in hitSamples)
                    {
                        if (sample.Control.TranslatePoint(new Point(sample.Control.Bounds.Width * sample.X,
                                sample.Control.Bounds.Height * sample.Y), mounted) is not { } point ||
                            point.X < 0 || point.Y < 0 || point.X >= mounted.ClientSize.Width || point.Y >= mounted.ClientSize.Height)
                        { attempts.Add($"{sample.Control.GetType().Name}:outside"); continue; }
                        var hit = mounted.InputHitTest(point) as Visual;
                        attempts.Add($"{sample.Control.GetType().Name}@{point}:{hit?.GetType().Name ?? "none"}");
                        if (hit is not null && (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit)))
                        { target = point; return true; }
                    }
                    diagnostic = $"outer offset={outer.Offset}, viewport={outer.Viewport}, extent={outer.Extent}; " +
                        $"chart={chart.Bounds}, row={row.Bounds}, row at mounted={row.TranslatePoint(default, mounted)}; " +
                        string.Join(", ", attempts);
                    return false;
                }
                try { WaitFor(OwnsHit, "actual mounted token period owns pointer"); }
                catch (InvalidOperationException)
                {
                    Console.WriteLine("Native token chart pointer diagnostic: " + diagnostic);
                    // Diagnostics only: never use a hit-test restricted to the
                    // chart, a disabled hit, or a lower visual as a click target.
                    try
                    {
                        static string Describe(Visual? visual)
                        {
                            if (visual is null) return "none";
                            var control = visual as Control;
                            var element = visual as InputElement;
                            var scroll = visual as ScrollViewer;
                            return $"{visual.GetType().Name}#{control?.Name ?? ""}" +
                                $" bounds={visual.Bounds} clip={visual.ClipToBounds} explicitClip={visual.Clip is not null}" +
                                $" visible={visual.IsEffectivelyVisible} hit={element?.IsHitTestVisible}" +
                                $" enabled={element?.IsEffectivelyEnabled} data={control?.DataContext?.GetType().Name}" +
                                (scroll is null ? "" : $" offset={scroll.Offset} extent={scroll.Extent} viewport={scroll.Viewport}");
                        }
                        static string Chain(Visual? visual) => visual is null ? "none" :
                            string.Join(" -> ", new[] { visual }.Concat(visual.GetVisualAncestors()).Select(Describe));
                        Console.WriteLine("Native token chart row ancestry: " + Chain(row));
                        Console.WriteLine("Native token chart list ancestry: " + Chain(chart));
                        foreach (var scroll in chart.GetVisualDescendants().OfType<ScrollViewer>())
                            Console.WriteLine("Native token chart inner scroll: " + Chain(scroll));
                        var samples = row.GetVisualDescendants().OfType<Control>().Where(control =>
                            control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                            (control is TextBlock || control.Name is "LocalCodexTokenSegment" or "LocalClaudeTokenSegment"))
                            .Append(row);
                        foreach (var sample in samples)
                        {
                            var sampleCenter = new Point(sample.Bounds.Width / 2, sample.Bounds.Height / 2);
                            if (sample.TranslatePoint(sampleCenter, mounted) is not { } samplePoint ||
                                sample.TranslatePoint(sampleCenter, chart) is not { } chartPoint ||
                                sample.TranslatePoint(sampleCenter, row) is not { } rowPoint) continue;
                            var actual = mounted.InputHitTest(samplePoint) as Visual;
                            var includingDisabled = mounted.InputHitTest(samplePoint, enabledElementsOnly: false) as Visual;
                            var chartOnly = chart.InputHitTest(chartPoint, enabledElementsOnly: false) as Visual;
                            var rowOnly = row.InputHitTest(rowPoint, enabledElementsOnly: false) as Visual;
                            Console.WriteLine($"Native token chart sample {Describe(sample)} window={samplePoint}, chart={chartPoint}, row={rowPoint}");
                            Console.WriteLine("  actual: " + Chain(actual));
                            Console.WriteLine("  disabled-inclusive: " + Chain(includingDisabled));
                            Console.WriteLine("  chart-local diagnostic: " + Chain(chartOnly));
                            Console.WriteLine("  row-local diagnostic: " + Chain(rowOnly));
                            Console.WriteLine("  full root visual stack: " + string.Join(" || ",
                                mounted.GetVisualsAt(samplePoint).Take(16).Select(Describe)));
                        }
                    }
                    catch (Exception error)
                    {
                        Console.WriteLine("Native token chart extra diagnostic failed: " + error.GetType().Name);
                    }
                    throw;
                }
                var point = target!.Value;
                mounted.MouseMove(point); mounted.MouseDown(point, MouseButton.Left); mounted.MouseUp(point, MouseButton.Left); Pump(100);
            }
            string Detail() => mounted.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(control => control.Name == "LocalTokenChartDetail").Text ?? "";
            Press(busiest);
            WaitFor(() => ReferenceEquals(chart.SelectedItem, busiest.DataContext) && Detail().Contains("400", StringComparison.Ordinal),
                "real pointer selection presents exact raw observed count");
            Require(AutomationProperties.GetName(busiest) == Detail() && busiest.Focusable,
                "selectable bucket carries full detail as native accessibility name");
            Press(empty);
            WaitFor(() => ReferenceEquals(chart.SelectedItem, empty.DataContext) &&
                (Detail().Contains("无完整本机 Token 观测", StringComparison.Ordinal) ||
                 Detail().Contains("No complete local token observations", StringComparison.Ordinal)),
                "empty bucket does not imply zero observations");
            Require(empty.Focus(NavigationMethod.Tab), "actual native empty-period item accepts keyboard focus");
            WaitFor(() => empty.IsFocused, "exact empty period owns focus before physical arrow navigation");
            mounted.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            mounted.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            WaitFor(() => ReferenceEquals(chart.SelectedItem, zero.DataContext) && zero.IsFocused &&
                Detail().Contains("Claude 0", StringComparison.Ordinal),
                "physical Right selects and focuses next observed-zero period with exact detail");
            mounted.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            mounted.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            WaitFor(() => ReferenceEquals(chart.SelectedItem, empty.DataContext) && empty.IsFocused &&
                (Detail().Contains("无完整本机 Token 观测", StringComparison.Ordinal) ||
                 Detail().Contains("No complete local token observations", StringComparison.Ordinal)),
                "physical Left returns exact empty period/detail and focus");
            Press(zero);
            WaitFor(() => ReferenceEquals(chart.SelectedItem, zero.DataContext) && Detail().Contains("Claude 0", StringComparison.Ordinal),
                "observed zero retains its actual driver count");
            Console.WriteLine("Native token chart keyboard: actual focused item Right / Left traverse adjacent periods and preserve exact zero versus empty detail.");
            Console.WriteLine("Native token chart vector: physical daily bars 80,0,0 with real 60/20 bottom-first stack and actual selectable empty versus observed zero.");

            var picker = mounted.GetVisualDescendants().OfType<ComboBox>().Single(control => control.IsEffectivelyVisible &&
                control.DataContext is SettingRowViewModel row && row.Name == "本机统计时段");
            picker.SelectedIndex = 1;
            WaitFor(() => Rows().Length == 24 && Rows().All(row => Height(row.DataContext!) == 0),
                "24h minute-aligned 24 complete UTC hourly buckets contain only exact observed zero");
            var hourlyRows = Rows();
            Require(hourlyRows.Sum(row => Records(row.DataContext!)) == 1 &&
                Records(hourlyRows[0].DataContext!) == 1 && hourlyRows.Skip(1).All(row => Records(row.DataContext!) == 0) &&
                hourlyRows.Select((row, index) => new { Row = row, Start = hourStart.AddHours(index) }).All(entry =>
                    Date(entry.Row.DataContext!) == entry.Start &&
                    (DateTimeOffset)Property(Property(entry.Row.DataContext, "Period"), "From")! == entry.Start &&
                    (DateTimeOffset)Property(Property(entry.Row.DataContext, "Period"), "Through")! == entry.Start.AddHours(1) &&
                    Equals(Property(Property(entry.Row.DataContext, "Period"), "IncludeThrough"), false)) &&
                (DateTimeOffset)Property(Property(hourlyRows[^1].DataContext, "Period"), "Through")! == hourEnd,
                "all 24 complete request-anchored half-open hourly bounds, no fabricated activity");
            picker.SelectedIndex = 0;
            WaitFor(() => Rows().Any(row => Date(row.DataContext!) == first && Height(row.DataContext!) == 80), "daily chart restored");
            Require(Events().SequenceEqual(initial), "interval switch and read-only projection preserve durable events exactly");

            // Existing raw counters still admit this lexical timestamp. The
            // chart alone must refuse a noncanonical UTC identity.
            var normal = first.AddHours(1).ToString("O", CultureInfo.InvariantCulture);
            Stamp(firstCodex, normal.Replace("+00:00", "+01:00", StringComparison.Ordinal));
            var malformed = reopened.ReadLocalUsage();
            Require(malformed.MeasuredTokens?.Models.Sum(row => row.Input + row.Output) == 400 &&
                Property(malformed.MeasuredTokens, "Chart") is null, "malformed UTC chart input cannot alter raw aggregate or yield partial chart");
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", hidden)!.Invoke(settings, [(Func<LocalUsageSummary>)reopened.ReadLocalUsage]);
            WaitFor(() => !chart.IsEffectivelyVisible && chart.SelectedItem is null,
                "reader replacement immediately retires stale chart and selection");
            Stamp(firstCodex, normal);
            Require(Events().SequenceEqual(initial), "exact fixture source restored after synthetic negative");
            Console.WriteLine("Native token chart controls: exact minute-aligned 24h half-open edge, zero count distinct, malformed UTC refuses only chart, stale selection retired, durable source unchanged.");
            Console.WriteLine("Native token chart accepted: bounded recorded native root token periods and actual selectable mounted chart, not cost or account usage.");
        }
        finally
        {
            window?.Close();
            SqliteConnection.ClearAllPools();
            directory.Delete(true);
        }
    }
}
