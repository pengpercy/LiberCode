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
    internal static void NativePaletteRemembersThreadPicks()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string setting = "palette.thread-picks.v1";
        var root = Directory.CreateTempSubdirectory("libercode-palette-picks-");
        var db = Path.Combine(root.FullName, "workspace.sqlite");
        try
        {
            using (var seed = new SqliteOrchestrationEngine(db))
            {
                seed.WriteSetting("project.location:fixture", root.FullName);
                foreach (var title in new[] { "Release checklist", "Relay pairing", "Fix oauth redirect", "Share auth across worktrees",
                    "Deploy", "Deploy timeout on Railway", "Fix browser", "Fix sidebar", "Lakebed", "Lakebed perf audit" })
                {
                    seed.CreateThread("fixture", "Fixture", title, Selection);
                    Pump(12);
                }
                var mixed = seed.CreateThread("fixture", "Fixture", "Fix predangerquux redirect", Selection);
                seed.CreateThread("fixture", "Fixture", "Share dangerquux across worktrees", Selection);
                var older = seed.CreateThread("fixture", "Fixture", "Older shared", Selection);
                Pump(12);
                var newer = seed.CreateThread("fixture", "Fixture", "Newer shared", Selection);
                Require(older.LastActivityAt < newer.LastActivityAt, "the branch-only control has newer activity");
                var metadata = new ThreadUiState(false, false, false, null, false, null, "refs/heads/metaowner", null);
                seed.WriteThreadUiStates([KeyValuePair.Create(older.ThreadId, metadata),
                    KeyValuePair.Create(newer.ThreadId, metadata)]);
                seed.WriteThreadUiStates([KeyValuePair.Create(mixed.ThreadId, new ThreadUiState(false, false, false,
                    null, false, null, "refs/heads/dangerquux", null))]);
            }

            WithWorkspace((vm, home) =>
            {
                Rank(vm, home, "rel", ["Relay pairing", "Release checklist"]);
                Pick(vm, home, "rel", "Release checklist");
            });

            WithWorkspace((vm, home) =>
            {
                Rank(vm, home, "rel", ["Release checklist", "Relay pairing"],
                    "the real command palette remembers the earlier selected Release thread across reopen");
                Rank(vm, home, "re", ["Relay pairing", "Release checklist"]);
                Rank(vm, home, "rela", ["Relay pairing"]);
                Pick(vm, home, "auth", "Fix oauth redirect");
                Rank(vm, home, "auth", ["Share auth across worktrees", "Fix oauth redirect"]);
                Pick(vm, home, "dangerquux", "Fix predangerquux redirect");
                Rank(vm, home, "dangerquux", ["Share dangerquux across worktrees", "Fix predangerquux redirect"]);
                Pick(vm, home, "deploy", "Deploy");
                Pick(vm, home, "deploy", "Deploy timeout on Railway");
                Rank(vm, home, "deploy", ["Deploy timeout on Railway", "Deploy"]);
                Pick(vm, home, "fix", "Fix browser");
                Pick(vm, home, "fix", "Fix sidebar");
                Pick(vm, home, "fix browser", "Fix browser");
                Rank(vm, home, "fix", ["Fix sidebar", "Fix browser"]);
                Pick(vm, home, "lakebed perf", "Lakebed perf audit");
                Rank(vm, home, "lakebed", ["Lakebed", "Lakebed perf audit"]);

                Rank(vm, home, "shared", ["Newer shared", "Older shared"]);
                Pick(vm, home, "metaowner", "Older shared");
                Rank(vm, home, "shared", ["Newer shared", "Older shared"],
                    "a branch-only pick never creates a title usage boost");
                Pick(vm, home, "older", "Older shared");
                Rank(vm, home, "shared", ["Older shared", "Newer shared"]);
                Rank(vm, home, "metaowner", ["Newer shared", "Older shared"],
                    "a strong title pick never promotes a branch-only result");
                Rank(vm, home, "fixture", ["Newer shared", "Older shared"],
                    "a strong title pick never promotes project-only results");
                Console.WriteLine("Palette open history: no metadata-only title lift in either direction.");
            });

            using (var edit = SqliteOrchestrationEngine.OpenCurrentSchema(db))
            {
                var saved = JsonNode.Parse(edit.ReadSetting(setting)!)!.AsArray();
                var branch = saved.Single(node => node!["Query"]!.GetValue<string>() == "METAOWNER")!;
                Require(branch["Score"] is null && branch["ScoredAt"] is null,
                    "the v1 branch pick itself has no usage metadata");
                var release = saved.Single(node => node!["Query"]!.GetValue<string>() == "REL")!["ThreadId"]!.GetValue<string>();
                var old = saved.Single(node => node!["ThreadId"]!.GetValue<string>() == release);
                old!["At"] = JsonValue.Create(DateTimeOffset.UtcNow.AddDays(-90));
                edit.WriteSetting(setting, saved.ToJsonString());
            }
            WithWorkspace((vm, home) =>
            {
                Rank(vm, home, "rel", ["Relay pairing", "Release checklist"]);
                var release = vm.Threads.Single(thread => thread.Title == "Release checklist");
                vm.SelectThreadCommand.Execute(release);
                Await(() => vm.ActiveThread?.ThreadId == release.ThreadId, "ordinary non-palette opening still navigates");
                Rank(vm, home, "rel", ["Relay pairing", "Release checklist"]);
                Pick(vm, home, "rel", "Relay pairing");
                Rank(vm, home, "rel", ["Relay pairing", "Release checklist"]);
            });
        }
        finally { root.Delete(recursive: true); }

        void WithWorkspace(Action<MainWindowViewModel, MainWindow> run)
        {
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store);
            var main = new MainWindow { Width = 1125, Height = 740, DataContext = vm };
            try { main.Show(); Pump(100); run(vm, main); }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }

        static (Window Palette, TextBox Input, ListBox Results) Find(MainWindowViewModel vm, MainWindow main, string query)
        {
            var field = typeof(MainWindow).GetField("_commandPalette", hidden)!;
            Require(vm.OpenCommandPaletteCommand.CanExecute(null), "the actual main window can open the command palette");
            vm.OpenCommandPaletteCommand.Execute(null);
            Await(() => field.GetValue(main) is Window { IsVisible: true }, "the actual modal palette opened");
            var palette = (Window)field.GetValue(main)!;
            var input = palette.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "PaletteSearchBox");
            var results = palette.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "PaletteResults");
            input.Text = query;
            input.Focus();
            Pump(70);
            return (palette, input, results);
        }

        static void Rank(MainWindowViewModel vm, MainWindow main, string query, string[] expected, string? reason = null)
        {
            var (palette, _, results) = Find(vm, main, query);
            try
            {
                var expectedFamily = query.StartsWith("re", StringComparison.Ordinal) ? new[] { "Relay pairing", "Release checklist" }
                    : query == "fix" ? new[] { "Fix browser", "Fix sidebar" } : expected;
                var actual = results.Items.Cast<object>().Select(Label).Where(label => expectedFamily.Contains(label)).ToArray();
                Require(actual.SequenceEqual(expected), reason ??
                    $"the true palette orders the expected conversation results for {query}: {string.Join(", ", actual)}");
            }
            finally { Close(palette); }
        }

        static void Pick(MainWindowViewModel vm, MainWindow main, string query, string title)
        {
            var (palette, input, results) = Find(vm, main, query);
            try
            {
                var index = Array.FindIndex(results.Items.Cast<object>().ToArray(), row => Label(row) == title);
                Require(index >= 0, "the requested conversation is a real palette result");
                results.SelectedIndex = index;
                input.Focus();
                palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Await(() => !palette.IsVisible && vm.ActiveThread?.Title == title, "Enter executes the real chosen conversation action");
                Pump(90);
            }
            finally { Close(palette); }
        }

        static string Label(object row) => (string)row.GetType().GetProperty("Label")!.GetValue(row)!;
        static void Close(Window palette)
        {
            if (palette.IsVisible) palette.Close();
            Pump(65);
        }
        static void Await(Func<bool> condition, string why)
        {
            for (var attempt = 0; attempt < 150 && !condition(); attempt++) Pump(20);
            Require(condition(), why);
        }
    }
}
