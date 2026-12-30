using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesRefreshSearchCap()
    {
        RunScenario(frozen: false);
        RunScenario(frozen: false, fallback: 1);
        RunScenario(frozen: false, fallback: 2);
        Console.WriteLine("Native Files refresh leaf controls: nonleaf and over-budget directories preserve original encountered capped rows.");
        RunScenario(frozen: true);
    }

    private static void RunScenario(bool frozen, int fallback = 0)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "files-refresh-search-cap";
        const string query = "generated-";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var crowded = root.CreateSubdirectory("src");
        var lib = root.CreateSubdirectory("lib");
        var retained = frozen ? lib : lib.CreateSubdirectory("nested");
        var older = Path.Combine(retained.FullName, "generated-existing.ts");
        File.WriteAllText(older, "unchanged prior search result");
        File.WriteAllText(Path.Combine(crowded.FullName, "ordinary.ts"), "not a match");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "files.sqlite"));
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Own filename results", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var input = panel.FindControl<TextBox>("FileTreeSearchField")!;
            WaitFor(() => input.IsEffectivelyVisible && input.Focus() && vm.VisibleFileTreeNodes.Count > 0,
                "the owned Files search is mounted");
            window.KeyTextInput(query);
            WaitFor(() => input.Text == query && vm.FileTreeSearchQuery == query &&
                Results().SequenceEqual([older]), "the only original search hit is visible through the real query");
            string[]? fallbackPaths = null;
            if (frozen)
            {
                WaitFor(() => Mounted(older), "the exact frozen prior lib/generated-existing.ts row is mounted");
                for (var i = 0; i < 2_000; i++)
                    File.WriteAllText(Path.Combine(crowded.FullName, $"generated-{i * 7_919 % 2_000:D4}.ts"), "");
                Require(crowded.EnumerateFiles("generated-*.ts").Count() == 2_000,
                    "the exact frozen permuted listing has 2,000 synthetic empty source files");
            }
            else if (fallback != 0)
            {
                // Existing nonleaf and oversized routes must keep the native
                // encountered order, not sort a partial directory universe.
                if (fallback == 1) crowded.CreateSubdirectory("ordinary-child");
                var count = fallback == 1 ? 81 : LocalFileTreeListing.MaximumDirectoryEntries + 1;
                for (var i = count - 1; i >= 0; --i)
                    File.WriteAllText(Path.Combine(crowded.FullName, $"generated-{i:D4}.ts"), "");
                fallbackPaths = Directory.EnumerateFileSystemEntries(crowded.FullName)
                    .Where(path => Path.GetFileName(path).StartsWith("generated-", StringComparison.Ordinal))
                    .Take(79).Order(StringComparer.Ordinal).ToArray();
                Require(fallbackPaths.Length == 79, "the synthetic fallback has a complete original encountered cap");
            }
            else
                for (var i = 0; i < 81; i++)
                    File.WriteAllText(Path.Combine(crowded.FullName, $"generated-{i:D4}.ts"), "fresh search match");

            var ownerField = typeof(MainWindowViewModel).GetField("_fileTreeReload", hidden)!;
            var owner = ownerField.GetValue(vm)!;
            var sequence = (LocalFileTreeReadSequence)owner.GetType().GetProperty("Sequence")!.GetValue(owner)!;
            var requested = typeof(LocalFileTreeReadSequence).GetField("_requested", hidden)!;
            var previous = (long)requested.GetValue(sequence)!;
            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.IsEffectivelyEnabled && ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            Require(window.InputHitTest(Center(refresh, window)) is Visual hit &&
                (ReferenceEquals(hit, refresh) || refresh.IsVisualAncestorOf(hit)), "the real Files refresh receives the pointer");
            Click(window, refresh);
            var pending = typeof(MainWindowViewModel).GetField("_pendingFilenameScan", hidden)!;
            WaitFor(() => (long)requested.GetValue(sequence)! > previous && !sequence.IsPending &&
                pending.GetValue(vm) is null && Results().Any(path => Path.GetDirectoryName(path) == crowded.FullName),
                "the same owned refreshed query has actually published new matching files");
            var actual = Results();
            Require(input.Text == query && vm.FileTreeSearchQuery == query && vm.FileTreeSearchHasMoreMatches && actual.Length == 80 &&
                actual.Contains(older, StringComparer.Ordinal),
                "native refresh search cap red: fresh matching rows cannot evict the prior owned result after a real refresh");
            if (fallbackPaths is not null)
                Require(actual.Where(path => Path.GetDirectoryName(path) == crowded.FullName)
                    .Order(StringComparer.Ordinal).SequenceEqual(fallbackPaths),
                    "nonleaf or over-budget refresh retains the original encountered matches and cap");
            if (frozen)
            {
                var first = Path.Combine(crowded.FullName, "generated-0000.ts");
                Console.WriteLine($"Native Files frozen :107 publication: query={input.Text}, count={actual.Length}, prior={actual.Contains(older, StringComparer.Ordinal)}, generated0000={actual.Contains(first, StringComparer.Ordinal)}.");
                WaitFor(() => Mounted(older) && actual.Any(path =>
                    Path.GetDirectoryName(path) == crowded.FullName && Mounted(path)),
                    "the retained prior result and a genuinely newly published filename row are mounted before checking the exact frozen name");
                if (input.Text == query && vm.FileTreeSearchQuery == query && actual.Contains(older, StringComparer.Ordinal) &&
                    !actual.Contains(first, StringComparer.Ordinal) && Mounted(older) &&
                    actual.Any(path => Path.GetDirectoryName(path) == crowded.FullName && Mounted(path)))
                    Console.WriteLine("Native Files frozen :107 actual canonical omission: original query and prior row retained, a new generated row mounted, but generated-0000.ts is absent.");
                Require(actual.Contains(first, StringComparer.Ordinal),
                    "the exact frozen new generated-0000.ts remains among the visible bounded rows");
                WaitFor(() => Mounted(older) && Mounted(first),
                    "both exact frozen prior and newly added filename rows are actually mounted and hit-testable");
                Require(input.IsEffectivelyVisible && input.Text == query && vm.FileTreeSearchQuery == query &&
                    !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null && new FileInfo(first).Length == 0,
                    "the exact search field is unchanged and no file was opened or changed");
                Console.WriteLine("Native Files frozen :107: actual generated-existing.ts and generated-0000.ts rows retained after 2,000 permuted synthetic additions and physical refresh.");
            }
            Require(File.ReadAllText(older) == "unchanged prior search result" &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0, "refresh never writes source or sends a conversation");
            if (!frozen && fallback == 0) Console.WriteLine("Native Files refresh cap regression: 81 new matches preserve the prior nested result and query at the existing 80-result cap.");

            bool Mounted(string path) => panel.GetVisualDescendants().OfType<Button>().Any(button =>
                button.IsEffectivelyVisible && button.Bounds.Height > 0 &&
                button.CommandParameter is FileTreeNode { IsNameSearchResult: true, IsDirectory: false } node &&
                node.FullPath == path && ReferenceEquals(button.DataContext, node) &&
                vm.VisibleFileTreeNodes.Contains(node) &&
                button.GetVisualDescendants().OfType<FileTreeMatchText>().Any(label =>
                    label.Name == "FileTreeMatchName" && label.IsEffectivelyVisible && label.Value == Path.GetFileName(path) &&
                    ReferenceEquals(label.DataContext, node)) &&
                window.InputHitTest(Center(button, window)) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)));

            string[] Results() => vm.VisibleFileTreeNodes.Where(node => node.IsNameSearchResult && !node.IsDirectory)
                .Select(node => node.FullPath).ToArray();
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
