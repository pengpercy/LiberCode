using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen reviewCommentContext.test.ts:73, bounded local passive one-pair copy.
    internal static void NativeDiffReplacementReview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string noteText = "Keep this compatible.", draft = "Independent unsent draft",
            sentinel = "replacement review clipboard before handoff", projectId = "review-replacement";
        const string path = "src/app.ts", shifted = "src/shifted.ts", ambiguous = "src/ambiguous.ts", clipped = "src/clipped.ts", eof = "src/eof.ts";
        var fixture = Directory.CreateTempSubdirectory("lc-diff-replacement-review-");
        var root = fixture.CreateSubdirectory("project").FullName;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(root, ".git", "no-hooks"));
            Git("config", "diff.context", "3");
            _ = Directory.CreateDirectory(Path.Combine(root, "src"));
            var before = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [path] = "one\ntwo\nthree\nfour\n",
                [shifted] = "one\ntwo\nthree\nfour\nfive\nsix\n",
                [ambiguous] = "one\noldA\noldB\nfour\n",
                [clipped] = "one\n" + new string('x', 1300) + "\nthree\n",
                [eof] = "one\nlast"
            };
            var after = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [path] = "one\nTWO\nthree\nfour\n",
                [shifted] = "new heading\none\ntwo\nthree\nFOUR\nfive\nsix\n",
                [ambiguous] = "one\nnewA\nnewB\nfour\n",
                [clipped] = "one\nshort\nthree\n",
                [eof] = "one\nLAST"
            };
            foreach (var (relative, text) in before) File.WriteAllText(Path.Combine(root, relative), text);
            Git("add", "--", path, shifted, ambiguous, clipped, eof);
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(root, ".git", "index"));
            foreach (var (relative, text) in after) File.WriteAllText(Path.Combine(root, relative), text);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            var frozen = Git("diff", "--no-ext-diff", "HEAD", "--", path);
            Require(frozen.Contains("@@ -1,4 +1,4 @@\n one\n-two\n+TWO\n three\n four", StringComparison.Ordinal) &&
                patch.Contains("-four\n+FOUR\n", StringComparison.Ordinal) && patch.Contains("-oldA\n-oldB\n+newA\n+newB\n", StringComparison.Ordinal) &&
                patch.Contains("\\ No newline at end of file", StringComparison.Ordinal),
                "actual disposable Git has exact frozen one-pair replacement, independently shifted pair and ambiguous multi-row run");

            var db = Path.Combine(fixture.FullName, "state.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + projectId, root);
            var thread = store.CreateThread(projectId, "Fixture", "Replacement review", Selection);
            var peer = store.CreateThread(projectId, "Fixture", "Peer draft", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            store.WriteComposerDraft(peer.ThreadId, "peer unchanged");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            var host = window = new Window { Width = 1000, Height = 880, Content = panel, DataContext = vm };
            host.Show(); host.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => !vm.IsDiffLoading && vm.IsDiffTab && vm.InspectorDiffFiles.Count == 5,
                "actual local Changes owns five independently captured original file diffs");
            var file = Mount(path, "2", "+", "TWO");
            Require(Rows(file).Any(row => row.DataContext is DiffLine { Marker: "-", Number: "2", Source: "two" }) &&
                Durable(), "exact frozen original before and after rows are mounted and Git/SQLite unchanged");
            var menu = OpenMenu(file, "2", "+", "TWO");
            Require(Item(menu, "CopyDiffLineReview") is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true },
                "existing right-side review action still mounted before replacement-copy addition");
            Console.WriteLine("Native replacement review preflight: real Git frozen L2 delete/add pair mounted with existing right-side review and durable state unchanged.");
            var action = Item(menu, "CopyDiffReplacementReview");
            if (action is null) Console.WriteLine("Native replacement review old outcome: actual original pair only offers right-side review, no explicit before/after patch note.");
            Require(action is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true },
                "native replacement review red: exact isolated original local delete/add pair must offer explicit before/after note");

            var clipboard = host.Clipboard ?? throw new InvalidOperationException("Missing Headless clipboard");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            // Dismiss the actual native popup, then deliver a retained action
            // synchronously before a dispatcher post could retire it.
            var dismissedReplays = 0;
            void ObserveDismissedReplay(object? _, RoutedEventArgs __) => dismissedReplays++;
            action!.Click += ObserveDismissedReplay;
            try
            {
                menu.Close();
                action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally { action.Click -= ObserveDismissedReplay; }
            Require(dismissedReplays == 1 && !menu.IsOpen && !host.OwnedWindows.Any(owned => owned.IsVisible) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "dismissed actual menu's immediate retained activation is refused before any dispatcher retirement");
            Pump(80);
            menu = OpenMenu(file, "2", "+", "TWO");
            action = Item(menu, "CopyDiffReplacementReview")!;
            var dialog = OpenDialog(action);
            Require(HasFixedLabel(dialog, 2, 2), "actual fixed replacement dialog exposes both exact old and new numbers, no editable range");
            // An already consumed menu receipt cannot open a second modal.
            var replays = 0;
            void ObserveReplay(object? _, RoutedEventArgs __) => replays++;
            action!.Click += ObserveReplay;
            try { action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump(70); }
            finally { action.Click -= ObserveReplay; }
            Require(replays == 1 && host.OwnedWindows.Count(owned => owned.IsVisible) == 1 &&
                ReferenceEquals(host.OwnedWindows.Single(owned => owned.IsVisible), dialog) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel, "retained replacement menu replay creates no extra modal or clipboard");
            FillNote(dialog);
            Submit(dialog);
            var expected = Expected(path, 2, 2, "two", "TWO");
            WaitFor(() => !dialog.IsVisible && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                "physical replacement review copy contains exact two original diff rows and explicit side ranges");
            Require(Durable(), "literal pair clipboard leaves Git and both conversation drafts unchanged");
            var format = typeof(FileReviewComment).GetMethod("CreateReviewedReplacementPair", BindingFlags.Public | BindingFlags.Static)!;
            FileReviewComment? Format(string relative, int oldNumber, int newNumber, string prior, string next) =>
                (FileReviewComment?)format.Invoke(null, [relative, oldNumber, newNumber, prior, next, noteText]);
            Require(Format(path, 2, 2, "two", "TWO")?.ToMarkdown() == expected &&
                Format(path, 0, 2, "two", "TWO") is null &&
                Format(path, 2, 2, "two\nforged", "TWO") is null &&
                Format("../src/app.ts", 2, 2, "two", "TWO") is null,
                "production literal formatter matches exact pair and refuses malformed side, body, and path");
            Console.WriteLine("Native replacement review vector: exact frozen L2 before/after clipboard, preserved note, fence, and unchanged Git/SQLite.");

            var shiftedFile = Mount(shifted, "5", "+", "FOUR");
            Require(Rows(shiftedFile).Any(row => row.DataContext is DiffLine { Marker: "-", Number: "4", Source: "four" }),
                "actual independently shifted old L4/new L5 pair is mounted");
            dialog = OpenDialog(Item(OpenMenu(shiftedFile, "5", "+", "FOUR"), "CopyDiffReplacementReview")!);
            Require(HasFixedLabel(dialog, 4, 5), "actual fixed replacement dialog keeps independently shifted old L4/new L5");
            FillNote(dialog); Submit(dialog);
            WaitFor(() => !dialog.IsVisible && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == Expected(shifted, 4, 5, "four", "FOUR"),
                "physical shifted replacement uses both original raw side numbers, not inferred equal range");
            Require(Durable(), "shifted literal copy does not authorize a local source action");
            Console.WriteLine("Native replacement review shifted: physical old L4/new L5 clipboard and actual side labels preserve independent numbers.");

            var capture = typeof(MainWindowViewModel).GetMethod("CaptureDiffReplacementReview", hidden)!;
            var ambiguousFile = Mount(ambiguous, "2", "+", "newA");
            var ambiguousMenu = OpenMenu(ambiguousFile, "2", "+", "newA");
            Require(Item(ambiguousMenu, "CopyDiffReplacementReview") is null &&
                ambiguousFile.Lines.Where(line => line.Marker == "+").All(line => capture.Invoke(vm, [ambiguousFile, line]) is null),
                "actual ambiguous multi-delete/add run receives no single-pair receipt or menu");
            ambiguousMenu.Close(); Pump(70);
            var clippedFile = Mount(clipped, "2", "+", "short");
            var clippedMenu = OpenMenu(clippedFile, "2", "+", "short");
            Require(clippedFile.Lines.Any(line => line.Marker == "-" && line.CutNote is not null) &&
                Item(clippedMenu, "CopyDiffReplacementReview") is null &&
                capture.Invoke(vm, [clippedFile, clippedFile.Lines.Single(line => line.Marker == "+")]) is null,
                "actual pair with clipped deleted source cannot obtain literal replacement review");
            clippedMenu.Close(); Pump(70);
            var eofFile = Mount(eof, "2", "+", "LAST");
            Require(Rows(eofFile).Any(row => row.DataContext is DiffLine { Marker: "-", Number: "2", Source: "last" }) &&
                capture.Invoke(vm, [eofFile, eofFile.Lines.Single(line => line.Marker == "+" && line.Source == "LAST")]) is null,
                "actual end-of-file pair without trailing context cannot infer absent newline metadata or obtain a replacement receipt");

            file = Mount(path, "2", "+", "TWO");
            Require(file.Lines.Where(line => line.Marker is "-" or " ").All(line => capture.Invoke(vm, [file, line]) is null),
                "deletion/context anchors do not acquire the separate right-side replacement offer");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            dialog = OpenDialog(Item(OpenMenu(file, "2", "+", "TWO"), "CopyDiffReplacementReview")!);
            FillNote(dialog);
            vm.ToggleDiffFileExpandedCommand.Execute(file);
            vm.ToggleDiffFileExpandedCommand.Execute(file);
            WaitFor(() => file.IsExpanded && Rows(file).Any(row => row.DataContext is DiffLine { Number: "2", Marker: "+" }),
                "actual file collapse/reopen restores same logical replacement rows");
            Submit(dialog);
            WaitFor(() => dialog.IsVisible && Status(dialog).Length > 0, "old two-row receipt retired after actual collapse/reopen");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Durable(), "retired modal cannot copy despite restored rows");
            dialog.Close(); Pump(70);

            file = Mount(path, "2", "+", "TWO");
            dialog = OpenDialog(Item(OpenMenu(file, "2", "+", "TWO"), "CopyDiffReplacementReview")!);
            FillNote(dialog);
            vm.RefreshDiffFilesCommand.Execute(null);
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 5, "real fresh patch read replaces the previous receipt");
            Submit(dialog);
            WaitFor(() => dialog.IsVisible && Status(dialog).Length > 0, "old replacement modal refuses after fresh Git projection");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Durable(), "refresh cannot publish stale patch text");
            dialog.Close(); Pump(70);

            file = Mount(path, "2", "+", "TWO");
            dialog = OpenDialog(Item(OpenMenu(file, "2", "+", "TWO"), "CopyDiffReplacementReview")!);
            FillNote(dialog);
            var observerType = typeof(RightPanelTabs).Assembly.GetType("LiberCode.Controls.WindowClipboardWrites")!;
            var observer = (ClipboardWriteObserver)observerType.GetMethod("For", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [host])!;
            var starts = 0; var collapsed = false; var restored = false;
            void RetireAtHandoff()
            {
                starts++;
                vm.ToggleDiffFileExpandedCommand.Execute(file);
                collapsed = !file.IsExpanded;
                vm.ToggleDiffFileExpandedCommand.Execute(file);
                restored = file.IsExpanded && ReferenceEquals(vm.InspectorDiffFiles.Single(row => row.RelativePath == path), file);
            }
            observer.Starting += RetireAtHandoff;
            try { Submit(dialog); }
            finally { observer.Starting -= RetireAtHandoff; }
            WaitFor(() => dialog.IsVisible && Status(dialog).Length > 0, "synchronous actual clipboard Starting ABA refuses old replacement pair before handoff");
            Require(starts == 1 && collapsed && restored && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Durable(),
                "retired original pair never reaches actual clipboard despite restored exact visual file");
            dialog.Close(); Pump(70);

            file = Mount(path, "2", "+", "TWO");
            dialog = OpenDialog(Item(OpenMenu(file, "2", "+", "TWO"), "CopyDiffReplacementReview")!);
            FillNote(dialog); Submit(dialog);
            WaitFor(() => !dialog.IsVisible && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                "fresh exact replacement pair copies normally to actual clipboard after stale refusals");
            Require(Durable(), "all copy/refusal paths leave Git bytes/index/HEAD and both SQLite drafts/queue/turns unchanged");
            Console.WriteLine("Native replacement review refusals: ambiguous/clipped/EOF-edge and wrong-side anchors refused; dismissed/consumed menu replay, collapse/reopen, refresh, synchronous clipboard Starting ABA preserve sentinel; fresh exact copy succeeds.");
            Console.WriteLine("Native replacement review accepted: exact isolated local before/after hunk pair, separate side numbers, physical note and clipboard, without file or send authority.");

            bool Durable()
            {
                using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                return Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                    index.SequenceEqual(File.ReadAllBytes(Path.Combine(root, ".git", "index"))) &&
                    after.All(pair => File.ReadAllText(Path.Combine(root, pair.Key)) == pair.Value) &&
                    reader.GetThread(thread.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                    reader.ReadComposerDraft(thread.ThreadId) == draft && reader.ReadComposerDraft(peer.ThreadId) == "peer unchanged" &&
                    reader.ReadReviewDraftReferences(thread.ThreadId).Count == 0 && reader.ReadComposerQueue().Count == 0;
            }
            DiffFileGroupViewModel Mount(string relative, string number, string marker, string text)
            {
                // Only the exact original local file projection is selected.
                var current = vm.InspectorDiffFiles.Single(row => row.RelativePath == relative);
                foreach (var other in vm.InspectorDiffFiles.Where(row => !ReferenceEquals(row, current) && row.IsExpanded).ToArray())
                    vm.ToggleDiffFileExpandedCommand.Execute(other);
                if (!current.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(current);
                WaitFor(() => Rows(current).Any(row => row.DataContext is DiffLine line &&
                    line.Number == number && line.Marker == marker && line.Source == text), "exact local projected row mounted: " + relative);
                return current;
            }
            Grid[] Rows(DiffFileGroupViewModel owner) => panel.GetVisualDescendants().OfType<Grid>().Where(row =>
                row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible &&
                row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow") is
                    { DataContext: DiffFileGroupViewModel fileOwner } && ReferenceEquals(fileOwner, owner)).ToArray();
            ContextMenu OpenMenu(DiffFileGroupViewModel owner, string number, string marker, string text)
            {
                var row = Rows(owner).Single(r => r.DataContext is DiffLine line &&
                    line.Number == number && line.Marker == marker && line.Source == text);
                var gutter = row.Children.OfType<TextBlock>().Single(block => Grid.GetColumn(block) == 1);
                gutter.BringIntoView(); Pump(100);
                var point = Center(gutter, host);
                WaitFor(() => host.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(gutter, hit) || gutter.IsVisualAncestorOf(hit)), "physical gutter owns exact original source row");
                host.MouseMove(point); host.MouseDown(point, MouseButton.Right); host.MouseUp(point, MouseButton.Right);
                ContextMenu? found = null;
                WaitFor(() => (found = host.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen &&
                        Item(candidate, "CopyDiffLineReview") is { IsEffectivelyVisible: true, Bounds.Width: > 0 })) is not null,
                    "actual mounted line review context menu opens");
                Pump(80);
                return found!;
            }
            static MenuItem? Item(ContextMenu menu, string name) => menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == name);
            Window OpenDialog(MenuItem menuAction)
            {
                Require(menuAction is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }, "exact replacement menu action is available");
                var popup = TopLevel.GetTopLevel(menuAction)!;
                var point = menuAction.TranslatePoint(new Point(menuAction.Bounds.Width / 2, menuAction.Bounds.Height / 2), popup)!.Value;
                WaitFor(() => popup.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(menuAction, hit) || menuAction.IsVisualAncestorOf(hit)), "physical popup pointer owns exact replacement menu item");
                popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
                WaitFor(() => host.OwnedWindows.Any(owned => owned.IsVisible), "physical replacement menu choice opens original owned note modal");
                return host.OwnedWindows.Single(owned => owned.IsVisible);
            }
            static bool HasFixedLabel(Window dialog, int oldNumber, int newNumber) =>
                dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Name == "DiffReviewLineLabel" &&
                    text.IsEffectivelyVisible && (text.Text == $"Before L{oldNumber} → after L{newNumber}" ||
                    text.Text == $"变更前 L{oldNumber} → 变更后 L{newNumber}")) &&
                !dialog.GetVisualDescendants().OfType<TextBox>().Any(box => (box.Name is "ReviewStartLine" or "ReviewEndLine") && box.IsEffectivelyVisible);
            static void FillNote(Window dialog)
            {
                var note = dialog.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "FileReviewNote");
                Require(note.Focus(), "actual replacement note owns focus");
                dialog.KeyTextInput(noteText); Pump(60);
                Require(note.Text == noteText, "physical note text exact");
            }
            static string Status(Window dialog) => dialog.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "FileReviewStatus").Text ?? "";
            static void Submit(Window dialog)
            {
                var button = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ConfirmFileReviewCopy");
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    dialog.InputHitTest(Center(button, dialog)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "physical copy button owns exact modal");
                Click(dialog, button);
            }
            static string Expected(string relative, int oldNumber, int newNumber, string prior, string next) =>
                $"```text\n{relative} old L{oldNumber} to new L{newNumber}\n{noteText}\n```\n\n```diff\n@@ -{oldNumber},1 +{newNumber},1 @@\n-{prior}\n+{next}\n```";
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            foreach (var key in info.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd(); var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable Git fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }
    }
}
