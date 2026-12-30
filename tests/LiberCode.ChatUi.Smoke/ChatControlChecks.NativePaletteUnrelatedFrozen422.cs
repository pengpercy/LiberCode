using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen paletteSearch.test.ts:422: all eight titles and all seven
    // unrelated queries. The mounted native palette must not invent a thread.
    internal static void NativePaletteUnrelatedFrozen422()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const string project = "fixture-unrelated-palette", draft = "Exact unsent owner draft";
        string[] titles =
        [
            "Projectless threads without Git",
            "Concern about connection setup",
            "Simplify worktree thread creation",
            "Start a new conversation",
            "Setting up the sentinel",
            "I plan to open source all of lakebed in the next few weeks",
            "Design notes",
            "Link pull request to thread"
        ];
        string[] queries = ["posthog", "cron", "stripe", "gpu", "fxsb", "lint", "deno"];
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting($"project.location:{project}", directory.Root.FullName);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        var threads = titles.Select(title => store.CreateThread(project, "Fixture", title, Selection)).ToArray();
        var owner = threads[0];
        var link = threads[^1];
        store.WriteComposerDraft(owner.ThreadId, draft);
        var drafts = threads.ToDictionary(thread => thread.ThreadId, thread => observer.ReadComposerDraftWriteGuard(thread.ThreadId));
        var records = threads.ToDictionary(thread => thread.ThreadId, thread => Payload(thread.ThreadId));
        Require(observer.ListThreads().Count == titles.Length, "exact frozen title set without a synthetic alternate row");
        var vm = new MainWindowViewModel(store) { ActiveThread = owner };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var main = new MainWindow { Width = 1120, Height = 740, DataContext = vm };
        Window? palette = null;
        try
        {
            main.Show(); main.Activate(); Pump(150);
            Require(vm.OpenCommandPaletteCommand.CanExecute(null), "the existing native palette is available");
            var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
            vm.OpenCommandPaletteCommand.Execute(null);
            WaitFor(() => paletteField.GetValue(main) is Window { IsVisible: true }, "actual native palette mounted");
            var actual = (Window)paletteField.GetValue(main)!;
            palette = actual;
            var input = actual.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
            var results = actual.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
            var searching = actual.GetType().GetField("_messageSearch", hidden)!;
            WaitFor(() => input.IsEffectivelyVisible && (input.IsFocused || input.Focus()), "physical search input owns focus");
            Query("link");
            WaitFor(ExactLink, "ordinary link query returns the original exact mounted thread");
            Query("lnik");
            WaitFor(ExactLink, "existing four-character adjacent swap finds the same exact mounted thread");
            Require(Immutable() && input.IsFocused && !new ThreadSearchQuery("link").IsPaletteTitleTypo("Link") &&
                new ThreadSearchQuery("lnik").IsPaletteTitleTypo("Link"),
                "ordinary and transposed title routes are intact without any explicit selection or pick");
            Console.WriteLine("Native palette unrelated preflight: exact eight frozen titles, physical link and lnik select only mounted Link result without opening it.");

            foreach (var query in queries)
            {
                Query(query);
                Pump(180);
                Require(searching.GetValue(actual) is null && input.IsFocused && Immutable(),
                    "physical frozen query settled without a stale message search or persisted action");
                var visible = VisibleThreads();
                var mounted = MountedThreads();
                var direct = new ThreadSearchQuery(query);
                // Direct witness is the identical production palette title
                // scorer + fallback, not an alternate implementation.
                var directRows = titles.Where(title => direct.ScorePaletteTerm(title) >= 0 ||
                    direct.IsPaletteTitleTypo(title)).ToArray();
                if (query == "lint" && visible.SequenceEqual([link.ThreadId]) &&
                    mounted.SequenceEqual([link.ThreadId]) && direct.IsPaletteTitleTypo(link.Title) &&
                    direct.ScorePaletteTerm(link.Title) < 0 && directRows.SequenceEqual([link.Title]))
                    Console.WriteLine("Native palette unrelated OLD red: actual physical lint query fabricates mounted Link thread through a short same-length substitution.");
                Require(visible.Length == 0 && mounted.Length == 0 && directRows.Length == 0,
                    "native palette unrelated red: no frozen unrelated query may return a conversation: " + query);
                Console.WriteLine("Native palette unrelated exact empty: " + query);
            }
            // Keep existing one omitted character and long typo behavior;
            // short substitution is disallowed without affecting sidebar.
            Require(new ThreadSearchQuery("lnks").IsPaletteTitleTypo("Links") &&
                new ThreadSearchQuery("drga").IsPaletteTitleTypo("drag") &&
                new ThreadSearchQuery("railwax").IsPaletteTitleTypo("Railway") &&
                !new ThreadSearchQuery("lint").IsPaletteTitleTypo("Link") &&
                !new ThreadSearchQuery("lank").IsPaletteTitleTypo("Link"),
                "four-character omitted/swap and longer substitution preserved; unrelated same-length replacements refused");
            Query("link");
            WaitFor(ExactLink, "ordinary exact result restores after all seven unrelated queries");
            Require(Immutable() && input.IsFocused && vm.ActiveThread?.ThreadId == owner.ThreadId,
                "all physical queries remained in original owner, no automatic open or action");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Require(reopened.ListThreads().Count == titles.Length && reopened.ReadComposerDraft(owner.ThreadId) == draft &&
                reopened.ReadComposerQueue().Count == 0 && reopened.ReadSetting("palette.thread-picks.v1") is null,
                "independent reopened storage retains original titles and draft and no pick or queue");
            Console.WriteLine("Native palette unrelated accepted: all seven exact frozen queries have no thread, valid ordinary/short typo routes recover, independent SQLite unchanged.");

            void Query(string value)
            {
                Require(input.IsFocused || input.Focus(), "existing native query input remains owned");
                input.SelectAll();
                actual.KeyTextInput(value);
                WaitFor(() => input.Text == value && searching.GetValue(actual) is null,
                    "physical query exact text and actual message lane settled: " + value);
                Pump(80);
            }
            string? Id(object? value) => value?.GetType().GetProperty("ThreadId", members)?.GetValue(value) as string;
            string[] VisibleThreads() => results.Items.Cast<object>().Select(Id).OfType<string>().ToArray();
            string[] MountedThreads() => results.GetVisualDescendants().OfType<ListBoxItem>()
                .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0)
                .Select(row => Id(row.DataContext)).OfType<string>().ToArray();
            bool ExactLink() => VisibleThreads().SequenceEqual([link.ThreadId]) && MountedThreads().SequenceEqual([link.ThreadId]);
            bool Immutable() => vm.ActiveThread?.ThreadId == owner.ThreadId &&
                observer.ListThreads().Count == titles.Length && observer.ReadComposerDraft(owner.ThreadId) == draft &&
                threads.All(thread => Payload(thread.ThreadId) == records[thread.ThreadId] &&
                    observer.ReadComposerDraftWriteGuard(thread.ThreadId) == drafts[thread.ThreadId]) &&
                observer.ReadComposerQueue().Count == 0 && observer.ReadSetting("palette.thread-picks.v1") is null;
        }
        finally
        {
            if (palette?.IsVisible == true) palette.Close();
            main.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        string Payload(string id) => JsonSerializer.Serialize(observer.GetThread(id), LiberCodeJsonContext.Default.ThreadRecord);
    }
}
