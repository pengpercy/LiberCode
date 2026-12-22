using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesRefreshSearchCap()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "files-refresh-search-cap";
        const string query = "generated-";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var crowded = root.CreateSubdirectory("src");
        var retained = root.CreateSubdirectory("lib").CreateSubdirectory("nested");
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
            Require(File.ReadAllText(older) == "unchanged prior search result" &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0, "refresh never writes source or sends a conversation");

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
