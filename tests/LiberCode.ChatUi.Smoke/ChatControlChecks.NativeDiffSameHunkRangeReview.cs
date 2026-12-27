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
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffSameHunkRangeReview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string noteText = "Check these visible lines.";
        var fixture = Directory.CreateTempSubdirectory("libercode-same-hunk-review-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        var root = fixture.CreateSubdirectory("project").FullName;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(root, ".git", "no-hooks"));
            Git("config", "diff.context", "2");
            var directory = Directory.CreateDirectory(Path.Combine(root, "src"));
            var path = Path.Combine(directory.FullName, "app.ts");
            var old = Enumerable.Range(1, 44).Select(i => $"line {i}").ToArray();
            old[0] = "one"; old[1] = "three"; old[2] = "four";
            old[19] = "twenty"; old[20] = "twenty-two";
            File.WriteAllText(path, string.Join('\n', old) + "\n");
            Git("add", "--", "src/app.ts"); Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(root, ".git", "index"));
            var current = old.ToList();
            current.Insert(1, "two");
            current.Insert(21, "twenty-one");
            current[41] = new string('x', 1300);
            var bytes = string.Join('\n', current) + "\n";
            File.WriteAllText(path, bytes);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            Require(patch.Contains("@@ -1,3 +1,4 @@", StringComparison.Ordinal) &&
                patch.Contains("+twenty-one\n", StringComparison.Ordinal),
                "real disposable Git emits the exact first frozen hunk and separated added line 22");

            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "state.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:review-range", root);
            var thread = store.CreateThread("review-range", "Fixture", "Review range", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var copies = new List<string>();
            var panel = new RightPanelTabs
            {
                DataContext = vm,
                InspectorClipboardWriter = text => { copies.Add(text); return Task.FromResult(true); }
            };
            var host = window = new Window { Width = 850, Height = 710, Content = panel, DataContext = vm };
            host.Show(); host.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => !vm.IsDiffLoading && vm.IsDiffTab && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles[0].Lines.Any(line => line.Marker == "+" && line.Number == "22" && line.Source == "twenty-one"),
                "actual local Changes owns the three separated patch hunks");
            var file = vm.InspectorDiffFiles.Single();
            if (!file.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(file);
            Wait(() => Rows().Any(row => row.DataContext is DiffLine { Marker: " ", Number: "1", Source: "one" }) &&
                Rows().Any(row => row.DataContext is DiffLine { Marker: " ", Number: "3", Source: "three" }),
                "true original first-hunk context and addition are mounted");

            // Existing non-ranged action at the terminal endpoint (new line 1).
            var single = OpenMenu("1", " ", "one");
            var singleAction = Item(single, "CopyDiffLineReview");
            Require(singleAction is { IsEffectivelyEnabled: true }, "existing single-line review is present on the mounted original row");
            var singleDialog = OpenDialog(singleAction!);
            FillNote(singleDialog);
            Submit(singleDialog);
            Wait(() => !singleDialog.IsVisible && copies.Count == 1, "single-line review still copies from the exact endpoint");
            Require(copies[0] == "```text\nsrc/app.ts L1\n" + noteText +
                "\n```\n\n```ts\none\n```" && Durable(), "native non-ranged endpoint stays exact");
            Console.WriteLine("Native diff range preflight: real separated Git hunks, mounted original right-side row and existing single-line clipboard.");

            var menu = OpenMenu("3", " ", "three");
            var rangeAction = Item(menu, "CopyDiffRangeReview");
            Require(rangeAction is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true },
                "native diff range red: original same-hunk right-side row lacks explicit range review copy action");
            // Direct production parser receives the exact frozen two-hunk
            // patch; no guessed gaps or new file reads. Old only reaches the
            // missing-menu red before these new receipt checks.
            const string frozen = "diff --git a/src/app.ts b/src/app.ts\n--- a/src/app.ts\n+++ b/src/app.ts\n" +
                "@@ -1,3 +1,4 @@\n one\n+two\n three\n four\n@@ -20,2 +21,3 @@\n twenty\n+twenty-one\n twenty-two\n";
            var parser = typeof(GitWorkspaceService).GetMethod("ParseMultiFileUnifiedDiff", BindingFlags.Static | BindingFlags.NonPublic)!;
            var receipt = typeof(GitFileDiffEntry).GetProperty("ReviewHunks")!;
            object[] ParseHunks(string source)
            {
                var result = new List<GitFileDiffEntry>();
                parser.Invoke(null, [source, result]);
                return ((System.Collections.IEnumerable)receipt.GetValue(result.Single())!).Cast<object>().ToArray();
            }
            var frozenHunks = ParseHunks(frozen);
            int ReadBound(object hunk, string name) => (int)hunk.GetType().GetProperty(name)!.GetValue(hunk)!;
            Require(frozenHunks.Length == 2 &&
                frozenHunks.Select(hunk => (ReadBound(hunk, "FirstRow"), ReadBound(hunk, "RowCount"))).SequenceEqual([(0, 4), (4, 3)]) &&
                ParseHunks(frozen.Replace("@@ -20,2 +21,3 @@", "@@ -20,3 +21,3 @@", StringComparison.Ordinal)).Length == 0 &&
                ParseHunks(frozen.Replace(" twenty-two\n", "", StringComparison.Ordinal)).Length == 0 &&
                ParseHunks(frozen.Replace("@@ -1,3 +1,4 @@", "@@ -invalid +1,4 @@", StringComparison.Ordinal)).Length == 0,
                "real parser retains exact complete original hunk bounds and refuses invalid or clipped headers");
            var liveHunks = ((System.Collections.IEnumerable)receipt.GetValue(typeof(DiffFileGroupViewModel).GetProperty("ReviewEntry", hidden)!.GetValue(file))!).Cast<object>().ToArray();
            Require(liveHunks.Length == 3, "actual live adapter supplies complete original hunk receipts, not inferred gaps");
            var dialog = OpenDialog(rangeAction!);
            var routedReplays = 0;
            void ObserveReplay(object? _, RoutedEventArgs __) => routedReplays++;
            rangeAction!.Click += ObserveReplay;
            try { rangeAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump(70); }
            finally { rangeAction.Click -= ObserveReplay; }
            Require(routedReplays == 1 && host.OwnedWindows.Count(owned => owned.IsVisible) == 1 &&
                ReferenceEquals(host.OwnedWindows.Single(owned => owned.IsVisible), dialog) && copies.Count == 1,
                "actual retained menu item's routed replay cannot open a second modal or copy");
            Require(Field(dialog, "ReviewStartLine").Text == "3" && Field(dialog, "ReviewEndLine").Text == "3" &&
                dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "L1–L4"),
                "range dialog is initialized to actual clicked row and displays exact original first hunk limits");
            FillNote(dialog);
            Fill(dialog, "2", "22");
            Submit(dialog);
            Wait(() => dialog.IsVisible && Status(dialog).Length > 0, "cross-hunk frozen endpoints are explicitly refused");
            Require(copies.Count == 1 && Durable(), "cross-hunk refusal is neither a partial copy nor another write");
            Fill(dialog, "3", "1");
            Submit(dialog);
            Wait(() => !dialog.IsVisible && copies.Count == 2, "reverse input normalizes to the exact complete visible right-side source range");
            Require(copies[1] == "```text\nsrc/app.ts L1 to L3\n" + noteText + "\n```\n\n```ts\none\ntwo\nthree\n```" &&
                Durable(), "clipboard has literal source and normalized L1-L3, no diff marker or unrelated route");
            Console.WriteLine("Native diff range vectors: exact reverse L3→L1 yields L1–L3, cross-hunk L2→L22 refuses, single endpoint L1 unchanged.");

            // Actual active projection, not manufactured lines: deleted and
            // clipped inputs must never acquire a new range receipt.
            var capture = typeof(MainWindowViewModel).GetMethod("CaptureDiffRangeReview", hidden)!;
            var removed = file.Lines.Single(line => line.Marker == "-" && line.Number == "40");
            var clipped = file.Lines.Single(line => line.Marker == "+" && line.Number == "42");
            Require(clipped.CutNote is not null && capture.Invoke(vm, [file, removed]) is null &&
                capture.Invoke(vm, [file, clipped]) is null, "actual deleted and clipped rows cannot obtain range ownership");

            dialog = OpenDialog(Item(OpenMenu("3", " ", "three"), "CopyDiffRangeReview")!);
            FillNote(dialog); Fill(dialog, "1", "3");
            vm.ToggleDiffFileExpandedCommand.Execute(file);
            vm.ToggleDiffFileExpandedCommand.Execute(file);
            Wait(() => file.IsExpanded && Rows().Any(row => row.DataContext is DiffLine { Number: "3", Marker: " " }),
                "actual same file collapse/reopen restores the original logical row");
            Submit(dialog);
            Wait(() => dialog.IsVisible && Status(dialog).Length > 0, "old visual range receipt is retired after collapse/reopen");
            Require(copies.Count == 2 && Durable(), "retired dialog never claims another clipboard or touches local Git/drafts");
            dialog.Close(); Pump(70);

            dialog = OpenDialog(Item(OpenMenu("3", " ", "three"), "CopyDiffRangeReview")!);
            FillNote(dialog); Fill(dialog, "1", "3");
            vm.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1, "new exact read supersedes old projection");
            Submit(dialog);
            Wait(() => dialog.IsVisible && Status(dialog).Length > 0, "old range receipt refuses immediately after refresh");
            Require(copies.Count == 2 && Durable(), "refresh and retired modal cannot copy old source");
            dialog.Close(); Pump(70);

            dialog = OpenDialog(Item(OpenMenu("3", " ", "three"), "CopyDiffRangeReview")!);
            FillNote(dialog); Fill(dialog, "1", "3");
            Submit(dialog);
            Wait(() => !dialog.IsVisible && copies.Count == 3, "fresh forward range remains usable");
            Require(copies[2] == copies[1] && Durable(), "fresh identical physical action gives exact same literal range");
            // Real Headless platform clipboard in addition to the guarded
            // writer sink. Starting observers are intentionally synchronous.
            panel.InspectorClipboardWriter = null;
            var clipboard = host.Clipboard ?? throw new InvalidOperationException("Missing Headless clipboard.");
            const string sentinel = "same-hunk range clipboard sentinel";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            dialog = OpenDialog(Item(OpenMenu("3", " ", "three"), "CopyDiffRangeReview")!);
            FillNote(dialog); Fill(dialog, "1", "3");
            var observerType = typeof(RightPanelTabs).Assembly.GetType("LiberCode.Controls.WindowClipboardWrites")!;
            var writesObserver = (ClipboardWriteObserver)observerType.GetMethod("For", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, [host])!;
            var starts = 0;
            var collapsedAtHandoff = false;
            var restoredAtHandoff = false;
            void RetireAtHandoff()
            {
                starts++;
                var mounted = vm.InspectorDiffFiles.Single();
                vm.ToggleDiffFileExpandedCommand.Execute(mounted);
                collapsedAtHandoff = !mounted.IsExpanded;
                vm.ToggleDiffFileExpandedCommand.Execute(mounted);
                restoredAtHandoff = mounted.IsExpanded && ReferenceEquals(vm.InspectorDiffFiles.Single(), mounted);
            }
            writesObserver.Starting += RetireAtHandoff;
            try { Submit(dialog); }
            finally { writesObserver.Starting -= RetireAtHandoff; }
            Wait(() => dialog.IsVisible && Status(dialog).Length > 0, "actual synchronous clipboard Starting owner ABA rejects before handoff");
            Require(starts == 1 && collapsedAtHandoff && restoredAtHandoff && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel &&
                copies.Count == 3 && Durable(), "retired range cannot change real Headless clipboard or sink after Starting");
            dialog.Close(); Pump(70);
            dialog = OpenDialog(Item(OpenMenu("3", " ", "three"), "CopyDiffRangeReview")!);
            FillNote(dialog); Fill(dialog, "1", "3");
            Submit(dialog);
            Wait(() => !dialog.IsVisible && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == copies[1],
                "fresh physical range copies the same exact source to the platform Headless clipboard");
            Require(copies.Count == 3 && Durable(), "actual clipboard handoff remains separate from prior injected sink and durable state");
            Console.WriteLine("Native diff range handoff: replay refused, synchronous Starting owner ABA leaves Headless sentinel; fresh platform clipboard exact.");
            Console.WriteLine("Native diff same-hunk range accepted: actual right-side copy, reverse normalization, cross-hunk/deleted/clipped/retired refusal, fresh range and durable Git/SQLite unchanged.");

            bool Durable()
            {
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "state.db"));
                return Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                    index.SequenceEqual(File.ReadAllBytes(Path.Combine(root, ".git", "index"))) &&
                    File.ReadAllText(path) == bytes && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && string.IsNullOrEmpty(observer.ReadComposerDraft(thread.ThreadId));
            }
            Grid[] Rows() => panel.GetVisualDescendants().OfType<Grid>().Where(row =>
                row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible).ToArray();
            ContextMenu OpenMenu(string number, string marker, string source)
            {
                var row = Rows().Single(r => r.DataContext is DiffLine line &&
                    line.Number == number && line.Marker == marker && line.Source == source);
                var gutter = row.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 1);
                gutter.BringIntoView(); Pump(100);
                var point = Center(gutter, host);
                Require(host.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(gutter, hit) || gutter.IsVisualAncestorOf(hit)), "physical gutter hit owns the exact original source row");
                host.MouseMove(point); host.MouseDown(point, MouseButton.Right); host.MouseUp(point, MouseButton.Right);
                ContextMenu? found = null;
                Wait(() => (found = host.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen &&
                        Item(candidate, "CopyDiffLineReview") is { IsEffectivelyVisible: true, Bounds.Width: > 0 })) is not null,
                    "actual mounted line review context menu opens");
                Pump(80);
                return found!;
            }
            static MenuItem? Item(ContextMenu menu, string name) => menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == name);
            Window OpenDialog(MenuItem action)
            {
                var popup = TopLevel.GetTopLevel(action)!;
                var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
                Wait(() => host.OwnedWindows.Any(owned => owned.IsVisible), "physical menu choice opens original review dialog");
                return host.OwnedWindows.Single(owned => owned.IsVisible);
            }
            static TextBox Field(Window dialog, string name) => dialog.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == name);
            static void FillNote(Window dialog)
            {
                var note = Field(dialog, "FileReviewNote");
                Require(note.Focus(), "actual review note focuses");
                dialog.KeyTextInput(noteText); Pump(60);
                Require(note.Text == noteText, "physical typing preserves literal review note");
            }
            static void Fill(Window dialog, string first, string last)
            {
                foreach (var (name, text) in new[] { ("ReviewStartLine", first), ("ReviewEndLine", last) })
                {
                    var field = Field(dialog, name);
                    Require(field.IsEffectivelyVisible && field.Focus(), "actual visible range input focuses");
                    field.SelectAll();
                    dialog.KeyTextInput(text); Pump(30);
                    Require(field.Text == text, "physical input sets exact typed range endpoint");
                }
            }
            static string Status(Window dialog) => dialog.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "FileReviewStatus").Text ?? "";
            static void Submit(Window dialog)
            {
                var button = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ConfirmFileReviewCopy");
                Wait(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    dialog.InputHitTest(Center(button, dialog)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "physical copy confirmation is exact mounted button");
                Click(dialog, button);
            }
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
