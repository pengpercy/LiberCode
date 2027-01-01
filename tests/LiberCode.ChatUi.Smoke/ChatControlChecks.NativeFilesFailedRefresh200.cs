using System.Diagnostics;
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
    // Frozen useDirectoryEntries.browser.test.tsx:200, local analogue only:
    // a previously disclosed unavailable directory can recover on an explicit
    // same-owner Refresh. No remote session, new read authority or file open.
    internal static void NativeFilesFailedRefresh200()
    {
        const string draft = "A separate unsent foreground draft.";
        const string readme = "# Restored ordinary local folder\n";
        const string neighborText = "Independent unchanged neighboring file.\n";
        const string collapsedText = "Must not enumerate an undisclosed folder.\n";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var away = fixture.Root.CreateSubdirectory("fixture-away").FullName;
        var recover = Directory.CreateDirectory(Path.Combine(repo, "recover")).FullName;
        var collapsed = Directory.CreateDirectory(Path.Combine(repo, "collapsed")).FullName;
        var missing = Directory.CreateDirectory(Path.Combine(repo, "missing")).FullName;
        var neighbor = Directory.CreateDirectory(Path.Combine(repo, "neighbor")).FullName;
        var recoverAway = Path.Combine(away, "recover");
        var collapsedAway = Path.Combine(away, "collapsed");
        var missingAway = Path.Combine(away, "missing");
        File.WriteAllText(Path.Combine(recover, "README.md"), readme);
        File.WriteAllText(Path.Combine(collapsed, "private.txt"), collapsedText);
        File.WriteAllText(Path.Combine(missing, "not-visible.txt"), "Unreachable local fixture.\n");
        File.WriteAllText(Path.Combine(neighbor, "unchanged.txt"), neighborText);

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        var project = Guid.NewGuid().ToString("N");
        Require(store.TryRegisterLocalProject(project, repo, out _), "isolated ordinary local project registered");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Files failed refresh", Selection);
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
                "actual local Files tree mounted with inert provider and independent foreground draft");
            Require(!Node("recover").IsExpanded && !Node("collapsed").IsExpanded && !Node("missing").IsExpanded &&
                FindRow("recover/README.md") is null && FindRow("collapsed/private.txt") is null &&
                FindRow("missing/not-visible.txt") is null,
                "initial actual folders are collapsed, no children admitted");
            Press(Row("neighbor"));
            var neighborBefore = Node("neighbor/unchanged.txt");
            Require(Node("neighbor").IsExpanded && neighborBefore.Name == "unchanged.txt",
                "independent ordinary sibling already has its actual child loaded");

            // The failed rows remain in the actual mounted snapshot. Each
            // real disclosure reads a directory that is genuinely absent; no
            // test-only callback, private reflection or injected error.
            Fail("recover", recover, recoverAway, "recover/README.md");
            Fail("collapsed", collapsed, collapsedAway, "collapsed/private.txt");
            Fail("missing", missing, missingAway, "missing/not-visible.txt");
            Press(Row("collapsed"));
            WaitFor(() => !Node("collapsed").IsExpanded && !Error("collapsed") &&
                FindRow("collapsed/private.txt") is null,
                "physical collapse retires the failed folder's disclosure intent");
            Directory.Move(recoverAway, recover);
            Directory.Move(collapsedAway, collapsed);
            Require(File.ReadAllText(Path.Combine(recover, "README.md")) == readme &&
                File.ReadAllText(Path.Combine(collapsed, "private.txt")) == collapsedText &&
                !Directory.Exists(missing), "exact original folder returned; collapsed guard restored, missing owner remains absent");

            // A passive re-projection from an unrelated disclosure is NOT a
            // retry. It must preserve the failed expanded row until the user
            // explicitly requests Refresh, and never open a file.
            Press(Row("neighbor"));
            WaitFor(() => !Node("neighbor").IsExpanded && FindRow("neighbor/unchanged.txt") is null,
                "actual unrelated neighbor collapsed");
            Press(Row("neighbor"));
            Require(ReferenceEquals(Node("neighbor/unchanged.txt"), neighborBefore) &&
                Node("recover").IsExpanded && Error("recover") && FindRow("recover/README.md") is null &&
                !Node("collapsed").IsExpanded && FindRow("collapsed/private.txt") is null &&
                Node("missing").IsExpanded && Error("missing") &&
                !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0,
                "unrelated real tree re-projection keeps exact error, collapsed guard and loaded neighbor without retry");
            Console.WriteLine("Native Files failed Refresh :200 preflight: actual expanded missing-folder error, same folder restored on disk, unrelated disclosure does not retry, collapsed and absent guards intact.");

            // Independent new root entry is a witness that the actual user's
            // Refresh really published a newer listing, rather than waiting
            // on an arbitrary timer or directly invoking a loader.
            File.WriteAllText(Path.Combine(repo, "refresh-sentinel.txt"), "Root listing witness only.\n");
            Button? refresh = null;
            WaitFor(() => (refresh = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                ReferenceEquals(button.Command, vm.RefreshFileTreeCommand))) is not null,
                "actual visible Files Refresh toolbar command is mounted");
            Press(refresh!);
            WaitFor(() => FindRow("refresh-sentinel.txt") is not null && FindRow("missing") is null &&
                FindRow("neighbor/unchanged.txt") is not null && FindRow("collapsed") is not null &&
                !Node("collapsed").IsExpanded,
                "physical Refresh publishes independent new root row and removes absent owner while retaining existing child and collapsed guard");
            Console.WriteLine("Native Files failed Refresh :200 listing preflight: physical Refresh publishes new root witness, removes missing owner, keeps loaded sibling and collapsed folder.");

            var recovered = Until(() => FindRow("recover/README.md") is not null &&
                Node("recover").IsExpanded && !Node("recover").HasDirectoryLoadError &&
                !Node("recover").IsDirectoryLoading && !Error("recover"), TimeSpan.FromSeconds(3));
            if (!recovered && FindRow("recover") is not null && Node("recover").IsExpanded &&
                Node("recover").HasDirectoryLoadError && Error("recover") &&
                !Node("recover").IsDirectoryLoading && FindRow("recover/README.md") is null)
                Console.WriteLine("Native Files failed Refresh :200 old outcome: root listing refreshed, exact previously disclosed restored folder still shows Directory unavailable and no README.md.");
            Require(recovered,
                "explicit native Files Refresh must retry the same expanded unavailable folder after it returns, without another disclosure");

            var recoveredChild = Node("recover/README.md");
            Require(recoveredChild.Name == "README.md" && recoveredChild.Depth == Node("recover").Depth + 1 &&
                vm.VisibleFileTreeNodes.Count(node => node.RelativePath.Replace('\\', '/') == "recover/README.md") == 1 &&
                !Node("collapsed").IsExpanded && !Node("collapsed").IsDirectoryLoading &&
                !Node("collapsed").ChildrenLoaded && Node("collapsed").Children.Count == 0 &&
                !Error("collapsed") && FindRow("collapsed/private.txt") is null &&
                FindRow("missing") is null && FindRow("missing/not-visible.txt") is null &&
                Node("neighbor").IsExpanded && Node("neighbor/unchanged.txt").Name == "unchanged.txt" &&
                vm.IsFileTreeVisible && !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(thread.ThreadId) == draft && peer.GetThread(thread.ThreadId)?.Turns.Count == 0 &&
                peer.ReadComposerQueue().Count == 0 &&
                File.ReadAllText(Path.Combine(recover, "README.md")) == readme &&
                File.ReadAllText(Path.Combine(collapsed, "private.txt")) == collapsedText &&
                File.ReadAllText(Path.Combine(neighbor, "unchanged.txt")) == neighborText,
                "only previously expanded exact failed owner recovers one visible child; no collapsed disclosure, missing owner, file open, edit or draft change");
            Console.WriteLine("Native Files failed Refresh :200 accepted: physical same-owner root Refresh restores exact previously disclosed README.md, no passive retry or collapsed/missing admission, existing neighbor and draft unchanged.");

            Button? FindRow(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Classes.Contains("file-tree-row") &&
                row.CommandParameter is FileTreeNode node && node.RelativePath.Replace('\\', '/') == path);

            Button Row(string path)
            {
                Button? row = null;
                WaitFor(() => (row = FindRow(path)) is not null, "native Files mounts " + path);
                return row!;
            }

            FileTreeNode Node(string path) => (FileTreeNode)Row(path).CommandParameter!;

            bool Error(string path) => FindRow(path) is { } row &&
                row.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Bounds.Height > 0 && label.Name == "FileTreeDirectoryUnavailable" &&
                    label.Text is "Directory unavailable" or "目录暂不可用");

            void Fail(string name, string original, string relocated, string child)
            {
                var old = Node(name);
                Require(!old.IsExpanded && !old.IsDirectoryLoading && !Error(name),
                    "exact mounted ordinary folder before temporary absence: " + name);
                Directory.Move(original, relocated);
                Require(!Directory.Exists(original) && Directory.Exists(relocated), "genuine missing folder path: " + name);
                Press(Row(name));
                WaitFor(() => Node(name).IsExpanded && Node(name).HasDirectoryLoadError &&
                    !Node(name).IsDirectoryLoading && Error(name) && FindRow(child) is null,
                    "actual mounted disclosure reports unavailable original directory: " + name);
                Require(ReferenceEquals(old, Node(name)), "failure belongs to the exact original mounted row: " + name);
            }

            void Press(Button button)
            {
                button.BringIntoView();
                WaitFor(() => button.IsAttachedToVisualTree() && button.IsEffectivelyVisible &&
                    button.IsEffectivelyEnabled && button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is { } point &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                    "actual native control owns physical click point");
                Click(window, button);
            }
        }
        finally
        {
            window.Close();
            vm.CloseOrchestration();
        }

        static bool Until(Func<bool> condition, TimeSpan limit)
        {
            var elapsed = Stopwatch.StartNew();
            while (!condition() && elapsed.Elapsed < limit) Pump(20);
            return condition();
        }
    }
}
