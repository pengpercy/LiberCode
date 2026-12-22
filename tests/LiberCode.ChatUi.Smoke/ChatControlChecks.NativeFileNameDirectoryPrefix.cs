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
    // Frozen filesystem.test.ts:62, limited to already admitted local checkout filenames.
    private static void NativeFileNameDirectoryPrefix()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "filename-directory-prefix";
        using var root = new TempInspectorFindDirectory();
        var checkout = root.Root.CreateSubdirectory("checkout");
        var wanted = FileAt("src/api/cache.ts", "owned direct cache source");
        FileAt("src/api/card.md", "owned direct card");
        FileAt("src/api/notes.md", "owned direct notes");
        FileAt("src/api/OpenAI", "literal first prefix");
        FileAt("src/api/OpenSourced", "literal second prefix");
        FileAt("src/api/my-open.txt", "substring witness only");
        FileAt("src/api/deeper/cap.ts", "unselected descendant");
        FileAt("src/api-v2/cache.ts", "sibling prefix collision");
        FileAt("vendor/src/api/cache.ts", "embedded directory namespace");
        var outside = Path.Combine(root.Root.FullName, "outside.ts");
        File.WriteAllText(outside, "outside checkout fixture");

        using var store = new SqliteOrchestrationEngine(Path.Combine(root.Root.FullName, "fixture.db"));
        store.WriteSetting("project.location:" + project, checkout.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Scoped filename prefix", Selection);
        const string draft = "Do not move or send this draft.";
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var field = panel.FindControl<TextBox>("FileTreeSearchField")!;
            WaitFor(() => window.IsActive && field.IsEffectivelyVisible && field.Focus(),
                "the actual owned Files filename field is mounted in the local checkout");
            Type("cache");
            Require(Results().SequenceEqual(["src/api-v2/cache.ts", "src/api/cache.ts", "vendor/src/api/cache.ts"]),
                "standalone filename search still reaches otherwise unrelated directory prefixes");
            Type("src/api/ca");
            Require(Results().SequenceEqual(["src/api/cache.ts", "src/api/card.md"]),
                "native filename directory prefix old red: immutable exact root-relative parent and leaf exclude sibling, deeper and embedded scopes");
            Type("src/api/");
            Require(Results().SequenceEqual(["src/api/OpenAI", "src/api/OpenSourced", "src/api/cache.ts", "src/api/card.md",
                "src/api/my-open.txt", "src/api/notes.md"]),
                "a trailing directory separator lists only admitted direct filenames");
            foreach (var unsafePath in new[] { "../outside", "src/../api/ca", "~/src/api/ca", "/src/api/ca",
                         @"C:\src\api\ca", "C:/", "//host/src/api/ca", "https://host/src/api/ca" })
            {
                Type(unsafePath);
                Require(Results().Length == 0 && vm.ActiveInspectorFile is null && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "unsupported path-shaped input creates no Files result, preview, or navigation");
            }
            Type("src/api/op");
            Require(Results().SequenceEqual(["src/api/OpenAI", "src/api/OpenSourced"]) && field.IsFocused &&
                field.CaretIndex == "src/api/op".Length && field.SelectionStart == field.SelectionEnd,
                "only actual owned direct literal matches participate, not a substring decoy");
            PressTab();
            Require(field.IsFocused && field.Text == "src/api/Open" &&
                field.CaretIndex == "src/api/Open".Length && vm.FileTreeSearchQuery == "src/api/Open",
                "native filename scoped Tab completion old red: plain Tab extends only the common leaf and keeps the search owner");
            Require(!vm.IsFileViewerVisible && vm.ActiveInspectorFile is null && store.ReadComposerDraft(thread.ThreadId) == draft &&
                store.ReadComposerQueue().Count == 0, "Tab changes filter text only");
            Type("src/api/cac");
            PressTab();
            Require(field.Text == "src/api/cache.ts" && !vm.IsFileViewerVisible,
                "one literal result completes its full owned filename without opening it");
            Type("op");
            PressTab();
            Require(field.Text == "op" && vm.ActiveInspectorFile is null,
                "ordinary name-only search keeps normal Tab behavior rather than completing a fuzzy result");
            Type("src/api/cache");
            Require(Results().SequenceEqual(["src/api/cache.ts"]), "the safe prefix contains only the exact owned file");
            var button = panel.GetVisualDescendants().OfType<Button>().Single(control =>
                control.IsEffectivelyVisible && control.CommandParameter is FileTreeNode { IsNameSearchResult: true } node &&
                node.FullPath == wanted);
            Require(window.InputHitTest(Center(button, window)) is Visual hit &&
                (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                "a real pointer hits the owned result rather than a synthetic preview command");
            Click(window, button);
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == wanted &&
                vm.InspectorFileLines.Any(line => line.Text == "owned direct cache source"),
                "explicit click still opens the exact unchanged source through the existing authorization");
            Require(store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0 &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && File.ReadAllText(outside) == "outside checkout fixture",
                "lexical query does not open outside files, move the draft or send a turn");

            string[] Results() => vm.VisibleFileTreeNodes.Where(node => node.IsNameSearchResult && !node.IsDirectory)
                .Select(node => node.RelativePath.Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

            void PressTab()
            {
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Pump(120);
            }

            void Type(string value)
            {
                Require(field.IsFocused || field.Focus(), "the existing filename field owns physical text input");
                field.SelectAll();
                window.KeyTextInput(value);
                var pending = typeof(MainWindowViewModel).GetField("_pendingFilenameScan", hidden)!;
                WaitFor(() => field.Text == value && vm.FileTreeSearchQuery == value && pending.GetValue(vm) is null,
                    "the exact native filename query has finished its owned projection");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }

        string FileAt(string relative, string text)
        {
            var path = Path.Combine(checkout.FullName, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
    }
}
