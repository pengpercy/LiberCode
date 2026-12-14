using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceFindCase()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("source").FullName;
        var path = Path.Combine(root, "case.ts");
        const string source = "FiNdMe\nfindme\n";
        File.WriteAllText(path, source);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:source-case", root);
        var thread = store.CreateThread("source-case", "Fixture", "Find case", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("case.ts", path, null, "", ""));
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: > 0 }).ToArray();
            WaitFor(() => Rows() is [{ Text: "FiNdMe" }, { Text: "findme" }, ..], "both source lines are mounted");
            Require(Rows()[0].Focus(), "preview takes focus");
            Press(Key.F, PhysicalKey.F, "f");
            var field = panel.FindControl<TextBox>("InspectorSourceFind")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorSourceFindCase")!;
            var status = panel.FindControl<TextBlock>("InspectorSourceFindStatus")!;
            Require(field.IsFocused && toggle.IsChecked == false, "match case starts off");
            window.KeyTextInput("findme");
            var active = typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!;
            bool Only(int index) => Rows().Count(row => active.GetValue(row) is int) == 1 &&
                active.GetValue(Rows()[index]) is 0 && status.Text == $"L{index + 1}";
            WaitFor(() => Only(0), "case-insensitive Find first marks FiNdMe");
            Toggle();
            WaitFor(() => toggle.IsChecked == true && field.Text == "findme" && Only(1),
                "clicking Aa moves the same literal query to the exact lowercase occurrence");
            Require(field.Focus(), "the existing local query regains focus");
            Press(Key.A, PhysicalKey.A, "a");
            window.KeyTextInput("FINDME");
            WaitFor(() => field.Text == "FINDME" && status.Text is ("无匹配项" or "No matches") &&
                Rows().All(row => active.GetValue(row) is null && string.IsNullOrEmpty(row.FindQuery)),
                "an exact miss removes the prior mark");
            Toggle();
            WaitFor(() => toggle.IsChecked == false && field.Text == "FINDME" && Only(0),
                "turning Aa off immediately resolves the existing query");

            // Retain the actual whole-file selection while dispatching Copy directly
            // to the inactive Find input (ReadOnlySourcePreview.browser.test.tsx:79).
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing desktop clipboard");
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            const string sentinel = "unrelated clipboard text";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var fileCopies = 0;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.CopyingInspectorContents) && vm.CopyingInspectorContents) fileCopies++;
            };
            var first = Rows()[0];
            bool SourceStillSelected() => first.IsFocused && !field.IsFocused && field.IsEffectivelyVisible &&
                ReferenceEquals(Rows().FirstOrDefault(), first) &&
                Rows().All(row => row.Classes.Contains("selectedSourceRow")) && Only(0);
            Require(toggle.Focus() && toggle.IsFocused, "Aa takes focus before selecting the file");
            Press(Key.A, PhysicalKey.A, "a");
            Require(SourceStillSelected() && Read() == sentinel && fileCopies == 0,
                "selecting from Aa leaves the source focused without copying it");
            Press(Key.C, PhysicalKey.C, "c");
            WaitFor(() => fileCopies == 1 && !vm.CopyingInspectorContents && Read() == source && SourceStillSelected(),
                "the file with its final newline was copied once; the source remains selected");

            // Select text without focusing: focusing would revoke the source selection.
            field.SelectAll();
            Require(SourceStillSelected() && field.SelectedText == "FINDME" && Read() == source,
                "the inactive query has its own text selection while the source keeps keyboard ownership");
            var queryCopies = 0;
            var copiedWhileInactive = false;
            field.CopyingToClipboard += (sender, args) =>
            {
                queryCopies++;
                copiedWhileInactive = ReferenceEquals(sender, field) && !args.Handled && SourceStillSelected() &&
                    field.SelectedText == "FINDME" && fileCopies == 1 && !vm.CopyingInspectorContents;
            };
            field.Copy();
            WaitFor(() => queryCopies == 1 && copiedWhileInactive && Read() == "FINDME",
                "direct Copy reaches the inactive Find field and copies its own selection");
            Require(SourceStillSelected() && fileCopies == 1 && !vm.CopyingInspectorContents,
                "inactive input Copy never re-enters the file copy path or clears the whole-file selection");

            var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand));
            Click(window, back);
            WaitFor(() => vm.IsFileTreeVisible && !field.IsEffectivelyVisible && string.IsNullOrEmpty(field.Text),
                "leaving the preview drops the old query");
            Require(!vm.IsInspectorTextEditing && File.ReadAllText(path) == source && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "case matching does not edit or send");

            void Toggle()
            {
                WaitFor(() => toggle.IsEffectivelyVisible && toggle.Bounds.Width > 0 && toggle.Bounds.Height > 0 &&
                    window.InputHitTest(Center(toggle, window)) is Visual hit && (toggle == hit || toggle.IsVisualAncestorOf(hit)),
                    "Aa owns its actual pointer target");
                Click(window, toggle);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void Press(Key key, PhysicalKey physical, string symbol)
        {
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(key, modifier, physical, symbol);
            window.KeyRelease(key, modifier, physical, symbol);
            Pump(75);
        }
    }
}
