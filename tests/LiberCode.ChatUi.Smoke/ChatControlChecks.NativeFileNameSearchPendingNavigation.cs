using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFileNameSearchPendingNavigation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-file-name-search";
        const string expected = "export const exactDelta = true;";
        var root = Directory.CreateTempSubdirectory("lc-filename-pending-");
        try
        {
            var checkout = root.CreateSubdirectory("checkout");
            var src = checkout.CreateSubdirectory("src");
            foreach (var name in new[] { "alpha.ts", "beta.ts", "gamma.ts", "dalpha.ts" })
                File.WriteAllText(Path.Combine(src.FullName, name), "// different fixture file");
            var delta = Path.Combine(src.FullName, "delta.ts");
            File.WriteAllText(delta, expected);
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Owned filename search", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Files");
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var field = panel.FindControl<TextBox>("FileTreeSearchField")!;
                var rows = panel.FindControl<ItemsControl>("InspectorFileTreeRows")!;
                Button? folder = null;
                WaitFor(() => (folder = Rows().SingleOrDefault(row => row.DataContext is FileTreeNode
                    { IsDirectory: true, Name: "src" } node && node.FullPath == src.FullName)) is not null &&
                    window.IsActive && panel.IsEffectivelyVisible && field.IsEffectivelyVisible &&
                    field.Bounds.Width > 0 && vm.IsFileTreeVisible && ReferenceEquals(panel.DataContext, vm),
                    "the actual local Files tree and native filename field are mounted");
                Click(window, folder!);
                WaitFor(() => Rows().Any(row => row.DataContext is FileTreeNode { IsDirectory: false, Name: "beta.ts" }),
                    "real expanded local Files tree shows the initial beta among alpha/beta/gamma");
                var at = Center(field, window);
                Require(window.InputHitTest(at) is Visual hit &&
                    (ReferenceEquals(field, hit) || field.IsVisualAncestorOf(hit)),
                    "physical input targets the actual filename search field");
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                WaitFor(() => field.IsFocused && string.IsNullOrEmpty(field.Text) && vm.ActiveInspectorFile is null,
                    "native filename search starts focused without an opened file");

                TypeAndNavigatePending("d", "d", tryPendingEnter: false);
                WaitFor(() => Settled("d", ["dalpha.ts", "delta.ts"]),
                    "real workspace scan publishes two ordered d matches from the exact current search");
                var selectedAfterTwo = ActiveResult(delta);

                TypeAndNavigatePending("e", "de", tryPendingEnter: true);
                Require(vm.ActiveInspectorFile is null && vm.IsFileTreeVisible && field.IsFocused,
                    "Enter during unresolved narrowing cannot open an older result");
                WaitFor(() => Settled("de", ["delta.ts"]),
                    "the real narrowing scan publishes only the exact delta.ts into this current owner");
                var selectedAfterOne = ActiveResult(delta);
                Console.WriteLine("W1106 native preflight: real filename d and de revisions were pending during ArrowDown, then published the exact local narrowed results.");
                KeyTap(Key.Enter, PhysicalKey.Enter);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == delta && vm.IsFileViewerVisible &&
                    !rows.IsEffectivelyVisible && (string?)typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(vm) == expected,
                    "W1106 red: physical Enter after pending filename navigation must open the exact narrowed local file.");
                Require(selectedAfterTwo && selectedAfterOne && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    File.ReadAllText(delta) == expected && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    store.ReadComposerQueue().Count == 0,
                    "each accepted generation visibly highlighted delta before dispatch and only the actual exact local preview opened");
                Console.WriteLine("W1106 native pending filename keys: stale generations never open, highlighted delta retained after narrowing and opened by Enter.");

                Button[] Rows() => rows.GetVisualDescendants().OfType<Button>().Where(row => row.IsEffectivelyVisible &&
                    ReferenceEquals(row.Command, vm.ActivateFileTreeNodeCommand) && row.DataContext is FileTreeNode).ToArray();

                void TypeAndNavigatePending(string text, string query, bool tryPendingEnter)
                {
                    var sawStatus = false;
                    var routedKeys = false;
                    string Diagnostic() => $"query={query}; editor={field.Text}; model={vm.FileTreeSearchQuery}; " +
                        $"focus={field.IsFocused}; active={window.IsActive}; tree={vm.IsFileTreeVisible}; " +
                        $"rows={vm.VisibleFileTreeNodes.Count}; status={vm.FileTreeSearchStatus}; " +
                        $"sameThread={vm.ActiveThread?.ThreadId == thread.ThreadId}";
                    string? pending = null;
                    void ObservePending(object? sender, PropertyChangedEventArgs args)
                    {
                        if (sawStatus || args.PropertyName != nameof(MainWindowViewModel.FileTreeSearchStatus) ||
                            vm.FileTreeSearchQuery != query || vm.FileTreeSearchStatus.Length == 0)
                            return;
                        sawStatus = true;
                        pending = Diagnostic();
                        if (!field.IsFocused || field.Text != query || !window.IsActive || !vm.IsFileTreeVisible ||
                            vm.ActiveThread?.ThreadId != thread.ThreadId || vm.VisibleFileTreeNodes.Count != 0)
                            return;
                        // This notification is synchronous, after old rows clear and before search is scheduled.
                        KeyTap(Key.Down, PhysicalKey.ArrowDown);
                        if (tryPendingEnter)
                            KeyTap(Key.Enter, PhysicalKey.Enter);
                        routedKeys = true;
                    }

                    vm.PropertyChanged += ObservePending;
                    try
                    {
                        window.KeyTextInput(text);
                        WaitFor(() => sawStatus, $"physical text must start actual pending filename search ({Diagnostic()})");
                        Require(routedKeys, $"pending owner must be focused and empty before dispatch; observed: {pending}");
                    }
                    finally { vm.PropertyChanged -= ObservePending; }
                }

                bool Settled(string query, string[] expectedNames) => field.IsFocused && vm.FileTreeSearchQuery == query &&
                    vm.FileTreeSearchStatus.Length == 0 && vm.VisibleFileTreeNodes.Where(node => !node.IsDirectory)
                        .Select(node => node.Name).SequenceEqual(expectedNames) &&
                    Rows().Where(row => row.DataContext is FileTreeNode { IsDirectory: false })
                        .Select(row => ((FileTreeNode)row.DataContext!).Name).SequenceEqual(expectedNames);

                bool ActiveResult(string path) => Rows().Single(row => row.DataContext is FileTreeNode node && node.FullPath == path)
                    .Classes.Contains("fileTreeSearchActive");

                void KeyTap(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
