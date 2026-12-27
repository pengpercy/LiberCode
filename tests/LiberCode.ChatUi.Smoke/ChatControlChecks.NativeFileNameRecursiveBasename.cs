using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen WorkspaceEntries.test.ts:383 exact recursive basename subset.
    // This is physical native search of existing admitted checkout names,
    // not glob expansion, alias opening, content search, or a server index.
    internal static void NativeFileNameRecursiveBasename()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "filename-recursive-basename", draft = "Keep this unsent draft unchanged.";
        Require(OperatingSystem.IsLinux(), "Linux local path fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var outside = fixture.Root.CreateSubdirectory("outside");
        var source = FileAt("src/index.ts");
        FileAt("src/Index.ts");
        FileAt("other/index.ts");
        FileAt("index.ts");
        FileAt("src/x/index.ts");
        FileAt("src/preindex.ts");
        FileAt("index.ts.bak");
        FileAt("ordinary/index.ts/unrelated.txt");
        FileAt("readme.md");
        FileAt("!note.txt");
        FileAt("wow!!.ts");
        var outsideTarget = Path.Combine(outside.FullName, "index.ts");
        File.WriteAllText(outsideTarget, "synthetic outside target must not be opened");
        var linkFolder = checkout.CreateSubdirectory("links");
        var alias = Path.Combine(linkFolder.FullName, "index.ts");
        File.CreateSymbolicLink(alias, outsideTarget);
        Directory.CreateSymbolicLink(Path.Combine(checkout.FullName, "alias-directory"), outside.FullName);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.sqlite"));
        store.WriteSetting("project.location:" + project, checkout.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Exact recursive filename lookup", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var field = panel.FindControl<TextBox>("FileTreeSearchField")!;
            var pending = typeof(MainWindowViewModel).GetField("_pendingFilenameScan", hidden)!;
            WaitFor(() => window.IsActive && field.IsEffectivelyVisible && field.Focus() &&
                vm.VisibleFileTreeNodes.Any(row => row.FullPath == Path.Combine(checkout.FullName, "index.ts")),
                "actual local filename field and root witness mounted");
            Type("index");
            Require(Results().Contains("src/index.ts") && Results().Contains("src/preindex.ts") &&
                Results().Contains("index.ts.bak") &&
                vm.VisibleFileTreeNodes.Single(row => row.FullPath == source).IsNameSearchResult,
                "unchanged physical fuzzy search contains real exact and nonexact basename decoys");
            Type("*.ts");
            Require(Results().SequenceEqual(["index.ts", "links/index.ts", "other/index.ts", "src/Index.ts", "src/index.ts", "src/preindex.ts", "src/x/index.ts", "wow!!.ts"]),
                "existing positive extension filter remains case-insensitive with passive alias row");
            Type("*.ts !src/index.ts");
            Require(Results().SequenceEqual(["index.ts", "other/index.ts", "src/Index.ts", "src/preindex.ts", "src/x/index.ts", "wow!!.ts"]),
                "existing precise relative exclusion retains siblings and rejects alias");
            Require(Durable(), "positive preflight has not opened or dispatched independent saved draft");
            Console.WriteLine("Native recursive basename preflight: physical existing fuzzy, extension and exact-relative exclusion controls; real root/nested basename and decoys; durable draft.");
            Type("**/index.ts");
            Require(Results().SequenceEqual(["index.ts", "other/index.ts", "src/index.ts", "src/x/index.ts"]),
                "native recursive basename red: standalone double-star slash literal must select exact ordinary basename at root and nested depths only");
            Type("**/Index.ts");
            Require(Results().SequenceEqual(["src/Index.ts"]),
                "exact glob literal ordinal case remains distinct on Linux");
            Type("**/preindex.ts");
            Require(Results().SequenceEqual(["src/preindex.ts"]), "complete literal basename is not substring or prefix");
            Type("**/index.ts.bak");
            Require(Results().SequenceEqual(["index.ts.bak"]), "literal complete multiple-dot filename is allowed");
            Type("**/unrelated.txt");
            Require(Results().SequenceEqual(["ordinary/index.ts/unrelated.txt"]), "a matching folder name never appears as a file");
            foreach (var unsupported in new[] { "**//index.ts", "**/../index.ts", "**/src/index.ts",
                "**/*", "**/index.*", "**/index.ts/", "**/index.ts extra", "**/.", "**/.." })
            {
                Type(unsupported);
                Require(Results().Length == 0, "unsupported wildcard or path syntax never becomes broad matching");
            }
            Type("!note");
            Require(Results().SequenceEqual(["!note.txt"]), "short ordinary bang remains literal");
            Type("!!");
            Require(Results().SequenceEqual(["wow!!.ts"]), "actual double bang remains literal");
            Type("**/index.ts");
            Require(Results().SequenceEqual(["index.ts", "other/index.ts", "src/index.ts", "src/x/index.ts"]) &&
                vm.VisibleFileTreeNodes.All(row => row.FullPath != alias &&
                    !row.RelativePath.StartsWith("alias-directory/", StringComparison.Ordinal)) && Durable(),
                "new exact basename query refuses synthetic matching symlink leaf and directory alias, never opens or modifies local draft");
            Console.WriteLine("Native recursive basename accepted: exact ordinal root and nested ordinary filenames, fuzzy and relative controls unchanged, mounted identities, invalid and symlink refusal, no draft mutation.");

            bool Durable() => !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.ReadComposerQueue().Count == 0 && observer.GetThread(thread.ThreadId)!.Turns.Count == 0;

            FileTreeNode[] ModelRows() => vm.VisibleFileTreeNodes
                .Where(row => row.IsNameSearchResult && !row.IsDirectory).ToArray();

            FileTreeNode[] MountedRows() => panel.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Bounds.Height > 0 &&
                    ReferenceEquals(button.Command, vm.ActivateFileTreeNodeCommand) &&
                    button.CommandParameter is FileTreeNode { IsNameSearchResult: true, IsDirectory: false } &&
                    ReferenceEquals(button.CommandParameter, button.DataContext))
                .Select(button => (Node: (FileTreeNode)button.CommandParameter!, Y: button.TranslatePoint(default, window)?.Y))
                .Where(row => row.Y is not null).OrderBy(row => row.Y).Select(row => row.Node).ToArray();

            string[] Results() => ModelRows().Select(row => row.RelativePath.Replace('\\', '/'))
                .Order(StringComparer.Ordinal).ToArray();

            void Type(string value)
            {
                Require(field.IsFocused || field.Focus(), "actual native search field owns keyboard input");
                field.SelectAll();
                window.KeyTextInput(value);
                WaitFor(() => field.Text == value && vm.FileTreeSearchQuery == value && pending.GetValue(vm) is null &&
                    MountedRows().SequenceEqual(ModelRows(), ReferenceEqualityComparer.Instance),
                    "exact raw recursive basename reaches its complete owned mounted row order and identities");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        string FileAt(string relative)
        {
            var path = Path.Combine(checkout.FullName, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "ordinary synthetic filename " + relative);
            return path;
        }
    }
}
