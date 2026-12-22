using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectContentSearch(bool checkRegex = false, bool checkComposition = false, bool checkFileCap = false,
        bool checkUnicodeCapitals = false, bool checkLegacy = false, bool checkGitIgnore = false)
    {
        // Frozen workspace Files/Contents case 7a888e5aa4ef2947.
        static Run[] Marks(TextBlock text) => text.Inlines?.OfType<Run>()
            .Where(run => run.Background is not null && run.FontWeight == FontWeight.SemiBold).ToArray() ?? [];
        static string InlineText(TextBlock text) => string.Concat(text.Inlines?.OfType<Run>().Select(run => run.Text) ?? []);
        static string Printed(TextBlock text) => string.IsNullOrEmpty(text.Text) ? InlineText(text) : text.Text;
        var fixture = Directory.CreateTempSubdirectory("libercode-project-contents-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            if (checkGitIgnore)
            {
                RunFixtureGit("init", "-q", "--template=");
                Directory.CreateDirectory(Path.Combine(root, "src"));
                Directory.CreateDirectory(Path.Combine(root, ".git", "info"));
                File.WriteAllText(Path.Combine(root, ".gitignore"), "ignored.txt\ntracked-ignore.txt\n");
                File.WriteAllText(Path.Combine(root, ".git", "info", "exclude"), "info-excluded.txt\n");
                File.WriteAllText(Path.Combine(root, "src", "keep.ts"), "square\nSquare\n");
                File.WriteAllText(Path.Combine(root, "ignored.txt"), "Square\n");
                File.WriteAllText(Path.Combine(root, "info-excluded.txt"), "Square\n");
                File.WriteAllText(Path.Combine(root, "tracked-ignore.txt"), "TrackedWitness\n");
                RunFixtureGit("add", "-f", "--", "tracked-ignore.txt");
            }
            void RunFixtureGit(params string[] args)
            {
                var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root };
                foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
                start.Environment["GIT_TERMINAL_PROMPT"] = "0";
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var result = Task.Run(() => LiberCode.Core.Projects.ProjectMachine.RunProcessAsync(start, null, timeout.Token)).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, "isolated Git fixture initialization succeeds");
            }

            var notes = Path.Combine(root, "notes.md");
            var words = Path.Combine(root, checkUnicodeCapitals ? "words.md" : "words.ts");
            const string unicodeNotes = "Über alles\nÜBER\nCafé au lait\nη οδος εδω\n";
            var unicodeWords = string.Concat(Enumerable.Repeat("Überall\n", 150)) + "Über\n";
            var legacy = Path.Combine(root, "latin1.ts");
            var legacyBytes = System.Text.Encoding.Latin1.GetBytes("café needle\r\ncaféé needle needle\r\n");
            var nulPath = Path.Combine(root, "nul.ts");
            var nulBytes = "plain ASCII\0 needle\r\n"u8.ToArray();
            if (checkLegacy)
            {
                File.WriteAllBytes(legacy, legacyBytes);
                File.WriteAllBytes(nulPath, nulBytes);
                File.WriteAllText(notes, "ordinaryprobe\n");
            }
            else if (checkUnicodeCapitals)
            {
                File.WriteAllText(notes, unicodeNotes);
                File.WriteAllText(words, unicodeWords);
            }
            else
            {
                File.WriteAllText(notes, "needle on its own\n");
                File.WriteAllText(words, "header\nneedle, Needle\n");
                File.WriteAllText(Path.Combine(root, "excluded.md"), "needles éneedle unneedle");
                File.WriteAllText(Path.Combine(root, "needle-filename.txt"), "Filename match only.");
            }
            const string cutoffWord = "edgecutoff";
            const string lateWord = "zLateFixtureNeedle";
            const string longName = "long-line.ts";
            var longPath = Path.Combine(root, longName);
            // The trailing X belongs to the same word and sits just after UTF-16
            // column 4096. The emoji before it distinguishes UTF-16 from scalar
            // and UTF-8 byte offsets for the later genuine hit.
            var longLine = "\U0001F680" + new string('x', 4083) + " " + cutoffWord + "X " +
                new string('y', 431) + " " + lateWord + " valid-right-context " + new string('z', 720);
            if (!checkRegex && !checkComposition && !checkFileCap && !checkUnicodeCapitals && !checkLegacy)
                File.WriteAllText(longPath, "preamble\n" + longLine + "\n");
            const string sourceLine = "call(Foo(bar));";
            var calls = Path.Combine(root, "src", "calls.ts");
            if (checkRegex)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(calls)!);
                File.WriteAllText(calls, sourceLine + "\n");
            }
            if (checkFileCap)
            {
                File.WriteAllText(Path.Combine(root, "a-dense.ts"), string.Concat(Enumerable.Repeat("tagdense\n", 150)));
                File.WriteAllText(Path.Combine(root, "b-exact.ts"), string.Concat(Enumerable.Repeat("tagexact\n", 100)) +
                    string.Concat(Enumerable.Repeat("xtagexact\n", 51)));
                File.WriteAllText(Path.Combine(root, "z-other.ts"), "tagdense\ntagexact\n");
                var firstGroup = Directory.CreateDirectory(Path.Combine(root, "left"));
                var secondGroup = Directory.CreateDirectory(Path.Combine(root, "right"));
                File.WriteAllText(Path.Combine(firstGroup.FullName, "same.ts"), "groupprobe, groupprobe\ngroupprobe\n");
                File.WriteAllText(Path.Combine(secondGroup.FullName, "same.ts"), "header\ngroupprobe\n");
            }
            if (checkComposition)
                foreach (var name in new[] { "c.ts", "b.ts", "a.ts" })
                    File.WriteAllText(Path.Combine(root, name), "計画\n");
            using var database = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            database.WriteSetting("providers.enableUpdateChecks", "false");
            database.WriteSetting("project.location:contents", root);
            var thread = database.CreateThread("contents", "Content fixture", "Search files", Selection);
            var vm = new MainWindowViewModel(database) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
            window.Show();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Files");
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                var expectedFilename = checkLegacy ? "latin1.ts" : checkUnicodeCapitals ? "words.md" : "needle-filename.txt";
                WaitFor(() => Visible<TextBox>("FileTreeSearchField") is not null &&
                    vm.VisibleFileTreeNodes.Any(node => node.RelativePath == expectedFilename),
                    "the native Files page defaults to the mounted filename tree");
                var filename = Visible<TextBox>("FileTreeSearchField")!;
                Enter(filename, checkLegacy ? "latin1" : checkUnicodeCapitals ? "words" : "needle");
                WaitFor(() => vm.VisibleFileTreeNodes.Select(node => node.RelativePath)
                    .SequenceEqual([expectedFilename]), "filename mode still filters paths, not contents");
                var mode = Visible<ToggleButton>("FilesContentSearchModeButton") ??
                    throw new InvalidOperationException("W1029 red: mounted Files must offer explicit workspace Contents search.");
                Require(mode.IsChecked == false, "Contents is explicitly opt-in from the default filename mode");
                Activate(mode);
                WaitFor(() => mode.IsChecked == true && Visible<TextBox>("FilesContentSearchField") is not null &&
                    Visible<TextBox>("FileTreeSearchField") is null, "real Contents action opens its own input and hides filename filter");
                var query = Visible<TextBox>("FilesContentSearchField")!;
                if (checkGitIgnore)
                {
                    var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                    var indexPath = Path.Combine(root, ".git", "index");
                    var indexBefore = File.ReadAllBytes(indexPath);
                    var gitMatchCase = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                    if (gitMatchCase.IsChecked != true) Activate(gitMatchCase);
                    Require(gitMatchCase.IsChecked == true && Visible<ToggleButton>("FilesContentSearchRegex")!.IsChecked == false &&
                        Visible<ToggleButton>("FilesContentSearchWholeWord")!.IsChecked == false,
                        "real Files input uses case-sensitive literal comparison");
                    Enter(query, "Square");
                    WaitFor(() => vm.FileContentSearchQuery == "Square" && work.GetValue(vm) is null &&
                        vm.FileContentSearchResults.Any(row => row.RelativePath == "src/keep.ts"),
                        "settled Files Contents search reaches the authorized frozen fixture result");
                    Require(vm.FileContentSearchResults.Select(row => (row.RelativePath, row.LineNumber))
                            .SequenceEqual([("src/keep.ts", 2)]),
                        "native project Git ignore red: visible Contents excludes both Git ignored paths");
                    WaitFor(() => Snapshot().SequenceEqual(["src/keep.ts:2:0-6"]),
                        "only the exact retained result is mounted");
                    Activate(Buttons().Single());
                    WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile is { LineRange: "2", Column: 1 } active &&
                        active.FullPath == Path.Combine(root, "src", "keep.ts") &&
                        vm.InspectorFileLines.Any(row => row is { Number: 2, IsTarget: true, Text: "Square" }),
                        "the real retained result opens the validated source at line 2 and column 1");
                    var close = inspector.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                        ReferenceEquals(button.Command, vm.CloseFileCommand) && ReferenceEquals(button.CommandParameter, vm.ActiveInspectorFile));
                    Activate(close);
                    WaitFor(() => !vm.IsFileViewerVisible && Visible<TextBox>("FilesContentSearchField") is not null,
                        "closing the preview returns to the Contents input");
                    Enter(Visible<TextBox>("FilesContentSearchField")!, "TrackedWitness");
                    WaitFor(() => vm.FileContentSearchQuery == "TrackedWitness" && work.GetValue(vm) is null &&
                        Snapshot().SequenceEqual(["tracked-ignore.txt:1:0-14"]),
                        "ignored-pattern matching does not hide an already tracked file");
                    Require(File.ReadAllBytes(indexPath).AsSpan().SequenceEqual(indexBefore) && !File.Exists(indexPath + ".lock"),
                        "search has not modified the Git index");
                    return;
                }
                if (checkLegacy)
                {
                    // Frozen WorkspaceSearchIndex.test.ts:525, 0ab9ea76fe7a22c8.
                    var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                    var caseToggle = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                    var wordToggle = Visible<ToggleButton>("FilesContentSearchWholeWord")!;
                    var regexToggle = Visible<ToggleButton>("FilesContentSearchRegex")!;
                    if (caseToggle.IsChecked != true) Activate(caseToggle);
                    Require(caseToggle.IsChecked == true && wordToggle.IsChecked == false && regexToggle.IsChecked == false,
                        "W1120 fixture starts with the frozen case-sensitive literal options.");
                    SearchLegacy("ordinaryprobe");
                    WaitFor(() => Snapshot().SequenceEqual(["notes.md:1:0-13"]),
                        "W1120 preflight: real mounted Contents finds the ordinary UTF-8 probe.");
                    Console.WriteLine("W1120 native preflight: mounted Files found the ordinary UTF-8 probe.");

                    string[] expected = ["latin1.ts:1:5-11", "latin1.ts:2:6-12,13-19"];
                    SearchLegacy("needle");
                    if (vm.FileContentSearchResults.Count == 0 && Snapshot().Length == 0 &&
                        (vm.FileContentSearchStatus is "没有匹配结果" or "No matching results" or "No matching results.") &&
                        caseToggle.IsChecked == true && regexToggle.IsChecked == false && wordToggle.IsChecked == false)
                        Console.WriteLine("W1120 native old outcome: settled project search omitted both legacy CRLF lines.");
                    Require(vm.FileContentSearchResults is [
                            { RelativePath: "latin1.ts", LineNumber: 1, Ranges: [{ Start: 5, End: 11 }] },
                            { RelativePath: "latin1.ts", LineNumber: 2, Ranges: [{ Start: 6, End: 12 }, { Start: 13, End: 19 }] }],
                        "W1120 red: mounted project Contents must return the frozen literal ranges on legacy CRLF bytes.");
                    WaitFor(() => Snapshot().SequenceEqual(expected), "both exact literal rows visibly mount");
                    Activate(wordToggle);
                    Activate(regexToggle);
                    Require(wordToggle.IsChecked == true && regexToggle.IsChecked == true,
                        "real options enable whole-word regex with Match Case still on");
                    WaitFor(() => work.GetValue(vm) is null && Snapshot().SequenceEqual(expected),
                        "whole-word regex re-search mounts the same frozen UTF-16 ranges");
                    Require(vm.FileContentSearchResults.Count == 2 &&
                        vm.FileContentSearchResults.All(row => row.RelativePath == "latin1.ts"),
                        "neither literal nor regex search returns the ASCII needle from the NUL file");
                    var legacyHitRow = Buttons().Single(button => Read(button.DataContext, "LineNumber") is 2);
                    Require(legacyHitRow.GetVisualDescendants().OfType<TextBlock>().Any(text => Printed(text) == "caf�� needle needle"),
                        "the mounted result renders replacement glyphs and unchanged surrounding text");
                    Activate(legacyHitRow);
                    WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile is { LineRange: "2", Column: 7 } selected &&
                        selected.FullPath == legacy &&
                        vm.InspectorFileLines.Any(line => line is { Number: 2, IsTarget: true } && line.Text == "caf�� needle needle"),
                        "the actual project result opens the decoded source at the exact first UTF-16 hit column");
                    Require(!vm.CanStartInspectorTextEdit && File.ReadAllBytes(legacy).AsSpan().SequenceEqual(legacyBytes),
                        "legacy project preview remains read-only and preserves CRLF and invalid bytes");

                    var close = inspector.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                        ReferenceEquals(button.Command, vm.CloseFileCommand) &&
                        ReferenceEquals(button.CommandParameter, vm.ActiveInspectorFile));
                    Activate(close);
                    WaitFor(() => !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 && Visible<TextBox>("FilesContentSearchField") is not null,
                        "closing the project preview returns to the real mounted Contents search");
                    SearchLegacy("needl");
                    SearchLegacy("needle");
                    WaitFor(() => Snapshot().SequenceEqual(expected), "a fresh exact project search mounts the raw-byte receipt");
                    var stale = Buttons().Single(button => Read(button.DataContext, "LineNumber") is 1);
                    var mutated = (byte[])legacyBytes.Clone();
                    mutated[3] = 0xe8;
                    Require(System.Text.Encoding.UTF8.GetString(mutated) == System.Text.Encoding.UTF8.GetString(legacyBytes),
                        "raw file changed but the replacement glyph and offsets are identical");
                    File.WriteAllBytes(legacy, mutated);
                    Require(stale.IsEffectivelyVisible && Snapshot().SequenceEqual(expected) && Buttons().Contains(stale),
                        "the original mounted result is still visible with the previous raw-byte receipt");
                    Activate(stale);
                    WaitFor(() => Visible<TextBlock>("FilesContentSearchStatus")?.Text is
                        "文件已更改，请重新搜索。" or "File changed. Search again.",
                        "the actual stale click renders the file-changed warning rather than trusting identical decoded text");
                    Require(!vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null &&
                        File.ReadAllBytes(legacy).AsSpan().SequenceEqual(mutated) &&
                        File.ReadAllBytes(nulPath).AsSpan().SequenceEqual(nulBytes) &&
                        database.GetThread(thread.ThreadId)!.Turns.Count == 0 && database.ReadComposerQueue().Count == 0,
                        "the stale raw digest cannot open a preview, overwrite source bytes, or trigger a turn");
                    var retry = Visible<Button>("RetryFilesContentSearch");
                    Require(retry is { IsEffectivelyEnabled: true },
                        "native stale Files search retry old red: stale result refusal needs an explicit Retry that keeps the current search");
                    Activate(retry!);
                    WaitFor(() => work.GetValue(vm) is null && Snapshot().SequenceEqual(expected) &&
                        Visible<Button>("RetryFilesContentSearch") is null && !Buttons().Contains(stale),
                        "fresh real search consumes Retry and mounts newly admitted rows, never the stale row");
                    Require(Visible<TextBox>("FilesContentSearchField")?.Text == "needle" && caseToggle.IsChecked == true &&
                        wordToggle.IsChecked == true && regexToggle.IsChecked == true && !vm.IsFileViewerVisible,
                        "explicit retry preserves exact query/options and does not open files automatically");
                    Activate(Buttons().Single(button => Read(button.DataContext, "LineNumber") is 2));
                    WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile is { LineRange: "2", Column: 7 } fresh &&
                        fresh.FullPath == legacy && vm.InspectorFileLines.Any(line =>
                            line is { Number: 2, IsTarget: true, Text: "caf�� needle needle" }),
                        "only a click on the newly verified result opens the fresh source at the original exact UTF-16 range");
                    Require(!vm.CanStartInspectorTextEdit && File.ReadAllBytes(legacy).AsSpan().SequenceEqual(mutated) &&
                        File.ReadAllBytes(nulPath).AsSpan().SequenceEqual(nulBytes) &&
                        database.GetThread(thread.ThreadId)!.Turns.Count == 0 && database.ReadComposerQueue().Count == 0,
                        "retry and fresh read-only navigation have no source or conversation side effect");
                    var freshClose = inspector.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                        ReferenceEquals(button.Command, vm.CloseFileCommand) &&
                        ReferenceEquals(button.CommandParameter, vm.ActiveInspectorFile));
                    Activate(freshClose);
                    WaitFor(() => !vm.IsFileViewerVisible && Visible<TextBox>("FilesContentSearchField") is not null,
                        "fresh preview closes back to Contents");
                    SearchLegacy("needl");
                    SearchLegacy("needle");
                    WaitFor(() => Snapshot().SequenceEqual(expected), "a second mounted scan captures the current file");
                    var staleAgain = Buttons().Single(button => Read(button.DataContext, "LineNumber") is 1);
                    File.WriteAllBytes(legacy, legacyBytes);
                    Activate(staleAgain);
                    WaitFor(() => Visible<Button>("RetryFilesContentSearch") is not null,
                        "the next genuinely stale result exposes its own receipt");
                    SearchLegacy("ordinaryprobe");
                    Require(Visible<Button>("RetryFilesContentSearch") is null &&
                        Snapshot().SequenceEqual(["notes.md:1:0-13"]) && !vm.IsFileViewerVisible,
                        "typing a different exact query retires the stale retry and keeps its ordinary results");
                    Console.WriteLine("W1120 native Files legacy: literal and whole-word regex ranges, read-only navigation, raw-stale refusal and exact scoped retry.");
                    return;

                    void SearchLegacy(string text)
                    {
                        var current = Visible<TextBox>("FilesContentSearchField")!;
                        Enter(current, text);
                        WaitFor(() => current.Text == text && vm.FileContentSearchQuery == text && work.GetValue(vm) is null,
                            "the mounted legacy project query completed: " + text);
                    }
                }
                if (checkUnicodeCapitals)
                {
                    // Frozen WorkspaceSearchIndex.test.ts:456, 7bc37141ae5c4799.
                    var caseToggle = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                    var wordToggle = Visible<ToggleButton>("FilesContentSearchWholeWord")!;
                    var regexToggle = Visible<ToggleButton>("FilesContentSearchRegex")!;
                    Require(caseToggle.IsChecked == false && wordToggle.IsChecked == false && regexToggle.IsChecked == false,
                        "W1119 starts in literal Contents mode, with Match Case and Whole Word off.");
                    var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                    string[] german = ["notes.md:1:0-4", "notes.md:2:0-4"];
                    Search("Über");
                    Require(Rows(notesOnly: true).SequenceEqual(german) &&
                        Snapshot().Where(row => row.StartsWith("notes.md:", StringComparison.Ordinal)).SequenceEqual(german),
                        "W1119 preflight: the mounted native uppercase form finds both frozen German ranges.");
                    Console.WriteLine("W1119 native preflight: mounted Files found the two frozen German ranges for Über.");

                    // Frozen plain search lowers the query and FFF folds ASCII only; lowercase ü must not acquire
                    // uppercase Ü. This contrast comes from buildContentSearchQuery and its plain finder route.
                    Search("über");
                    if (Rows(notesOnly: true).SequenceEqual(german) && Snapshot().Contains(german[0]))
                        Console.WriteLine("W1119 native old outcome: lowercase über incorrectly matches the mounted uppercase notes.");
                    Require(vm.FileContentSearchResults.Count == 0 && Snapshot().Length == 0 &&
                        vm.FileContentSearchStatus is "没有匹配结果" or "No matching results" or "No matching results.",
                        "W1119 red: lowercase über must not acquire uppercase Ü in literal Contents with Match Case off.");

                    Search("ÜBER");
                    Require(Rows(notesOnly: true).SequenceEqual(german),
                        "the uppercase spelling finds the identical frozen German ranges");
                    Search("CAFÉ");
                    Require(Rows().SequenceEqual(["notes.md:3:0-4"]),
                        "typed accented capitals match the frozen mixed-case source");
                    Search("ΟΔΟΣ");
                    Require(Rows().SequenceEqual(["notes.md:4:2-6"]),
                        "uppercase Greek reaches the final sigma at the frozen UTF-16 range");

                    Activate(wordToggle);
                    Require(wordToggle.IsChecked == true, "the mounted Whole Word toggle is on");
                    Search("Über");
                    Require(Rows().SequenceEqual(["notes.md:1:0-4", "notes.md:2:0-4", "words.md:151:0-4"]),
                        "the real whole word after 150 longer words retains its frozen line and range");
                    Activate(wordToggle);
                    Require(wordToggle.IsChecked == false, "restore frozen literal options for Greek result navigation");
                    var extended = Path.Combine(root, "extended.md");
                    const string extendedText = "İ!\ni\u0307!\ni!\nÜber²\nÜber\u20dd\n";
                    File.WriteAllText(extended, extendedText);
                    Search("İ");
                    Require(Rows().SequenceEqual(["extended.md:1:0-1", "extended.md:2:0-2"]),
                        "dotted uppercase I finds its literal and decomposed lowercase forms at their actual UTF-16 widths");
                    Search("i\u0307");
                    Require(Rows().SequenceEqual(["extended.md:2:0-2"]),
                        "a lowercase combining sequence does not match back to the uppercase scalar");
                    Activate(wordToggle);
                    Require(wordToggle.IsChecked == true, "confirm whole-word mode for the Unicode boundary check");
                    Search("Über");
                    Require(Rows().SequenceEqual(["notes.md:1:0-4", "notes.md:2:0-4", "words.md:151:0-4"]),
                        "Unicode numbers and enclosing marks keep their preceding spelling inside a word");
                    Activate(wordToggle);
                    Require(wordToggle.IsChecked == false, "restore literal search options before opening the Greek row");
                    Search("ΟΔΟΣ");
                    WaitFor(() => Snapshot().SequenceEqual(["notes.md:4:2-6"]),
                        "the Greek result mounts at the frozen UTF-16 rather than UTF-8 offsets");
                    var result = Buttons().Single();
                    Require(result.GetVisualDescendants().OfType<TextBlock>().Any(text => Printed(text) == "η οδος εδω"),
                        "actual result renders the exact Greek line");
                    Activate(result);
                    WaitFor(() => vm.ActiveInspectorFile is { LineRange: "4", Column: 3 } active &&
                        active.FullPath == notes && vm.IsFileViewerVisible &&
                        vm.InspectorFileLines.Any(line => line is { Number: 4, IsTarget: true } && line.Text == "η οδος εδω"),
                        "the real result opens line four at one-based UTF-16 column three, not its UTF-8 byte column");
                    Require(File.ReadAllText(notes) == unicodeNotes && File.ReadAllText(words) == unicodeWords &&
                        database.GetThread(thread.ThreadId)!.Turns.Count == 0 && database.ReadComposerQueue().Count == 0,
                        "search and navigation preserve fixture sources and do not dispatch a conversation turn");
                    Console.WriteLine("W1119 native Files Unicode capitals: frozen literal ranges, lowercase contrast, whole-word tail, UTF-16 navigation.");
                    return;

                    string[] Rows(bool notesOnly = false) => vm.FileContentSearchResults
                        .Where(row => !notesOnly || row.RelativePath == "notes.md")
                        .Select(row => $"{row.RelativePath}:{row.LineNumber}:{string.Join(',', row.Ranges.Select(range => $"{range.Start}-{range.End}"))}")
                        .ToArray();

                    void Search(string text)
                    {
                        Enter(query, text);
                        WaitFor(() => query.Text == text && vm.FileContentSearchQuery == text && work.GetValue(vm) is null,
                            "the exact native Contents query completed: " + text);
                    }
                }
                if (checkFileCap)
                {
                    var capWholeWord = Visible<ToggleButton>("FilesContentSearchWholeWord")!;
                    if (capWholeWord.IsChecked != true) Activate(capWholeWord);
                    Require(capWholeWord.IsChecked == true, "the real Contents query uses the whole-word selector");
                    Enter(query, "absentprobe");
                    WaitFor(() => query.Text == "absentprobe" &&
                        Visible<TextBlock>("FilesContentSearchStatus")?.Text is "没有匹配结果" or "No matching results" or "No matching results.",
                        "the real no-match query has settled before testing the empty summary");
                    Require(Visible<TextBlock>("FilesContentSearchSummary") is null && vm.FileContentSearchResults.Count == 0,
                        "no stale summary is shown for a completed empty query");
                    Enter(query, "groupprobe");
                    WaitFor(() => Snapshot().SequenceEqual(["left/same.ts:1:0-10,12-22",
                        "left/same.ts:2:0-10", "right/same.ts:2:0-10"]) && Buttons().Length == 3,
                        "the physical query returns ordered rows from two different files sharing a basename");
                    var accessibleGroupResults = Buttons().Where(button =>
                        Read(button.DataContext, "RelativePath") is "left/same.ts").ToArray();
                    Require(accessibleGroupResults.Length == 2 &&
                        accessibleGroupResults.Select(button => Read(button.DataContext, "LineNumber")).SequenceEqual(new object[] { 1, 2 }),
                        "two real actionable buttons in the same path report different actual line numbers");
                    var names = accessibleGroupResults.Select(button =>
                        ControlAutomationPeer.CreatePeerForElement(button)?.GetName()).ToArray();
                    Require(names.SequenceEqual(new[] { "left/same.ts，第 1 行",
                            "left/same.ts，第 2 行" }) ||
                        names.SequenceEqual(new[] { "left/same.ts, line 1", "left/same.ts, line 2" }),
                        "native file result line automation old red: two results from one file need distinct visible-line names");
                    var resultsBeforeFind = vm.FileContentSearchResults;
                    var sourceBeforeFind = vm.ActiveInspectorFile;
                    var threadBeforeFind = vm.ActiveThread?.ThreadId;
                    Require(capWholeWord.Focus() && capWholeWord.IsFocused && !query.IsFocused &&
                        query.IsEffectivelyVisible && Visible<TextBox>("FileTreeSearchField") is null,
                        "Find starts on a real Files toggle with the current Contents field visible and the filename field hidden");
                    var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.F, primary, PhysicalKey.F, "f");
                    window.KeyRelease(Key.F, primary, PhysicalKey.F, "f");
                    Pump(100);
                    Require(query.IsFocused,
                        "native Files Contents Find focus old red: primary+F must focus the visible owned Contents query");
                    Require(vm.IsFileContentSearchMode && query.Text == "groupprobe" && !vm.IsThreadFindOpen &&
                        ReferenceEquals(resultsBeforeFind, vm.FileContentSearchResults) &&
                        sourceBeforeFind == vm.ActiveInspectorFile && threadBeforeFind == vm.ActiveThread?.ThreadId,
                        "focus alone keeps the same query, result list, source, thread and search mode");
                    WaitFor(() => Headers().Length == 2,
                        "native project content group headers red: each exact file path has a mounted returned-row count");
                    var headers = Headers();
                    Require(HeadingCounts("left/same.ts", 2, "right/same.ts", 1) &&
                        headers.All(header => !header.IsHitTestVisible),
                        "headings distinguish directories, count matching lines not highlight spans, and are never selectable results");
                    Require(Buttons().Select(button => button.CommandParameter)
                        .SequenceEqual(vm.FileContentSearchResults, ReferenceEqualityComparer.Instance),
                        "group headers do not replace or reorder any raw navigation result");
                    WaitFor(() => Summary("3", 2),
                        "native project content summary red: mounted total reports three matching lines across two exact paths");
                    Enter(query, "tagdense");
                    WaitFor(() => vm.FileContentSearchResults.Any(row => row.RelativePath == "z-other.ts" && row.LineNumber == 1) &&
                        Buttons().Any(button => Read(button.DataContext, "RelativePath") is "z-other.ts"),
                        "the other file produced its actual mounted dense-case result after the search settled");
                    Console.WriteLine("W1116 native preflight: real Files search finds a dense file and an independent file.");
                    var dense = vm.FileContentSearchResults.Where(row => row.RelativePath == "a-dense.ts").ToArray();
                    if (dense.Length == 150 && vm.FileContentSearchResults.Count == 151)
                        Console.WriteLine("W1116 native old outcome: the mounted dense file returns all 150 matching rows.");
                    var notice = Visible<TextBlock>("FilesContentSearchStatus")?.Text ?? "";
                    bool Partial(string status) => status == "仅显示部分搜索结果" ||
                        status.Contains("partial", StringComparison.OrdinalIgnoreCase);
                    Require(dense.Select(row => row.LineNumber).SequenceEqual(Enumerable.Range(1, 100)) &&
                        vm.FileContentSearchResults.Count == 101 && Partial(notice),
                        "W1116 red: a dense file yields only its first hundred matching rows, with the sibling and partial notice.");
                    WaitFor(() => HeadingCounts("a-dense.ts", 100, "z-other.ts", 1),
                        "the same mounted headings report returned rows only without hiding the partial-result notice");
                    WaitFor(() => Summary("101+", 2),
                        "only the truncated result is reported as a lower bound across the two displayed files");
                    Enter(query, "tagexact");
                    WaitFor(() => vm.FileContentSearchResults.Any(row => row.RelativePath == "z-other.ts" && row.LineNumber == 2) &&
                        Buttons().Any(button => Read(button.DataContext, "RelativePath") is "z-other.ts" &&
                            Read(button.DataContext, "LineNumber") is 2),
                         "the exact-count query settles and mounts the other file at the next line");
                    WaitFor(() => Summary("101", 2),
                        "the exact same-size response is displayed without a lower-bound marker");
                    var exact = vm.FileContentSearchResults.Where(row => row.RelativePath == "b-exact.ts").ToArray();

                    bool Summary(string count, int files) => Visible<TextBlock>("FilesContentSearchSummary")?.Text is { } text &&
                        (text == $"结果：{count} 条 · 已显示文件：{files} 个" || text == $"Results: {count} · Files shown: {files}");
                    Require(exact.Select(row => row.LineNumber).SequenceEqual(Enumerable.Range(1, 100)) &&
                        vm.FileContentSearchResults.Count == 101 && vm.FileContentSearchStatus == "",
                        "one hundred whole-word rows with fifty-one lookalikes do not indicate a truncated result");
                    Activate(Buttons().Single(button => Read(button.DataContext, "RelativePath") is "z-other.ts"));
                    WaitFor(() => vm.ActiveInspectorFile is { LineRange: "2", Column: 1 } selected &&
                        selected.FullPath == Path.Combine(root, "z-other.ts"),
                        "the actual independent result opens its verified local line and column");
                    Console.WriteLine("W1116 native Files search: returned rows per exact file, dense-file cap, exact-count completeness and sibling navigation passed.");
                    return;

                    TextBlock[] Headers() => inspector.GetVisualDescendants().OfType<TextBlock>()
                        .Where(header => header.Name == "FilesContentSearchGroupHeader" && header.IsEffectivelyVisible &&
                            header.Bounds.Width > 0).ToArray();

                    bool HeadingCounts(string left, int leftCount, string right, int rightCount)
                    {
                        var labels = Headers().Select(header => header.Text).ToArray();
                        return labels.SequenceEqual([$"{left} · 已返回 {leftCount} 条结果", $"{right} · 已返回 {rightCount} 条结果"]) ||
                            labels.SequenceEqual([$"{left} · {leftCount} returned results", $"{right} · {rightCount} returned results"]);
                    }
                }
                if (checkComposition)
                {
                    // Frozen ProjectContentSearchDialog.composition.browser.test.tsx:54–76.
                    Enter(query, "計画");
                    WaitFor(() => query.IsFocused && Snapshot().SequenceEqual(["a.ts:1:0-2", "b.ts:1:0-2", "c.ts:1:0-2"]),
                        "the native project content input owns focus and exposes the three matching results in frozen order");
                    var request = typeof(MainWindowViewModel).GetField("_inspectorOpenFileRequest", hidden)!;
                    int Requests() => (int)request.GetValue(vm)!;
                    int before = Requests();
                    bool StillSearching() => vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 &&
                        Requests() == before && query.IsFocused && query.IsEffectivelyVisible && query.Text == "計画";
                    var presenter = query.GetVisualDescendants().OfType<TextPresenter>().Single();
                    Require(StillSearching(), "the real search is mounted without any file navigation");
                    Console.WriteLine("W1076 native preflight: focused 計画 search exposes a.ts, b.ts and c.ts in exact order.");
                    try
                    {
                        presenter.PreeditText = "けいかく";
                        Press(Key.Down);
                        Require(StillSearching(), "composing ArrowDown leaves the existing results and does not open a file");
                        presenter.PreeditText = "けいかく";
                        Press(Key.Enter);
                        Require(StillSearching(), "composing Enter belongs to the native editor and does not close search or open");
                    }
                    finally { presenter.PreeditText = ""; }
                    Press(Key.ImeProcessed);
                    Require(StillSearching() && Snapshot().SequenceEqual(["a.ts:1:0-2", "b.ts:1:0-2", "c.ts:1:0-2"]),
                        "the platform processed key does not select, navigate or replace the committed query");
                    Press(Key.Enter);
                    var first = Path.Combine(root, "a.ts");
                    for (var i = 0; i < 70 && vm.ActiveInspectorFile is null; i++) Pump(20);
                    Require(vm.ActiveInspectorFile is { LineRange: "1" } selected && selected.FullPath == first,
                        "W1076 red: plain Enter on the focused content query opens the first result at a.ts line 1.");
                    Pump(160);
                    Require(Requests() == before + 1 && vm.OpenFiles.Count == 1 && vm.IsFileViewerVisible &&
                        !query.IsEffectivelyVisible &&
                        vm.InspectorFileLines.Any(line => line is { Number: 1, IsTarget: true } && line.Text == "計画") &&
                        database.GetThread(thread.ThreadId)!.Turns.Count == 0,
                        "the same owned result path opens at the frozen line exactly once and replaces the search surface");
                    ReenterContents();
                    var beforeUp = Requests();
                    Press(Key.Up);
                    var pickedLast = Selected() is "c.ts";
                    Require(vm.ActiveInspectorFile is null && Requests() == beforeUp && query.IsFocused,
                        "using an arrow in the real focused editor does not open or move keyboard focus");
                    Press(Key.Enter);
                    WaitFor(() => vm.ActiveInspectorFile is { LineRange: "1", Column: 1 } last &&
                        last.FullPath == Path.Combine(root, "c.ts") && vm.IsFileViewerVisible,
                        "native project content keyboard selection red: Up from the first real result wraps and Enter opens c.ts");
                    Require(pickedLast && Requests() == beforeUp + 1 && vm.OpenFiles.Count == 1,
                        "the exact final row was visibly selected before Enter and opened only once");

                    ReenterContents();
                    var beforeDown = Requests();
                    Press(Key.Down);
                    Require(Selected() is "b.ts" && vm.ActiveInspectorFile is null && Requests() == beforeDown &&
                        query.IsFocused, "Down selects the exact second visible row without opening it");
                    Press(Key.Enter);
                    WaitFor(() => vm.ActiveInspectorFile is { LineRange: "1", Column: 1 } second &&
                        second.FullPath == Path.Combine(root, "b.ts") && vm.IsFileViewerVisible,
                        "Enter opens the selected second result's verified first line");
                    Require(Requests() == beforeDown + 1 && database.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                        new[] { "a.ts", "b.ts", "c.ts" }.All(name => File.ReadAllText(Path.Combine(root, name)) == "計画\n"),
                        "keyboard navigation opens only the intended file and never edits or starts a turn");
                    Console.WriteLine("W1076 project keyboard: preedit yields; default and wrapped/current owned results open exactly once.");
                    return;

                    object? Selected() => Buttons().SingleOrDefault(button => button.Classes.Contains("selected")) is { } selectedButton
                        ? Read(selectedButton.DataContext, "RelativePath") : null;

                    void ReenterContents()
                    {
                        var close = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                            button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.CloseFileCommand) &&
                            ReferenceEquals(button.CommandParameter, vm.ActiveInspectorFile));
                        Activate(close);
                        WaitFor(() => vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null &&
                            Visible<TextBox>("FilesContentSearchField") is not null,
                            "closing through the real file button returns to the Contents results");
                        query = Visible<TextBox>("FilesContentSearchField")!;
                        Require(query.Focus(), "the reopened actual input takes focus before starting a new query");
                        query.SelectAll();
                        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                        window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                        WaitFor(() => string.IsNullOrEmpty(query.Text) && vm.FileContentSearchResults.Count == 0,
                            "changing the query invalidates the previous exact results and their selection");
                        Enter(query, "計画");
                        WaitFor(() => query.IsFocused && Snapshot().SequenceEqual(["a.ts:1:0-2", "b.ts:1:0-2", "c.ts:1:0-2"]),
                            "the same view has a fresh exact ordered result list and the input keeps focus");
                    }

                    void Press(Key key)
                    {
                        var physical = key switch
                        {
                            Key.Up => PhysicalKey.ArrowUp,
                            Key.Down => PhysicalKey.ArrowDown,
                            Key.Enter => PhysicalKey.Enter,
                            _ => default,
                        };
                        window.KeyPress(key, RawInputModifiers.None, physical, null);
                        window.KeyRelease(key, RawInputModifiers.None, physical, null);
                        Pump(90);
                    }
                }
                if (checkRegex)
                {
                    const string emptyQuery = "f[o]o";
                    const string invalid = "foo(";
                    const string expected = "src/calls.ts:1:5-9";
                    Enter(query, invalid);
                    WaitFor(() => Snapshot().SequenceEqual([expected]),
                        "default literal mode finds the frozen case-insensitive range");
                    Console.WriteLine("W1075 native preflight: Files Contents found src/calls.ts line 1 range [5,9) in literal mode.");
                    var regex = Visible<ToggleButton>("FilesContentSearchRegex");
                    Require(regex is not null,
                        "W1075 red: mounted Files Contents offers an explicit regular expression toggle.");
                    Require(regex!.IsChecked == false, "regex is off by default");
                    Activate(regex!);
                    WaitFor(() => regex!.IsChecked == true && Snapshot().SequenceEqual([expected]) && InvalidWarning(),
                        "invalid regex reports literal fallback while retaining the exact frozen range");
                    Enter(query, emptyQuery);
                    WaitFor(() => Snapshot().SequenceEqual(["src/calls.ts:1:5-8"]) && !InvalidWarning(),
                        "valid regex is evaluated as a pattern, not literal text, and clears the earlier warning");
                    WaitFor(() => Buttons() is [var regexHit] && regexHit.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.IsEffectivelyVisible && Marks(text) is [var regexMark] && regexMark.Text == "Foo"),
                        "the real result highlights the exact matched Foo text, not the regex pattern");
                    Enter(query, invalid);
                    WaitFor(() => Snapshot().SequenceEqual([expected]) && InvalidWarning(),
                        "return to the frozen invalid query before opening its mounted result");
                    Activate(Buttons().Single());
                    WaitFor(() => vm.ActiveInspectorFile is { LineRange: "1", Column: 6 } hit && hit.FullPath == calls &&
                        vm.InspectorFileLines.Any(line => line is { Number: 1, IsTarget: true } && line.Text == sourceLine),
                        "the actual scoped result opens its verified source at the first character of the frozen range");
                    Require(File.ReadAllText(calls) == sourceLine + "\n", "search and result navigation preserve source bytes");
                    Console.WriteLine("W1075 project regex: opt-in syntax fallback, exact range and mounted source navigation.");
                    return;
                }
                var matchCase = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                var wholeWord = Visible<ToggleButton>("FilesContentSearchWholeWord")!;
                if (matchCase.IsChecked != true) Activate(matchCase);
                if (wholeWord.IsChecked != true) Activate(wholeWord);
                Require(matchCase.IsChecked == true && wholeWord.IsChecked == true, "the native toggles enable both literal options");
                Enter(query, "needle");
                WaitFor(() => Snapshot().SequenceEqual(["notes.md:1:0-6", "words.ts:2:0-6"]),
                    "case-sensitive whole-word results exclude uppercase, suffix and Unicode-prefixed tokens");
                Activate(matchCase);
                Enter(query, "NEEDLE");
                WaitFor(() => query.Text == "NEEDLE" && matchCase.IsChecked == false && wholeWord.IsChecked == true &&
                    Snapshot().SequenceEqual(["notes.md:1:0-6", "words.ts:2:0-6,8-14"]),
                    "settled case-insensitive workspace results expose exact paths, lines and match ranges");
                var target = Buttons().Single(button => Read(button.DataContext, "RelativePath") is "words.ts");
                Require(target.GetVisualDescendants().OfType<TextBlock>().Any(text => Printed(text) == "needle, Needle"),
                    "the native result renders its exact source preview");
                Activate(target);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == words && vm.IsFileViewerVisible &&
                    vm.InspectorFileLines.Any(line => line is { Number: 2, IsTarget: true } && line.Text == "needle, Needle"),
                    "the real scoped result opens the existing file preview at matched line two");
                Require(File.ReadAllText(notes) == "needle on its own\n" && File.ReadAllText(words) == "header\nneedle, Needle\n",
                    "searching and opening a result preserve exact local bytes");
                var returnToResults = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.CloseFileCommand) &&
                    ReferenceEquals(button.CommandParameter, vm.ActiveInspectorFile));
                Activate(returnToResults);
                WaitFor(() => !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                    Visible<TextBox>("FilesContentSearchField") is not null,
                    "close the ordinary result and return to the same mounted Contents search");
                var longQuery = Visible<TextBox>("FilesContentSearchField")!;
                var runningSearch = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                Require(wholeWord.IsChecked == true && longLine.IndexOf(cutoffWord, StringComparison.Ordinal) + cutoffWord.Length == 4096,
                    "the real Whole Word option tests a word that appears complete at the old line cutoff");
                Enter(longQuery, cutoffWord);
                WaitFor(() => vm.FileContentSearchQuery == cutoffWord && runningSearch.GetValue(vm) is null,
                    "the cutoff-prefix query settles through the ordinary mounted search input");
                Require(vm.FileContentSearchResults.Count == 0 && Buttons().Length == 0 && vm.OpenFiles.Count == 0,
                    "cutting the original line for display never fabricates a whole-word result at UTF-16 offset 4096");
                var utf16Start = longLine.IndexOf(lateWord, StringComparison.Ordinal);
                Require(utf16Start > 4096, "the genuine result lies beyond the old long-line cap");
                Enter(longQuery, lateWord);
                WaitFor(() => vm.FileContentSearchQuery == lateWord && runningSearch.GetValue(vm) is null,
                    "the beyond-cutoff query settles through the same visible search input");
                Require(vm.FileContentSearchResults is [{ RelativePath: longName, LineNumber: 2 }],
                    "native long-line semantic red: the true post-4096 match must appear in the project result list");
                var matched = vm.FileContentSearchResults.Single();
                Require(matched.Ranges is [var original] && original.Start == utf16Start &&
                    original.End == utf16Start + lateWord.Length, "the result receipt uses exact full-line UTF-16 offsets");
                WaitFor(() => Buttons() is [var loaded] && Read(loaded.DataContext, "RelativePath") is longName,
                    "the exact late result has one real mounted row");
                var late = Buttons().Single();
                var displayed = late.GetVisualDescendants().OfType<TextBlock>().Single(text =>
                    text.IsEffectivelyVisible && Printed(text) is { Length: <= 256 } snippet &&
                    snippet.Contains(lateWord, StringComparison.Ordinal) && snippet.Length < longLine.Length);
                Require(Printed(displayed) == matched.DisplaySnippet &&
                    matched.DisplaySnippet.StartsWith('…') && matched.DisplaySnippet.EndsWith('…'),
                    "the mounted result supplies the exact bounded excerpt and its omission markers");
                Require(Marks(displayed) is [var mark] && mark.Text == lateWord &&
                    AutomationProperties.GetName(displayed) == matched.DisplaySnippet &&
                    string.Concat(displayed.Inlines!.OfType<Run>().Select(run => run.Text)) == matched.DisplaySnippet,
                    "native project content match highlight red: only the true matched substring in the clipped result is marked");
                Activate(late);
                WaitFor(() => vm.ActiveInspectorFile is { LineRange: "2" } selected &&
                    selected.FullPath == longPath && selected.Column == utf16Start + 1 && vm.IsFileViewerVisible &&
                    vm.InspectorFileLines.Any(line => line is { Number: 2, IsTarget: true } && line.Text == longLine),
                    "clicking the real late result opens the full verified line at the exact original one-based UTF-16 column");
                Require(File.ReadAllText(longPath) == "preamble\n" + longLine + "\n" &&
                    database.GetThread(thread.ThreadId)?.Turns.Count == 0 && database.ReadComposerQueue().Count == 0,
                    "the long-line search and click leave source bytes and conversation history unchanged");
                Console.WriteLine("Native Files Contents: default filename, exact word options, bounded long-line snippet and absolute UTF-16 navigation.");

                T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
                bool InvalidWarning() => Visible<TextBlock>("FilesContentSearchStatus")?.Text is
                    "正则表达式无效，已按字面文本搜索。" or "Invalid regular expression. Searched as literal text.";
                Button[] Buttons() => inspector.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Name == "FilesContentSearchResult").ToArray();
                string[] Snapshot() => Buttons().Select(button =>
                {
                    var row = button.DataContext;
                    var ranges = (Read(row, "Ranges") as IEnumerable)?.Cast<object>()
                        .Select(range => $"{Read(range, "Start")}-{Read(range, "End")}") ?? [];
                    return $"{Read(row, "RelativePath")}:{Read(row, "LineNumber")}:{string.Join(',', ranges)}";
                }).ToArray();
                static object? Read(object? row, string name) => row?.GetType().GetProperty(name)?.GetValue(row);
                void Activate(Control control)
                {
                    control.BringIntoView();
                    WaitFor(() => control.IsEffectivelyEnabled && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(Center(control, window)) is Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                        "real pointer hit belongs to " + control.Name);
                    var at = Center(control, window);
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Left);
                    window.MouseUp(at, MouseButton.Left);
                    Pump(90);
                }
                void Enter(TextBox field, string value)
                {
                    Activate(field);
                    Require(field.IsFocused, "the expected search field receives real keyboard focus");
                    field.SelectAll();
                    window.KeyTextInput(value);
                    Pump(60);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
