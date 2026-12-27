using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarDemoMetadata()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-real-metadata";
        const string projectName = "Sidebar metadata witness";
        const string diffTitle = "差异视图的键盘导航";
        const string switchTitle = "优化提供方切换";
        const string aotTitle = "检查 Native AOT 启动";
        const string macTitle = "验证 macOS 打包";
        const string startupTitle = "检查启动性能";
        const string branch = "fixture-real-branch";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("project").FullName;
        var worktree = fixture.Root.CreateSubdirectory("saved-checkout").FullName;
        var profile = fixture.Root.CreateSubdirectory("import-profile").FullName;
        Require(!worktree.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.Ordinal),
            "fixture absolute saved worktree is outside HOME abbreviation");
        var path = Path.Combine(fixture.Root.FullName, "workspace.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root);
        store.WriteSetting(SidebarProjectScope.SettingKey, project);
        ThreadRecord Make(string title) => store.CreateThread(project, projectName, title, Selection);
        var diff = Make(diffTitle);
        var switching = Make(switchTitle);
        var aot = Make(aotTitle);
        var mac = Make(macTitle);
        var startup = Make(startupTitle);
        var saved = Make(diffTitle);
        var imported = new InMemoryOrchestrationEngine().CreateThread(project, projectName, diffTitle, Selection) with
        {
            Status = ThreadStatus.Completed,
            ImportedConversation = new(Selection.InstanceId, "sidebar-import-witness", root, "", profile, "")
        };
        Require(store.ImportProjectHistory(project, root, new ProjectConfiguration(), [imported]) == 1,
            "a real imported conversation with duplicate specimen title was committed to SQLite");
        var records = new[] { diff, switching, aot, mac, startup, saved, imported };
        var states = records.Select((record, index) => KeyValuePair.Create(record.ThreadId,
            new ThreadUiState(false, false, false, null, true, index * 10,
                record == saved ? branch : null, record == saved ? worktree : null))).ToDictionary(pair => pair.Key, pair => pair.Value);
        store.WriteThreadUiStates(states);
        foreach (var record in records) store.WriteComposerDraft(record.ThreadId, "untouched:" + record.ThreadId);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", Hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 660, Height = 1000, Content = sidebar };
        try
        {
            window.Show(); window.Activate(); Pump(300);
            var expectedIds = records.Select(record => record.ThreadId).Order(StringComparer.Ordinal).ToArray();
            Await(() => vm.VisibleRecentThreads.Select(row => row.Thread.ThreadId).Order(StringComparer.Ordinal).SequenceEqual(expectedIds) &&
                records.All(record => OrdinaryButton(record.ThreadId) is not null), "all seven exact durable ordinary/imported rows mounted");
            Require(Durable() && vm.VisibleRecentThreads.Single(row => row.Thread.ThreadId == imported.ThreadId).Thread.ImportedConversation
                == imported.ImportedConversation, "real imported identity, saved branch/worktree and independent drafts durable");
            var savedCard = Hover(saved.ThreadId, search: false);
            Require(savedCard.Labels.SequenceEqual(Expected(savedCard.Row, branch, worktree)) && savedCard.Width == 316 &&
                savedCard.Row.Branch == branch && savedCard.Row.Worktree == worktree,
                "preflight actual duplicate-title saved checkout tooltip shows only its exact durable metadata");
            var ordinaryCard = Hover(diff.ThreadId, search: false);
            Require(ordinaryCard.Labels.Contains(ordinaryCard.Row.Title) &&
                ordinaryCard.Labels.Contains(ordinaryCard.Row.ProjectLabel) && ordinaryCard.Labels.Contains(ordinaryCard.Row.ModelLabel) &&
                ordinaryCard.Row.Thread.ThreadId == diff.ThreadId && Durable(),
                "preflight exact unsaved checkout tooltip is mounted and normal title/project/model labels are present");
            Console.WriteLine("native sidebar demo metadata preflight: exact SQLite ordinary and imported duplicate-title rows mounted; real saved branch/worktree tooltip and independent drafts verified");
            Require(ordinaryCard.Labels.SequenceEqual(Expected(ordinaryCard.Row)) && ordinaryCard.Width == 256,
                "native sidebar demo metadata red: ordinary duplicate specimen title fabricated a branch or worktree in its actual tooltip");

            foreach (var record in records.Where(record => record != saved))
            {
                var card = Hover(record.ThreadId, search: false);
                Require(card.Row.Branch is null && card.Row.Worktree is null &&
                    !card.Row.HasBranchMismatch && card.Row.PreviousProviderLabel is null &&
                    card.Row.TerminalStatus is null && card.Row.PullRequestLabel is null && !card.Row.HasWideHoverCard &&
                    card.Labels.SequenceEqual(Expected(card.Row)) && card.Width == 256, "actual ordinary or imported row has no invented checkout, handoff, process or PR: " + record.ThreadId);
            }
            var searchField = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            searchField.Text = ordinaryCard.Row.Title;
            var searchIds = new[] { diff.ThreadId, saved.ThreadId, imported.ThreadId }.Order(StringComparer.Ordinal).ToArray();
            Await(() => !vm.IsSearchingMessages && vm.SearchResults.Select(row => row.Row.Thread.ThreadId).Order(StringComparer.Ordinal).SequenceEqual(searchIds) &&
                searchIds.All(id => SearchButton(id) is not null), "actual query mounts exactly the three duplicate-title owners");
            foreach (var id in searchIds)
            {
                var card = Hover(id, search: true);
                var hasSavedCheckout = id == saved.ThreadId;
                Require(card.Labels.SequenceEqual(hasSavedCheckout ? Expected(card.Row, branch, worktree) : Expected(card.Row)) &&
                    card.Width == (hasSavedCheckout ? 316 : 256) && Durable(),
                    "search result hover uses exact stored owner without duplicate-title fallback");
            }
            searchField.Text = "feature/diff-keyboard";
            Await(() => !vm.IsSearchingMessages && vm.SearchQuery == "feature/diff-keyboard", "fabricated branch query settled");
            Require(vm.SearchResults.Count == 0 && Durable(), "synthetic specimen branch cannot match ordinary or imported search entries");
            searchField.Text = branch;
            Await(() => !vm.IsSearchingMessages && vm.SearchResults.Select(row => row.Row.Thread.ThreadId).SequenceEqual([saved.ThreadId]) &&
                SearchButton(saved.ThreadId) is not null, "actual saved branch still participates in metadata search for exactly its stored owner");
            Require(Durable(), "hover/search did not mutate any conversation, drafts, checkout metadata, or queued prompts");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(vm, null);
        }

        // An imported static snapshot is real data, unlike the explicit demo.
        // Exercise the actual constructor and projection; the existing PR
        // indicator regression separately preserves explicitly static specimens.
        var snapshotType = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.PreviewConversationSnapshot")!;
        var snapshot = Activator.CreateInstance(snapshotType, [1, diff.ThreadId, new[] { diff }, Array.Empty<DelegatedTaskRecord>()])!;
        var ctor = typeof(MainWindowViewModel).GetConstructors(Hidden).Single(item => item.GetParameters().Length == 6);
        var previewEngine = new InMemoryOrchestrationEngine([diff]);
        var preview = (MainWindowViewModel)ctor.Invoke([previewEngine, true, snapshot, null, null, null]);
        try
        {
            Require(preview.IsStaticPreview && preview.IsImportedPreview, "actual imported static snapshot mode");
            var row = preview.RecentThreads.Single(item => item.Thread.ThreadId == diff.ThreadId);
            Require(row.Branch is null && row.Worktree is null && row.PullRequestLabel is null && !row.HasWideHoverCard,
                "imported static snapshot cannot acquire demo metadata");
        }
        finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(preview, null); }
        Console.WriteLine("Native sidebar demo metadata: actual ordinary and imported SQLite rows, saved duplicate exact metadata, mounted ordinary/search tooltips and branch query isolation; imported snapshot excludes demo.");

        bool Durable() => observer.ListThreads().Count == records.Length &&
            records.All(record => observer.GetThread(record.ThreadId) is { } stored && stored.Title == record.Title &&
                stored.ImportedConversation == record.ImportedConversation && stored.Turns.Count == 0 &&
                observer.ReadComposerDraft(record.ThreadId) == "untouched:" + record.ThreadId) &&
            states.All(pair => observer.ReadThreadUiStates().TryGetValue(pair.Key, out var state) && state == pair.Value) &&
            observer.ReadComposerQueue().Count == 0;
        Button? OrdinaryButton(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
        Button? SearchButton(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("searchResult") &&
            button.DataContext is SidebarSearchRow row && row.Row.Thread.ThreadId == id);
        static ThreadRow? Owner(Button anchor) => anchor.DataContext switch
        {
            ThreadRow row => row,
            SidebarSearchRow row => row.Row,
            _ => null
        };
        (ThreadRow Row, string?[] Labels, double Width) Hover(string id, bool search)
        {
            Button? Find() => search ? SearchButton(id) : OrdinaryButton(id);
            Await(() => Find() is not null, "exact hover owner row exists");
            var button = Find()!;
            button.BringIntoView();
            Pump(100);
            Await(() => Find() is { } current && Owner(current)?.Thread.ThreadId == id &&
                ToolTip.GetTip(current) is ToolTip { Content: Border }, "requested row remains mounted with hover anchor");
            button = Find()!;
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
            Require(center.HasValue, "actual requested row has a position in mounted window");
            window.MouseMove(center!.Value, RawInputModifiers.None); Pump(40);
            Require(Owner(button)?.Thread.ThreadId == id && ReferenceEquals(Find(), button) && button.IsPointerOver,
                "actual pointer is over the exact requested row after bring-into-view");
            var card = (ToolTip)ToolTip.GetTip(button)!;
            ToolTip.SetIsOpen(button, true);
            try
            {
                Await(() => ReferenceEquals(Find(), button) && Owner(button)?.Thread.ThreadId == id &&
                    ToolTip.GetIsOpen(button) && card.Content is Border { IsEffectivelyVisible: true } frame && frame.IsAttachedToVisualTree(),
                    "actual anchored native tooltip popup is mounted for the same requested row");
                var row = Owner(button)!;
                var frame = (Border)card.Content!;
                var labels = frame.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                    .Select(text => text.Text).ToArray();
                return (row, labels, frame.Width);
            }
            finally { ToolTip.SetIsOpen(button, false); Pump(30); }
        }
        static string[] Expected(ThreadRow row, string? actualBranch = null, string? actualWorktree = null)
        {
            var expected = new List<string> { row.Title, row.ProjectLabel, row.Thread.DeviceLabel };
            if (actualBranch is not null) expected.Add(actualBranch);
            if (actualWorktree is not null) expected.Add(actualWorktree);
            expected.Add(row.ModelLabel);
            return expected.ToArray();
        }
        static void Await(Func<bool> ready, string description)
        {
            for (var i = 0; i < 300 && !ready(); i++) Pump(20);
            Require(ready(), description);
        }
    }
}
