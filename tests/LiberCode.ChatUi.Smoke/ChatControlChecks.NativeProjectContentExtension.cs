using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
    internal static void NativeProjectContentExtension()
    {
        // T3 82eacef WorkspaceSearchIndex.test.ts:1186 (not a declaration in the frozen ledger).
        var fixture = Directory.CreateTempSubdirectory("libercode-project-content-extension-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var notes = Path.Combine(root, "notes.md");
            var words = Path.Combine(root, "words.ts");
            const string notesText = "needle *.ts\n*.ts needle\n";
            const string wordsText = "needleSuffix\nneedle, needle.\néneedle\n";
            File.WriteAllText(notes, notesText);
            File.WriteAllText(words, wordsText);
            using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            db.WriteSetting("providers.enableUpdateChecks", "false");
            db.WriteSetting("providers.configured", "[]");
            db.WriteSetting("project.location:extension", root);
            var thread = db.CreateThread("extension", "Fixture", "Extension search", Selection);
            var vm = new MainWindowViewModel(db) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
            try
            {
                window.Show();
                vm.SelectInspectorTabCommand.Execute("Files");
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                WaitFor(() => Visible<ToggleButton>("FilesContentSearchModeButton") is not null &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == words),
                    "the real Files panel shows the owned TypeScript fixture");
                Press(Visible<ToggleButton>("FilesContentSearchModeButton")!);
                WaitFor(() => Visible<TextBox>("FilesContentSearchField") is not null,
                    "the real Contents input mounts");
                var input = Visible<TextBox>("FilesContentSearchField")!;
                var matchCase = Visible<ToggleButton>("FilesContentSearchMatchCase")!;
                var whole = Visible<ToggleButton>("FilesContentSearchWholeWord")!;
                var regex = Visible<ToggleButton>("FilesContentSearchRegex")!;
                var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
                if (matchCase.IsChecked != true) Press(matchCase);
                if (whole.IsChecked != true) Press(whole);
                Require(matchCase.IsChecked == true && whole.IsChecked == true && regex.IsChecked == false,
                    "literal Contents uses the reference Match Case and Whole Word options");

                Search("needle");
                WaitFor(() => Snapshot().SequenceEqual(["notes.md:1:0-6", "notes.md:2:5-11", "words.ts:2:0-6,8-14"]),
                    "W1121 preflight: mounted ordinary search contains Markdown and TypeScript whole-word hits.");
                Console.WriteLine("W1121 native preflight: mounted ordinary search contains Markdown and TypeScript whole-word hits.");
                Search("*.ts needle");
                if (vm.FileContentSearchResults is [{ RelativePath: "notes.md", LineNumber: 2 }])
                {
                    WaitFor(() => Snapshot().SequenceEqual(["notes.md:2:0-11"]),
                        "the old raw literal hit really appears in mounted Markdown results");
                    Console.WriteLine("W1121 native old outcome: extension syntax matched the literal Markdown line instead of TypeScript.");
                }
                Require(vm.FileContentSearchResults is [{ RelativePath: "words.ts", LineNumber: 2,
                            Ranges: [{ Start: 0, End: 6 }, { Start: 8, End: 14 }] }],
                    "W1121 red: literal *.ts needle must scope the query to TypeScript without changing the two match ranges.");
                WaitFor(() => Snapshot().SequenceEqual(["words.ts:2:0-6,8-14"]),
                    "the actual scoped row visibly renders both exact UTF-16 ranges");

                Search("*.TS needle");
                WaitFor(() => Snapshot().SequenceEqual(["words.ts:2:0-6,8-14"]),
                    "the extension constraint is case-insensitive even when the content search is case-sensitive");
                const string compound = "*.ts type:rust needle";
                File.AppendAllText(notes, compound + "\n");
                Search(compound);
                WaitFor(() => Snapshot().SequenceEqual(["notes.md:3:0-21"]),
                    "a query with an additional filter-shaped token retains raw literal behavior");
                Press(regex);
                Require(regex.IsChecked == true, "explicit regex mode mounts for the comparison");
                Search(@"\*\.ts needle");
                WaitFor(() => Snapshot().SequenceEqual(["notes.md:2:0-11"]),
                    "an explicitly escaped regex remains a regex of the literal source, not an extension scope");
                Press(regex);
                Search("*.ts needle");
                WaitFor(() => Snapshot().SequenceEqual(["words.ts:2:0-6,8-14"]),
                    "restore the scoped literal search before clicking its only result");
                var row = Rows().Single();
                Require(row.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                    (string.IsNullOrEmpty(block.Text)
                        ? string.Concat(block.Inlines?.OfType<Run>().Select(run => run.Text) ?? []) : block.Text) == "needle, needle."),
                    "the physical result shows the unchanged TypeScript line");
                Press(row);
                WaitFor(() => vm.ActiveInspectorFile is { LineRange: "2", Column: 1 } hit && hit.FullPath == words &&
                    vm.IsFileViewerVisible && vm.InspectorFileLines.Any(line => line is { Number: 2, IsTarget: true } &&
                        line.Text == "needle, needle."),
                    "the actual scoped row opens line two at the first UTF-16 column");
                Require(File.ReadAllText(notes) == notesText + compound + "\n" && File.ReadAllText(words) == wordsText &&
                    db.GetThread(thread.ThreadId)!.Turns.Count == 0 && db.ReadComposerQueue().Count == 0,
                    "filtering and opening the row preserves both sources and does not send anything");
                Console.WriteLine("W1121 native Files extension scope: exact TypeScript results, explicit regex unchanged, physical row opened.");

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
