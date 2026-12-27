using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
    // T3 Sidebar.tsx:3290 copies the actual thread workspace path, or refuses
    // unavailable metadata. No corresponding frozen test row is claimed.
    internal static void NativeSidebarCommittedCopyPath()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string targetProject = "copy-path-target";
        const string foregroundProject = "copy-path-foreground";
        const string remoteProject = "copy-path-literal-remote";
        const string missingProject = "copy-path-missing";
        const string unregisteredProject = "copy-path-unregistered";
        const string draft = "Keep independent foreground draft";
        const string sentinel = "sidebar copy path clipboard sentinel";
        var demoRoot = (string)typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.DemoConversation")!
            .GetProperty("Root", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
        var demoMetadata = typeof(ThreadRow).GetProperty("ShowDemoMetadata", hidden)!;
        var checkoutMissing = typeof(ThreadRow).GetProperty("CheckoutMissing", hidden)!;
        using var fixture = new TempInspectorFindDirectory();
        var targetRoot = fixture.Root.CreateSubdirectory("exact target project").FullName;
        var foregroundRoot = fixture.Root.CreateSubdirectory("foreground").FullName;
        var worktree = fixture.Root.CreateSubdirectory("exact saved checkout").FullName;
        var changedRoot = fixture.Root.CreateSubdirectory("peer relocated root").FullName;
        var remoteRoot = fixture.Root.CreateSubdirectory("remote metadata only").FullName;
        var missingRoot = Path.Combine(fixture.Root.FullName, "missing");
        var database = Path.Combine(fixture.Root.FullName, "sidebar-copy.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + targetProject, targetRoot);
        store.WriteSetting("project.location:" + foregroundProject, foregroundRoot);
        store.WriteSetting("project.location:" + remoteProject, remoteRoot);
        store.WriteSetting("project.location:" + missingProject, missingRoot);
        var target = store.CreateThread(targetProject, "Target", "差异视图的键盘导航", Selection);
        var saved = store.CreateThread(targetProject, "Target", "Saved checkout", Selection);
        var foreground = store.CreateThread(foregroundProject, "Other", "Unrelated foreground", Selection);
        var remote = store.CreateThread(remoteProject, "Remote metadata", "Remote path unavailable", Selection);
        var missing = store.CreateThread(missingProject, "Absent", "Missing project path", Selection);
        var unavailable = store.CreateThread(unregisteredProject, "Not registered", "No registered path", Selection);
        var imported = new InMemoryOrchestrationEngine().CreateThread(targetProject, "Target", "Imported history", Selection) with
        {
            Status = ThreadStatus.Completed,
            ImportedConversation = new(Selection.InstanceId, "copy-path-imported", targetRoot, "",
                fixture.Root.CreateSubdirectory("synthetic import").FullName, "")
        };
        Require(store.ImportProjectHistory(targetProject, targetRoot, new ProjectConfiguration(), [imported]) == 1,
            "an actual imported-history identity is committed separately from ordinary rows");
        var savedState = new ThreadUiState(false, false, false, null, true, 20, "fixture", worktree);
        store.WriteThreadUiStates([new(saved.ThreadId, savedState)]);
        store.WriteComposerDraft(foreground.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, ActiveThread = store.GetThread(foreground.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 680, Height = 950 };
        try
        {
            window.Show(); window.Activate(); Pump(350);
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing actual sidebar clipboard.");
            Require(targetRoot != demoRoot && targetRoot != foregroundRoot &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                peer.ReadSetting("project.location:" + targetProject) == targetRoot &&
                peer.ReadThreadUiStates()[saved.ThreadId] == savedState,
                "exact durable ordinary root, saved worktree and unrelated active editor are distinct");
            var targetButton = Row(target.ThreadId);
            Require(targetButton.DataContext is ThreadRow ordinary && ordinary.Project.Location == targetRoot &&
                ordinary.Worktree is null && demoMetadata.GetValue(ordinary) is false && checkoutMissing.GetValue(ordinary) is false,
                "actual ordinary duplicate specimen title carries the committed project root and no fabricated checkout");
            Write(sentinel);
            var firstMenu = OpenPath(target.ThreadId);
            Require(firstMenu.Item.IsEffectivelyEnabled && Read() == sentinel && Durable(),
                "actual local ordinary row has a physical enabled Copy Path action, clipboard sentinel and unrelated draft");
            Console.WriteLine("native sidebar committed path preflight: actual inactive ordinary row, exact stored distinct local root, no worktree/demo metadata, physical Copy Path and clipboard sentinel.");
            Hit(firstMenu.Item);
            WaitFor(() => Read() != sentinel, "physical ordinary Copy Path writes its actual clipboard value");
            if (Read() == demoRoot)
                Console.WriteLine("native sidebar committed path old outcome: ordinary project Copy Path wrote the unrelated demo directory.");
            Require(Read() == targetRoot,
                "native sidebar committed path red: physical ordinary Copy Path must copy its own committed project root, never the demo root");
            Require(Durable(), "copy is a metadata-only clipboard action and never changes the foreground draft");

            Write(sentinel);
            Hit(OpenPath(saved.ThreadId).Item);
            WaitFor(() => Read() == worktree, "the actual saved worktree continues to copy its own exact literal");
            Require(Durable(), "saved worktree copy does not change stored checkout or draft");

            Write(sentinel);
            var stale = OpenPath(target.ThreadId);
            var staleContext = stale.Anchor.DataContext;
            peer.WriteSetting("project.location:" + targetProject, changedRoot);
            Require(ReferenceEquals(stale.Anchor.DataContext, staleContext) && stale.Menu.IsOpen &&
                stale.Item.IsEffectivelyVisible && stale.Item.IsEffectivelyEnabled &&
                peer.ReadSetting("project.location:" + targetProject) == changedRoot,
                "an independent committed root changed while the old actual menu still owns its displayed row");
            Hit(stale.Item);
            Pump(100);
            Require(Read() == sentinel && peer.ReadSetting("project.location:" + targetProject) == changedRoot && Durable(),
                "stale menu cannot copy either old or newly retargeted root or mutate the independent owner");
            peer.WriteSetting("project.location:" + targetProject, targetRoot);
            Write(sentinel);
            Hit(OpenPath(target.ThreadId).Item);
            WaitFor(() => Read() == targetRoot, "fresh menu after exact committed restoration copies the ordinary root");

            NoPath(missing.ThreadId);
            NoPath(unavailable.ThreadId);
            NoPath(imported.ThreadId);
            // Project settings are metadata in this fixture. Change the actual
            // persisted and projected configuration after local construction,
            // never issue a remote command or probe this new host.
            var remoteOption = vm.Projects.Single(project => project.Id == remoteProject);
            var remoteConfiguration = remoteOption.Configuration with { RemoteHost = "fixture-remote.invalid" };
            peer.WriteSetting(ProjectConfiguration.SettingKey(remoteProject), remoteConfiguration.Serialize());
            remoteOption.Configuration = remoteConfiguration;
            typeof(MainWindowViewModel).GetMethod("UpdateThreadRows", hidden)!.Invoke(vm, [false]);
            WaitFor(() => Row(remote.ThreadId).DataContext is ThreadRow row && row.Project.IsRemote && row.Worktree is null,
                "actual mounted remote metadata row has no existing worktree");
            NoPath(remote.ThreadId);
            Require(Durable(), "unavailable/remote/imported rows cannot acquire a new path or change source history");
            // The actual explicitly chosen demo constructor retains its old
            // synthetic metadata, independent from the ordinary root path.
            var demoEngine = new InMemoryOrchestrationEngine();
            var demoThread = demoEngine.CreateThread("example-demo", "Demo", "Explicit demo path fallback", Selection);
            var demo = new MainWindowViewModel(demoEngine, staticPreview: true);
            try
            {
                var demoRow = demo.RecentThreads.Single(row => row.Thread.ThreadId == demoThread.ThreadId);
                var resolve = typeof(MainWindowViewModel).GetMethod("ResolveSidebarThreadCopyPath", hidden)!;
                Require(demo.IsStaticPreview && !demo.IsImportedPreview && demoMetadata.GetValue(demoRow) is true &&
                    demoRow.Worktree is null && Equals(resolve.Invoke(demo, [demoRow]), demoRoot),
                    "only the actual explicit static demo projection retains its former synthetic root fallback");
            }
            finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(demo, null); }
            Console.WriteLine("native sidebar committed path accepted: exact inactive local root and saved worktree; peer-stale, unavailable, remote and imported path refused; clipboard only.");

            bool Durable() => peer.GetThread(foreground.ThreadId)?.Turns.Count == 0 &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft && vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                peer.ReadThreadUiStates()[saved.ThreadId] == savedState && peer.ReadComposerQueue().Count == 0;
            void Write(string value) => clipboard.SetTextAsync(value).GetAwaiter().GetResult();
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            Button Row(string id)
            {
                Button? button = null;
                WaitFor(() => (button = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Classes.Contains("threadRow") &&
                    candidate.DataContext is ThreadRow row && row.Thread.ThreadId == id)) is not null,
                    "actual sidebar row is mounted for exact persisted thread");
                return button!;
            }
            (ContextMenu Menu, Button Anchor, MenuItem Copy) OpenMenu(string id)
            {
                var anchor = Row(id);
                anchor.BringIntoView(); Pump(50);
                var point = Center(anchor, window);
                Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, anchor) || anchor.IsVisualAncestorOf(hit)),
                    "actual context click physically hits the exact source row");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right);
                ContextMenu? menu = null;
                WaitFor(() => (menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(value => value.IsOpen)) is not null, "physical context click opens actual native row menu");
                var copy = menu!.Items.OfType<MenuItem>().Single(item => item.Header is "复制" or "Copy");
                Require(copy.Items.OfType<MenuItem>().Any(item => item.Header is "会话 ID" or "Conversation ID"),
                    "the real Copy submenu retains the independent conversation ID action");
                return (menu, anchor, copy);
            }
            (ContextMenu Menu, Button Anchor, MenuItem Item) OpenPath(string id)
            {
                var opened = OpenMenu(id);
                var copy = opened.Copy;
                WaitFor(() => copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled && copy.Bounds.Width > 0,
                    "actual Copy submenu is laid out");
                var host = TopLevel.GetTopLevel(copy)!;
                Require(copy.Focus(), "actual Copy submenu receives focus");
                host.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                host.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                var item = copy.Items.OfType<MenuItem>().Single(candidate => candidate.Header is "路径" or "Path");
                WaitFor(() => copy.IsSubMenuOpen && item.IsEffectivelyVisible && item.IsAttachedToVisualTree() &&
                    item.Bounds is { Width: > 0, Height: > 0 }, "physical Right opens actual native Path item");
                return (opened.Menu, opened.Anchor, item);
            }
            void NoPath(string id)
            {
                Write(sentinel);
                var opened = OpenMenu(id);
                try
                {
                    Require(opened.Copy.Items.OfType<MenuItem>().All(item => item.Header is not ("路径" or "Path")) &&
                        Read() == sentinel, "unavailable or non-ordinary row has no fabricated Copy Path action");
                }
                finally { opened.Menu.Close(); Pump(100); }
            }
            static void Hit(MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No actual Copy Path popup.");
                var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("No actual Path menu hit point.");
                Require(popup.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, item) || item.IsVisualAncestorOf(hit)),
                    "actual Path item owns its physical native popup click");
                popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
