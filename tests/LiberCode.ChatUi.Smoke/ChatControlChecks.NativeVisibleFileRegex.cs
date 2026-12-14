using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeVisibleFileRegex()
    {
        // Frozen WorkspaceEntries.test.ts:498. Only explicitly expanded, local Files rows.
        var fixture = Directory.CreateTempSubdirectory("libercode-visible-regex-");
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        MainWindow? window = null;
        MainWindowViewModel? vm = null;
        try
        {
            var root = fixture.CreateSubdirectory("checkout");
            var path = Path.Combine(root.CreateSubdirectory("src").FullName, "calls.ts");
            const string text = "call(Foo(bar));\n";
            File.WriteAllText(path, text);
            var wordsPath = Path.Combine(root.FullName, "words.ts");
            File.WriteAllText(wordsPath, string.Concat(Enumerable.Repeat("getUserName\n", 110)) + "getUser\ngetuser\n" +
                "²tag\ntagⅧ\n\u20DDtag\ntag\u20DD\n𐐀tag\ntag𐐀\n👋tag\n");
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("unexpanded").FullName, "more.ts"), text);
            using var engine = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            engine.WriteSetting("project.location:pattern", root.FullName);
            var thread = engine.CreateThread("pattern", "Local project", "Find pattern", Selection);
            vm = new MainWindowViewModel(engine) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            window = new MainWindow { Width = 1320, Height = 780, DataContext = vm };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Files");
            Pump(160);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Click(window, panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: true, Name: "src" } &&
                ReferenceEquals(button.Command, vm.ActivateFileTreeNodeCommand)));
            var input = panel.FindControl<TextBox>("VisibleContentQuery")!;
            var submit = panel.FindControl<Button>("FindVisibleContents")!;
            var status = panel.FindControl<TextBlock>("VisibleContentStatus")!;
            Require(input.IsEffectivelyVisible && submit.IsEffectivelyVisible &&
                vm.VisibleFileTreeNodes.Where(node => !node.IsDirectory).Select(node => node.FullPath).ToHashSet()
                    .SetEquals([path, wordsPath]),
                "real Files projection contains the two visible files, not the collapsed duplicate");
            Search("foo(");
            WaitFor(() => status.Text == "0" && Results().Length == 0,
                "default search requires a word boundary before bar, even after punctuation");
            var toggle = panel.FindControl<ToggleButton>("VisibleContentRegexToggle");
            Require(toggle is { IsEffectivelyVisible: true, IsEnabled: true, IsChecked: false, Bounds.Height: > 0 },
                "visible Files search needs an opt-in regular expression toggle");
            Click(window, toggle!);
            Require(toggle!.IsChecked == true && input.Text == "foo(" && string.IsNullOrEmpty(status.Text),
                "switching modes preserves input but invalidates results without a new read");
            var matchCase = panel.FindControl<ToggleButton>("VisibleContentCaseToggle")!;
            var wholeWord = panel.FindControl<ToggleButton>("VisibleContentWordToggle")!;
            Require(matchCase.IsEnabled && wholeWord.IsEnabled && wholeWord.IsChecked == true,
                "native regex search keeps case and whole-word controls available");
            Click(window, matchCase);
            Require(matchCase.IsChecked == true, "the visible case toggle takes effect in regex mode");
            Search("get[U]ser");
            WaitFor(() => status.Text == "1" && Results() is [{ Content: "words.ts:111:1", DataContext: VisibleContentHit
                { MatchRanges: [{ Start: 0, End: 7 }] } }],
                "whole-word regex ignores 110 prefix hits and excludes different case before counting the exact hit");
            Click(window, matchCase);
            Search("get[U]ser");
            WaitFor(() => status.Text == "2" && Results().Select(row => row.Content).SequenceEqual(["words.ts:111:1", "words.ts:112:1"]),
                "turning off case matching admits the lowercase whole word and still excludes all prefixes");
            Search(@"foo\(");
            WaitFor(() => status.Text == "1" && Exact(9),
                "whole-word regex keeps a matched opening parenthesis next to the argument");
            Search(@"\(bar");
            WaitFor(() => status.Text == "1" && Results() is [{ Content: "src/calls.ts:1:9", DataContext: VisibleContentHit
                { MatchRanges: [{ Start: 8, End: 12 }] } }],
                "leading punctuation is a boundary even when immediately after an identifier");
            Search("ta[g]");
            WaitFor(() => status.Text == "1" && Results() is [{ Content: "words.ts:119:3", DataContext: VisibleContentHit
                { MatchRanges: [{ Start: 2, End: 5 }] } }],
                "regex excludes Unicode numbers, enclosing marks and astral letters without swallowing the emoji separator");
            Search("foo(");
            WaitFor(Fallback, "regex syntax fallback preserves both the punctuation edge and the invalid-pattern notice");
            Click(window, wholeWord);
            Require(wholeWord.IsChecked == false && string.IsNullOrEmpty(status.Text), "turning off whole-word clears old hits");
            Search("foo(");
            WaitFor(Fallback, "invalid foo( must find Foo( inside the line with literal-fallback feedback");
            var stale = (VisibleContentHit)Results().Single().DataContext!;
            Click(window, toggle);
            vm.OpenVisibleContentCommand.Execute(stale);
            Pump(60);
            Require(Results().Length == 0 && string.IsNullOrEmpty(status.Text) && !vm.IsFileViewerVisible &&
                vm.OpenFiles.Count == 0, "switching back revokes the old click target");
            Click(window, toggle);
            Search("fo+");
            WaitFor(() => status.Text == "1" && Exact(8), "valid fo+ matches Foo without a fallback notice");
            Search("(?=foo)");
            WaitFor(() => Results().Length == 0 && status.IsEffectivelyVisible &&
                status.Text is "不支持此正则表达式。" or "Unsupported regular expression.",
                "unsupported lookahead fails closed instead of using a backtracking engine");
            Search("foo(");
            WaitFor(Fallback, "fresh invalid pattern restores exactly the original UTF-16 coordinates");
            Click(window, Results().Single());
            WaitFor(() => vm.ActiveInspectorFile is { LineRange: "1", Column: 6 } file && file.FullPath == path &&
                vm.IsFileViewerVisible && panel.FindControl<ItemsControl>("FileLines")?.ContainerFromIndex(0) is
                    { IsEffectivelyVisible: true, DataContext: InspectorFileLine { Number: 1, Text: "call(Foo(bar));", IsTarget: true } },
                "the real fallback result opens the verified source line at column six");
            Require(vm.VisibleContentResults.Count == 0 && vm.VisibleContentQuery == "" &&
                File.ReadAllText(path) == text && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "leaving Files clears query ownership without changing source or conversation");
            Console.WriteLine("Visible Files: default 0; fo+ [5,8); invalid foo( literal [5,9), src/calls.ts:1:6; lookahead refused.");

            Button[] Results() => panel.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("visible-content-result")).ToArray();
            bool Exact(int end) => Results() is [{ Content: "src/calls.ts:1:6", DataContext: VisibleContentHit
                { Path: "src/calls.ts", LineNumber: 1, MatchRanges: [{ Start: 5, End: var actual }] } }] && actual == end;
            bool Fallback() => Exact(9) && status.IsEffectivelyVisible &&
                status.Text is "1 · 正则表达式无效，已按字面文本搜索。" or "1 · Invalid regular expression. Searched as literal text.";
            void Search(string query)
            {
                Require(input.Focus(), "visible content input accepts focus");
                input.SelectAll();
                window.KeyTextInput(query);
                Pump(60);
                Require(input.Text == query, "native text input reached the content field");
                Click(window, submit);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }
    }
}
