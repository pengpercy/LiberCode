using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectContentRootIgnore()
    {
        // Frozen WorkspaceSearchIndex.test.ts:565 (94fe9a35d0273bfa), Linux native bounded scan only.
        var fixture = Directory.CreateTempSubdirectory("libercode-project-content-root-ignore-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var dense = Path.Combine(root, "dense.ts");
            var exact = Path.Combine(root, "exact.ts");
            var wholeFile = Path.Combine(root, "whole.ts");
            var words = Path.Combine(root, "words.ts");
            var ignore = Path.Combine(root, ".ignore");
            var excluded = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "out")).FullName, "dense.ts");
            var other = Path.Combine(root, "other.ts");
            var nested = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "sub", "out")).FullName, "inside.ts");
            var sibling = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "outlier")).FullName, "visible.ts");
            var retained = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "keep")).FullName, "visible.ts");
            var sameNamedFile = Path.Combine(root, "sub", "ordinary", "out");
            Directory.CreateDirectory(Path.GetDirectoryName(sameNamedFile)!);
            string Repeat(string value, int count) => string.Concat(Enumerable.Repeat(value, count));
            const string originalRules = "out/\n";
            const string otherText = "overcap\nexactcap\nigncap\n";
            File.WriteAllText(ignore, originalRules);
            File.WriteAllText(dense, Repeat("overcap\n", 150));
            File.WriteAllText(exact, Repeat("exactcap\n", 100));
            File.WriteAllText(wholeFile, Repeat("wordcap\n", 100) + Repeat("wordcapExtra\n", 20));
            File.WriteAllText(words, Repeat("getUserName\n", 110) + "getUser\n");
            File.WriteAllText(excluded, Repeat("igncap\n", 150));
            File.WriteAllText(other, otherText);
            File.WriteAllText(nested, "boundaryprobe\n");
            File.WriteAllText(sibling, "boundaryprobe\n");
            File.WriteAllText(retained, "boundaryprobe\n");
            File.WriteAllText(sameNamedFile, "boundaryprobe\n");
            var git = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root };
            foreach (var key in git.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToArray())
                git.Environment.Remove(key);
            git.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            git.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            git.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var arg in new[] { "init", "-q", "--template=" }) git.ArgumentList.Add(arg);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var initialized = Task.Run(() => LiberCode.Core.Projects.ProjectMachine.RunProcessAsync(git, null, timeout.Token)).GetAwaiter().GetResult();
            Require(initialized.ExitCode == 0, "independent ordinary Git fixture initialized without hooks");
            using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            db.WriteSetting("providers.enableUpdateChecks", "false");
            db.WriteSetting("providers.configured", "[]");
            db.WriteSetting("project.location:root-ignore", root);
            var thread = db.CreateThread("root-ignore", "Fixture", "Root ignore search", Selection);
            var vm = new MainWindowViewModel(db) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
            try
            {
                window.Show();
                vm.SelectInspectorTabCommand.Execute("Files");
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                WaitFor(() => Visible<ToggleButton>("FilesContentSearchModeButton") is not null &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == other),
                    "the real Files panel shows the owned sibling TypeScript fixture");
                Press(Visible<ToggleButton>("FilesContentSearchModeButton")!);
                WaitFor(() => Visible<TextBox>("FilesContentSearchField") is not null,
                    "the real Contents input mounts");
                var input = Visible<TextBox>("FilesContentSearchField")!;
                var matchCase = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                var whole = Visible<ToggleButton>("FilesContentSearchWholeWord")!;
                var regex = Visible<ToggleButton>("FilesContentSearchRegex")!;
                var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                if (matchCase.IsChecked != true) Press(matchCase);
                Require(matchCase.IsChecked == true && whole.IsChecked == false && regex.IsChecked == false,
                    "native controls select the frozen case-sensitive literal options first");
                Search("overcap");
                Require(vm.FileContentSearchResults.Count == 101 &&
                    vm.FileContentSearchResults.Where(row => row.RelativePath == "dense.ts").Select(row => row.LineNumber)
                        .SequenceEqual(Enumerable.Range(1, 100)) &&
                    vm.FileContentSearchResults.Any(row => row.RelativePath == "other.ts" && row.LineNumber == 1) && Partial(),
                    "frozen overcap is exactly 100 dense rows plus the sibling and a truncation notice");
                Search("exactcap");
                Require(vm.FileContentSearchResults.Count == 101 &&
                    vm.FileContentSearchResults.Where(row => row.RelativePath == "exact.ts").Select(row => row.LineNumber)
                        .SequenceEqual(Enumerable.Range(1, 100)) &&
                    vm.FileContentSearchResults.Any(row => row.RelativePath == "other.ts" && row.LineNumber == 2) &&
                    vm.FileContentSearchStatus == "",
                    "the same-size exact result is complete, not truncated");
                Press(whole);
                Press(regex);
                Search("wordcap");
                Require(vm.FileContentSearchResults.Count == 100 &&
                    vm.FileContentSearchResults.All(row => row.RelativePath == "whole.ts") &&
                    vm.FileContentSearchResults.Select(row => row.LineNumber).SequenceEqual(Enumerable.Range(1, 100)) &&
                    vm.FileContentSearchStatus == "",
                    "whole-word regex counts exactly 100 eligible rows and omits the 20 lookalikes");
                Search("get[U]ser");
                // Frozen pattern and identical 111-line words.ts fixture from :499.
                Require(vm.FileContentSearchResults is [{ RelativePath: "words.ts", LineNumber: 111,
                    Ranges: [{ Start: 0, End: 7 }] }] && vm.FileContentSearchStatus == "",
                    "the genuine whole-word regex after 110 longer names is not lost to the match cap");
                WaitFor(() => Snapshot().SequenceEqual(["words.ts:111:0-7"]),
                    "the late exact regex hit is actually mounted");
                Press(regex);
                Press(whole);
                Require(matchCase.IsChecked == true && whole.IsChecked == false && regex.IsChecked == false,
                    "return to exact literal frozen ignore query options");
                Console.WriteLine("Root ignore native preflight: real Files Contents returned exact overcap, exactcap, whole-word cap and late regex rows.");
                Search("igncap");
                if (vm.FileContentSearchResults.Count == 101 &&
                    vm.FileContentSearchResults.Count(row => row.RelativePath == "out/dense.ts") == 100 &&
                    vm.FileContentSearchResults.Any(row => row.RelativePath == "other.ts" && row.LineNumber == 3) && Partial())
                {
                    WaitFor(() => Rows().Any(row => row.DataContext is LiberCode.Core.Projects.ProjectContentMatch { RelativePath: "out/dense.ts" }),
                        "the old excluded directory's actual result is mounted");
                    Console.WriteLine("Root ignore native old outcome: exact root .ignore out/ did not exclude the 100 dense rows or their truncation.");
                }
                Require(vm.FileContentSearchResults is [{ RelativePath: "other.ts", LineNumber: 3,
                    Ranges: [{ Start: 0, End: 6 }] }] && vm.FileContentSearchStatus == "",
                    "Root ignore native red: the existing ordinary root .ignore out/ must exclude the directory before accepting rows and truncation.");
                WaitFor(() => Snapshot().SequenceEqual(["other.ts:3:0-6"]),
                    "only the retained sibling mounts with its exact source range");
                Search("*.ts igncap");
                WaitFor(() => Snapshot().SequenceEqual(["other.ts:3:0-6"]),
                    "extension filtering must not discard the captured .ignore snapshot");
                Search("boundaryprobe");
                Require(vm.FileContentSearchResults.Select(row => row.RelativePath)
                    .SequenceEqual(["keep/visible.ts", "outlier/visible.ts", "sub/ordinary/out"]) && vm.FileContentSearchStatus == "",
                    "literal directory rule is exact at every depth and never matches an ordinary same-named file or a prefix sibling");

                File.WriteAllText(ignore, "# comment\rout/\n");
                Search("igncap");
                Require(vm.FileContentSearchResults.Count == 101 &&
                    vm.FileContentSearchResults.Count(row => row.RelativePath == "out/dense.ts") == 100 && Partial() &&
                    !IgnoreWarning(),
                    "a bare CR in a frozen LF comment cannot secretly introduce an out/ rule");
                File.WriteAllText(ignore, "out/\rkeep/\n");
                Search("boundaryprobe");
                Require(vm.FileContentSearchResults.Select(row => row.RelativePath)
                    .SequenceEqual(["keep/visible.ts", "outlier/visible.ts", "sub/ordinary/out", "sub/out/inside.ts"]) &&
                    IgnoreWarning(), "unsupported interior CR introduces neither out/ nor keep/ exclusion");
                File.WriteAllText(ignore, originalRules);
                var nestedRules = Path.Combine(root, "sub", ".ignore");
                File.WriteAllText(nestedRules, "!out/\n");
                Search("*.ts boundaryprobe");
                Require(vm.FileContentSearchResults.Select(row => row.RelativePath)
                    .SequenceEqual(["keep/visible.ts", "outlier/visible.ts", "sub/out/inside.ts"]) &&
                    IgnoreWarning(), "known nested rules suppress the root subset before it could hide a re-included child");
                File.Delete(nestedRules);
                var omittedWitness = Path.Combine(root, "over-scan-budget.txt");
                File.WriteAllText(omittedWitness, new string('x', 64 * 1024 + 1));
                Search("*.ts igncap");
                Require(vm.FileContentSearchResults.Count == 101 &&
                    vm.FileContentSearchResults.Count(row => row.RelativePath == "out/dense.ts") == 100 &&
                    Partial() && IgnoreWarning(), "an incomplete secure scan cannot prove absence of overriding omitted rules");
                File.Delete(omittedWitness);
                File.WriteAllText(ignore, "out/\r\n");
                Search("igncap");
                WaitFor(() => Snapshot().SequenceEqual(["other.ts:3:0-6"]) && vm.FileContentSearchStatus == "",
                    "one terminal CR in CRLF preserves the canonical root literal rule");
                const string unsupportedRules = "out/\n!out/dense.ts\n";
                File.WriteAllText(ignore, unsupportedRules);
                Search("*.ts igncap");
                Require(vm.FileContentSearchResults.Count == 101 &&
                    vm.FileContentSearchResults.Count(row => row.RelativePath == "out/dense.ts") == 100 && Partial() &&
                    IgnoreWarning(),
                    "unsupported negation cannot silently apply the positive rules; the real status identifies the unsupported file");
                var externalRules = Path.Combine(fixture.FullName, "outside.ignore");
                File.WriteAllText(externalRules, originalRules);
                File.Delete(ignore);
                File.CreateSymbolicLink(ignore, externalRules);
                Search("igncap");
                Require(vm.FileContentSearchResults.Count == 101 &&
                    vm.FileContentSearchResults.Count(row => row.RelativePath == "out/dense.ts") == 100 && Partial() &&
                    File.ReadAllText(externalRules) == originalRules,
                    "a root .ignore symlink never authorizes following the outside rules");
                File.Delete(ignore);
                File.WriteAllText(ignore, originalRules);
                Search("*.ts igncap");
                WaitFor(() => Snapshot().SequenceEqual(["other.ts:3:0-6"]) && vm.FileContentSearchStatus == "",
                    "fresh valid .ignore selection restores the lone sibling without retaining the warning");
                var mountedResult = Rows().Single();
                Press(mountedResult);
                WaitFor(() => vm.ActiveInspectorFile is { LineRange: "3", Column: 1 } hit && hit.FullPath == other &&
                    vm.IsFileViewerVisible && vm.InspectorFileLines.Any(line => line is { Number: 3, IsTarget: true } &&
                        line.Text == "igncap"), "actual remaining row opens its verified source at the exact line and column");
                Require(File.ReadAllText(ignore) == originalRules && File.ReadAllText(other) == otherText &&
                    File.ReadAllText(excluded) == Repeat("igncap\n", 150) &&
                    db.GetThread(thread.ThreadId)!.Turns.Count == 0 && db.ReadComposerQueue().Count == 0,
                    "search and opening preserve the source files and add no turn or queue item");
                Console.WriteLine("Root ignore native Files: exact caps, literal directory exclusion, unsupported-rule warning and physical row navigation.");

                bool IgnoreWarning() => vm.FileContentSearchStatus.Contains("无法完整应用 .ignore 规则", StringComparison.Ordinal) ||
                    vm.FileContentSearchStatus.Contains("The .ignore rules could not be fully applied", StringComparison.Ordinal);
                bool Partial() => vm.FileContentSearchStatus.Contains("仅显示部分搜索结果", StringComparison.Ordinal) ||
                    vm.FileContentSearchStatus.Contains("partial", StringComparison.OrdinalIgnoreCase);
                T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
                Button[] Rows() => inspector.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Name == "FilesContentSearchResult").ToArray();
                string[] Snapshot() => Rows().Select(button => button.DataContext)
                    .OfType<LiberCode.Core.Projects.ProjectContentMatch>().Select(item =>
                        $"{item.RelativePath}:{item.LineNumber}:{string.Join(',', item.Ranges.Select(range => $"{range.Start}-{range.End}"))}")
                    .ToArray();
                void Search(string text)
                {
                    Press(input);
                    Require(input.IsFocused, "mounted Contents input receives real keyboard focus");
                    input.SelectAll();
                    window.KeyTextInput(text);
                    WaitFor(() => input.Text == text && vm.FileContentSearchQuery == text && work.GetValue(vm) is null,
                        "the exact mounted query settled");
                }
                void Press(Control control)
                {
                    control.BringIntoView();
                    WaitFor(() => control.IsEffectivelyEnabled && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(Center(control, window)) is Avalonia.Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                        "real pointer hit belongs to the expected Files control");
                    var at = Center(control, window);
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Left);
                    window.MouseUp(at, MouseButton.Left);
                    Pump(90);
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
