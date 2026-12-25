using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using System.ComponentModel;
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
    internal static void NativeObservedSourceFindRetention()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        if (!OperatingSystem.IsLinux() || !ProjectContentSearch.IsSupported) throw new PlatformNotSupportedException("Linux descriptor watcher is required.");
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(root, "stream.ts");
        const string first = "const needle = 1;\n";
        const string last = "const needle = 2;\n";
        const string third = "const other = 3;\n";
        const string fourth = "const other = 4;\n";
        File.WriteAllText(path, first);
        var peer = Path.Combine(root, "peer.ts");
        const string peerText = "const peer = 7;\n";
        File.WriteAllText(peer, peerText);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:source-observed-find-retention", root);
        var thread = store.CreateThread("source-observed-find-retention", "Fixture", "Observed source Find retention", Selection);
        const string draft = "Keep the existing draft.";
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.Root.FullName, "fixture.db"));
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var marks = typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!;
        var spans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var field = panel.FindControl<TextBox>("InspectorSourceFind")!;
            var count = panel.FindControl<TextBlock>("InspectorSourceFindCount")!;
            var caseOption = panel.FindControl<ToggleButton>("InspectorSourceFindCase")!;
            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: > 0 }).ToArray();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("stream.ts", path, null, "", ""));
            WaitFor(() => Rows().Any(row => row.Text == first.TrimEnd('\n')), "the initial real source row has mounted");
            var owner = vm.ActiveInspectorFile;
            Require(owner?.FullPath == path && vm.IsFileViewerVisible && !vm.IsInspectorTextEditing &&
                File.ReadAllText(path) == first, "the actual source is visible read-only in the mounted viewer");
            var firstRow = Rows().Single(row => row.DataContext is InspectorFileLine { Number: 1 } &&
                row.Text == first.TrimEnd('\n'));
            Point? GlyphPoint()
            {
                if (!firstRow.IsEffectivelyEnabled || !firstRow.IsArrangeValid) return null;
                foreach (var rect in firstRow.TextLayout.HitTestTextRange(0, 1))
                {
                    if (rect.Width <= 0 || rect.Height <= 0) continue;
                    var glyph = new Point(firstRow.Padding.Left + rect.Center.X, firstRow.Padding.Top + rect.Center.Y);
                    if (firstRow.TranslatePoint(glyph, window) is { } point && window.InputHitTest(point) is Visual hit &&
                        (firstRow == hit || firstRow.IsVisualAncestorOf(hit))) return point;
                }
                return null;
            }
            WaitFor(() => GlyphPoint().HasValue, "the retained first source glyph owns its pointer target");
            var at = GlyphPoint() ?? throw new InvalidOperationException("The source glyph lost its pointer target.");
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            WaitFor(() => firstRow.IsFocused && Rows().Contains(firstRow), "the real glyph click focuses the same first row");
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
            window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
            WaitFor(() => field.IsFocused, "physical Mod+F focuses the mounted source Find");
            window.KeyTextInput("needle");
            WaitFor(() => field.IsFocused && field.Text == "needle" && count.Text == "1/1" && ExactHit(1, "needle"),
                "actual original query has one exact source hit and retains focus");
            Click(window, caseOption);
            WaitFor(() => caseOption.IsChecked == true && field.Text == "needle" && ExactHit(1, "needle"),
                "actual case toggle preserves exact original query");
            var fieldPoint = Center(field, window);
            Require(window.InputHitTest(fieldPoint) is Visual fieldHit &&
                (ReferenceEquals(fieldHit, field) || field.IsVisualAncestorOf(fieldHit)),
                "the actual mounted query field owns its physical click point");
            window.MouseMove(fieldPoint); window.MouseDown(fieldPoint, MouseButton.Left); window.MouseUp(fieldPoint, MouseButton.Left);
            Pump(70);
            WaitFor(() => field.IsFocused && field.Text == "needle", "physical query click restores the actual focus");
            Require(Original(first), "preflight source/draft/session unchanged");
            Console.WriteLine("native observed source Find preflight: actual focused query and exact 1/1 match before same-identity append");
            File.AppendAllText(path, last);
            WaitFor(() => Rows().Any(row => row.DataContext is InspectorFileLine { Number: 2 } &&
                row.Text == last.TrimEnd('\n')),
                "the genuine watcher publishes the accepted append into the same visible native source");
            Require(ReferenceEquals(vm.ActiveInspectorFile, owner) &&
                ReferenceEquals(panel.FindControl<ItemsControl>("FileLines"), lines) && Original(first + last),
                "accepted source update keeps exact owner, mounted viewport and original persisted session");
            if (!field.IsEffectivelyVisible && string.IsNullOrEmpty(field.Text))
                throw new InvalidOperationException("native observed source Find red: accepted same-file append closes and clears the active Find");
            WaitFor(() => field.IsEffectivelyVisible && field.IsFocused && field.Text == "needle" &&
                caseOption.IsChecked == true && count.Text == "1/2" && ExactHit(1, "needle"),
                "accepted appended row updates the existing active Find count without losing query or focus");
            KeyStroke(Key.Enter, PhysicalKey.Enter, "\r", RawInputModifiers.None);
            WaitFor(() => count.Text == "2/2" && ExactHit(2, "needle") && field.IsFocused,
                "actual Enter reaches newly appended second hit in the same Find");
            // A newer physical query is delivered during the actual
            // accepted watcher publication, before its replacement rows
            // are eligible to rebind Find. No helper is invoked directly.
            var newerDelivered = false;
            void NewerDuringPublication(object? sender, PropertyChangedEventArgs args)
            {
                if (newerDelivered || args.PropertyName != nameof(vm.InspectorFileLines) ||
                    !vm.InspectorFileLines.Any(line => line.Number == 3 && line.Text == third.TrimEnd('\n'))) return;
                Require(field.IsFocused && field.Text == "needle" && count.Text == "" &&
                    !Rows().Any(row => marks.GetValue(row) is int),
                    "actual append notification has retired stale Find marks before new physical input");
                window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                window.KeyTextInput("other");
                newerDelivered = field.IsFocused && field.Text == "other";
            }
            vm.PropertyChanged += NewerDuringPublication;
            try
            {
                File.AppendAllText(path, third);
                WaitFor(() => newerDelivered && Rows().Any(row => row.Text == third.TrimEnd('\n')) && field.IsFocused &&
                    field.Text == "other" && count.Text == "1/1" && ExactHit(3, "other"),
                    "newer physical query during actual append rebind wins, never replays needle");
            }
            finally { vm.PropertyChanged -= NewerDuringPublication; }
            KeyStroke(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            WaitFor(() => !field.IsEffectivelyVisible && string.IsNullOrEmpty(field.Text),
                "actual Escape closes Find and retires the active match");
            File.AppendAllText(path, fourth);
            WaitFor(() => Rows().Any(row => row.Text == fourth.TrimEnd('\n')),
                "closed Find does not block an independent accepted append");
            Require(!field.IsEffectivelyVisible && string.IsNullOrEmpty(field.Text) && caseOption.IsChecked == false &&
                !Rows().Any(row => marks.GetValue(row) is int) && Original(first + last + third + fourth),
                "closed Find never reopens or restores stale query/case");
            // Explicitly open the current source again, then switch to a peer
            // through actual Files Back and tree click, never carry Find over.
            var activeRow = Rows().Single(row => row.DataContext is InspectorFileLine { Number: 3 });
            Point? PeerGlyph()
            {
                var hit = activeRow.TextLayout.HitTestTextRange(0, 1).FirstOrDefault();
                if (hit.Width <= 0 || hit.Height <= 0) return null;
                var point = activeRow.TranslatePoint(new Point(activeRow.Padding.Left + hit.Center.X,
                    activeRow.Padding.Top + hit.Center.Y), window);
                return point is { } at && ReferenceEquals(window.InputHitTest(at), activeRow) ? at : null;
            }
            WaitFor(() => PeerGlyph().HasValue, "actual accepted third source glyph is hit-owned");
            var reopen = PeerGlyph()!.Value;
            window.MouseMove(reopen); window.MouseDown(reopen, MouseButton.Left); window.MouseUp(reopen, MouseButton.Left);
            KeyStroke(Key.F, PhysicalKey.F, "f", RawInputModifiers.Control);
            WaitFor(() => field.IsFocused, "explicit physical Mod+F opens a fresh current Find");
            window.KeyTextInput("other");
            WaitFor(() => field.Text == "other" && count.Text == "1/2", "fresh query sees both appended other tokens");
            var back = panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand));
            Click(window, back);
            WaitFor(() => vm.IsFileTreeVisible && !field.IsEffectivelyVisible, "physical Files Back retires Find ownership");
            Button? peerRow = null;
            WaitFor(() => (peerRow = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.IsEffectivelyVisible && b.Classes.Contains("file-tree-row") &&
                b.CommandParameter is FileTreeNode node && node.Name == "peer.ts" && !node.IsDirectory)) is not null,
                "actual independent peer row is mounted");
            Click(window, peerRow!);
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && Rows().Any(row => row.Text == peerText.TrimEnd('\n')),
                "physical peer click loads independent actual source");
            Require(!field.IsEffectivelyVisible && string.IsNullOrEmpty(field.Text) &&
                !Rows().Any(row => marks.GetValue(row) is int) && Original(first + last + third + fourth),
                "peer replacement never carries prior query or source marks, original file/session unchanged");
            Console.WriteLine("native observed source Find accepted: actual same-identity append retains focused latest query and exact recount, next match, closed and peer refusal, original persisted session");

            bool ExactHit(int number, string word)
            {
                var active = Rows().Where(row => marks.GetValue(row) is int).ToArray();
                return active.Length == 1 && active[0].DataContext is InspectorFileLine line && line.Number == number &&
                    marks.GetValue(active[0]) is 6 && active[0].FindQuery == word &&
                    ((ValueTuple<int, int>[])spans.Invoke(active[0], [])!).SequenceEqual([(6, word.Length)]);
            }
            bool Original(string expected) => !vm.IsInspectorTextEditing && !vm.IsThreadFindOpen &&
                File.ReadAllText(path) == expected && File.ReadAllText(peer) == peerText &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.ReadComposerQueue().Count == 0;
            void KeyStroke(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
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
