using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceRangeReview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string note = "Keep this guarded.", sentinel = "prior clipboard";
        var fixture = Directory.CreateTempSubdirectory("lc-source-range-note-");
        var rows = Enumerable.Range(1, 24).Select(i => $"const item{i:D2} = {i};").ToArray();
        var original = string.Join('\n', rows) + "\n";
        var selectedText = string.Join('\n', rows[6..16]);
        var shifted = "// external 1\n// external 2\n// external 3\n// external 4\n" + original;
        var ambiguous = selectedText + "\n" + shifted;
        try
        {
            var checkout = fixture.CreateSubdirectory("checkout").FullName;
            var path = Path.Combine(checkout, "source.ts");
            File.WriteAllText(path, original);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:source-range-note", checkout);
            var thread = store.CreateThread("source-range-note", "Fixture", "Source range", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var inspector = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 800, Height = 690, Content = inspector };
            window.Show();
            window.Activate();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Files");
                Button? TreeFile() => inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode { Name: "source.ts" });
                WaitFor(() => TreeFile() is { IsEffectivelyEnabled: true }, "native Files tree contains the exact local file");
                Press(TreeFile()!);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible && SourceRow(16, rows[15]),
                    "owned native Files source mounted the pre-insertion line sixteen");
                var ownedFile = vm.ActiveInspectorFile;
                var pane = Visible<Expander>("SourceRangeReviewPanel") ??
                    throw new InvalidOperationException("W1048 red: actual native owned source needs a review range editor.");
                WaitFor(() => pane.GetVisualDescendants().OfType<ToggleButton>().Any(t => t.IsEffectivelyVisible),
                    "native source review disclosure is realized");
                Press(pane.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.IsEffectivelyVisible));
                WaitFor(() => pane.IsExpanded && Visible<TextBox>("SourceRangeReviewFirst") is not null &&
                    Visible<TextBox>("SourceRangeReviewLast") is not null, "native range fields opened");
                Type(Visible<TextBox>("SourceRangeReviewFirst")!, "7");
                Type(Visible<TextBox>("SourceRangeReviewLast")!, "16");
                Press(Visible<Button>("StartSourceRangeReview")!);
                WaitFor(() => Visible<TextBlock>("SourceRangeReviewLabel")?.Text == "L7 to L16" &&
                    Visible<TextBox>("SourceRangeReviewEditor") is not null, "the initial source range owns the note editor");
                Type(Visible<TextBox>("SourceRangeReviewEditor")!, note);
                File.WriteAllText(path, shifted);
                Press(Visible<Button>("ReloadSourceRangeReview")!);
                WaitFor(() => ReferenceEquals(vm.ActiveInspectorFile, ownedFile) && SourceRow(1, "// external 1") &&
                    SourceRow(20, rows[15]) && Visible<TextBlock>("SourceRangeReviewLabel")?.Text == "L11 to L20" &&
                    Visible<TextBox>("SourceRangeReviewEditor")?.Text == note &&
                    Visible<Button>("CopySourceRangeReview") is { IsEffectivelyEnabled: true },
                    "real recheck relocates the unchanged note in the same owned preview");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing clipboard");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Press(Visible<Button>("CopySourceRangeReview")!);
                var expected = $"```text\nsource.ts L11 to L20\n{note}\n```\n\n```ts\n{selectedText}\n```";
                string? ReadClipboard() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                WaitFor(() => ReadClipboard() == expected, "actual Copy preserves exact new range, note and ten literal source lines");
                Require(File.ReadAllText(path) == shifted, "copy leaves authoritative in-place edit unchanged");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                File.WriteAllText(path, ambiguous);
                Press(Visible<Button>("ReloadSourceRangeReview")!);
                WaitFor(() => Visible<TextBlock>("SourceRangeReviewStatus")?.Text is { } status &&
                    (status.Contains("Could not confirm", StringComparison.Ordinal) || status.Contains("无法确认评审范围", StringComparison.Ordinal)) &&
                    Visible<TextBox>("SourceRangeReviewEditor")?.Text == note &&
                    Visible<Button>("CopySourceRangeReview") is not { IsEffectivelyEnabled: true } &&
                    Visible<Button>("ReloadSourceRangeReview") is not { IsEffectivelyEnabled: true },
                    "duplicate fragments refuse relocation and copying while preserving the typed note");
                Require(ReadClipboard() == sentinel && File.ReadAllText(path) == ambiguous && vm.ComposerText.Length == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                    "refusal never copies stale data, edits source, or sends the note");
                Console.WriteLine("Native source range review: exact L7–L16 to L11–L20, literal note/source clipboard, ambiguous refusal.");

                T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(x => x.Name == name && x.IsEffectivelyVisible);
                bool SourceRow(int line, string text) => inspector.FindControl<ItemsControl>("FileLines")!
                    .GetVisualDescendants().OfType<FindTextBlock>().Any(row => row.IsEffectivelyVisible && row.IsSourceLine &&
                        row.DataContext is InspectorFileLine state && state.Number == line && row.Text == text);
                void Press(Button button)
                {
                    button.BringIntoView();
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        button.Bounds is { Width: > 0, Height: > 0 } && window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "real pointer target: " + button.Name);
                    Click(window, button);
                }
                void Type(TextBox box, string text)
                {
                    box.BringIntoView();
                    Pump(80);
                    Require(box.Focus(), "actual review control accepts native keyboard input");
                    box.SelectAll();
                    window.KeyTextInput(text);
                    WaitFor(() => box.Text == text, "literal text was inserted in the mounted review control");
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
