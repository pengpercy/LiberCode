using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffEofNewline()
    {
        // Frozen apps/mobile/src/features/review/reviewModel.test.ts:101.
        // Use exact captured synthetic same-text old+new flags and real Git
        // for the visible changed-text, newline-only and context contrasts.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "diff-eof", draft = "Independent unsent draft", header =
            "diff --git a/a.ts b/a.ts\n--- a/a.ts\n+++ b/a.ts\n";
        const string mark = "\\ No newline at end of file\n";
        const string frozen = header + "@@ -1 +1 @@\n-value\n" + mark + "+value\n" + mark;
        const string clippedPath = "clipped-eof.ts";
        var longSource = new string('x', 1300);
        var fixture = Directory.CreateTempSubdirectory("lc-diff-eof-");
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
            var before = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.ts"] = "value", ["old.ts"] = "value", ["new.ts"] = "value\n",
                ["context.ts"] = "before\nlast", ["control.ts"] = "first\n", ["whitespace.ts"] = "value ", [clippedPath] = "first\n"
            };
            var after = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.ts"] = "new value", ["old.ts"] = "value\n", ["new.ts"] = "value",
                ["context.ts"] = "after\nlast", ["control.ts"] = "\\ No newline at end of file\n", ["whitespace.ts"] = "value", [clippedPath] = longSource
            };
            foreach (var item in before) File.WriteAllText(Path.Combine(root, item.Key), item.Value);
            Git("add", "--", "a.ts", "old.ts", "new.ts", "context.ts", "control.ts", "whitespace.ts", clippedPath);
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD").TrimEnd('\r', '\n');
            var index = File.ReadAllBytes(Path.Combine(root, ".git", "index"));
            foreach (var item in after) File.WriteAllText(Path.Combine(root, item.Key), item.Value);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            Require(patch.Contains("-value\n" + mark + "+new value\n" + mark, StringComparison.Ordinal) &&
                patch.Contains("-value\n" + mark + "+value\n", StringComparison.Ordinal) &&
                patch.Contains("-value\n+value\n" + mark, StringComparison.Ordinal) &&
                patch.Contains(" last\n" + mark, StringComparison.Ordinal) &&
                patch.Contains("+\\ No newline at end of file\n", StringComparison.Ordinal) &&
                Git("diff", "--no-ext-diff", "HEAD", "--", "whitespace.ts").Contains(
                    "-value \n" + mark + "+value\n" + mark, StringComparison.Ordinal) &&
                Git("diff", "--no-ext-diff", "HEAD", "--", clippedPath).Contains(
                    "-first\n+" + longSource + "\n" + mark, StringComparison.Ordinal),
                "real local Git produces exact both-side, old-only, new-only, context, literal marker, tracked whitespace-only and clipped EOF data");

            var db = Path.Combine(fixture.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "EOF review", Selection);
            var peer = store.CreateThread(project, "Fixture", "Peer", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            store.WriteComposerDraft(peer.ThreadId, "peer draft");
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            var host = window = new Window { Width = 1000, Height = 880, Content = panel, DataContext = vm };
            host.Show(); host.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => !vm.IsDiffLoading && vm.IsDiffTab && vm.InspectorDiffFiles.Count == 7,
                "actual owned Changes loads all independent local tracked file diffs");
            var file = Mount("a.ts", "-1:value", "+1:new value");
            Require(file.AddedLabel == "+1" && file.RemovedLabel == "-1" && Durable(),
                "actual original native rows preserve exact source line count and durable fixture");
            var parsed = UnifiedDiffParser.Parse(frozen);
            var snapshot = GitReviewSnapshot.Capture("fixture-eof", frozen);
            var grouped = ParseGrouped(frozen).Single();
            Require(parsed.Select(row => row.Prefix + row.LineNumber + ":" + row.Content).SequenceEqual(["-1:value", "+1:value"]) &&
                grouped.Lines.Select(row => row.Marker + row.LineNumber + ":" + row.Content).SequenceEqual(["-1:value", "+1:value"]) &&
                grouped.AddedLines == 1 && grouped.RemovedLines == 1 &&
                snapshot.CaptureRow(0, GitReviewSide.Old) is { Line: 1 } oldAnchor && snapshot.Resolve(oldAnchor)?.Content == "value" &&
                snapshot.CaptureRow(1, GitReviewSide.New) is { Line: 1 } newAnchor && snapshot.Resolve(newAnchor)?.Content == "value" &&
                snapshot.CaptureRow(0, GitReviewSide.New) is null && snapshot.CaptureRow(1, GitReviewSide.Old) is null,
                "exact frozen two text rows and unchanged real review coordinates through both existing production parsers");
            Console.WriteLine("Native diff EOF preflight: exact frozen same-value old/new lines and real local Git missing-newline records, two displayed rows, unchanged original anchors/counts and durable state.");
            if (parsed.All(row => FlagsOf(row) == 0) && grouped.Lines.All(row => FlagsOf(row) == 0) &&
                file.Lines.All(row => FlagsOf(row) == 0) && VisibleMarkers(file).Length == 0)
                Console.WriteLine("Native diff EOF old outcome: both observed EOF notices disappear from production parser rows and actual Changes display.");
            Require(parsed.Select(FlagsOf).SequenceEqual([1, 2]) &&
                grouped.Lines.Select(FlagsOf).SequenceEqual([1, 2]) &&
                snapshot.Rows.Select(FlagsOf).SequenceEqual([1, 2]) &&
                file.Lines.Select(FlagsOf).SequenceEqual([1, 2]),
                "native diff EOF red: exact reported old/new EOF sides must be retained by both production parsers and actual mounted file rows");
            WaitFor(() => VisibleMarkers(file).SequenceEqual([1, 2]),
                "actual unified Changes displays two separate passive side-specific marker labels");
            Console.WriteLine("Native diff EOF frozen vector: exact same-text synthetic -value/+value preserves old and new EOF flags, unchanged counts and review anchors; real tracked before/after rows display both markers.");

            FullVersions(file, oldMissing: true, newMissing: true);
            var whitespace = panel.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
                button.Name == "IgnoreDiffWhitespaceToggle" && button.IsEffectivelyVisible);

            file = Mount("old.ts", "-1:value", "+1:value");
            WaitFor(() => VisibleMarkers(file).SequenceEqual([1]), "actual old-only EOF marker");
            Require(file.Lines.Select(FlagsOf).SequenceEqual([1, 0]), "old-only observed marker never moves to next side");
            FullVersions(file, true, false);
            Press(whitespace);
            WaitFor(() => vm.IgnoreDiffWhitespace && Rows(file).Select(row => Key((DiffLine)row.DataContext!)).SequenceEqual(["-1:value", "+1:value"]) &&
                VisibleMarkers(file).SequenceEqual([1]) && file.AddedLabel == "+1" && file.RemovedLabel == "-1",
                "actual ignore-whitespace toggle does not hide a newline-only change");
            Press(whitespace);
            WaitFor(() => !vm.IgnoreDiffWhitespace, "actual raw whitespace mode restored");

            file = Mount("new.ts", "-1:value", "+1:value");
            WaitFor(() => VisibleMarkers(file).SequenceEqual([2]), "actual new-only EOF marker");
            Require(file.Lines.Select(FlagsOf).SequenceEqual([0, 2]), "new-only observed marker never moves to old side");
            FullVersions(file, false, true);

            file = Mount("context.ts", "-1:before", "+1:after", " 2:last");
            WaitFor(() => VisibleMarkers(file).SequenceEqual([3]), "actual shared context row displays one explicit both-side marker");
            Require(file.Lines.Select(FlagsOf).SequenceEqual([0, 0, 3]) && file.AddedLabel == "+1" && file.RemovedLabel == "-1",
                "ending context marker belongs to both sides without adding change rows");
            FullVersions(file, true, true);

            file = Mount("control.ts", "-1:first", "+1:\\ No newline at end of file");
            Require(file.Lines.All(row => FlagsOf(row) == 0) && VisibleMarkers(file).Length == 0,
                "actual literal source spelling is not reinterpreted as patch metadata");
            FullVersions(file, false, false);

            file = Mount("whitespace.ts", "-1:value ", "+1:value");
            WaitFor(() => VisibleMarkers(file).SequenceEqual([1, 2]), "both EOF notices retained before real whitespace-only projection");
            Press(whitespace);
            WaitFor(() => vm.IgnoreDiffWhitespace && Rows(file).Select(row => Key((DiffLine)row.DataContext!)).SequenceEqual([" 1:value"]) &&
                VisibleMarkers(file).SequenceEqual([3]) && file.AddedLabel == "+0" && file.RemovedLabel == "-0",
                "whitespace-only neutral projection keeps both original EOF side flags without change counts");
            Press(whitespace);
            WaitFor(() => !vm.IgnoreDiffWhitespace && VisibleMarkers(file).SequenceEqual([1, 2]),
                "restoring raw projection restores both separate marker rows");

            Console.WriteLine("Native diff EOF physical controls: old-only, new-only, shared context and literal marker source, exact side-by-side bytes and side labels, physical whitespace toggle retains newline-only change and combines both EOF flags for an actual whitespace-only neutral pair.");

            foreach (var malformed in new[]
            {
                header + "@@ -1 +1 @@\n" + mark + "-value\n+value\n",
                header + "@@ -1 +1 @@\n-value\n" + mark + mark + "+value\n",
                header + "@@ -1,2 +1 @@\n-value\n" + mark + "-other\n+value\n",
                header + "@@ -1 +1,2 @@\n-value\n" + mark + "+value\n",
                header + "@@ -1 +1 @@\n-value\n" + mark + "+value\n@@ -2 +2 @@\n-later\n+later\n",
                header + mark + "@@ -1 +1 @@\n-value\n" + mark + "+value\n" + mark,
                "diff --git a/a.ts b/a.ts\n@@ -1 +1 @@\n-value\n" + mark + "+value\n" + mark,
                "diff --git a/a.ts b/a.ts\n--- \"a/a.ts\n+++ b/a.ts\n@@ -1 +1 @@\n-value\n" + mark + "+value\n" + mark,
                "diff --git a/a.ts b/a.ts\n--- a/a\u0001.ts\n+++ b/a.ts\n@@ -1 +1 @@\n-value\n" + mark + "+value\n" + mark,
                header + "@@ -1 +1 @@\n-value\n+\\ No newline at end of file\n"
            })
                Require(UnifiedDiffParser.Parse(malformed).All(row => FlagsOf(row) == 0) &&
                    ParseGrouped(malformed).SelectMany(entry => entry.Lines).All(row => FlagsOf(row) == 0),
                    "malformed, repeated, premature, truncated, later-side and literal marker cases refuse EOF metadata");
            var spaced = frozen.Replace("a/a.ts", "a/a file.ts", StringComparison.Ordinal)
                .Replace("b/a.ts", "b/a file.ts", StringComparison.Ordinal)
                .Replace("--- a/a file.ts\n", "--- a/a file.ts\t\n", StringComparison.Ordinal)
                .Replace("+++ b/a file.ts\n", "+++ b/a file.ts\t\n", StringComparison.Ordinal);
            // The grouped parser's existing path display is independent; do
            // not assign any path authority from this opaque header evidence.
            Require(UnifiedDiffParser.Parse(spaced).Select(FlagsOf).SequenceEqual([1, 2]) &&
                ParseGrouped(spaced).SelectMany(entry => entry.Lines).Select(FlagsOf).SequenceEqual([1, 2]),
                "ordinary Git header delimiter after a filename with spaces preserves exact side evidence");
            Require(UnifiedDiffParser.Parse(frozen, 2).Select(FlagsOf).SequenceEqual([1, 2]) &&
                UnifiedDiffParser.Parse(frozen, 1).Select(FlagsOf).SequenceEqual([0]),
                "display row budget unchanged; exact final marker may mark last admitted row, incomplete file cannot claim EOF");
            var contextEvidence = ParseGrouped(header + "@@ -1,2 +1,2 @@\n-before\n+after\n last\n" + mark).Single();
            Require(GitDiffFullSourceIdentity.Matches(new("before\nlast", "after\nlast"), contextEvidence.Lines, 1, 1) &&
                !GitDiffFullSourceIdentity.Matches(new("before\nother", "after\nother"), contextEvidence.Lines, 1, 1),
                "shared EOF context must match both exact last literals, not only unchanged-text equality");
            Require(GitDiffFullSourceIdentity.Matches(new("value", "value"), grouped.Lines, 1, 1) &&
                !GitDiffFullSourceIdentity.Matches(new("value\n", "value"), grouped.Lines, 1, 1) &&
                !GitDiffFullSourceIdentity.Matches(new("value", "value\n"), grouped.Lines, 1, 1),
                "actual complete review source verifier refuses newline-only stale replacement against observed EOF flags");
            Require(Durable(), "all observed marker, preview and toggle controls leave Git/SQLite unchanged");
            Console.WriteLine("Native diff EOF parser controls: malformed, repeated, premature, truncated and contradictory marker refusals, exact display budget, full-source newline stale refusal and durable Git/SQLite state.");

            // Exact tracked clipped source actually has a reported new EOF.
            // The source, passive marker and full-copy action must never share
            // the same geometry slot, and refreshed rows must not retain them.
            file = Mount(clippedPath, "-1:first", "+1:" + longSource);
            var clipped = Rows(file).Single(row => row.DataContext is DiffLine { Marker: "+" });
            WaitFor(() => VisibleMarkers(file).SequenceEqual([2]) &&
                clipped.Children.OfType<StackPanel>().Any(child => child.Name == "DiffLineCutActions" && child.IsEffectivelyVisible),
                "real clipped EOF row has both passive marker and complete-copy actions");
            var marker = clipped.Children.OfType<TextBlock>().Single(text => text.Name == "DiffMissingNewline");
            var actions = clipped.Children.OfType<StackPanel>().Single(child => child.Name == "DiffLineCutActions");
            Require(clipped.RowDefinitions.Count == 3 && Grid.GetRow(marker) == 1 && Grid.GetRow(actions) == 2 &&
                marker.Bounds.Height > 0 && actions.Bounds.Height > 0 && marker.Bounds.Bottom <= actions.Bounds.Top + .5 &&
                clipped.DataContext is DiffLine { Source: var full, CutNote: not null } && full == longSource,
                "actual source, passive EOF and clipped full-copy occupy separate exact visual slots");
            var copy = actions.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CopyCompleteDiffLine");
            var clipboard = host.Clipboard ?? throw new InvalidOperationException("Missing Headless clipboard");
            clipboard.SetTextAsync("EOF clipping sentinel").GetAwaiter().GetResult();
            Press(copy);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == longSource,
                "physical clipped EOF CopyComplete returns exact original long source, not marker metadata or shortened text");
            WaitFor(() => copy.IsEffectivelyEnabled, "original copy action completes before fixture refresh");
            Require(Durable(), "physical full copy leaves actual Git, source, index and independent drafts unchanged");

            file = RefreshClipped("short");
            var shortened = Rows(file).Single(row => row.DataContext is DiffLine { Marker: "+" });
            WaitFor(() => VisibleMarkers(file).SequenceEqual([2]) && shortened.RowDefinitions.Count == 2 &&
                !shortened.Children.OfType<StackPanel>().Any(child => child.Name == "DiffLineCutActions"),
                "actual refreshed short EOF source retains marker slot but retires cut action");
            file = RefreshClipped("short\n");
            var ordinary = Rows(file).Single(row => row.DataContext is DiffLine { Marker: "+" });
            WaitFor(() => VisibleMarkers(file).Length == 0 && ordinary.RowDefinitions.Count == 0 &&
                !ordinary.Children.OfType<StackPanel>().Any(child => child.Name == "DiffLineCutActions"),
                "actual refreshed LF-terminated ordinary row retires marker slots and returns to implicit original layout");
            Require(Durable(), "new synthetic revisions only, all actual refreshes and prior copy leave index/HEAD/drafts unchanged");
            Console.WriteLine("Native diff EOF clipping: exact tracked long EOF source, separate marker/cut action geometry, physical complete copy, short EOF and ordinary LF refresh retire exact slots.");

            Console.WriteLine("Native diff EOF accepted: exact passive original/new missing-newline evidence and actual native unified and side-by-side labels, no extra rows, source edits, requests or authority.");

            DiffFileGroupViewModel RefreshClipped(string text)
            {
                // Only the disposable fixture writes a deliberate new source
                // version before explicit production refresh.
                var previous = vm.InspectorDiffFiles.Single(row => row.RelativePath == clippedPath);
                var expected = new[] { "-1:first", "+1:" + text.TrimEnd('\n') };
                var expectedFlags = text.EndsWith('\n') ? 0 : 2;
                File.WriteAllText(Path.Combine(root, clippedPath), text);
                after[clippedPath] = text;
                patch = Git("diff", "--no-ext-diff", "HEAD");
                var exactPatch = Git("diff", "--no-ext-diff", "HEAD", "--", clippedPath);
                Require(exactPatch.Contains("-first\n+" + text.TrimEnd('\n') + "\n", StringComparison.Ordinal) &&
                    exactPatch.Contains(mark, StringComparison.Ordinal) == (expectedFlags == 2),
                    "real tracked Git refresh reports exact literal source and corresponding new EOF evidence");
                vm.RefreshDiffFilesCommand.Execute(null);
                WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 7 &&
                    vm.InspectorDiffFiles.SingleOrDefault(row => row.RelativePath == clippedPath) is { } current &&
                    !ReferenceEquals(current, previous) && current.Lines.Select(Key).SequenceEqual(expected) &&
                    current.Lines.Select(FlagsOf).SequenceEqual(new[] { 0, expectedFlags }),
                    "actual refreshed owner has exact literal source and EOF flags, not the previous equal-sized roster");
                return Mount(clippedPath, expected);
            }
            DiffFileGroupViewModel Mount(string path, params string[] expected)
            {
                var current = vm.InspectorDiffFiles.Single(row => row.RelativePath == path);
                foreach (var other in vm.InspectorDiffFiles.Where(row => !ReferenceEquals(row, current) && row.IsExpanded).ToArray())
                    vm.ToggleDiffFileExpandedCommand.Execute(other);
                if (!current.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(current);
                WaitFor(() => Rows(current).Select(row => Key((DiffLine)row.DataContext!)).SequenceEqual(expected),
                    "actual mounted source rows: " + path);
                return current;
            }
            Grid[] Rows(DiffFileGroupViewModel owner) => panel.GetVisualDescendants().OfType<Grid>().Where(row =>
                row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible &&
                row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow") is
                    { DataContext: DiffFileGroupViewModel fileOwner } && ReferenceEquals(fileOwner, owner)).ToArray();
            int[] VisibleMarkers(DiffFileGroupViewModel owner) => Rows(owner)
                .SelectMany(row => row.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.Name == "DiffMissingNewline" && text.IsEffectivelyVisible && text.Bounds.Height > 0)
                    .Select(text =>
                    {
                        var flags = FlagsOf(row.DataContext!);
                        Require(LabelMatches(text.Text, flags), "actual side-specific marker label text and row owner");
                        return flags;
                    })).ToArray();
            void FullVersions(DiffFileGroupViewModel owner, bool oldMissing, bool newMissing)
            {
                var button = panel.GetVisualDescendants().OfType<Button>().Single(candidate =>
                    candidate.Name == "OpenDiffVersionsButton" && candidate.IsEffectivelyVisible &&
                    ReferenceEquals(candidate.DataContext, owner));
                Press(button);
                WaitFor(() => !owner.IsReadingFullVersions && owner.FullVersions is not null &&
                    VersionText("DiffOldVersionText") == before[owner.RelativePath] &&
                    VersionText("DiffNewVersionText") == after[owner.RelativePath],
                    "physical full-source view retains exact original and current raw texts");
                WaitFor(() => VersionMarkers("DiffOldVersionMissingNewline", 1) == oldMissing &&
                    VersionMarkers("DiffNewVersionMissingNewline", 2) == newMissing,
                    "actual side-by-side view shows only corresponding EOF labels");
                Require(!owner.IsFullVersionSourceStale && !owner.IsDiffSourceUnavailable && Durable(),
                    "full-version labels are passive and do not change existing source/owner");
                Press(button);
                WaitFor(() => owner.FullVersions is null, "physical full-source view closes normally");
                string? VersionText(string name) => panel.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(text =>
                    text.Name == name && ReferenceEquals(text.DataContext, owner) && text.IsEffectivelyVisible)?.Text;
                bool VersionMarkers(string name, int side)
                {
                    var visible = panel.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
                        text.Name == name && ReferenceEquals(text.DataContext, owner) && text.IsEffectivelyVisible);
                    if (visible is null || visible.Bounds.Height <= 0) return false;
                    Require(LabelMatches(visible.Text, side), "actual full-source marker belongs to exact side and localized label");
                    return true;
                }
            }
            void Press(Control control)
            {
                control.BringIntoView();
                WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                    control.Bounds is { Width: > 0, Height: > 0 } &&
                    host.InputHitTest(Center(control, host)) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)), "actual native target " + control.Name);
                var point = Center(control, host);
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
            bool Durable() => Git("rev-parse", "HEAD").TrimEnd('\r', '\n') == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(root, ".git", "index"))) &&
                Git("diff", "--no-ext-diff", "HEAD") == patch &&
                after.All(item => File.ReadAllText(Path.Combine(root, item.Key)) == item.Value) &&
                reader.ReadComposerDraft(thread.ThreadId) == draft && reader.ReadComposerDraft(peer.ThreadId) == "peer draft" &&
                reader.GetThread(thread.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                reader.ReadComposerQueue().Count == 0 && vm.ComposerText == draft && vm.ActiveThread?.ThreadId == thread.ThreadId;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        // Read real new metadata via reflection so this exact fixture compiles
        // on the old product, rather than fabricating a compile-error red.
        static int FlagsOf(object line) => line.GetType().GetProperty("MissingNewline")?.GetValue(line) is { } value
            ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        static string Key(DiffLine line) => line.Marker + line.Number + ":" + line.Source;
        static bool LabelMatches(string? text, int flags) => flags switch
        {
            1 => text is "No newline at end of original file" or "原版文件末尾无换行",
            2 => text is "No newline at end of current file" or "当前文件末尾无换行",
            3 => text is "No newline at end of either file" or "两侧文件末尾无换行",
            _ => false
        };
        static List<GitFileDiffEntry> ParseGrouped(string patch)
        {
            var rows = new List<GitFileDiffEntry>();
            typeof(GitWorkspaceService).GetMethod("ParseMultiFileUnifiedDiff", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [patch, rows]);
            return rows;
        }
        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            info.Environment["LC_ALL"] = "C";
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd();
            var errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "disposable local Git fixture: " + errors);
            return output;
        }
    }
}
