using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectContentAsciiWildcardIgnore()
    {
        // Frozen IgnorePatterns.test.ts:52. Extend only the actual native
        // captured root rule subset, not Git, path authority or traversal.
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-root-wildcard-ignore-");
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var ignore = Path.Combine(root, ".ignore");
            var pattern = string.Concat(Enumerable.Repeat("a*", 20)) + "b\n";
            var positive = new string('a', 200) + "b";
            var negative = new string('a', 200) + "c";
            const string allText = "wildcardprobe\nwildcardcontrol\n";
            var files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["keep.ts"] = "baselineprobe\n" + allText,
                ["out/inside.ts"] = "baselineprobe\n" + allText,
                ["other/out"] = allText,
                ["generated.tmp"] = allText,
                ["cache.tmp/inside.ts"] = allText,
                [positive] = allText,
                [negative] = allText,
                ["other/keep.tmp.txt"] = allText,
                ["pré.tmp"] = allText,
            };
            foreach (var (name, text) in files)
            {
                var path = Path.Combine(root, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            const string literal = "out/\n";
            var mixed = literal + "*.tmp\n" + pattern;
            File.WriteAllText(ignore, literal);
            var all = files.Keys.Order(StringComparer.Ordinal).ToArray();
            var retained = new[] { "keep.ts", "other/out", "other/keep.tmp.txt", negative }.Order(StringComparer.Ordinal).ToArray();
            using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            db.WriteSetting("providers.enableUpdateChecks", "false");
            db.WriteSetting("providers.configured", "[]");
            db.WriteSetting("project.location:wildcard-ignore", root);
            var thread = db.CreateThread("wildcard-ignore", "Fixture", "Wildcard search", Selection);
            var vm = new MainWindowViewModel(db) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
            try
            {
                window.Show(); window.Activate();
                vm.SelectInspectorTabCommand.Execute("Files");
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                WaitFor(() => Visible<ToggleButton>("FilesContentSearchModeButton") is not null &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == Path.Combine(root, "keep.ts")),
                    "real Files panel owns the ordinary synthetic checkout");
                Press(Visible<ToggleButton>("FilesContentSearchModeButton")!);
                WaitFor(() => Visible<TextBox>("FilesContentSearchField") is not null, "real Contents input mounts");
                var input = Visible<TextBox>("FilesContentSearchField")!;
                var matchCase = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                var whole = Visible<ToggleButton>("FilesContentSearchWholeWord")!;
                var regex = Visible<ToggleButton>("FilesContentSearchRegex")!;
                var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                if (matchCase.IsChecked != true) Press(matchCase);
                Require(matchCase.IsChecked == true && whole.IsChecked == false && regex.IsChecked == false,
                    "actual Contents controls select exact literal query options");
                Search("baselineprobe");
                WaitFor(() => MountedPaths().SequenceEqual(["keep.ts"]), "the prior literal-only retained row is mounted");
                Require(Paths().SequenceEqual(["keep.ts"]) && vm.FileContentSearchStatus == "" &&
                    Rows().Single().DataContext is ProjectContentMatch { RelativePath: "keep.ts", LineNumber: 1 },
                    "the prior literal directory rule genuinely works before testing supported wildcard extension");
                Console.WriteLine("Native wildcard ignore preflight: actual mounted Contents literal out/ excludes baseline file, exact local ordinary checkout.");
                File.WriteAllText(ignore, mixed);
                Search("wildcardprobe");
                if (Paths().SequenceEqual(all) && IgnoreWarning())
                {
                    WaitFor(() => Rows().Any(row => row.DataContext is ProjectContentMatch { RelativePath: "generated.tmp" }),
                        "actual old generated.tmp false hit is mounted");
                    Console.WriteLine("Native wildcard ignore old outcome: actual mounted generated.tmp false hit, all mixed rules withheld with warning.");
                }
                Require(Paths().SequenceEqual(retained) && vm.FileContentSearchStatus == "",
                    "Native wildcard ignore red: supported positive bare-star rules must exclude their exact local matches without withholding literal rules.");
                WaitFor(() => MountedPaths().SequenceEqual(retained), "only expected retained actual rows mount");

                // Test the actual production parser used above, not a duplicate
                // algorithm and not a new public route. This code is reached
                // only after the old product's genuine mounted false-hit red.
                var type = typeof(ProjectContentSearch).Assembly.GetType("LiberCode.Core.Projects.ProjectContentRootIgnore", true)!;
                var parse = type.GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!;
                var decides = type.GetMethod("Ignores", BindingFlags.Instance | BindingFlags.NonPublic)!;
                object? Rules(string value) => parse.Invoke(null, [Encoding.UTF8.GetBytes(value)]);
                bool Ignores(object rules, string path) => (bool)decides.Invoke(rules, [path, CancellationToken.None])!;
                var once = Rules(pattern);
                var many = Rules(string.Concat(Enumerable.Repeat(pattern, 50)));
                Require(once is not null && many is not null && !Ignores(once, negative) &&
                    !Ignores(many, new string('a', 1000) + "c") && Ignores(once, positive),
                    "exact three frozen adversarial vectors run through the actual production wildcard matcher");
                var supported = Rules(mixed)!;
                Require(Ignores(supported, "nested/cache.tmp/file.ts") && Ignores(supported, "nested/pré.tmp") &&
                    !Ignores(supported, "nested/keep.tmp.txt") && !Ignores(supported, "other/out") &&
                    Ignores(supported, "nested/out/file.ts") &&
                    Ignores(Rules("a*ab*abc\n")!, "aaababc") && !Ignores(Rules("a*ab*abc\n")!, "aabc"),
                    "bounded wildcard matching respects ordered disjoint runs, boundaries, Unicode names and original directory-only rules");
                foreach (var unsupported in new[] { "!a*", "**/a", "a**b", "/a*", "a*/b", "a?", "a[0-9]", "a\\*", "a* ", "a*\rb*", "bare", "a*/" })
                    Require(Rules(mixed + unsupported + "\n") is null, "unsupported pattern cannot leave any positive subset applied");
                Require(Rules(mixed + string.Concat(Enumerable.Range(0, 33).Select(n => $"x{n}*\n"))) is null &&
                    Rules(string.Concat(Enumerable.Range(0, 18).Select(n => $"{n:D2}" + new string('a', 120) + "*\n"))) is null,
                    "unique-count and total wildcard-character budgets fail the complete parser closed to filtering");
                Console.WriteLine("Native wildcard ignore vectors: exact frozen adversarial inputs and strict bounded unsupported-rule rejection through actual parser.");

                File.WriteAllText(ignore, mixed + "!generated.tmp\n");
                Search("wildcardcontrol");
                Require(Paths().SequenceEqual(all) && IgnoreWarning(), "unknown negation withholds every positive rule");
                File.WriteAllText(ignore, mixed);
                var nested = Path.Combine(root, "other", ".ignore");
                File.WriteAllText(nested, "!generated.tmp\n");
                Search("wildcardprobe");
                Require(Paths().SequenceEqual(all) && IgnoreWarning(), "known nested rule withholds the entire root subset");
                File.Delete(nested);
                var outside = Path.Combine(fixture.FullName, "outside-rule");
                File.WriteAllText(outside, "!generated.tmp\n");
                File.CreateSymbolicLink(nested, outside);
                Search("wildcardcontrol");
                Require(Paths().SequenceEqual(all) && IgnoreWarning() && File.ReadAllText(outside) == "!generated.tmp\n",
                    "rejected nested alias withholds root rules, never follows outside rule");
                File.Delete(nested);
                var omitted = Path.Combine(root, "oversized.txt");
                File.WriteAllText(omitted, new string('x', 64 * 1024 + 1));
                Search("wildcardprobe");
                Require(Paths().SequenceEqual(all) && IgnoreWarning() &&
                    (vm.FileContentSearchStatus.Contains("仅显示部分搜索结果", StringComparison.Ordinal) ||
                     vm.FileContentSearchStatus.Contains("partial", StringComparison.OrdinalIgnoreCase)),
                    "incomplete secure capture withholds entire root subset");
                File.Delete(omitted);
                File.WriteAllText(ignore, mixed.Replace("\n", "\r\n", StringComparison.Ordinal));
                Search("wildcardcontrol");
                Require(Paths().SequenceEqual(retained) && vm.FileContentSearchStatus == "", "fresh CRLF root restores corrected results");
                Search("*.ts wildcardprobe");
                WaitFor(() => MountedPaths().SequenceEqual(["keep.ts"]) && vm.FileContentSearchStatus == "",
                    "extension selection retains root rule bytes and excludes both directory kinds");
                Press(Rows().Single());
                WaitFor(() => vm.ActiveInspectorFile is { LineRange: "2", Column: 1 } hit && hit.FullPath == Path.Combine(root, "keep.ts") &&
                    vm.IsFileViewerVisible && vm.InspectorFileLines.Any(line => line is { Number: 2, IsTarget: true } && line.Text == "wildcardprobe"),
                    "actual retained result opens only its verified exact local source range");
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "fixture.db"));
                Require(files.All(pair => File.ReadAllText(Path.Combine(root, pair.Key)) == pair.Value) &&
                    File.ReadAllText(ignore) == mixed.Replace("\n", "\r\n", StringComparison.Ordinal) &&
                    File.ReadAllText(outside) == "!generated.tmp\n" && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0, "no search or navigation mutation to any synthetic source, outside rule, thread or queue");
                Console.WriteLine("Native wildcard ignore accepted: actual mounted false hits removed, frozen adversarial vectors, unknown/nested/rejected/incomplete fail-open and retained source navigation.");

                string[] Paths() => vm.FileContentSearchResults.Select(row => row.RelativePath).ToArray();
                bool IgnoreWarning() => vm.FileContentSearchStatus.Contains("无法完整应用 .ignore 规则", StringComparison.Ordinal) ||
                    vm.FileContentSearchStatus.Contains("The .ignore rules could not be fully applied", StringComparison.Ordinal);
                T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
                Button[] Rows() => inspector.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Name == "FilesContentSearchResult").ToArray();
                string[] MountedPaths() => Rows().Select(row => row.DataContext).OfType<ProjectContentMatch>()
                    .Select(row => row.RelativePath).ToArray();
                void Search(string text)
                {
                    Press(input);
                    Require(input.IsFocused, "actual Contents input owns physical query");
                    input.SelectAll(); window.KeyTextInput(text);
                    WaitFor(() => input.Text == text && vm.FileContentSearchQuery == text && work.GetValue(vm) is null,
                        "exact mounted query settled");
                }
                void Press(Control control)
                {
                    control.BringIntoView();
                    WaitFor(() => control.IsEffectivelyEnabled && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(Center(control, window)) is Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)), "real pointer owns expected mounted Files control");
                    var at = Center(control, window);
                    window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(90);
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
