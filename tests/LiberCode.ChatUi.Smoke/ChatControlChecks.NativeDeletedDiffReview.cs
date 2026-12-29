using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    // Frozen reviewCommentContext.test.ts:160, bounded old-side local literal copy.
    internal static void NativeDeletedDiffReview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string noteText = "Why was this old line removed?", draft = "Independent unsent draft",
            sentinel = "deleted review clipboard before handoff", projectId = "review-deleted";
        const string path = "src/app.ts", clipped = "src/clipped.ts", eof = "src/eof.ts";
        var fixture = Directory.CreateTempSubdirectory("lc-diff-deleted-review-");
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
            var original = Enumerable.Range(1, 30).Select(number => $"line {number}\n").ToArray();
            var modified = original.Take(6).Concat(Enumerable.Range(1, 10).Select(number => $"new {number}\n"))
                .Concat(original.Skip(6)).Select(line => line == "line 25\n" ? "line twenty-five\n" : line).ToArray();
            var before = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [path] = string.Concat(original),
                [clipped] = "one\n" + new string('x', 1300) + "\nthree\n",
                [eof] = "one\nlast"
            };
            var after = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [path] = string.Concat(modified), [clipped] = "one\nshort\nthree\n", [eof] = "one\nLAST"
            };
            foreach (var (relative, text) in before) File.WriteAllText(Path.Combine(root, relative), text);
            Git("add", "--", path, clipped, eof);
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(root, ".git", "index"));
            foreach (var (relative, text) in after) File.WriteAllText(Path.Combine(root, relative), text);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            var frozen = Git("diff", "--no-ext-diff", "HEAD", "--", path);
            var expectedFrozen = "@@ -4,6 +4,16 @@\n line 4\n line 5\n line 6\n" +
                string.Concat(Enumerable.Range(1, 10).Select(number => $"+new {number}\n")) +
                " line 7\n line 8\n line 9\n@@ -22,7 +32,7 @@\n line 22\n line 23\n line 24\n-line 25\n+line twenty-five\n line 26\n line 27\n line 28";
            // Git may annotate an original hunk with a preceding function or
            // source heading. Only that optional header suffix is immaterial;
            // the two coordinates and every original source row remain exact.
            var normalizedFrozen = string.Join("\n", frozen.Split('\n').Select(line =>
                line.StartsWith("@@ ", StringComparison.Ordinal) && line.IndexOf(" @@", 3, StringComparison.Ordinal) is var end && end >= 0
                    ? line[..(end + 3)] : line));
            Require(normalizedFrozen.Contains(expectedFrozen, StringComparison.Ordinal) &&
                patch.Contains("\\ No newline at end of file", StringComparison.Ordinal),
                "actual disposable Git exactly contains frozen two separated hunks and independent old/new line numbers");
            var db = Path.Combine(fixture.FullName, "state.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + projectId, root);
            var thread = store.CreateThread(projectId, "Fixture", "Deleted review", Selection);
            var peer = store.CreateThread(projectId, "Fixture", "Peer draft", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            store.WriteComposerDraft(peer.ThreadId, "peer unchanged");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            var host = window = new Window { Width = 1000, Height = 880, Content = panel, DataContext = vm };
            host.Show(); host.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => !vm.IsDiffLoading && vm.IsDiffTab && vm.InspectorDiffFiles.Count == 3,
                "actual local Changes owns three independent original captured diffs");
            var file = Mount(path, "25", "-", "line 25");
            var exactOld = file.Lines.Single(line => line.Marker == "-" && line.Number == "25");
            Require(exactOld.MissingNewline == GitDiffMissingNewline.None &&
                Raw(file).Lines.Single(line => line.Marker == "-" && line.LineNumber == "25").MissingNewline == GitDiffMissingNewline.None &&
                file.Lines.Single(line => line.Marker == " " && line.Number == "36").MissingNewline ==
                    Raw(file).Lines.Single(line => line.Marker == " " && line.LineNumber == "36").MissingNewline &&
                file.Lines.Any(line => line.Marker == "+" && line.Number == "35" && line.Source == "line twenty-five") &&
                file.Lines.All(line => line.Number != "15" || line.Marker != "-") && Durable(),
                "exact frozen old L25/new L35 pair and only admitted hunk source, Git/SQLite unchanged");
            var right = PressGutter(file, "35", "+", "line twenty-five");
            Require(right is not null && Item(right, "CopyDiffLineReview") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "existing physical right-side review action still mounted");
            right!.Close(); Pump(100);
            var menu = PressGutter(file, "25", "-", "line 25");
            var action = menu is null ? null : Item(menu, "CopyDeletedDiffReview");
            Console.WriteLine("Native deleted review preflight: exact frozen separated original Git hunks, mounted old L25/new L35 and existing right-side review, durable unchanged.");
            if (action is null) Console.WriteLine("Native deleted review old outcome: physical old L25 gutter has no explicit deleted-line review note.");
            Require(action is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true },
                "native deleted review red: exact original local old L25 deletion must offer a passive note");

            var clipboard = host.Clipboard ?? throw new InvalidOperationException("Missing Headless clipboard");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var dismissed = 0;
            void ObserveDismissed(object? _, RoutedEventArgs __) => dismissed++;
            action!.Click += ObserveDismissed;
            try { menu!.Close(); action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
            finally { action.Click -= ObserveDismissed; }
            Require(dismissed == 1 && !menu!.IsOpen && !host.OwnedWindows.Any(owned => owned.IsVisible) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "dismissed actual old-side menu immediate replay cannot open a modal or alter clipboard");
            Pump(100);
            action = OpenDeleted(file);
            var dialog = OpenDialog(action);
            Require(HasFixedLabel(dialog), "actual old-side fixed label is L25 not the shifted new L35, no editable range");
            var replays = 0;
            void ObserveReplay(object? _, RoutedEventArgs __) => replays++;
            action.Click += ObserveReplay;
            try { action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump(70); }
            finally { action.Click -= ObserveReplay; }
            Require(replays == 1 && host.OwnedWindows.Count(owned => owned.IsVisible) == 1 &&
                ReferenceEquals(host.OwnedWindows.Single(owned => owned.IsVisible), dialog), "consumed old-side menu replay creates no extra modal");
            FillNote(dialog); Submit(dialog);
            var expected = Expected();
            WaitFor(() => !dialog.IsVisible && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                "physical old-line review copy is exact old L25 and literal minus row, not a reconstructed patch");
            var formatter = typeof(FileReviewComment).GetMethod("CreateDeletedReviewedLine", BindingFlags.Public | BindingFlags.Static)!;
            FileReviewComment? Format(string relative, int number, string source) =>
                (FileReviewComment?)formatter.Invoke(null, [relative, number, source, noteText]);
            Require(Format(path, 25, "line 25")?.ToMarkdown() == expected && Format(path, 0, "line 25") is null &&
                Format(path, 25, "line\nforged") is null && Format("../app.ts", 25, "line 25") is null && Durable(),
                "actual production old-side formatter refuses invalid side/body/path and preserves durable Git/SQLite");
            Console.WriteLine("Native deleted review vector: exact frozen old L25 against shifted new L35, physical fixed note and literal minus row clipboard, durable unchanged.");

            var capture = typeof(MainWindowViewModel).GetMethod("CaptureDeletedDiffReview", hidden)!;
            Require(file.Lines.Where(line => line.Marker is "+" or " ").All(line => capture.Invoke(vm, [file, line]) is null) &&
                capture.Invoke(vm, [file, new DiffLine("15", "-", "line 15")]) is null &&
                capture.Invoke(vm, [file, new DiffLine("25", "-", "line 25")]) is null,
                "right/context, gap outside original frozen hunks and equal-valued foreign row confer no old-side receipt");
            var clippedFile = Mount(clipped, "2", "+", "short");
            var cut = clippedFile.Lines.Single(line => line.Marker == "-");
            Require(cut.CutNote is not null && capture.Invoke(vm, [clippedFile, cut]) is null &&
                PressGutter(clippedFile, cut.Number, "-", cut.Source) is null, "actual clipped deleted source cannot copy a review");
            var eofFile = Mount(eof, "2", "-", "last");
            var markedEof = eofFile.Lines.Single(line => line.Marker == "-");
            Require(markedEof.MissingNewline == GitDiffMissingNewline.Old &&
                Raw(eofFile).Lines.Single(line => line.Marker == "-").MissingNewline == GitDiffMissingNewline.Old &&
                capture.Invoke(vm, [eofFile, markedEof]) is null && PressGutter(eofFile, "2", "-", "last") is null,
                "actual original raw and mounted old EOF marker refuses deleted-source review without reconstructing newline");
            file = Mount(path, "25", "-", "line 25");
            var whitespace = panel.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
                button.Name == "IgnoreDiffWhitespaceToggle" && button.IsEffectivelyVisible);
            Click(host, whitespace);
            WaitFor(() => vm.IgnoreDiffWhitespace && Rows(file).Any(row => row.DataContext is DiffLine { Marker: "-", Number: "25" }),
                "physical whitespace transform retains semantic deletion as a separate actual row");
            Require(capture.Invoke(vm, [file, file.DisplayRows.OfType<DiffLine>().Single(line => line.Marker == "-" && line.Number == "25")]) is null &&
                PressGutter(file, "25", "-", "line 25") is null, "transformed projection does not confer original old-side authority");
            Click(host, whitespace);
            WaitFor(() => !vm.IgnoreDiffWhitespace && Rows(file).Any(row => row.DataContext is DiffLine { Marker: "-", Number: "25" }),
                "physical whitespace toggle restores original projection");
            Console.WriteLine("Native deleted review admission: exact old raw/mounted flag None, actual raw/mounted old EOF marker refuses, foreign/equal row, right/context/gap, clipped and physical whitespace-transform negatives.");

            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            dialog = OpenDialog(OpenDeleted(file)); FillNote(dialog);
            vm.ToggleDiffFileExpandedCommand.Execute(file); vm.ToggleDiffFileExpandedCommand.Execute(file);
            WaitFor(() => file.IsExpanded && Rows(file).Any(row => row.DataContext is DiffLine { Number: "25", Marker: "-" }),
                "actual file collapse/reopen restores same logical old row");
            Submit(dialog);
            WaitFor(() => dialog.IsVisible && Status(dialog).Length > 0, "retired old-row receipt cannot copy after collapse/reopen");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Durable(), "retired old-row modal leaves clipboard and Git/SQLite unchanged");
            dialog.Close(); Pump(70);

            file = Mount(path, "25", "-", "line 25");
            dialog = OpenDialog(OpenDeleted(file)); FillNote(dialog);
            int Request(string name) => (int)typeof(MainWindowViewModel).GetField(name, hidden)!.GetValue(vm)!;
            var priorRequest = Request("_workspaceRequest");
            vm.RefreshDiffFilesCommand.Execute(null);
            var refreshRequest = Request("_workspaceRequest");
            Require(refreshRequest != priorRequest, "actual explicit refresh retires the old workspace request");
            WaitFor(() => !vm.IsDiffLoading && Request("_workspaceRequest") == refreshRequest &&
                Request("_diffRowsRequest") == refreshRequest && vm.InspectorDiffFiles.Count == 3,
                "real fresh patch projection completes the exact new request before testing stale modal");
            Submit(dialog);
            WaitFor(() => dialog.IsVisible && Status(dialog).Length > 0, "old-row receipt refuses after fresh Git projection");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Durable(), "fresh projection cannot publish stale clipboard");
            dialog.Close(); Pump(70);

            file = Mount(path, "25", "-", "line 25");
            dialog = OpenDialog(OpenDeleted(file)); FillNote(dialog);
            var observerType = typeof(RightPanelTabs).Assembly.GetType("LiberCode.Controls.WindowClipboardWrites")!;
            var observer = (ClipboardWriteObserver)observerType.GetMethod("For", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [host])!;
            var starts = 0; var collapsed = false; var restored = false;
            void RetireAtHandoff()
            {
                starts++; vm.ToggleDiffFileExpandedCommand.Execute(file); collapsed = !file.IsExpanded;
                vm.ToggleDiffFileExpandedCommand.Execute(file);
                restored = file.IsExpanded && ReferenceEquals(vm.InspectorDiffFiles.Single(row => row.RelativePath == path), file);
            }
            observer.Starting += RetireAtHandoff;
            try { Submit(dialog); }
            finally { observer.Starting -= RetireAtHandoff; }
            WaitFor(() => dialog.IsVisible && Status(dialog).Length > 0, "synchronous actual clipboard Starting retires old-row receipt");
            Require(starts == 1 && collapsed && restored && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Durable(),
                "retired old row never reaches actual clipboard despite restored exact file owner");
            dialog.Close(); Pump(70);

            file = Mount(path, "25", "-", "line 25");
            dialog = OpenDialog(OpenDeleted(file)); FillNote(dialog); Submit(dialog);
            WaitFor(() => !dialog.IsVisible && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                "fresh original deleted row copies normally after stale refusals");
            Require(Durable(), "all old-side copy/refusal cases leave Git bytes and both SQLite owners unchanged");
            Console.WriteLine("Native deleted review stale refusal: dismissed/consumed menu replay, collapse/reopen, refresh and synchronous clipboard handoff ABA preserve sentinel, fresh exact copy succeeds.");
            Console.WriteLine("Native deleted review accepted: exact original local old-side deleted row, fixed old number and passive literal clipboard, no file or send authority.");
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
            GitFileDiffEntry Raw(DiffFileGroupViewModel owner) => (GitFileDiffEntry)typeof(DiffFileGroupViewModel)
                .GetProperty("ReviewEntry", hidden)!.GetValue(owner)!;
            Grid[] Rows(DiffFileGroupViewModel owner) => panel.GetVisualDescendants().OfType<Grid>().Where(row =>
                row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible &&
                row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow") is
                    { DataContext: DiffFileGroupViewModel fileOwner } && ReferenceEquals(fileOwner, owner)).ToArray();
            ContextMenu? PressGutter(DiffFileGroupViewModel owner, string number, string marker, string text)
            {
                var row = Rows(owner).Single(r => r.DataContext is DiffLine line &&
                    line.Number == number && line.Marker == marker && line.Source == text);
                var gutter = row.Children.OfType<TextBlock>().Single(block => Grid.GetColumn(block) == 1);
                gutter.BringIntoView(); Pump(100);
                var point = Center(gutter, host);
                WaitFor(() => host.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(gutter, hit) || gutter.IsVisualAncestorOf(hit)), "physical gutter owns exact original source row");
                host.MouseMove(point); host.MouseDown(point, MouseButton.Right); host.MouseUp(point, MouseButton.Right);
                Pump(300);
                return host.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen && (Item(candidate, "CopyDiffLineReview") is not null ||
                        Item(candidate, "CopyDeletedDiffReview") is not null));
            }
            MenuItem OpenDeleted(DiffFileGroupViewModel owner) =>
                Item(PressGutter(owner, "25", "-", "line 25")!, "CopyDeletedDiffReview")!;
            static MenuItem? Item(ContextMenu menu, string name) => menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == name);
            Window OpenDialog(MenuItem menuAction)
            {
                Require(menuAction is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }, "exact deleted-line menu action is available");
                var popup = TopLevel.GetTopLevel(menuAction)!;
                var point = menuAction.TranslatePoint(new Point(menuAction.Bounds.Width / 2, menuAction.Bounds.Height / 2), popup)!.Value;
                WaitFor(() => popup.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(menuAction, hit) || menuAction.IsVisualAncestorOf(hit)), "physical popup pointer owns exact deleted-line menu item");
                popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
                WaitFor(() => host.OwnedWindows.Any(owned => owned.IsVisible), "physical deleted-line menu choice opens original owned note modal");
                return host.OwnedWindows.Single(owned => owned.IsVisible);
            }
            static bool HasFixedLabel(Window dialog) =>
                dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Name == "DiffReviewLineLabel" &&
                    text.IsEffectivelyVisible && (text.Text == "Before L25 (deleted)" || text.Text == "变更前 L25（已删除）")) &&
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
            static string Expected() => $"```text\n{path} old L25\n{noteText}\n```\n\n```diff\n-line 25\n```";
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
