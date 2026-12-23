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
    internal static void NativeWorkspaceSqliteScope()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-workspace-sqlite-scope-fixture";
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-sqlite-scope-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var ordinary = Path.Combine(root, "orders.sqlite");
            var other = Path.Combine(root, "peer.sqlite");
            var sidecar = Path.Combine(root, "sidecar.sqlite");
            var corrupt = Path.Combine(root, "corrupt.db");
            using (var setup = NewSqlite(ordinary))
                Run(setup, "CREATE TABLE aaOrders(price INTEGER); INSERT INTO aaOrders VALUES (7); CREATE TABLE zzEmpty(stock INTEGER);");
            using (var setup = NewSqlite(other))
                Run(setup, "CREATE TABLE aaOrders(price INTEGER); INSERT INTO aaOrders VALUES (99);");
            File.Copy(ordinary, sidecar);
            File.Copy(ordinary, corrupt);
            var invalid = File.ReadAllBytes(corrupt);
            invalid[95] ^= 1; // actual ordinary DB with stale header valid-for number
            File.WriteAllBytes(corrupt, invalid);
            var stateDirectory = sidecar + "-shm";
            Directory.CreateDirectory(stateDirectory);
            var sentinel = Path.Combine(stateDirectory, "inert-marker");
            File.WriteAllText(sentinel, "do not traverse or read sidecar directory");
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
            var otherChip = Chip(other);
            var sidecarChip = Chip(sidecar);
            var corruptChip = Chip(corrupt);
            var links = new StackPanel { Children = { ordinaryChip, otherChip, sidecarChip, corruptChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 820, Content = host, DataContext = workspace };
            window.Show(); window.Activate(); Pump(160);

            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            ComboBox? Picker() => inspector.FindControl<ComboBox>("InspectorSqliteTableChoice");
            InspectorXlsxGrid? Table() => inspector.FindControl<InspectorXlsxGrid>("InspectorSqliteGrid");
            bool Mounted() => Picker() is { IsEffectivelyVisible: true } && Table() is { IsEffectivelyVisible: true, Sheet: not null };
            Press((Button)ordinaryChip.Content!, "physical ordinary SQLite with empty table");
            WaitFor(() => Mounted() && Label(Picker()!.SelectedItem) == "aaOrders" && Table()!.SelectedValue == "7",
                "ordinary first table is actually mounted");
            var oldChoice = workspace.SelectedInspectorSqliteChoice;
            Pick("zzEmpty");
            var emptyHeaders = inspector.FindControl<TextBlock>("InspectorSqliteEmptyHeaders")!;
            WaitFor(() => Label(Picker()!.SelectedItem) == "zzEmpty" && emptyHeaders.IsEffectivelyVisible &&
                emptyHeaders.Text == "stock" && Table() is
                    { Sheet: null, IsEffectivelyVisible: false, SelectedAddress: "", SelectedValue: "", CanCopyCell: false },
                "actual empty ordinary table exposes its own headers with no invented rows");
            Press((Button)otherChip.Content!, "physical different database with identically named first table");
            WaitFor(() => Mounted() && workspace.ActiveInspectorFile?.FullPath == other && Table()!.SelectedValue == "99",
                "same table name in another exact file displays different actual value");
            workspace.SelectedInspectorSqliteChoice = oldChoice;
            Pump(100);
            Require(Table()!.SelectedValue == "99" && !ReferenceEquals(workspace.SelectedInspectorSqliteChoice, oldChoice),
                "a retired exact choice cannot rebind the new file despite same table name");
            OpenRefused(sidecarChip, sidecar);
            Require(Table()?.Sheet is null, "an adjacent directory sidecar refuses all rows");
            OpenRefused(corruptChip, corrupt);
            Require(Table()?.Sheet is null, "a stale header page count valid-for receipt refuses all rows");
            Press((Button)ordinaryChip.Content!, "physical fresh ordinary SQLite");
            WaitFor(() => Mounted() && Label(Picker()!.SelectedItem) == "aaOrders" && Table()!.SelectedValue == "7",
                "fresh ordinary SQLite visit independently restores its own first row");
            workspace.ToggleRightPanelCommand.Execute(null);
            WaitFor(() => !workspace.IsRightPanelOpen && !Mounted() && Table()?.Sheet is null,
                "hidden actual inspector exposes no cached database rows");
            workspace.ToggleRightPanelCommand.Execute(null);
            WaitFor(() => workspace.IsRightPanelOpen && Mounted() && Table()!.SelectedValue == "7",
                "return to same live owner starts at its own first table");
            Require(Immutable() && File.ReadAllText(sentinel) == "do not traverse or read sidecar directory",
                "database files, sidecar directory and transcript unchanged");
            Console.WriteLine("native workspace SQLite scope accepted: actual empty table, same-name stale choice refusal, directory sidecar and corrupt header fallback, hidden owner rows retired");

            bool Immutable() => Directory.EnumerateFiles(root).ToHashSet(StringComparer.Ordinal).SetEquals(original.Keys) &&
                original.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                Directory.EnumerateFileSystemEntries(stateDirectory).SequenceEqual([sentinel]) &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0;

            void OpenRefused(InlineFileChip chip, string path)
            {
                Press((Button)chip.Content!, "physical refused database file");
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == path && fileLines.IsEffectivelyVisible &&
                    !string.IsNullOrWhiteSpace(workspace.InspectorFileText) && !Mounted() && !workspace.CanStartInspectorTextEdit,
                    "WAL, existing journal or invalid database retains inert status and no native table");
            }

            static string? Label(object? choice) => choice?.ToString()?.Split(" (", StringSplitOptions.None)[0];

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
