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
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceRangeReview(bool large = false, bool fourDigit = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string note = "Keep this guarded.", sentinel = "prior clipboard";
        var fixture = Directory.CreateTempSubdirectory("lc-source-range-note-");
        var first = fourDigit ? 1020 : large ? 220 : 7;
        var last = first + 9;
        var rows = Enumerable.Range(1, fourDigit ? 1120 : large ? 240 : 24).Select(i => $"const item{i:D2} = {i};").ToArray();
        var original = string.Join('\n', rows) + "\n";
        var selectedText = string.Join('\n', rows[(first - 1)..last]);
        var shifted = "// external 1\n// external 2\n// external 3\n// external 4\n" + original;
        var ambiguous = selectedText + "\n" + shifted;
        try
        {
            var checkout = fixture.CreateSubdirectory("checkout").FullName;
            var path = Path.Combine(checkout, "source.ts");
            File.WriteAllText(path, original);
            var otherPath = Path.Combine(checkout, "peer.txt");
            if (large) File.WriteAllText(otherPath, "independent file");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:source-range-note", checkout);
            var thread = store.CreateThread("source-range-note", "Fixture", "Source range", Selection);
            var originalDraft = large ? "Independent unsent owner draft" : "";
            var peer = large ? store.CreateThread("source-range-note", "Fixture", "Independent", Selection) : null;
            if (large)
            {
                store.WriteComposerDraft(thread.ThreadId, originalDraft);
                store.WriteComposerDraft(peer!.ThreadId, "independent peer draft");
            }
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "fixture.sqlite"));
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
                if (large)
                {
                    Require(vm.InspectorFileLines.Count == 201 && SourceRow(16, rows[15]) && File.ReadAllText(path) == original &&
                        vm.CanStartSourceRangeReview && typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(vm) is string complete &&
                        complete == original && vm.ComposerText == originalDraft && reader.ReadComposerDraft(peer!.ThreadId) == "independent peer draft",
                        "actual bounded source viewport is mounted for the unchanged complete local fixture");
                    Type(Visible<TextBox>("SourceRangeReviewFirst")!, "40");
                    Type(Visible<TextBox>("SourceRangeReviewLast")!, "240");
                    Press(Visible<Button>("StartSourceRangeReview")!);
                    Require(!vm.HasSourceRangeReview && Visible<Button>("CopySourceRangeReview") is not { IsEffectivelyEnabled: true } &&
                        RangeRefused(), "201 selected lines remain refused even in complete larger source");
                }
                Type(Visible<TextBox>("SourceRangeReviewFirst")!, first.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Type(Visible<TextBox>("SourceRangeReviewLast")!, last.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (large)
                {
                    Require(vm.SourceRangeReviewFirst == (fourDigit ? "1020" : "220") &&
                        vm.SourceRangeReviewLast == (fourDigit ? "1029" : "229") &&
                        vm.CanStartSourceRangeReview && typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(vm) is string source &&
                        source == original, "exact short range fields match the complete admitted source");
                    if (fourDigit)
                    {
                        Require(Visible<TextBox>("SourceRangeReviewFirst") is { MaxLength: 4, Text: "1020" } &&
                            Visible<TextBox>("SourceRangeReviewLast") is { MaxLength: 4, Text: "1029" },
                            "actual native range fields admit both exact four-digit values without truncation");
                        Console.WriteLine("Native four-digit range preflight: exact 1120-line complete fixture, physical L1020-L1029 inputs, 201 selected lines refused.");
                    }
                    else Console.WriteLine("Native large range preflight: exact 240-line fixture, actual 200-row source viewport and mounted L220-L229 inputs; 201 selected lines refused.");
                }
                Press(Visible<Button>("StartSourceRangeReview")!);
                if (large && !fourDigit && !vm.HasSourceRangeReview && RangeRefused() &&
                    Visible<Button>("CopySourceRangeReview") is not { IsEffectivelyEnabled: true } &&
                    File.ReadAllText(path) == original && vm.ComposerText == originalDraft)
                    Console.WriteLine("Native large range old outcome: actual valid L220-L229 refuses the whole 240-line source, no review owner.");
                WaitFor(() => Visible<TextBlock>("SourceRangeReviewLabel")?.Text == $"L{first} to L{last}" &&
                    Visible<TextBox>("SourceRangeReviewEditor") is not null, large
                    ? "native large range red: exact short range beyond 200 in a complete source must own the native note editor"
                    : "the initial source range owns the note editor");
                Type(Visible<TextBox>("SourceRangeReviewEditor")!, note);
                File.WriteAllText(path, shifted);
                Press(Visible<Button>("ReloadSourceRangeReview")!);
                WaitFor(() => ReferenceEquals(vm.ActiveInspectorFile, ownedFile) && SourceRow(1, "// external 1") &&
                    SourceRow(20, rows[15]) && Visible<TextBlock>("SourceRangeReviewLabel")?.Text == $"L{first + 4} to L{last + 4}" &&
                    Visible<TextBox>("SourceRangeReviewEditor")?.Text == note &&
                    Visible<Button>("CopySourceRangeReview") is { IsEffectivelyEnabled: true },
                    "real recheck relocates the unchanged note in the same owned preview");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing clipboard");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Press(Visible<Button>("CopySourceRangeReview")!);
                var expected = $"```text\nsource.ts L{first + 4} to L{last + 4}\n{note}\n```\n\n```ts\n{selectedText}\n```";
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
                Require(ReadClipboard() == sentinel && File.ReadAllText(path) == ambiguous && vm.ComposerText == originalDraft &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                    "refusal never copies stale data, edits source, or sends the note");
                if (large)
                {
                    Require(reader.ReadComposerDraft(thread.ThreadId) == originalDraft &&
                        reader.ReadComposerDraft(peer!.ThreadId) == "independent peer draft" &&
                        reader.GetThread(peer!.ThreadId)!.Turns.Count == 0 && reader.ReadComposerQueue().Count == 0 &&
                        File.ReadAllText(otherPath) == "independent file", "independent SQLite and peer source are untouched");
                    if (fourDigit)
                    {
                        Console.WriteLine("Native four-digit range accepted: actual L1020-L1029 input to L1024-L1033 recheck, exact source/note clipboard and duplicate refusal; unchanged drafts and file.");
                        return;
                    }
                    // Exercise the exact bounded production locator, without
                    // additional filesystem access or any larger rendered source.
                    var bounded = string.Join('\n', Enumerable.Range(1, 4096).Select(i => $"r{i:D4}")) + "\n";
                    var over = bounded + "r4097\n";
                    var characterLimit = new string('x', 65535) + "\n";
                    Require(FileReviewRangeRelocation.Relocate(bounded, bounded, 3897, 4096) is { } admitted && admitted == (3897, 4096) &&
                        FileReviewRangeRelocation.Relocate(characterLimit, characterLimit, 1, 1) is { } characterAdmission && characterAdmission == (1, 1) &&
                        FileReviewRangeRelocation.Relocate(bounded, bounded, 3896, 4096) is null &&
                        FileReviewRangeRelocation.Relocate(over, over, 4000, 4001) is null &&
                        FileReviewRangeRelocation.Relocate(bounded, "new\n" + bounded, 3897, 4096) is null &&
                        FileReviewRangeRelocation.Relocate(new string('x', 65537), new string('x', 65537), 1, 1) is null,
                        "exact 4096 document rows and 200 selected limit, larger document and over-budget text refused");
                    Console.WriteLine("Native large range controls: actual 201-span refusal, exact 4096-row/200-selected/65536-character locator bounds and independent durable state.");
                    Console.WriteLine("Native large range accepted: actual L220-L229 to L224-L233, exact clipboard note/source, duplicate refusal and no draft or file mutation.");
                }
                else Console.WriteLine("Native source range review: exact L7–L16 to L11–L20, literal note/source clipboard, ambiguous refusal.");

                bool RangeRefused() => vm.SourceRangeReviewStatus is "请选择当前文件中唯一的有效行范围。" or
                    "Choose a unique valid line range in the current file.";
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
