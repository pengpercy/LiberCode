using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only supplement to :200. A real loading notification may trigger
    // a new explicit disclosure command or retire the whole mounted Files
    // surface synchronously; the older toolbar click must not reacquire it.
    internal static void NativeFilesFailedRefresh200Guards()
    {
        NativeFilesFailedRefresh200Guard(contentsAba: false);
        NativeFilesFailedRefresh200Guard(contentsAba: true);
    }

    private static void NativeFilesFailedRefresh200Guard(bool contentsAba)
    {
        const string draft = "Unrelated local foreground draft.";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var away = fixture.Root.CreateSubdirectory("fixture-away").FullName;
        var a = Directory.CreateDirectory(Path.Combine(repo, "a-first")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(repo, "b-peer")).FullName;
        var neighborPath = Directory.CreateDirectory(Path.Combine(repo, "neighbor")).FullName;
        var aAway = Path.Combine(away, "a-first");
        var bAway = Path.Combine(away, "b-peer");
        File.WriteAllText(Path.Combine(a, "README.md"), "First local fixture.\n");
        File.WriteAllText(Path.Combine(b, "README.md"), "Second local fixture.\n");
        File.WriteAllText(Path.Combine(neighborPath, "unchanged.txt"), "Independent neighbor.\n");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        var project = Guid.NewGuid().ToString("N");
        Require(store.TryRegisterLocalProject(project, repo, out _), "actual isolated local Files owner for synchronous guard");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Files expanded failed callback guard", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        var vm = new MainWindowViewModel(store)
        {
            ActiveThread = store.GetThread(thread.ThreadId), IsRightPanelOpen = true, IsTerminalOpen = false
        };
        vm.Settings.StopProviderBackgroundRefresh();
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            WaitFor(() => window.IsActive && vm.IsFilesTab && vm.IsFileTreeVisible &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft && vm.Providers.Count == 0,
                "actual native Files owner and foreground draft remain independent");
            Press(Row("neighbor"));
            Row("neighbor/unchanged.txt");
            Fail("a-first", a, aAway);
            Fail("b-peer", b, bAway);
            var first = Node("a-first");
            var second = Node("b-peer");
            Require(vm.VisibleFileTreeNodes.IndexOf(first) >= 0 &&
                vm.VisibleFileTreeNodes.IndexOf(first) < vm.VisibleFileTreeNodes.IndexOf(second) &&
                first.IsExpanded && second.IsExpanded && first.HasDirectoryLoadError && second.HasDirectoryLoadError &&
                !first.ChildrenLoaded && !second.ChildrenLoaded && first.Children.Count == 0 && second.Children.Count == 0,
                "both failed exact mounted owners are expanded, in concrete first/second refresh order");
            Directory.Move(aAway, a);
            Directory.Move(bAway, b);
            Require(File.Exists(Path.Combine(a, "README.md")) && File.Exists(Path.Combine(b, "README.md")) &&
                Error("a-first") && Error("b-peer"), "both ordinary original fixture directories restored but no passive retry");
            File.WriteAllText(Path.Combine(repo, "refresh-sentinel.txt"), "Independent listing witness only.\n");

            var observed = false;
            var callbackCompleted = false;
            var secondReadStarted = false;
            PropertyChangedEventHandler observeSecond = (_, args) =>
            {
                if (args.PropertyName == nameof(FileTreeNode.IsDirectoryLoading) && second.IsDirectoryLoading)
                    secondReadStarted = true;
            };
            PropertyChangedEventHandler observeFirst = (_, args) =>
            {
                if (observed || args.PropertyName != nameof(FileTreeNode.IsDirectoryLoading) || !first.IsDirectoryLoading)
                    return;
                observed = true;
                Require(first.IsExpanded && !first.ChildrenLoaded && first.HasDirectoryLoadError &&
                    second.IsExpanded && !second.IsDirectoryLoading && !second.ChildrenLoaded && second.HasDirectoryLoadError &&
                    ReferenceEquals(Node("a-first"), first) && ReferenceEquals(Node("b-peer"), second) &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && vm.IsFilesTab && !vm.IsFileContentSearchMode,
                    "real first retry loading callback owns the exact earlier failed row and still-unstarted independent peer");
                if (contentsAba)
                {
                    // Real public native mode transitions, empty query; do
                    // not invoke content search or inject a separate loader.
                    vm.IsFileContentSearchMode = true;
                    Require(vm.IsFileContentSearchMode && !first.IsDirectoryLoading && vm.FileContentSearchQuery.Length == 0,
                        "actual Contents transition retires first pending retry without a content query");
                    vm.IsFileContentSearchMode = false;
                    Require(!vm.IsFileContentSearchMode && vm.IsFilesTab && vm.IsFileTreeVisible &&
                        vm.FileContentSearchQuery.Length == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                        vm.VisibleFileTreeNodes.Contains(first) && vm.VisibleFileTreeNodes.Contains(second),
                        "actual mode ABA returns to exact same loaded Files owner but old retry authority remains retired");
                }
                else
                {
                    // The exact actual row's normal public activation command
                    // is the same command a user disclosure button invokes.
                    // Invoke synchronously from the actual property callback
                    // rather than fabricating row state or a worker slot.
                    var actual = Row("b-peer");
                    Require(ReferenceEquals(actual.Command, vm.ActivateFileTreeNodeCommand) &&
                        ReferenceEquals(actual.CommandParameter, second),
                        "actual mounted peer's normal disclosure command owns the synchronous collapse");
                    vm.ActivateFileTreeNodeCommand.Execute(second);
                    Require(!second.IsExpanded && !second.IsDirectoryLoading && !second.ChildrenLoaded &&
                        second.Children.Count == 0, "newer actual collapse withdraws the peer disclosure intent");
                }
                callbackCompleted = true;
            };
            first.PropertyChanged += observeFirst;
            second.PropertyChanged += observeSecond;
            try
            {
                Press(Refresh());
                WaitFor(() => observed && callbackCompleted, "physical Refresh caused exact synchronous loading observer to run");
                if (contentsAba)
                {
                    // A successful root listing would expose the new sentinel.
                    // Give the real dispatcher time to publish if an obsolete
                    // worker/refresh had been wrongly retained.
                    Pump(1500);
                    Require(!secondReadStarted && FindRow("refresh-sentinel.txt") is null &&
                        !Node("a-first").IsDirectoryLoading && !Node("b-peer").IsDirectoryLoading &&
                        !Node("a-first").ChildrenLoaded && !Node("b-peer").ChildrenLoaded &&
                        Node("a-first").Children.Count == 0 && Node("b-peer").Children.Count == 0 &&
                        FindRow("a-first/README.md") is null && FindRow("b-peer/README.md") is null &&
                        Node("b-peer").IsExpanded && Error("b-peer") && FindRow("neighbor/unchanged.txt") is not null,
                        "retired old toolbar click does not start second failed owner, publish a replacement root listing, or revive old pending read");
                    Console.WriteLine("Native Files failed Refresh :200 observer ABA guard: actual loading callback enters/leaves Contents with blank query; same mounted scope returns, obsolete toolbar scan and both old retries absent.");
                }
                else
                {
                    WaitFor(() => FindRow("refresh-sentinel.txt") is not null && FindRow("a-first/README.md") is not null &&
                        !Node("a-first").IsDirectoryLoading && !Error("a-first"),
                        "remaining exact first owner recovers through the actual refresh");
                    Require(!secondReadStarted && !Node("b-peer").IsExpanded && !Node("b-peer").IsDirectoryLoading &&
                        !Node("b-peer").ChildrenLoaded && Node("b-peer").Children.Count == 0 &&
                        FindRow("b-peer/README.md") is null && FindRow("neighbor/unchanged.txt") is not null,
                        "synchronous peer collapse is not resurrected or filled by same older toolbar action");
                    Console.WriteLine("Native Files failed Refresh :200 observer collapse guard: actual first retry loading callback collapses exact peer, first recovers and root witness publishes, newer peer withdrawal stays unloaded.");
                }
            }
            finally
            {
                first.PropertyChanged -= observeFirst;
                second.PropertyChanged -= observeSecond;
            }

            // Independent positive control: a fresh explicit native action
            // must still be able to load the exact previously withdrawn peer.
            if (contentsAba) Press(Refresh());
            else Press(Row("b-peer"));
            WaitFor(() => FindRow("refresh-sentinel.txt") is not null && FindRow("b-peer/README.md") is not null &&
                Node("b-peer").IsExpanded && !Node("b-peer").IsDirectoryLoading && !Error("b-peer"),
                "fresh actual explicit action after observer retirement retrieves exact returned peer");
            Require(vm.VisibleFileTreeNodes.Count(row => Key(row) == "b-peer/README.md") == 1 &&
                Node("neighbor").IsExpanded && FindRow("neighbor/unchanged.txt") is not null &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(thread.ThreadId) == draft && peer.GetThread(thread.ThreadId)?.Turns.Count == 0 &&
                peer.ReadComposerQueue().Count == 0 && vm.IsFileTreeVisible && !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                File.ReadAllText(Path.Combine(a, "README.md")) == "First local fixture.\n" &&
                File.ReadAllText(Path.Combine(b, "README.md")) == "Second local fixture.\n" &&
                File.ReadAllText(Path.Combine(neighborPath, "unchanged.txt")) == "Independent neighbor.\n",
                "fresh exact read yields one mounted child; unrelated neighbor, transcript, draft, files and queue unchanged");
            Console.WriteLine(contentsAba
                ? "Native Files failed Refresh :200 observer guards accepted: fresh toolbar after Contents ABA recovers exact peer, no obsolete scan or disclosure, original owner and draft preserved."
                : "Native Files failed Refresh :200 observer collapse positive: only newer fresh explicit peer disclosure recovers one README.md.");

            static string Key(FileTreeNode row) => row.RelativePath.Replace('\\', '/');
            Button? FindRow(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Classes.Contains("file-tree-row") &&
                row.CommandParameter is FileTreeNode node && Key(node) == path);
            Button Row(string path)
            {
                Button? current = null;
                WaitFor(() => (current = FindRow(path)) is not null, "actual native Files mounts " + path);
                return current!;
            }
            FileTreeNode Node(string path) => (FileTreeNode)Row(path).CommandParameter!;
            bool Error(string path) => FindRow(path) is { } row && row.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.Bounds.Height > 0 && label.Name == "FileTreeDirectoryUnavailable" &&
                label.Text is "Directory unavailable" or "目录暂不可用");
            Button Refresh()
            {
                Button? current = null;
                WaitFor(() => (current = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && ReferenceEquals(button.Command, vm.RefreshFileTreeCommand))) is not null,
                    "actual current Files Refresh toolbar is mounted");
                return current!;
            }
            void Fail(string name, string original, string relocated)
            {
                var row = Node(name);
                Require(!row.IsExpanded && !row.ChildrenLoaded, "ordinary native folder currently collapsed");
                Directory.Move(original, relocated);
                Require(!Directory.Exists(original), "actual mounted directory became unavailable before disclosure");
                Press(Row(name));
                WaitFor(() => Error(name) && row.IsExpanded && !row.IsDirectoryLoading && !row.ChildrenLoaded &&
                    row.Children.Count == 0 && FindRow(name + "/README.md") is null,
                    "actual missing local disclosure failed without children");
                Require(ReferenceEquals(Node(name), row), "error belongs to exact mounted preexisting folder");
            }
            void Press(Button button)
            {
                button.BringIntoView();
                WaitFor(() => button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is { } point &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                    "actual native mounted pointer target is hit-test owned");
                Click(window, button);
            }
        }
        finally
        {
            window.Close();
            vm.CloseOrchestration();
        }
    }
}
