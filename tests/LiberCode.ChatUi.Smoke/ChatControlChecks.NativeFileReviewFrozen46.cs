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
    internal static void NativeFileReviewFrozen46()
    {
        // Frozen reviewCommentContext.test.ts:46, both exact newline vectors.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "frozen-file-review-46", relative = "src/server.ts",
            note = "Check these", draft = "Independent unsent owner draft", sentinel = "before review copy";
        string[] lines = ["const a = 1;", "const b = 2;", "const c = 3;"];
        const string selected = "const b = 2;\nconst c = 3;";
        var root = Directory.CreateTempSubdirectory("lc-frozen-file-review-46-");
        try
        {
            foreach (var newline in new[] { "\r", "\r\n" })
            {
                var scenario = root.CreateSubdirectory(newline.Length == 1 ? "cr" : "crlf");
                var checkout = scenario.CreateSubdirectory("checkout");
                var src = checkout.CreateSubdirectory("src");
                var file = Path.Combine(src.FullName, "server.ts");
                var source = string.Join(newline, lines) + newline;
                File.WriteAllText(file, source);
                var originalBytes = File.ReadAllBytes(file);
                var core = FileReviewComment.Create(relative, source, 2, 3, note);
                Require(core is not null && core.FilePath == relative && core.Range == "L2 to L3" &&
                    core.Text == note && core.Source == selected && core.FormatSource() == "```ts\n" + selected + "\n```",
                    "frozen :46 exact production source projection normalizes lone CR and CRLF to LF only in requested lines");
                const string expected = "```text\nsrc/server.ts L2 to L3\nCheck these\n```\n\n```ts\nconst b = 2;\nconst c = 3;\n```";
                Require(core!.ToMarkdown() == expected, "production clipboard format contains only the two literal requested rows");

                var database = Path.Combine(scenario.FullName, "fixture.sqlite");
                using var store = new SqliteOrchestrationEngine(database);
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                store.WriteSetting("project.location:" + project, checkout.FullName);
                var thread = store.CreateThread(project, "Fixture", "Frozen line endings", Selection);
                var peer = store.CreateThread(project, "Fixture", "Independent peer", Selection);
                store.WriteComposerDraft(thread.ThreadId, draft);
                store.WriteComposerDraft(peer.ThreadId, "independent peer");
                using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var vm = new MainWindowViewModel(store) { ActiveThread = thread };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var inspector = new RightPanelTabs { DataContext = vm };
                var window = new Window { Width = 1000, Height = 880, Content = inspector };
                window.Show();
                window.Activate();
                try
                {
                    vm.SelectInspectorTabCommand.Execute("Files");
                    Button? TreeRow(string path) => inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                        button.CommandParameter is FileTreeNode row && row.RelativePath.Replace('\\', '/') == path);
                    WaitFor(() => TreeRow("src") is { IsEffectivelyEnabled: true }, "actual native folder row has exact source owner");
                    Press(TreeRow("src")!);
                    WaitFor(() => TreeRow(relative) is { IsEffectivelyEnabled: true }, "actual native file row has exact frozen source path");
                    Press(TreeRow(relative)!);
                    WaitFor(() => vm.ActiveInspectorFile?.FullPath == file && vm.IsFileViewerVisible &&
                        Enumerable.Range(1, 3).All(number => vm.InspectorFileLines.Any(row =>
                            row.Number == number && row.Text == lines[number - 1])) &&
                        vm.CanStartSourceRangeReview, "actual source viewport preserves all three frozen rows for this line-break kind");
                    var owned = vm.ActiveInspectorFile;
                    Require(typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(vm) is string complete &&
                        complete == source, "admitted source remains exact original CR or CRLF bytes");
                    var pane = Visible<Expander>("SourceRangeReviewPanel")!;
                    WaitFor(() => pane is not null && pane.GetVisualDescendants().OfType<ToggleButton>().Any(button => button.IsEffectivelyVisible),
                        "actual review disclosure is mounted");
                    Press(pane.GetVisualDescendants().OfType<ToggleButton>().Single(button => button.IsEffectivelyVisible));
                    WaitFor(() => pane.IsExpanded && Visible<TextBox>("SourceRangeReviewFirst") is not null &&
                        Visible<TextBox>("SourceRangeReviewLast") is not null, "real range inputs are open");
                    Type(Visible<TextBox>("SourceRangeReviewFirst")!, "2");
                    Type(Visible<TextBox>("SourceRangeReviewLast")!, "3");
                    Press(Visible<Button>("StartSourceRangeReview")!);
                    WaitFor(() => Visible<TextBlock>("SourceRangeReviewLabel")?.Text == "L2 to L3" &&
                        Visible<TextBox>("SourceRangeReviewEditor") is not null, "exact frozen L2-L3 owns the actual note editor");
                    Type(Visible<TextBox>("SourceRangeReviewEditor")!, note);
                    var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing clipboard");
                    clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                    Require(ReferenceEquals(vm.ActiveInspectorFile, owned) && vm.SourceRangeReviewText == note &&
                        Visible<Button>("CopySourceRangeReview") is { IsEffectivelyEnabled: true } &&
                        clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel, "actual owner and untouched clipboard before physical Copy");
                    Press(Visible<Button>("CopySourceRangeReview")!);
                    WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                        "physical review Copy returns exact LF-normalized selected lines and literal frozen note");
                    Require(File.ReadAllBytes(file).SequenceEqual(originalBytes) && vm.ComposerText == draft &&
                        reader.ReadComposerDraft(thread.ThreadId) == draft && reader.ReadComposerDraft(peer.ThreadId) == "independent peer" &&
                        reader.GetThread(thread.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                        reader.ReadComposerQueue().Count == 0 && reader.ReadReviewDraftReferences(thread.ThreadId).Count == 0 &&
                        ReferenceEquals(vm.ActiveInspectorFile, owned), "copy never changes source bytes, local owner, peer draft, turns, queue or attachments");
                    Console.WriteLine(newline.Length == 1
                        ? "Native file review frozen :46 CR: actual local source L2-L3 physical Copy preserves exact selected text, note, raw bytes and durable owner."
                        : "Native file review frozen :46 CRLF: actual local source L2-L3 physical Copy preserves exact selected text, note, raw bytes and durable owner.");

                    T? Visible<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                        .SingleOrDefault(control => control.Name == name && control.IsEffectivelyVisible);
                    void Press(Button button)
                    {
                        button.BringIntoView();
                        WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                            button.Bounds is { Width: > 0, Height: > 0 } &&
                            window.InputHitTest(Center(button, window)) is Visual hit &&
                            (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "exact physical review target " + button.Name);
                        Click(window, button);
                    }
                    void Type(TextBox box, string text)
                    {
                        box.BringIntoView();
                        Pump(80);
                        Require(box.Focus(), "actual mounted review textbox owns focus");
                        box.SelectAll();
                        window.KeyTextInput(text);
                        WaitFor(() => box.Text == text, "physical text edit retained in exact review textbox");
                    }
                }
                finally
                {
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("Native file review frozen :46 accepted: exact CR and CRLF source range extraction and physical review clipboard, without source or durable mutation.");
    }
}
