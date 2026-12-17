using System.Collections;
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
    internal static void NativeProjectContentSearch(bool checkRegex = false)
    {
        // Frozen workspace Files/Contents case 7a888e5aa4ef2947.
        var fixture = Directory.CreateTempSubdirectory("libercode-project-contents-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var notes = Path.Combine(root, "notes.md");
            var words = Path.Combine(root, "words.ts");
            File.WriteAllText(notes, "needle on its own\n");
            File.WriteAllText(words, "header\nneedle, Needle\n");
            File.WriteAllText(Path.Combine(root, "excluded.md"), "needles éneedle unneedle");
            File.WriteAllText(Path.Combine(root, "needle-filename.txt"), "Filename match only.");
            const string sourceLine = "call(Foo(bar));";
            var calls = Path.Combine(root, "src", "calls.ts");
            if (checkRegex)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(calls)!);
                File.WriteAllText(calls, sourceLine + "\n");
            }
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
                WaitFor(() => Visible<TextBox>("FileTreeSearchField") is not null &&
                    vm.VisibleFileTreeNodes.Any(node => node.RelativePath == "needle-filename.txt"),
                    "the native Files page defaults to the mounted filename tree");
                var filename = Visible<TextBox>("FileTreeSearchField")!;
                Enter(filename, "needle");
                WaitFor(() => vm.VisibleFileTreeNodes.Select(node => node.RelativePath)
                    .SequenceEqual(["needle-filename.txt"]), "filename mode still filters paths, not contents");
                var mode = Visible<ToggleButton>("FilesContentSearchModeButton") ??
                    throw new InvalidOperationException("W1029 red: mounted Files must offer explicit workspace Contents search.");
                Require(mode.IsChecked == false, "Contents is explicitly opt-in from the default filename mode");
                Activate(mode);
                WaitFor(() => mode.IsChecked == true && Visible<TextBox>("FilesContentSearchField") is not null &&
                    Visible<TextBox>("FileTreeSearchField") is null, "real Contents action opens its own input and hides filename filter");
                var query = Visible<TextBox>("FilesContentSearchField")!;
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
                Require(target.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "needle, Needle"),
                    "the native result renders its exact source preview");
                Activate(target);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == words && vm.IsFileViewerVisible &&
                    vm.InspectorFileLines.Any(line => line is { Number: 2, IsTarget: true } && line.Text == "needle, Needle"),
                    "the real scoped result opens the existing file preview at matched line two");
                Require(File.ReadAllText(notes) == "needle on its own\n" && File.ReadAllText(words) == "header\nneedle, Needle\n",
                    "searching and opening a result preserve exact local bytes");
                Console.WriteLine("Native Files Contents: default filename mode, exact case/whole-word ranges, scoped preview line.");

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
