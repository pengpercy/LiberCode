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
    // Frozen WorkspaceEntries.test.ts:383 negative-only suffix subset.
    // This is physical native search of existing admitted checkout names,
    // not glob expansion, alias opening, content search, or a server index.
    internal static void NativeFileNameNegativeExtensions()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "filename-negative-extensions", draft = "Keep this unsent draft unchanged.";
        Require(OperatingSystem.IsLinux(), "Linux local path fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var outside = fixture.Root.CreateSubdirectory("outside");
        var source = FileAt("src/index.ts");
        FileAt("src/legacy.TS");
        FileAt("src/notes.txt");
        FileAt("readme.md");
        FileAt("upper.MD");
        FileAt("keep.txt");
        FileAt("!note.txt");
        FileAt("wow!!.ts");
        var outsideTarget = Path.Combine(outside.FullName, "outside.txt");
        File.WriteAllText(outsideTarget, "synthetic outside target must not be opened");
        var alias = Path.Combine(checkout.FullName, "alias.txt");
        File.CreateSymbolicLink(alias, outsideTarget);
        Directory.CreateSymbolicLink(Path.Combine(checkout.FullName, "alias-directory"), outside.FullName);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.sqlite"));
        store.WriteSetting("project.location:" + project, checkout.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Negative filename filters", Selection);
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
                vm.VisibleFileTreeNodes.Any(row => row.FullPath == Path.Combine(checkout.FullName, "keep.txt")),
                "actual local filename field and root witness mounted");
            Type("index");
            Require(Results().SequenceEqual(["src/index.ts"]) &&
                vm.VisibleFileTreeNodes.Single(row => row.FullPath == source).IsNameSearchResult,
                "unchanged physical search returns the actual nested ordinary source");
            Type("*.ts");
            Require(Results().SequenceEqual(["src/index.ts", "src/legacy.TS", "wow!!.ts"]),
                "existing positive extension filter remains case-insensitive");
            Type("*.{ts,md}");
            Require(Results().SequenceEqual(["readme.md", "src/index.ts", "src/legacy.TS", "upper.MD", "wow!!.ts"]),
                "existing positive brace alternatives remain exact");
            Require(vm.ActiveThread?.ThreadId == thread.ThreadId && !vm.IsFileViewerVisible &&
                vm.ActiveInspectorFile is null && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.ReadComposerQueue().Count == 0 && observer.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "positive preflight has not moved or dispatched the independent saved draft");
            Console.WriteLine("negative filename extensions preflight: mounted actual local field, positive literal/extension/brace controls and unchanged independent draft.");
            Type("!*.ts");
            if (Results().Length == 0)
                Console.WriteLine("negative filename extensions old outcome: physical !*.ts returns no admitted ordinary files.");
            Require(Results().SequenceEqual(["!note.txt", "keep.txt", "readme.md", "src/notes.txt", "upper.MD"]),
                "negative filename extensions red: a physical negative-only suffix query must keep every other ordinary admitted file");
            Type("!*.{ts,md}");
            Require(Results().SequenceEqual(["!note.txt", "keep.txt", "src/notes.txt"]),
                "negative brace alternatives exclude both suffixes, not similarly named directories");
            Type("!*.{TS}");
            Require(Results().SequenceEqual(["!note.txt", "keep.txt", "readme.md", "src/notes.txt", "upper.MD"]),
                "single brace suffix retains exact case-insensitive exclusion");
            Type("!note");
            Require(Results().SequenceEqual(["!note.txt"]),
                "unsupported non-extension literal remains literal/fuzzy filename input, not a new broad filter");
            Type("!!");
            Require(Results().SequenceEqual(["wow!!.ts"]),
                "actual short double-bang remains ordinary literal/fuzzy filename input");
            foreach (var unsupported in new[] { "!*.{}", "!*.{ts,}", "!*.{ts,{md}}", "!*.*", "!*.ts extra" })
            {
                Type(unsupported);
                Require(Results().Length == 0, "unsupported or mixed negative expressions never become broad filters");
            }
            Type("!*.{ts,md}");
            Require(Results().SequenceEqual(["!note.txt", "keep.txt", "src/notes.txt"]) &&
                vm.VisibleFileTreeNodes.All(row => row.FullPath != alias &&
                    !row.RelativePath.StartsWith("alias-directory/", StringComparison.Ordinal)) &&
                !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null &&
                vm.ActiveThread?.ThreadId == thread.ThreadId &&
                observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.ReadComposerQueue().Count == 0 && observer.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "new filter does not surface the synthetic symlink leaf or traverse its directory alias, open a preview, dispatch or change the independent persisted draft");
            Console.WriteLine("negative filename extensions accepted: physical single and brace exclusions, exact mounted row order, unchanged positive and short bang matching, synthetic symlink and unsupported syntax refusal, no preview or draft mutation.");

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
                    "exact raw negative filter reaches its complete owned mounted row order and identities");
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
