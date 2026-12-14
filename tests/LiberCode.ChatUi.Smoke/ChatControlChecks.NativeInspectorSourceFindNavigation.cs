using System.Reflection;
using Avalonia;
using Avalonia.Automation;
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
    internal static void NativeInspectorSourceFindNavigation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(root, "cue.ts");
        var other = Path.Combine(root, "other.ts");
        var source = string.Join('\n', Enumerable.Range(1, 201).Select(i => i switch
        {
            1 => "😀Cue cue", 90 => "cue", 201 => "tailOnly cue", _ => "filler"
        })) + "\n";
        const string next = "aaaaa\n";
        File.WriteAllText(path, source);
        File.WriteAllText(other, next);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:source-navigation", root);
        var thread = store.CreateThread("source-navigation", "Fixture", "Find navigation", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        var active = typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!;
        var spans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            var field = panel.FindControl<TextBox>("InspectorSourceFind")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorSourceFindCase")!;
            var status = panel.FindControl<TextBlock>("InspectorSourceFindStatus")!;
            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: > 0 }).ToArray();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("cue.ts", path, null, "", ""));
            WaitFor(() => Rows() is { Length: 200 } visible && visible[0].Text == "😀Cue cue" && visible[89].Text == "cue" &&
                viewport.Extent.Height > 3000, "only the first 200 numbered lines mount in a scrollable preview");
            OpenFind();
            window.KeyTextInput("cue");
            WaitFor(() => At(1, 2), "Find starts at the case-insensitive literal after the surrogate pair");
            Step();
            Require(At(1, 6), "Enter advances to the second occurrence on the same source line");
            var count = panel.FindControl<TextBlock>("InspectorSourceFindCount")!;
            Match(2, 3, 1, 6);
            Step();
            Match(3, 3, 90, 0);
            WaitFor(() => viewport.Offset.Y > 0 && InView(Rows()[89]), "the off-screen source hit is revealed");
            Step();
            Match(1, 3, 1, 2);
            WaitFor(() => InView(Rows()[0]), "wrapping forward reveals line one again");
            Step(back: true);
            Match(3, 3, 90, 0);
            Step(back: true);
            Match(2, 3, 1, 6);

            Click(window, toggle);
            Require(toggle.IsChecked == true && field.Focus(), "Aa switches to literal case-sensitive matches");
            Match(1, 2, 1, 6);
            Step(back: true);
            Match(2, 2, 90, 0);
            Replace("Cue");
            Match(1, 1, 1, 2);
            Step();
            Match(1, 1, 1, 2);
            Replace("tailOnly");
            WaitFor(NoMatches, "a match only in the unmounted tail is not a preview hit");
            Step();
            Step(back: true);
            Require(NoMatches(), "both keys preserve the no-match message and never revive an old mark");
            Press(Key.A, PhysicalKey.A, "a", primary);
            Press(Key.Back, PhysicalKey.Backspace, "\b", RawInputModifiers.None);
            WaitFor(() => string.IsNullOrEmpty(field.Text) && EmptyStatus(), "deleting the query clears the live result");
            window.KeyTextInput("cue");
            Match(1, 2, 1, 6);
            Step();
            Match(2, 2, 90, 0);

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing desktop clipboard");
            clipboard.SetTextAsync("sentinel").GetAwaiter().GetResult();
            Require(toggle.Focus(), "the case toggle accepts focus after navigation");
            Press(Key.A, PhysicalKey.A, "a", primary);
            Require(Rows()[89].IsFocused && Rows().All(row => row.Classes.Contains("selectedSourceRow")),
                "the active hit owns whole-source selection, not the first row");
            Press(Key.C, PhysicalKey.C, "c", primary);
            WaitFor(() => !vm.CopyingInspectorContents && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == source,
                "normal whole-file Copy still includes the unmounted tail and final newline");

            var previous = Rows()[89];
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("other.ts", other, null, "", ""));
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == other && Rows().FirstOrDefault()?.Text == "aaaaa" &&
                !field.IsEffectivelyVisible && string.IsNullOrEmpty(field.Text) && toggle.IsChecked == false &&
                EmptyStatus() && active.GetValue(previous) is null, "changing files clears the query, case, marks and index");
            OpenFind();
            window.KeyTextInput("aa");
            Match(1, 2, 1, 0);
            Step();
            Match(2, 2, 1, 2);
            Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            WaitFor(() => !field.IsEffectivelyVisible && Rows()[0].IsFocused && EmptyStatus(),
                "Escape returns to the source and removes all Find state");
            Require(!vm.IsInspectorTextEditing && !vm.IsThreadFindOpen && string.IsNullOrEmpty(vm.FileTreeSearchQuery) &&
                File.ReadAllText(path) == source && File.ReadAllText(other) == next && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "preview navigation never enters editing, changes either source, filters the tree or sends a turn");

            void OpenFind()
            {
                Require(Rows()[0].Focus(), "the native source owns focus");
                Press(Key.F, PhysicalKey.F, "f", primary);
                Require(field.IsFocused && field.IsEffectivelyVisible, "Mod+F opens the local source query");
            }

            void Replace(string value)
            {
                Press(Key.A, PhysicalKey.A, "a", primary);
                window.KeyTextInput(value);
                WaitFor(() => field.IsFocused && field.Text == value, "typing replaces only the preview query");
            }

            bool InView(FindTextBlock row) =>
                row.TranslatePoint(new Point(0, row.Bounds.Height / 2), viewport) is { } p &&
                p.Y >= 0 && p.Y < viewport.Viewport.Height;

            bool At(int number, int offset)
            {
                var rows = Rows();
                if (!field.IsFocused || field.Text is not { Length: > 0 } query || rows.Length < number ||
                    status.Text != $"L{number}" || rows.Count(item => active.GetValue(item) is int) != 1) return false;
                var row = rows[number - 1];
                return row.FindQuery == query && active.GetValue(row) is int current && current == offset &&
                    row.SelectionStart == row.SelectionEnd && ((ValueTuple<int, int>[])spans.Invoke(row, [])!)
                        .SequenceEqual([(offset, query.Length)]);
            }

            void Match(int index, int total, int line, int offset) =>
                WaitFor(() => At(line, offset) && count.IsEffectivelyVisible && count.Text == $"{index}/{total}" &&
                    AutomationProperties.GetLiveSetting(count) == AutomationLiveSetting.Polite &&
                    (AutomationProperties.GetName(count) == $"第 {index} 个匹配项，共 {total} 个" ||
                     AutomationProperties.GetName(count) == $"Match {index} of {total}"),
                    $"one marked span and a live count for result {index}/{total} at line {line}:{offset}");

            bool NoMarks() => string.IsNullOrEmpty(count.Text) && string.IsNullOrEmpty(AutomationProperties.GetName(count)) &&
                Rows().All(row => active.GetValue(row) is null && string.IsNullOrEmpty(row.FindQuery));
            bool EmptyStatus() => string.IsNullOrEmpty(status.Text) && NoMarks();
            bool NoMatches() => field.IsFocused && field.Text == "tailOnly" &&
                status.Text is ("无匹配项" or "No matches") && NoMarks();
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void Step(bool back = false) =>
            Press(Key.Enter, PhysicalKey.Enter, "\r", back ? RawInputModifiers.Shift : RawInputModifiers.None);

        void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(75);
        }
    }
}
