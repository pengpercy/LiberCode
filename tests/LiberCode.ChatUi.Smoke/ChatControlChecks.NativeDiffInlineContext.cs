using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffInlineContext()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-inline-context-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            // T3 codeViewContextExpansion.browser.test.ts:29. Re-supply the same partial
            // notes.txt patch in version 2 before asking the unified view for line 30.
            var path = Path.Combine(fixture.FullName, "notes.txt");
            var lines = Enumerable.Range(1, 60).Select(i => $"line {i}").ToArray();
            File.WriteAllText(path, string.Join('\n', lines) + "\n");
            Git("config", "diff.context", "3");
            Git("add", "--", "notes.txt");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            lines[0] = "changed 1";
            lines[^1] = "changed 60";
            var next = string.Join('\n', lines) + "\n";
            File.WriteAllText(path, next);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            Require(patch.Contains("@@ -1,4 +1,4 @@", StringComparison.Ordinal) &&
                patch.Contains("@@ -57,4 +57,4 @@", StringComparison.Ordinal), "real Git emits the two frozen hunk coordinates");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "temporary local checkout is mounted");
            var reviewCopies = new List<string>();
            var panel = new RightPanelTabs
            {
                DataContext = vm,
                InspectorClipboardWriter = text => { reviewCopies.Add(text); return Task.FromResult(true); }
            };
            window = new Window { Width = 800, Height = 600, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles[0].Lines.Count == 10, "an exact partial patch is loaded");
            var file = vm.InspectorDiffFiles.Single();
            if (!file.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(file);
            var original = file.Lines.ToArray();
            Wait(Partial, "line 57 but not line 30 is visible in the first partial diff");
            const string reviewNote = "Check this one line.";
            CopyReview("+", "1", "changed 1");
            CopyReview(" ", "2", "line 2", keyboard: true);
            Require(Git("rev-parse", "HEAD") == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                File.ReadAllText(path) == next,
                "single-line review copies leave the real working file, index and HEAD untouched");
            var firstOffer = Gap()?.DataContext;
            var selected = Block(4);
            selected.BringIntoView();
            Pump(100);
            var anchor = Caret(0);
            var extent = Caret(4);
            window.MouseMove(anchor);
            window.MouseDown(anchor, MouseButton.Left);
            window.MouseMove(extent, RawInputModifiers.LeftMouseButton);
            window.MouseUp(extent, MouseButton.Left);
            Pump(60);
            Require(SelectionIntact(), "the user dragged a real text selection on line 4");
            Refresh();
            Require(Git("diff", "--no-ext-diff", "HEAD") == patch && file.Lines.SequenceEqual(original),
                "the next complete request returned precisely the same two hunks");
            var button = Gap();
            Require(button is not null, "Changes must expand a hidden interval after the identical patch is refreshed");
            Require(button!.Content is "展开 52 行未更改的代码" or "Expand 52 unchanged lines",
                "the action advertises exactly lines 5 to 56");
            Require(firstOffer is not null && !ReferenceEquals(firstOffer, button.DataContext) && SelectionIntact(),
                "same-patch refresh retires the old offer without remounting the selected line");
            Press(button);
            Wait(() => Rows().Length == 62 && Rows().Any(row => Text(row) == "line 30"),
                "the actual mounted expansion renders line 30 inline");
            var context = Rows().Select(row => (DiffLine)row.DataContext!).Where(line => line.Marker == " ").ToArray();
            Require(context.Select(line => line.Number).SequenceEqual(Enumerable.Range(2, 58).Select(i => i.ToString())) &&
                context.Select(line => line.Source).SequenceEqual(lines[1..^1]) && Gap() is null &&
                file.Lines.SequenceEqual(original) && file.DisplayLines.SequenceEqual(original) &&
                original.Zip(file.Lines).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                SelectionIntact() &&
                file.FullVersions is null && file.AddedLabel == "+2" && file.RemovedLabel == "-2" &&
                vm.DiffTotalAddedLabel == "+2" && vm.DiffTotalRemovedLabel == "-2",
                "only the missing rows are revealed; selection, patch objects, counts and separate version panes are intact");

            Refresh();
            Require(SelectionIntact(), "revoking revealed context preserves the selected original line");
            var latest = next.Replace("line 30\n", "secret newer text\n", StringComparison.Ordinal);
            File.WriteAllText(path, latest);
            Press(Gap()!);
            Wait(() => file.IsFullVersionSourceStale && !file.IsReadingFullVersions &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "DiffFullSourceStaleNotice" &&
                    t.IsEffectivelyVisible), "a changed hidden line requires refresh instead of revealing stale contents");
            Require(Partial() && Rows().All(row => Text(row) != "secret newer text") &&
                Git("rev-parse", "HEAD") == head && index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                File.ReadAllText(path) == latest && !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "neither expansion nor rejection writes to the index, refs, working file or network");
            // The edit in the middle gives us two intervals. Lose access after reading the
            // first and both full versions: the second click must revoke all earlier additions.
            Refresh(() => Rows().Length == 18 && Gaps().Length == 2);
            var multi = vm.InspectorDiffFiles.Single();
            var raw = multi.Lines.ToArray();
            Press(Gaps()[0]);
            Wait(() => !multi.IsReadingFullVersions && Gaps().Length == 1 && Rows().Any(row => Text(row) == "line 17"),
                "the first of two intervals is revealed independently");
            Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "OpenDiffVersionsButton" &&
                b.IsEffectivelyVisible));
            Wait(() => multi.FullVersions?.NewContents == latest && !multi.IsReadingFullVersions,
                "the same refreshed file also offers current full panes");
            var oversized = new string('x', 1024 * 1024 + 1);
            File.WriteAllText(path, oversized);
            Press(Gap()!);
            Wait(() => !multi.IsReadingFullVersions && multi.FullVersions is null && Gaps().Length == 2 &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "DiffSourceUnavailableNotice" &&
                    t.IsEffectivelyVisible), "unavailable second read withdraws both earlier context and complete panes");
            Require(!multi.IsFullVersionSourceStale && Rows().Length == 18 && Rows().All(row => Text(row) != "line 17") &&
                raw.Zip(multi.Lines).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                Git("rev-parse", "HEAD") == head && index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                File.ReadAllText(path) == oversized, "unreadable is not misreported as a confirmed edit and does not rewrite Git");
            File.WriteAllText(path, next);
            Refresh();
            var oldReviewLine = Rows().Select(row => (DiffLine)row.DataContext!).Single(line =>
                line.Marker == "+" && line.Number == "1");
            var staleReview = OpenLineReview("+", "1");
            var intervening = next.Replace("changed 1\n", "newer line text\n", StringComparison.Ordinal);
            File.WriteAllText(path, intervening);
            // A modal blocks clicking the parent toolbar. Invoke that actual
            // refresh command, then verify the visible diff has replaced the line.
            vm.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !vm.IsDiffLoading && Rows().Any(row => row.DataContext is DiffLine line &&
                line.Marker == "+" && line.Number == "1" && line.Source == "newer line text" &&
                !ReferenceEquals(line, oldReviewLine)) && Rows().All(row => !ReferenceEquals(row.DataContext, oldReviewLine)),
                "the real Changes refresh replaces the reviewed row with a newer visible snapshot");
            SubmitLineReview(staleReview);
            Wait(() => staleReview.IsVisible && staleReview.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.Name == "FileReviewStatus" && text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)),
                "refreshing the reviewed line before confirmation refuses the stale review");
            Require(reviewCopies.Count == 2 && ReviewInput(staleReview).Text == reviewNote &&
                File.ReadAllText(path) == intervening && Git("rev-parse", "HEAD") == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))),
                "the stale confirmation copies nothing, retains the note, and leaves the newer edit untouched");
            staleReview.Close();
            Console.WriteLine("Inline context: same-patch refresh, exact lines 5-56, native drag, stale and unavailable rejection passed.");

            void CopyReview(string marker, string number, string expectedSource, bool keyboard = false)
            {
                var prior = reviewCopies.Count;
                var dialog = OpenLineReview(marker, number, keyboard);
                SubmitLineReview(dialog);
                Wait(() => reviewCopies.Count == prior + 1 && !dialog.IsVisible,
                    "confirming the actual single-line dialog copies exactly once");
                Require(reviewCopies[^1] == "```text\nnotes.txt L" + number + "\n" + reviewNote +
                    "\n```\n\n```txt\n" + expectedSource + "\n```",
                    "clipboard contains one exact current source line and note, not adjacent or removed patch text");
            }

            Window OpenLineReview(string marker, string number, bool keyboard = false)
            {
                var row = Rows().Single(candidate => candidate.DataContext is DiffLine line &&
                    line.Marker == marker && line.Number == number);
                var before = reviewCopies.Count;
                if (keyboard)
                {
                    var source = row.Children.OfType<SelectableTextBlock>().Single();
                    window!.Activate();
                    source.BringIntoView();
                    Pump(100);
                    Require(source.Focus() && window.IsActive && source.IsFocused && source.IsEffectivelyVisible &&
                        ReferenceEquals(window.FocusManager?.GetFocusedElement(), source),
                        "the existing selectable diff source, not the number gutter, owns actual keyboard focus");
                    var chord = Application.Current!.PlatformSettings!.HotkeyConfiguration.OpenContextMenu
                        .Where(gesture => gesture.Key is Key.Apps or Key.F10)
                        .OrderByDescending(gesture => gesture.Key == Key.F10 && gesture.KeyModifiers == KeyModifiers.Shift)
                        .FirstOrDefault();
                    Require(chord is not null, "the headless platform must advertise a physical context-menu key");
                    var modifiers = RawInputModifiers.None;
                    if (chord!.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= RawInputModifiers.Shift;
                    if (chord.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= RawInputModifiers.Control;
                    if (chord.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= RawInputModifiers.Alt;
                    if (chord.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= RawInputModifiers.Meta;
                    var physical = chord.Key == Key.Apps ? PhysicalKey.ContextMenu : PhysicalKey.F10;
                    var keyOnSource = false;
                    var contextOnSource = false;
                    var contextCount = 0;
                    void ObserveKey(object? sender, KeyEventArgs args) =>
                        keyOnSource |= args.Key == chord.Key && ReferenceEquals(args.Source, source);
                    void ObserveContext(object? sender, ContextRequestedEventArgs args)
                    {
                        contextCount++;
                        contextOnSource |= ReferenceEquals(args.Source, source) && !args.TryGetPosition(source, out _);
                    }
                    window.AddHandler(InputElement.KeyDownEvent, ObserveKey, RoutingStrategies.Tunnel, handledEventsToo: true);
                    window.AddHandler(InputElement.ContextRequestedEvent, ObserveContext, RoutingStrategies.Bubble, handledEventsToo: true);
                    var trace = typeof(RightPanelTabs).GetProperty("DiffLineReviewKeyboardTrace",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    try
                    {
                        trace?.SetValue(panel, (Action<string>)(stage => Console.WriteLine($"Changes review keyboard stage: {stage}")));
                        window.KeyPress(chord.Key, modifiers, physical, null);
                        window.KeyRelease(chord.Key, modifiers, physical, null);
                        Pump(80);
                    }
                    finally
                    {
                        trace?.SetValue(panel, null);
                        window.RemoveHandler(InputElement.KeyDownEvent, ObserveKey);
                        window.RemoveHandler(InputElement.ContextRequestedEvent, ObserveContext);
                    }
                    Console.WriteLine($"Changes context key {chord.KeyModifiers}+{chord.Key}: " +
                        $"key routed to exact text={keyOnSource}, context events={contextCount}, exact keyboard context={contextOnSource}.");
                }
                else
                {
                    var gutter = row.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 1);
                    gutter.BringIntoView();
                    Pump(100);
                    var point = Center(gutter, window!);
                    Require(window!.InputHitTest(point) is Visual gutterHit &&
                        (ReferenceEquals(gutter, gutterHit) || gutter.IsVisualAncestorOf(gutterHit)),
                        "the physical right-click point is the exact original line-number gutter");
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                }
                MenuItem? action = null;
                Wait(() => (action = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .Where(menu => menu.IsOpen).SelectMany(menu => menu.Items.OfType<MenuItem>())
                    .SingleOrDefault(item => item.Name == "CopyDiffLineReview")) is
                        { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, Bounds: { Width: > 0, Height: > 0 } },
                    keyboard
                        ? "the physical platform context-menu key on existing focused diff text offers review for that exact line"
                        : "native Changes line review red: right-clicking an original line number offers review for that exact line");
                var popup = TopLevel.GetTopLevel(action!)!;
                var actionPoint = action!.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(actionPoint);
                popup.MouseDown(actionPoint, MouseButton.Left);
                popup.MouseUp(actionPoint, MouseButton.Left);
                Wait(() => window.OwnedWindows.Any(owned => owned.IsVisible), "the real pointer menu action opens the review dialog");
                var dialog = window.OwnedWindows.Single(owned => owned.IsVisible);
                Require(dialog.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.Name == "DiffReviewLineLabel" && text.IsEffectivelyVisible && text.Text == "L" + number),
                    "the review note is locked to the exact clicked new-file line number");
                var note = ReviewInput(dialog);
                Require(note.Focus(), "the existing review dialog focuses the note");
                dialog.KeyTextInput(reviewNote);
                Pump(60);
                Require(note.Text == reviewNote && reviewCopies.Count == before,
                    "opening the menu, choosing the action and typing a literal note do not write the clipboard");
                return dialog;
            }

            static TextBox ReviewInput(Window dialog) => dialog.GetVisualDescendants().OfType<TextBox>()
                .Single(box => box.Name == "FileReviewNote");

            static void SubmitLineReview(Window dialog)
            {
                var copy = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ConfirmFileReviewCopy");
                Wait(() => copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled && copy.Bounds.Width > 0 &&
                    dialog.InputHitTest(Center(copy, dialog)) is Visual hit &&
                    (ReferenceEquals(copy, hit) || copy.IsVisualAncestorOf(hit)), "the review confirmation is a physical pointer target");
                Click(dialog, copy);
            }

            bool SelectionIntact() => ReferenceEquals(Block(4), selected) && selected.IsFocused && selected.SelectedText == "line";
            Point Caret(int index)
            {
                var caret = selected.TextLayout.HitTestTextPosition(index);
                return selected.TranslatePoint(new Point(selected.Padding.Left + caret.Left + 0.5,
                    selected.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached line.");
            }

            Grid[] Rows() => panel.GetVisualDescendants().OfType<Grid>()
                .Where(row => row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible)
                .OrderBy(row => row.TranslatePoint(default, panel)!.Value.Y).ToArray();
            static string? Text(Grid row) => row.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text;
            SelectableTextBlock Block(int i) => Rows().Single(row => Text(row) == $"line {i}")
                .GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            Button[] Gaps() => panel.GetVisualDescendants().OfType<Button>().Where(b =>
                b.Name == "ExpandDiffContextButton" && b.IsEffectivelyVisible)
                .OrderBy(b => b.TranslatePoint(default, panel)!.Value.Y).ToArray();
            Button? Gap() => Gaps().SingleOrDefault();
            bool Partial() => Rows().Length == 10 && Rows().Any(row => Text(row) == "line 57") &&
                Rows().All(row => Text(row) != "line 30");
            void Refresh(Func<bool>? ready = null)
            {
                var field = typeof(MainWindowViewModel).GetField("_diffRowsRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var prior = (int)field.GetValue(vm)!;
                Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.RefreshDiffFilesCommand)));
                Wait(() => (int)field.GetValue(vm)! > prior && !vm.IsDiffLoading && (ready?.Invoke() ?? Partial()),
                    "refresh publishes a new complete snapshot with the hidden interval collapsed");
            }

            void Press(Button button)
            {
                button.BringIntoView();
                Pump(100);
                Click(window!, button);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            foreach (var key in info.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable Git fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string label)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
