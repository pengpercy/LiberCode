using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteOpenHistory()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string savedKey = "palette.thread-picks.v1";
        const string older = "Uploadthing notes";
        const string newer = "Download notes";
        var root = Directory.CreateTempSubdirectory("libercode-palette-opens-");
        var db = Path.Combine(root.FullName, "workspace.sqlite");
        try
        {
            string target;
            using (var seed = new SqliteOrchestrationEngine(db))
            {
                seed.WriteSetting("project.location:fixture", root.FullName);
                var first = seed.CreateThread("fixture", "Fixture", older, Selection);
                target = first.ThreadId;
                Pump(15);
                var second = seed.CreateThread("fixture", "Fixture", newer, Selection);
                Require(first.LastActivityAt < second.LastActivityAt, "the unpicked control starts with newer activity");
            }

            WithWorkspace((store, vm, main) =>
            {
                SelectOther(vm);
                Require(Order(vm, main, "notes").SequenceEqual([newer, older]) &&
                    store.ReadSetting(savedKey) is null, "search alone and direct selection do not count as a pick");
                Choose(vm, main, "  Upl ");
                var first = store.ReadPaletteThreadPicks(DateTimeOffset.UtcNow);
                Require(first.Count == 1 && first[0].ThreadId == target && first[0].Query == "UPL",
                    "the actual first selection persists its normalized key");
                SelectOther(vm);
                Choose(vm, main, "uploadthing");
                var both = store.ReadPaletteThreadPicks(DateTimeOffset.UtcNow);
                Require(both.Count == 2 && both.All(item => item.ThreadId == target) &&
                    both[0].Query == "UPLOADTHING" && both[1].Query == first[0].Query && both[1].At == first[0].At &&
                    both[0].At > both[1].At && both[0].At - both[1].At < TimeSpan.FromMinutes(10),
                    "a quick second open retains two distinct picks and advances time, without a pick for the other thread");
            });

            WithWorkspace((store, vm, main) =>
            {
                SelectOther(vm);
                var before = store.ReadSetting(savedKey)!;
                Require(Order(vm, main, "no").SequenceEqual([newer, older]),
                    "two-letter searches keep their original activity order");
                // Neither previous query starts with notes, and both displayed titles contain the same whole word.
                var order = Order(vm, main, "notes");
                Require(order.Length == 2 && order.Contains(older) && order.Contains(newer),
                    "both equal matches survived the SQLite round trip");
                Console.WriteLine("Palette open history: title picks=2; another complete word; older first=" + (order[0] == older));
                Require(order[0] == older, "an equal whole-word match must use open history after restart, not just exact or prefix picks");
                var rows = JsonNode.Parse(before)!.AsArray();
                var latest = rows.Single(row => row!["Query"]!.GetValue<string>() == "UPLOADTHING")!;
                var prior = rows.Single(row => row!["Query"]!.GetValue<string>() == "UPL")!;
                Require(latest["Score"]?.GetValue<double>() == 1 &&
                    latest["ScoredAt"]?.GetValue<DateTimeOffset>() == prior["At"]!.GetValue<DateTimeOffset>(),
                    "the quick reopen is not a second counted open and keeps its original decay anchor");
                Require(store.ReadSetting(savedKey) == before && store.ListThreads().Count == 2 &&
                    store.ListThreads().All(thread => thread.Turns.Count == 0),
                    "a new search adds no history, dispatch, or thread");
                Console.WriteLine("Palette open history: deduped, persisted, no dispatch.");
            });
        }
        finally { root.Delete(recursive: true); }

        void WithWorkspace(Action<SqliteOrchestrationEngine, MainWindowViewModel, MainWindow> inspect)
        {
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1125, Height = 740, DataContext = vm };
            try { main.Show(); Pump(100); inspect(store, vm, main); }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }

        static void SelectOther(MainWindowViewModel vm)
        {
            var thread = vm.Threads.Single(row => row.Title == newer);
            vm.SelectThreadCommand.Execute(thread);
            Await(() => vm.ActiveThread?.ThreadId == thread.ThreadId, "ordinary selection commits to the control");
        }

        static (Window Dialog, TextBox Input, ListBox Results) Open(MainWindowViewModel vm, MainWindow main, string query)
        {
            var field = typeof(MainWindow).GetField("_commandPalette", hidden)!;
            Require(vm.OpenCommandPaletteCommand.CanExecute(null), "the real palette command is available");
            vm.OpenCommandPaletteCommand.Execute(null);
            Await(() => field.GetValue(main) is Window { IsVisible: true }, "the modal palette opened");
            var dialog = (Window)field.GetValue(main)!;
            var input = dialog.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "PaletteSearchBox");
            var results = dialog.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "PaletteResults");
            input.Text = query;
            input.Focus();
            Await(() => input.IsKeyboardFocusWithin && results.Items.Cast<object>().Any(item => Label(item) == older),
                "the real search input is focused and the target title is a result");
            return (dialog, input, results);
        }

        static string[] Order(MainWindowViewModel vm, MainWindow main, string query)
        {
            var (dialog, _, results) = Open(vm, main, query);
            try { return results.Items.Cast<object>().Select(Label).Where(title => title == older || title == newer).ToArray(); }
            finally { Close(dialog); }
        }

        static void Choose(MainWindowViewModel vm, MainWindow main, string query)
        {
            var (dialog, input, results) = Open(vm, main, query);
            try
            {
                results.SelectedIndex = Array.FindIndex(results.Items.Cast<object>().ToArray(), item => Label(item) == older);
                input.Focus();
                dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Await(() => !dialog.IsVisible && vm.ActiveThread?.Title == older, "Enter opens the selected conversation");
            }
            finally { Close(dialog); }
        }

        static string Label(object row) => (string)row.GetType().GetProperty("Label")!.GetValue(row)!;
        static void Close(Window dialog)
        {
            if (dialog.IsVisible) dialog.Close();
            Pump(65);
        }
        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 150 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
