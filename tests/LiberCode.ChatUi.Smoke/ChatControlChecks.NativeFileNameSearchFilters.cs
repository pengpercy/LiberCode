using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFileNameSearchFilters()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "filename-filter-syntax";
        var fixture = Directory.CreateTempSubdirectory("lc-filename-filter-syntax-");
        try
        {
            var checkout = fixture.CreateSubdirectory("checkout");
            var src = checkout.CreateSubdirectory("src");
            var rootFile = Path.Combine(checkout.FullName, "index.ts");
            File.WriteAllText(rootFile, "root source fixture");
            File.WriteAllText(Path.Combine(src.FullName, "nested.ts"), "nested source fixture");
            File.WriteAllText(Path.Combine(checkout.FullName, "other.md"), "different extension");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Filename filters", Selection);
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
                WaitFor(() => window.IsActive && field.IsEffectivelyVisible && field.Focus() &&
                    vm.VisibleFileTreeNodes.Any(row => row.FullPath == rootFile),
                    "an owned ordinary filename search field and root source file are both mounted");
                Type("nested");
                WaitFor(() => Results().SequenceEqual(["src/nested.ts"]), "a real literal query establishes normal filename matching");
                Type("*.ts");
                Settled();
                Require(Results().SequenceEqual(["index.ts", "src/nested.ts"]),
                    "native filename extension filter red: a physical *.ts query selects both admitted source paths");
                Type("*.{ts,md}");
                Settled();
                Require(Results().SequenceEqual(["index.ts", "other.md", "src/nested.ts"]),
                    "native filename extension braces red: one bounded brace group matches either literal suffix");
                Type("*.{ts}");
                Settled();
                Require(Results().SequenceEqual(["index.ts", "src/nested.ts"]),
                    "a single brace suffix matches exactly the same file types");
                Type("*.ts !/src/");
                Settled();
                Require(Results().SequenceEqual(["index.ts"]), "the actual folder exclusion keeps only the root TypeScript file");
                var button = panel.GetVisualDescendants().OfType<Button>().Single(row =>
                    row.IsEffectivelyVisible && row.CommandParameter is FileTreeNode { IsNameSearchResult: true } node &&
                    node.FullPath == rootFile);
                Require(window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "the owned result row receives a real pointer without bypassing preview authorization");
                Click(window, button);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == rootFile &&
                    vm.InspectorFileLines.Any(line => line.Text == "root source fixture"),
                    "the actual filtered result opens its unchanged local source");
                Require(store.GetThread(thread.ThreadId)!.Turns.Count == 0, "filename filtering sends no conversation");

                string[] Results() => vm.VisibleFileTreeNodes.Where(row => row.IsNameSearchResult && !row.IsDirectory)
                    .Select(row => row.RelativePath).Order(StringComparer.Ordinal).ToArray();

                void Type(string value)
                {
                    Require(field.IsFocused || field.Focus(), "the real filename input owns text");
                    field.SelectAll();
                    window.KeyTextInput(value);
                    WaitFor(() => field.Text == value && vm.FileTreeSearchQuery == value, "native input preserves the raw filter syntax");
                }

                void Settled()
                {
                    var pending = typeof(MainWindowViewModel).GetField("_pendingFilenameScan", hidden)!;
                    WaitFor(() => pending.GetValue(vm) is null, "owned deferred filename scan completed");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
        NativeFileNameDirectoryPrefix();
    }
}
