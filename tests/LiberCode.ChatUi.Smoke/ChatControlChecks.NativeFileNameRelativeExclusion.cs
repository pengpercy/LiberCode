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
    // Frozen WorkspaceEntries.test.ts:383 exact relative exclusion subset.
    // This is physical native search of existing admitted checkout names,
    // not glob expansion, alias opening, content search, or a server index.
    internal static void NativeFileNameRelativeExclusion()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "filename-relative-exclusion", draft = "Keep this unsent draft unchanged.";
        Require(OperatingSystem.IsLinux(), "Linux local path fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var outside = fixture.Root.CreateSubdirectory("outside");
        var source = FileAt("src/index.ts");
        FileAt("src/Index.ts");
        FileAt("other/index.ts");
        FileAt("index.ts");
        FileAt("src/x/index.ts");
        FileAt("readme.md");
        FileAt("!note.txt");
        FileAt("wow!!.ts");
        var outsideTarget = Path.Combine(outside.FullName, "outside.ts");
        File.WriteAllText(outsideTarget, "synthetic outside target must not be opened");
        var alias = Path.Combine(checkout.FullName, "alias.ts");
        File.CreateSymbolicLink(alias, outsideTarget);
        Directory.CreateSymbolicLink(Path.Combine(checkout.FullName, "alias-directory"), outside.FullName);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.sqlite"));
        store.WriteSetting("project.location:" + project, checkout.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Exact relative filename exclusion", Selection);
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
            Require(Results().SequenceEqual(["index.ts", "other/index.ts", "src/Index.ts", "src/index.ts", "src/x/index.ts"]) &&
                vm.VisibleFileTreeNodes.Single(row => row.FullPath == source).IsNameSearchResult,
                "unchanged physical fuzzy search includes the exact case-distinct paths");
            Type("*.ts");
            Require(Results().SequenceEqual(["alias.ts", "index.ts", "other/index.ts", "src/Index.ts", "src/index.ts", "src/x/index.ts", "wow!!.ts"]),
                "existing positive extension filter remains case-insensitive with passive alias row");
            Type("*.ts !/src/");
            Require(Results().SequenceEqual(["alias.ts", "index.ts", "other/index.ts", "wow!!.ts"]),
                "existing positive folder exclusion remains unchanged");
            Require(Durable(), "positive preflight has not opened or dispatched the independent saved draft");
            Console.WriteLine("native relative filename exclusion preflight: mounted local field, exact case-distinct ordinary rows, unchanged positive and folder filters, durable draft.");
            Type("*.ts !src/index.ts");
            Require(Results().SequenceEqual(["index.ts", "other/index.ts", "src/Index.ts", "src/x/index.ts", "wow!!.ts"]),
                "native relative filename exclusion red: exact relative exclusion must omit only the named ordinary path, not its case-distinct or same-basename siblings");
            Type("*.{ts,md} !src/index.ts !other/index.ts");
            Require(Results().SequenceEqual(["index.ts", "readme.md", "src/Index.ts", "src/x/index.ts", "wow!!.ts"]),
                "multiple exact literal exclusions compose with bounded positive brace options");
            Type("*.ts !src/index.ts !/other/");
            Require(Results().SequenceEqual(["index.ts", "src/Index.ts", "src/x/index.ts", "wow!!.ts"]),
                "exact relative and existing folder exclusion compose without suppressing other same-basename paths");
            Type("!note");
            Require(Results().SequenceEqual(["!note.txt"]), "short ordinary bang input remains literal");
            Type("!!");
            Require(Results().SequenceEqual(["wow!!.ts"]), "actual short double bang remains ordinary literal");
            foreach (var unsupported in new[] { "*.ts !/src/index.ts", "*.ts !src/../index.ts",
                "*.ts !src//index.ts", "*.ts !src/*", "*.ts !src/./index.ts", "*.ts !src/index.ts/" })
            {
                Type(unsupported);
                Require(Results().Length == 0, "unsupported literal path syntax never becomes a broad filter");
            }
            Type("*.ts !src/index.ts");
            Require(Results().SequenceEqual(["index.ts", "other/index.ts", "src/Index.ts", "src/x/index.ts", "wow!!.ts"]) &&
                vm.VisibleFileTreeNodes.All(row => row.FullPath != alias &&
                    !row.RelativePath.StartsWith("alias-directory/", StringComparison.Ordinal)) && Durable(),
                "exact filter refuses synthetic alias leaf and directory traversal; independent draft remains unchanged");
            Console.WriteLine("native relative filename exclusion accepted: exact case-sensitive ordinary path, same-basename siblings, mixed folder/brace controls, mounted row identities, no alias or draft mutation.");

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
                    "exact raw relative exclusion reaches its complete owned mounted row order and identities");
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
