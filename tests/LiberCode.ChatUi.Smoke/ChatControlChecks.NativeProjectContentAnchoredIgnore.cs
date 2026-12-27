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
    // Frozen IgnorePatterns.test.ts:15, anchored positive literal subset.
    internal static void NativeProjectContentAnchoredIgnore()
    {
        Require(OperatingSystem.IsLinux(), "actual Linux native root-ignore fixture");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "independent unchanged draft";
        var fixture = Directory.CreateTempSubdirectory("lc-root-anchored-ignore-");
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var ignore = Path.Combine(root, ".ignore");
            const string original = "out/\n";
            const string mixed = "out/\n/link\na/link\n/rootdir/\na/owned/\n";
            const string probe = "anchorprobe\nanchorcontrol\n";
            var files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["keep.ts"] = "anchorbaseline\n" + probe,
                ["out/hidden.ts"] = "anchorbaseline\n" + probe,
                ["link"] = probe,
                ["Link"] = probe,
                ["a/link"] = probe,
                ["a/Link"] = probe,
                ["a/blink"] = probe,
                ["a/link-suffix"] = probe,
                ["a/owned/hidden.ts"] = probe,
                ["x/a/link"] = probe,
                ["x/a/owned/visible.ts"] = probe,
                ["x/link"] = probe,
                ["rootdir"] = probe,
                ["x/rootdir/visible.ts"] = probe,
            };
            foreach (var (name, text) in files)
            {
                var path = Path.Combine(root, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            File.WriteAllText(ignore, original);
            var all = files.Keys.Order(StringComparer.Ordinal).ToArray();
            var excluded = new[] { "out/hidden.ts", "link", "a/link", "a/owned/hidden.ts" };
            var expected = all.Except(excluded, StringComparer.Ordinal).ToArray();
            var dbPath = Path.Combine(fixture.FullName, "fixture.db");
            using var db = new SqliteOrchestrationEngine(dbPath);
            db.WriteSetting("providers.enableUpdateChecks", "false");
            db.WriteSetting("providers.configured", "[]");
            db.WriteSetting("project.location:anchored-ignore", root);
            var thread = db.CreateThread("anchored-ignore", "Fixture", "Anchored ignore", Selection);
            db.WriteComposerDraft(thread.ThreadId, draft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(dbPath);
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
                    "real owned local Files tree mounts ordinary synthetic source");
                Press(Visible<ToggleButton>("FilesContentSearchModeButton")!);
                WaitFor(() => Visible<TextBox>("FilesContentSearchField") is not null, "actual Contents input mounts");
                var input = Visible<TextBox>("FilesContentSearchField")!;
                var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                var matchCase = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                if (matchCase.IsChecked != true) Press(matchCase);
                Require(matchCase.IsChecked == true && Visible<ToggleButton>("FilesContentSearchWholeWord")!.IsChecked == false &&
                    Visible<ToggleButton>("FilesContentSearchRegex")!.IsChecked == false,
                    "actual mounted query uses case-sensitive literal mode");

                Search("anchorbaseline");
                Require(Paths().SequenceEqual(new[] { "keep.ts" }) && vm.FileContentSearchStatus == "" && Durable(),
                    "genuine existing out/ directory rule retains only baseline ordinary sibling");
                WaitFor(() => MountedPaths().SequenceEqual(new[] { "keep.ts" }), "exact baseline retained path visibly mounts");
                File.WriteAllText(ignore, mixed);
                Search("anchorprobe");
                if (Paths().SequenceEqual(all) && IgnoreWarning())
                {
                    WaitFor(() => MountedPaths().SequenceEqual(all) && Rows().Any(row =>
                        row.DataContext is ProjectContentMatch { RelativePath: "link" }),
                        "actual old anchored root false hit is visibly mounted beside all ordinary files");
                    Console.WriteLine("Native anchored ignore old outcome: all mixed rules withheld, actual root link false hit with warning.");
                }
                Console.WriteLine("Native anchored ignore preflight: actual mounted local Contents, existing out/ retained only baseline sibling and mixed exact captured rule source.");
                Require(Paths().SequenceEqual(expected) && vm.FileContentSearchStatus == "",
                    "native anchored ignore red: root and exact relative literal patterns must remove their ordinary matches without withholding supported out/ rule");
                WaitFor(() => MountedPaths().SequenceEqual(expected), "only exact anchored-rule retained paths visibly mount");
                Require(Durable() && Paths().Contains("x/a/link") && Paths().Contains("a/Link") && Paths().Contains("rootdir"),
                    "deeper, case-distinct and same-name ordinary file are not erased by a root or folder-only rule");

                // Direct actual parser vectors from frozen :15. This does not
                // add a public API or stop at static source classification.
                var type = typeof(ProjectContentSearch).Assembly.GetType("LiberCode.Core.Projects.ProjectContentRootIgnore", true)!;
                var parse = type.GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!;
                var match = type.GetMethod("Ignores", BindingFlags.Instance | BindingFlags.NonPublic)!;
                object? Rules(string text) => parse.Invoke(null, [Encoding.UTF8.GetBytes(text)]);
                bool Ignores(object rules, string path) => (bool)match.Invoke(rules, [path, CancellationToken.None])!;
                var rootOnly = Rules("/link\n")!;
                var relative = Rules("a/link\n")!;
                Require(!Ignores(rootOnly, "a/link") && Ignores(rootOnly, "link") && !Ignores(relative, "x/a/link") &&
                    Ignores(relative, "a/link") && Ignores(relative, "a/link/child.ts") &&
                    !Ignores(relative, "a/blink") && !Ignores(relative, "a/link-suffix") && !Ignores(relative, "a/Link"),
                    "actual frozen applicable anchored literal vectors plus exact ancestor and case boundaries");
                var folders = Rules("/rootdir/\na/owned/\n")!;
                Require(!Ignores(folders, "rootdir") && Ignores(folders, "rootdir/child.ts") &&
                    !Ignores(folders, "x/rootdir/child.ts") && !Ignores(folders, "a/owned") &&
                    Ignores(folders, "a/owned/child.ts") && !Ignores(folders, "x/a/owned/child.ts"),
                    "trailing slash accepts only exact anchored directory ancestors");
                foreach (var unsupported in new[] { "bare", "/a*", "a/*.ts", "!a/link", "/../link",
                    "a//link", "a/./link", "/a\\link", "/link ", "a/link\rb", "//link", "a//" })
                    Require(Rules(mixed + unsupported + "\n") is null,
                        "unsupported path syntax cannot partially apply the otherwise supported root rules");
                Require(Rules(mixed + string.Concat(Enumerable.Range(0, 32).Select(n => $"x/{n}\n"))) is null &&
                    Rules(string.Concat(Enumerable.Range(0, 18).Select(n => $"{n:D2}/" + new string('x', 117) + "\n"))) is null &&
                    Rules(string.Join("/", Enumerable.Repeat("x", 33))) is null,
                    "shared count/character and segment bounds reject the complete parser");
                Console.WriteLine("Native anchored ignore vectors: frozen root/relative path anchors, ordinal ancestor and folder-only boundaries, unsupported and budget guards.");

                File.WriteAllText(ignore, mixed + "!a/link\n");
                Search("anchorcontrol");
                Require(Paths().SequenceEqual(all) && IgnoreWarning(), "unsupported negation still withholds every supported mixed rule");
                File.WriteAllText(ignore, mixed);
                var nested = Path.Combine(root, "x", ".ignore");
                File.WriteAllText(nested, "!link\n");
                Search("anchorprobe");
                Require(Paths().SequenceEqual(all) && IgnoreWarning(), "known nested rules still withhold mixed root filtering");
                File.Delete(nested);
                var outside = Path.Combine(fixture.FullName, "outside.ignore");
                File.WriteAllText(outside, "!link\n");
                File.CreateSymbolicLink(nested, outside);
                Search("anchorcontrol");
                Require(Paths().SequenceEqual(all) && IgnoreWarning() && File.ReadAllText(outside) == "!link\n",
                    "rejected nested alias still withholds every root rule and leaves the outside target bytes unchanged");
                File.Delete(nested);
                var oversized = Path.Combine(root, "oversized.txt");
                File.WriteAllText(oversized, new string('x', 64 * 1024 + 1));
                Search("anchorprobe");
                Require(Paths().SequenceEqual(all) && IgnoreWarning() &&
                    (vm.FileContentSearchStatus.Contains("仅显示部分搜索结果", StringComparison.Ordinal) ||
                     vm.FileContentSearchStatus.Contains("partial", StringComparison.OrdinalIgnoreCase)),
                    "incomplete secure scan still cannot certify unknown nested rules");
                File.Delete(oversized);
                File.WriteAllText(ignore, mixed.Replace("\n", "\r\n", StringComparison.Ordinal));
                Search("anchorcontrol");
                WaitFor(() => MountedPaths().SequenceEqual(expected) && vm.FileContentSearchStatus == "",
                    "CRLF mixed captured root rules restore exact retained mounted identities");
                Require(Durable() && File.ReadAllText(ignore) == mixed.Replace("\n", "\r\n", StringComparison.Ordinal) &&
                    File.ReadAllText(outside) == "!link\n" && files.All(file => File.ReadAllText(Path.Combine(root, file.Key)) == file.Value),
                    "all fixture source bytes, outside sentinel and independently saved draft remain unchanged");
                Console.WriteLine("Native anchored ignore accepted: real exact mounted root exclusions and retained decoys; nested/rejected/incomplete fallback unchanged, no source or draft mutation.");

                bool Durable() => vm.ActiveThread?.ThreadId == thread.ThreadId && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                    !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null;
                string[] Paths() => vm.FileContentSearchResults.Select(row => row.RelativePath).ToArray();
                bool IgnoreWarning() => vm.FileContentSearchStatus.Contains("无法完整应用 .ignore 规则", StringComparison.Ordinal) ||
                    vm.FileContentSearchStatus.Contains("The .ignore rules could not be fully applied", StringComparison.Ordinal);
                T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
                Button[] Rows() => inspector.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.Name == "FilesContentSearchResult").ToArray();
                string[] MountedPaths()
                {
                    var mounted = Rows().Select(row => row.DataContext).OfType<ProjectContentMatch>().ToArray();
                    if (!mounted.SequenceEqual(vm.FileContentSearchResults, ReferenceEqualityComparer.Instance) ||
                        mounted.Any(row => !files.TryGetValue(row.RelativePath, out var contents) ||
                            row.LineNumber != Array.IndexOf(contents.Split('\n'), vm.FileContentSearchQuery) + 1 ||
                            row.Line != vm.FileContentSearchQuery))
                        return [];
                    return mounted.Select(row => row.RelativePath).ToArray();
                }
                void Search(string text)
                {
                    Press(input);
                    Require(input.IsFocused, "actual native Contents field owns input");
                    input.SelectAll(); window.KeyTextInput(text);
                    WaitFor(() => input.Text == text && vm.FileContentSearchQuery == text && work.GetValue(vm) is null,
                        "exact physical query settled");
                }
                void Press(Control control)
                {
                    control.BringIntoView();
                    WaitFor(() => control.IsEffectivelyEnabled && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(Center(control, window)) is Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                        "actual native control owns physical pointer");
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
