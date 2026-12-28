using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen paletteSearch.test.ts:234 single-word ASCII title subset.
    internal static void NativePaletteTitleTypo()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "palette-typo-fixture", draft = "Independent local draft";
        (string Query, string Title)[] vectors =
        [
            ("railwya", "Hosting alternatives to Railway"), ("drga", "Restore drag handles"),
            ("t3coed", "t3code perf audit"), ("oath2", "Fix oauth2 redirect"),
            ("githbu", "GitHub API usage"), ("macso", "Fix macOS window"),
        ];
        var directory = Directory.CreateTempSubdirectory("lc-palette-title-typo-");
        try
        {
            var path = Path.Combine(directory.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:" + project, directory.CreateSubdirectory("checkout").FullName);
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var peer = store.CreateThread(project, "Fixture", "Independent conversation", Selection);
            store.WriteComposerDraft(peer.ThreadId, draft);
            var threads = vectors.Select(vector => store.CreateThread(project, "Fixture", vector.Title, Selection)).ToArray();
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var vm = new MainWindowViewModel(store) { ActiveThread = peer };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1120, Height = 740, DataContext = vm };
            Window? palette = null;
            try
            {
                main.Show(); main.Activate(); Pump(140);
                Require(vm.OpenCommandPaletteCommand.CanExecute(null), "native exact owned palette command is available");
                var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
                vm.OpenCommandPaletteCommand.Execute(null);
                WaitFor(() => paletteField.GetValue(main) is Window { IsVisible: true }, "native palette mounts");
                var actual = (Window)paletteField.GetValue(main)!;
                palette = actual;
                var input = actual.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var results = actual.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
                WaitFor(() => input.IsEffectivelyVisible && (input.IsFocused || input.Focus()) && input.IsKeyboardFocusWithin,
                    "physical palette search owns input");
                Query("railway");
                WaitFor(() => Exact(0), "existing exact title route returns the original mounted conversation");
                Require(Immutable() && vm.ActiveThread?.ThreadId == peer.ThreadId &&
                    observer.ReadSetting("palette.thread-picks.v1") is null,
                    "ordinary search does not open, mutate drafts, send or record a pick");
                Console.WriteLine("Native palette typo preflight: exact Railway title and actual mounted row, untouched local conversation drafts and pick history.");
                Query(vectors[0].Query);
                Pump(260);
                if (VisibleThreads().Length == 0 && results.Items.Count == 0 && Immutable())
                    Console.WriteLine("Native palette typo old outcome: physical railwya query returns no conversation although exact Railway works.");
                Require(Exact(0), "native palette typo red: one transposed title word must return the exact eligible local conversation");

                for (var index = 1; index < vectors.Length; index++)
                {
                    Query(vectors[index].Query);
                    var at = index;
                    WaitFor(() => Exact(at), "actual native palette returns exact corresponding title: " + vectors[index].Query);
                }
                Require(Immutable() && vm.ActiveThread?.ThreadId == peer.ThreadId &&
                    observer.ReadSetting("palette.thread-picks.v1") is null,
                    "all actual typo searches remain read-only before an explicit choice");

                // Direct call to the real grouped production ranker, not an
                // alternate matcher. Verify each exact constituent and refusal.
                DirectVectors();
                Console.WriteLine("Native palette typo vectors: six exact single-word typo titles, exact metadata suppresses fallback; numeric, quoted, short, unrelated and oversized guards.");
                Query(vectors[0].Query);
                WaitFor(() => Exact(0) && RowId(results.SelectedItem) == threads[0].ThreadId,
                    "the actual matching title is the selected native result");
                actual.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (actual.IsVisible) actual.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => !actual.IsVisible && vm.ActiveThread?.ThreadId == threads[0].ThreadId,
                    "explicit physical Enter opens only the original already-eligible local thread");
                WaitFor(() => observer.ReadPaletteThreadPicks(DateTimeOffset.UtcNow) is
                    [{ ThreadId: var id, Query: "RAILWYA", Score: null }] && id == threads[0].ThreadId,
                    "the existing optional pick records the explicit weak selection without inventing a strong title score");
                Require(Immutable() && observer.ReadComposerDraft(threads[0].ThreadId) is null,
                    "explicit opening leaves original prompt drafts and all stored conversation bodies untouched");
                Console.WriteLine("Native palette typo accepted: exact actual title fallback and explicit native selection, no strong pick promotion or durable draft/send mutation.");

                void Query(string value)
                {
                    Require(input.IsFocused || input.Focus(), "the native query field remains owned");
                    input.SelectAll(); actual.KeyTextInput(value); Pump(100);
                    Require(input.Text == value, "physical query preserves every authored character");
                }
                static string? RowId(object? value) =>
                    value?.GetType().GetProperty("ThreadId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(value) as string;
                string[] VisibleThreads() => results.Items.Cast<object>().Select(RowId).OfType<string>().ToArray();
                string[] MountedThreads() => results.GetVisualDescendants().OfType<ListBoxItem>()
                    .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0)
                    .Select(row => (Id: RowId(row.DataContext), Y: row.TranslatePoint(default, actual)?.Y))
                    .Where(row => row.Id is not null && row.Y is not null).OrderBy(row => row.Y)
                    .Select(row => row.Id!).ToArray();
                bool Exact(int at) => VisibleThreads().SequenceEqual([threads[at].ThreadId]) &&
                    MountedThreads().SequenceEqual([threads[at].ThreadId]);
                bool Immutable() => observer.ReadComposerDraft(peer.ThreadId) == draft &&
                    observer.GetThread(peer.ThreadId) is { Turns.Count: 0 } &&
                    threads.Select((thread, at) => observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } saved &&
                        saved.Title == vectors[at].Title && observer.ReadComposerDraft(thread.ThreadId) is null).All(value => value) &&
                    observer.ReadComposerQueue().Count == 0;
            }
            finally
            {
                if (palette?.IsVisible == true) palette.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { directory.Delete(recursive: true); }

        void DirectVectors()
        {
            const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var assembly = typeof(MainWindow).Assembly;
            var paletteType = assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", throwOnError: true)!;
            var itemType = assembly.GetType("LiberCode.Views.WorkspacePaletteItem", throwOnError: true)!;
            var ctor = itemType.GetConstructor(members, null,
                [typeof(string), typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>),
                 typeof(string), typeof(int), typeof(DateTimeOffset?), typeof(bool), typeof(bool)], null)!;
            var rank = paletteType.GetMethod("RankItems", BindingFlags.Static | BindingFlags.NonPublic, null,
                [typeof(IEnumerable<>).MakeGenericType(itemType), typeof(ThreadSearchQuery)], null)!;
            var label = itemType.GetProperty("Label", members)!;
            var id = itemType.GetProperty("ThreadId", members)!;
            var executed = false;
            var unrelatedAvailabilityCalls = 0;
            Action noAction = () => executed = true;
            foreach (var (query, title) in vectors)
                Require(Rank(query, [(1, title, "", true), (1, "Other", "", true)]).SequenceEqual([title]),
                    "production ranker exact frozen vector " + query);
            Require(Rank("railwya", [(1, vectors[0].Title, "", true), (0, "railwya", "", true)]).SequenceEqual(["railwya"]) &&
                Rank("railwya", [(1, vectors[0].Title, "", true), (1, "Other", "railwya", true)]).SequenceEqual(["Other"]),
                "exact command or actual metadata match wins before any title fallback");
            Require(Rank("railwya", [(1, vectors[0].Title, "", true),
                    (1, "Unrelated availability probe", "", true)]).SequenceEqual([vectors[0].Title]) &&
                    unrelatedAvailabilityCalls == 0,
                "unrelated thread availability is not enumerated by typo fallback");
            Require(Rank("railwya", [(0, vectors[0].Title, "", true), (2, vectors[0].Title, "", true),
                    (1, vectors[0].Title, "", false)]).Length == 0,
                "fuzzy fallback never broadens action, project or disabled thread eligibility");
            Require(Rank("22889", [(1, "Stats 22189", "", true)]).Length == 0,
                "numeric query receives no fuzzy candidate");
            Require(Rank("\"railwya\"", [(1, vectors[0].Title, "", true)]).Length == 0,
                "quoted query receives no fuzzy candidate");
            Require(Rank("ing", [(1, "Nightly build fix", "", true)]).Length == 0,
                "short query receives no fuzzy candidate");
            Require(Rank("cron", [(1, "Config cleanup", "", true)]).Length == 0,
                "unrelated query receives no fuzzy candidate");
            Require(Rank("railwya", [(1, new string('x', 1024) + " Railway", "", true)]).Length == 0,
                "oversized title receives no fuzzy candidate");
            Require(Rank(new string('a', 4500) + "b", [(1, new string('x', 1024) + "end", "", true)]).Length == 0,
                "oversized query with no existing ordinary match receives no fuzzy candidate");
            Require(Rank(new string('a', 4500) + "b", [(1, string.Concat(Enumerable.Repeat("a'a ", 3000)) + "end", "", true)]).Length == 0,
                "the exact frozen oversized query is refused rather than matching a clipped joined prefix");
            Require(!executed, "ranker never executes any candidate action");
            string[] Rank(string query, (int Kind, string Label, string Keyword, bool Available)[] entries)
            {
                var array = Array.CreateInstance(itemType, entries.Length);
                for (var i = 0; i < entries.Length; i++)
                {
                    var entry = entries[i];
                    Func<bool> available = () =>
                    {
                        if (entry.Label == "Unrelated availability probe") unrelatedAvailabilityCalls++;
                        return entry.Available;
                    };
                    var item = ctor.Invoke([entry.Label, "", entry.Keyword, null, noAction, available, null,
                        entry.Kind, null, false, false]);
                    if (entry.Kind == 1) id.SetValue(item, "fixture-thread-" + i);
                    array.SetValue(item, i);
                }
                var returned = ((IEnumerable)rank.Invoke(null, [array, new ThreadSearchQuery(query)])!).Cast<object>().ToArray();
                Require(returned.All(value => array.Cast<object>().Any(source => ReferenceEquals(source, value))),
                    "actual production ranker returns only original catalog objects");
                return returned.Select(value => (string)label.GetValue(value)!).ToArray();
            }
        }
    }
}
