using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceFindButtons()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported, "Linux native local source watcher is available");
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(root, "current.ts");
        var peer = Path.Combine(root, "peer.ts");
        var source = string.Join('\n', Enumerable.Range(1, 100).Select(i => i switch
        {
            1 => "cue first cue", 90 => "cue last", _ => "filler"
        })) + "\n";
        const string appended = "cue new\n", peerSource = "peer cue\n";
        File.WriteAllText(path, source);
        File.WriteAllText(peer, peerSource);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:source-find-buttons", root);
        var thread = store.CreateThread("source-find-buttons", "Fixture", "Source Find buttons", Selection);
        const string draft = "Preserve this draft.";
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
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
            var count = panel.FindControl<TextBlock>("InspectorSourceFindCount")!;
            var status = panel.FindControl<TextBlock>("InspectorSourceFindStatus")!;
            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: > 0 }).ToArray();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("current.ts", path, null, "", ""));
            WaitFor(() => Rows() is { Length: 101 } visible && visible[0].Text == "cue first cue" &&
                visible[89].Text == "cue last" && visible[100].DataContext is InspectorFileLine { Number: 101, Text: "" } &&
                viewport.Extent.Height > viewport.Viewport.Height,
                "ordinary local read-only source mounts its exact numbered rows");
            var owner = vm.ActiveInspectorFile;
            var first = Rows()[0];
            Require(owner?.FullPath == path && first.Focus(), "actual mounted first source row owns native focus");
            Press(Key.F, PhysicalKey.F, "f", RawInputModifiers.Control);
            WaitFor(() => field.IsFocused && field.IsEffectivelyVisible, "actual Mod+F opens the ordinary source search");
            window.KeyTextInput("cue");
            Match(1, 3, 1, 0);
            Press(Key.Enter, PhysicalKey.Enter, "\r", RawInputModifiers.None);
            Match(2, 3, 1, 10);
            Require(Unchanged(source), "ordinary keyboard navigation has not mutated the source or owning conversation");
            Console.WriteLine("native source Find buttons preflight: mounted ordinary source query has three exact hits and existing Enter reaches the second");
            var previous = panel.FindControl<Button>("InspectorSourceFindPrevious");
            var next = panel.FindControl<Button>("InspectorSourceFindNext");
            if (previous is null && next is null)
                throw new InvalidOperationException("native source Find buttons red: mounted ordinary source search has no Previous and Next buttons");
            Require(previous is not null && next is not null, "both actual new native navigation controls are present");
            Require(Accessible(previous!, "上一处匹配", "Previous match") && Accessible(next!, "下一处匹配", "Next match"),
                "actual visible controls have localized accessible names and matching tooltip text");
            var before = previous!;
            var after = next!;
            ClickOwned(after);
            Match(3, 3, 90, 0);
            WaitFor(() => viewport.Offset.Y > 0 && InView(Rows()[89]), "physical Next reveals the actual off-screen source hit");
            ClickOwned(after);
            Match(1, 3, 1, 0);
            WaitFor(() => InView(Rows()[0]), "physical Next wraps and reveals line one");
            ClickOwned(before);
            Match(3, 3, 90, 0);
            ClickOwned(before);
            Match(2, 3, 1, 10);
            Replace("absent");
            WaitFor(() => field.Text == "absent" && status.Text is ("无匹配项" or "No matches") &&
                !before.IsEffectivelyEnabled && !after.IsEffectivelyEnabled && NoMarks(),
                "actual no-result query disables both navigation controls");
            Press(Key.A, PhysicalKey.A, "a", RawInputModifiers.Control);
            Press(Key.Back, PhysicalKey.Backspace, "\b", RawInputModifiers.None);
            WaitFor(() => string.IsNullOrEmpty(field.Text) && string.IsNullOrEmpty(status.Text) &&
                !before.IsEffectivelyEnabled && !after.IsEffectivelyEnabled && NoMarks(),
                "an actual query deletion keeps both controls disabled with no stale hit");
            window.KeyTextInput("cue");
            Match(1, 3, 1, 0);
            var sawPending = false;
            void ObservePending(object? sender, PropertyChangedEventArgs args)
            {
                if (sawPending || args.PropertyName != nameof(vm.InspectorFileLines) ||
                    !vm.InspectorFileLines.Any(line => line.Number == 101 && line.Text == "cue new")) return;
                Require(field.IsFocused && field.Text == "cue" && count.Text == "" &&
                    !before.IsEffectivelyEnabled && !after.IsEffectivelyEnabled && NoMarks(),
                    "actual watcher publication disables both buttons before replacement rows can be searched");
                sawPending = true;
            }
            vm.PropertyChanged += ObservePending;
            try
            {
                File.AppendAllText(path, appended);
                WaitFor(() => sawPending && Rows() is { Length: 102 } appendedRows &&
                    appendedRows[100].DataContext is InspectorFileLine { Number: 101, Text: "cue new" } &&
                    appendedRows[101].DataContext is InspectorFileLine { Number: 102, Text: "" } &&
                    ReferenceEquals(owner, vm.ActiveInspectorFile) &&
                    before.IsEffectivelyEnabled && after.IsEffectivelyEnabled && count.Text == "1/4",
                    "accepted same-owner append enables buttons only after the exact new mounted rows are counted");
            }
            finally { vm.PropertyChanged -= ObservePending; }
            Match(1, 4, 1, 0);
            ClickOwned(before);
            Match(4, 4, 101, 0);
            WaitFor(() => InView(Rows()[100]), "physical Previous wraps to the newly appended actual source hit");
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("peer.ts", peer, null, "", ""));
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && Rows().FirstOrDefault()?.Text == "peer cue" &&
                !field.IsEffectivelyVisible && !before.IsEffectivelyEnabled && !after.IsEffectivelyEnabled && NoMarks(),
                "independent peer source retires the old search and both navigation controls");
            Require(Rows()[0].Focus(), "fresh mounted peer source owns focus");
            Press(Key.F, PhysicalKey.F, "f", RawInputModifiers.Control);
            WaitFor(() => field.IsFocused && string.IsNullOrEmpty(field.Text) &&
                !before.IsEffectivelyEnabled && !after.IsEffectivelyEnabled, "fresh peer Find does not inherit query or enabled navigation");
            window.KeyTextInput("cue");
            Match(1, 1, 1, 5);
            ClickOwned(after);
            Match(1, 1, 1, 5);
            Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            WaitFor(() => !field.IsEffectivelyVisible && !before.IsEffectivelyEnabled && !after.IsEffectivelyEnabled && NoMarks(),
                "existing Escape closes native Find and retires button admission");
            Require(Unchanged(source + appended), "only the fixture append changed either source; owning draft, turns and queue remain untouched");
            Console.WriteLine("native source Find buttons accepted: physical previous and next wrap exact mounted hits, disabled while no result or pending append, peer reset");

            bool Accessible(Button button, string chinese, string english) =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                (AutomationProperties.GetName(button) == chinese || AutomationProperties.GetName(button) == english) &&
                Equals(ToolTip.GetTip(button), AutomationProperties.GetName(button));
            bool InView(FindTextBlock row) =>
                row.TranslatePoint(new Point(0, row.Bounds.Height / 2), viewport) is { } p &&
                p.Y >= 0 && p.Y < viewport.Viewport.Height;
            bool NoMarks() => string.IsNullOrEmpty(count.Text) && Rows().All(row => active.GetValue(row) is null);
            bool Unchanged(string expected) => !vm.IsInspectorTextEditing && !vm.IsThreadFindOpen &&
                File.ReadAllText(path) == expected && File.ReadAllText(peer) == peerSource &&
                observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } && observer.ReadComposerQueue().Count == 0;

            void Match(int index, int total, int number, int offset)
            {
                WaitFor(() =>
                {
                    var rows = Rows();
                    var selected = rows.Where(row => active.GetValue(row) is int).ToArray();
                    return field.IsFocused && field.Text == "cue" && status.Text == $"L{number}" &&
                        count.Text == $"{index}/{total}" && selected is { Length: 1 } &&
                        selected[0].DataContext is InspectorFileLine line && line.Number == number &&
                        active.GetValue(selected[0]) is int mark && mark == offset &&
                        ((ValueTuple<int, int>[])spans.Invoke(selected[0], [])!).SequenceEqual([(offset, 3)]);
                }, $"exact current source hit {index}/{total} at {number}:{offset}");
            }
            void Replace(string value)
            {
                Press(Key.A, PhysicalKey.A, "a", RawInputModifiers.Control);
                window.KeyTextInput(value);
                WaitFor(() => field.IsFocused && field.Text == value, "physical typing replaces only the query");
            }
            void ClickOwned(Button button)
            {
                Point? OwnedPoint()
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || !button.IsArrangeValid) return null;
                    var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
                    return at is { } point && window.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)) ? point : null;
                }
                WaitFor(() => OwnedPoint().HasValue, "actual native navigation button owns its physical point");
                var point = OwnedPoint()!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                // Remove hover from the toolbar without bypassing native tooltip
                // behavior; the settled query input is the neutral physical target.
                var neutral = Center(field, window);
                Require(window.InputHitTest(neutral) is Visual inputHit &&
                    (ReferenceEquals(inputHit, field) || field.IsVisualAncestorOf(inputHit)),
                    "the real query input owns the neutral pointer target");
                window.MouseMove(neutral);
                Pump(70);
            }
            void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(70);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
