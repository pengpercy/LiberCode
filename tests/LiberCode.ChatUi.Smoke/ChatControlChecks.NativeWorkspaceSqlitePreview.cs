using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkspaceSqlitePreview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-workspace-sqlite-fixture";
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-sqlite-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        SqliteConnection? walConnection = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var ordinary = Path.Combine(root, "orders.sqlite");
            var wal = Path.Combine(root, "active.sqlite");
            var journal = Path.Combine(root, "journal.db");
            var malformed = Path.Combine(root, "invalid.db");
            var peer = Path.Combine(root, "note.txt");
            using (var setup = NewSqlite(ordinary))
            {
                Run(setup, """
                    PRAGMA journal_mode=DELETE;
                    CREATE TABLE aaOrders(price INTEGER, quantity INTEGER,
                        total INTEGER GENERATED ALWAYS AS (price*quantity) STORED,
                        doubled INTEGER GENERATED ALWAYS AS (price*2) VIRTUAL);
                    INSERT INTO aaOrders(price,quantity) VALUES (7,3),(9,4);
                    CREATE TABLE zzInventory(stock INTEGER);
                    INSERT INTO zzInventory VALUES (42);
                    CREATE VIEW hidden_view AS SELECT stock FROM zzInventory;
                    """);
            }
            // Test setup alone opens these synthetic databases. The feature is
            // never allowed to open the original file or any of these sidecars.
            File.Copy(ordinary, journal);
            File.WriteAllBytes(journal + "-journal", "synthetic existing journal sentinel"u8.ToArray());
            walConnection = NewSqlite(wal);
            Run(walConnection, """
                PRAGMA journal_mode=WAL;
                PRAGMA wal_autocheckpoint=0;
                CREATE TABLE walOnly(value TEXT);
                INSERT INTO walOnly VALUES ('must not be read from live WAL');
                """);
            Require(File.Exists(wal + "-wal") && File.Exists(wal + "-shm"),
                "fixture has genuine WAL and shared-memory sidecars");
            var ordinaryBytes = File.ReadAllBytes(ordinary);
            var walBytes = File.ReadAllBytes(wal);
            Require(ordinaryBytes[18] == 1 && ordinaryBytes[19] == 1 && walBytes[18] == 2 && walBytes[19] == 2,
                "fixture main files have genuine rollback and WAL header versions");
            File.WriteAllBytes(malformed, new byte[] { 65, 0, 66, 255 });
            File.WriteAllText(peer, "Unrelated ordinary note");
            var original = Directory.EnumerateFiles(root).ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);

            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var owner = store.CreateThread(project, "Fixture", "Workspace SQLite", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "synthetic local database fixture disables background updates");
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs();
            var ordinaryChip = Chip(ordinary);
            var walChip = Chip(wal);
            var journalChip = Chip(journal);
            var malformedChip = Chip(malformed);
            var peerChip = Chip(peer);
            var links = new StackPanel { Children = { ordinaryChip, walChip, journalChip, malformedChip, peerChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 820, Content = host, DataContext = workspace };
            window.Show(); window.Activate(); Pump(160);

            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            ComboBox? Picker() => inspector.FindControl<ComboBox>("InspectorSqliteTableChoice");
            InspectorXlsxGrid? Table() => inspector.FindControl<InspectorXlsxGrid>("InspectorSqliteGrid");
            bool Mounted() => Picker() is { IsEffectivelyVisible: true } && Table() is { IsEffectivelyVisible: true, Sheet: not null };
            bool OriginalBinary() => fileLines.IsEffectivelyVisible &&
                (workspace.InspectorFileText.Contains("binary data", StringComparison.OrdinalIgnoreCase) ||
                 workspace.InspectorFileText.Contains("二进制数据", StringComparison.Ordinal));

            OpenRefused(walChip, wal);
            OpenRefused(journalChip, journal);
            OpenRefused(malformedChip, malformed);
            Press((Button)ordinaryChip.Content!, "physical ordinary rollback SQLite file");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == ordinary && (Mounted() || OriginalBinary()),
                "actual complete local database loads either mounted native tables or original binary fallback");
            Require(Immutable() && !workspace.IsInspectorTextEditing && !workspace.CanStartInspectorTextEdit,
                "original DBs, real sidecars, directory and conversation remain unchanged");
            Console.WriteLine("native workspace SQLite preflight: actual rollback DB and genuine WAL/journal/invalid refusal files selected; source bytes and sidecars unchanged");
            if (!Mounted() && OriginalBinary())
                Console.WriteLine("native workspace SQLite old outcome: ordinary local SQLite shows binary text fallback and no table selector");
            Require(Mounted(), "native workspace SQLite red: ordinary local rollback SQLite must mount an actual read-only table picker and grid");

            var picker = Picker()!;
            var grid = Table()!;
            Require(picker.ItemCount == 2 && picker.Items.Cast<object>().Select(Label).SequenceEqual(["aaOrders", "zzInventory"]),
                "only the two actual ordinary user tables are exposed, never the view");
            Require(Header("price", "quantity", "total", "doubled") && grid.SelectedAddress == "A2" && grid.SelectedValue == "7",
                "native first table contains all actual fields and starts at its first data cell");
            Press(Cell("C2"), "physical stored generated cell");
            Require(grid.SelectedValue == "21", "stored generated value matches the actual database");
            Press(Cell("D2"), "physical virtual generated cell");
            Require(grid.SelectedValue == "14", "virtual generated value matches the actual database");
            Pick("zzInventory");
            WaitFor(() => Label(picker.SelectedItem) == "zzInventory" && Header("stock") &&
                grid.SelectedAddress == "A2" && grid.SelectedValue == "42", "actual second table replaces former rows and resets selection");
            Pick("aaOrders");
            WaitFor(() => Label(picker.SelectedItem) == "aaOrders" && Header("price", "quantity", "total", "doubled") &&
                grid.SelectedValue == "7", "returning to first table restores its own cached cells");
            Press(Cell("C3"), "physical second row generated cell");
            Require(grid.SelectedValue == "36", "second real row belongs to original table");
            OpenRefused(walChip, wal);
            Require(!Mounted() && Table()?.Sheet is null, "live WAL owner cannot retain the previous table");
            Press((Button)peerChip.Content!, "physical unrelated ordinary text");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == peer && workspace.InspectorFileText.Contains("Unrelated ordinary note", StringComparison.Ordinal)
                && !Mounted() && Table()?.Sheet is null, "unrelated file has original text and no prior rows");
            Press((Button)ordinaryChip.Content!, "physical fresh ordinary database");
            WaitFor(() => Mounted() && Label(Picker()!.SelectedItem) == "aaOrders" && Table()!.SelectedValue == "7",
                "fresh database visit mounts its own first table and selection");
            Require(Immutable(), "original database bytes, sidecars, directory contents and transcript unchanged");
            Console.WriteLine("native workspace SQLite accepted: actual bounded ordinary tables, stored/virtual generated cells, physical table switch, WAL/journal refusal and exact source immutability");

            bool Immutable() => Directory.EnumerateFiles(root).ToHashSet(StringComparer.Ordinal).SetEquals(original.Keys) &&
                original.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0;

            void OpenRefused(InlineFileChip chip, string path)
            {
                Press((Button)chip.Content!, "physical refused database file");
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == path && fileLines.IsEffectivelyVisible &&
                    !string.IsNullOrWhiteSpace(workspace.InspectorFileText) && !Mounted() && !workspace.CanStartInspectorTextEdit,
                    "WAL, existing journal or invalid database retains inert status and no native table");
            }

            static string? Label(object? choice) => choice?.ToString()?.Split(" (", StringSplitOptions.None)[0];

            bool Header(params string[] names) => Table()!.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.IsEffectivelyVisible && names.Contains(block.Text, StringComparer.Ordinal))
                .Select(block => block.Text).Distinct().SequenceEqual(names);

            Button Cell(string address)
            {
                Button? cell = null;
                WaitFor(() => (cell = Table()!.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell") &&
                    AutomationProperties.GetName(button) == address)) is not null, "actual native selected database cell " + address);
                return cell!;
            }

            void Pick(string name)
            {
                var control = Picker()!;
                control.BringIntoView();
                var point = PhysicalHit(control, window!, "actual SQLite chooser owns pointer hit");
                window!.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                ComboBoxItem? item = null;
                WaitFor(() => control.IsDropDownOpen && (item = window.OpenedPopups.Select(popup => popup.Child).OfType<Visual>()
                    .SelectMany(popupRoot => popupRoot.GetVisualDescendants()).Concat(control.GetVisualDescendants()).OfType<ComboBoxItem>()
                    .Distinct().SingleOrDefault(choice => choice.IsEffectivelyVisible && Label(choice.Content) == name)) is
                        { Bounds: { Width: > 0, Height: > 0 } }, "actual SQLite table popup mounts the exact requested table");
                var top = TopLevel.GetTopLevel(item!) ?? throw new InvalidOperationException("table choice has no popup host");
                var hit = PhysicalHit(item!, top, "actual SQLite table choice owns pointer hit");
                top.MouseMove(hit); top.MouseDown(hit, MouseButton.Left); top.MouseUp(hit, MouseButton.Left); Pump(120);
            }

            void Press(Button button, string reason)
            {
                button.BringIntoView();
                var hit = PhysicalHit(button, window!, reason);
                window!.MouseMove(hit); window.MouseDown(hit, MouseButton.Left); window.MouseUp(hit, MouseButton.Left); Pump(120);
            }

            static Point PhysicalHit(Control target, TopLevel top, string reason)
            {
                Point? hit = null;
                WaitFor(() =>
                {
                    if (target is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                        Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                        foreach (var x in new[] { .5, .85, .15 })
                            if (target.TranslatePoint(new Point(target.Bounds.Width * x, target.Bounds.Height * y), top) is { } point &&
                                top.InputHitTest(point) is Visual visual &&
                                (ReferenceEquals(target, visual) || target.IsVisualAncestorOf(visual)))
                            { hit = point; return true; }
                    return false;
                }, reason);
                return hit!.Value;
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            walConnection?.Dispose();
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };
        static SqliteConnection NewSqlite(string path)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            return connection;
        }
        static void Run(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
