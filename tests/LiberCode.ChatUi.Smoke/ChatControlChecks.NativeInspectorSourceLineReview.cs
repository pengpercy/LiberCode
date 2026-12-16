using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceLineReview()
    {
        // Frozen T3 source preview line-note reconciliation case dd85d6f8905b8e19.
        var fixture = Directory.CreateTempSubdirectory("libercode-inline-source-review-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string initial = "const first = 1;\nconst second = 2;\nconst third = 3;\n";
        const string replacement = "const replacement = 4;\n";
        const string draft = "Unsent annotation for original line three.";
        try
        {
            var checkout = fixture.CreateSubdirectory("checkout").FullName;
            var path = Path.Combine(checkout, "source.ts");
            File.WriteAllText(path, initial);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:source-note", checkout);
            var thread = store.CreateThread("source-note", "Fixture", "Source note", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var inspector = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 800, Height = 690, Content = inspector };
            window.Show();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Files");
                Button? TreeFile() => inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode { Name: "source.ts" });
                WaitFor(() => TreeFile() is { IsEffectivelyEnabled: true }, "native Files tree contains the real owned source file");
                ClickExact(TreeFile()!);
                var lines = inspector.FindControl<ItemsControl>("FileLines")!;
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible && lines.IsEffectivelyVisible &&
                    SourceRow(3, "const third = 3;") is not null,
                    "actual native source preview mounted the third line of the selected file");
                var third = Gutter(3) ??
                    throw new InvalidOperationException("W1031 red: actual mounted source line three needs an inline review gutter action.");
                ClickExact(third);
                WaitFor(() => Editor() is { IsFocused: true, Text.Length: 0 }, "third-line gutter opens a fresh focused inline note editor");
                var stale = Editor()!;
                Require(stale.GetVisualAncestors().Any(x => x is ContentControl { DataContext: InspectorFileLine { Number: 3 } }),
                    "the editor is mounted on the authoritative third source row");
                window.KeyTextInput(draft);
                WaitFor(() => stale.Text == draft, "real keyboard input edits only the unsent third-line note");
                Require(File.ReadAllText(path) == initial && vm.ComposerText.Length == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "an unsent review note cannot edit the source, change the chat draft or send a turn");

                // Simulate an authoritative external file replacement while the same preview
                // remains selected. Reuse its existing disk reload entry, not the note API or tab navigation.
                var selected = vm.ActiveInspectorFile!;
                File.WriteAllText(path, replacement);
                typeof(MainWindowViewModel).GetMethod("ReloadInspectorFilePreview", hidden)!.Invoke(vm, [selected]);
                WaitFor(() => ReferenceEquals(vm.ActiveInspectorFile, selected) && vm.IsFileViewerVisible &&
                    SourceRow(1, "const replacement = 4;") is not null && SourceRow(3, "const third = 3;") is null &&
                    Editor() is null && !stale.IsAttachedToVisualTree(),
                    "same open preview reconciles authoritative one-line content and retires the old third-line editor");
                var first = Gutter(1);
                Require(first is not null && Gutter(3) is null, "only the surviving line still offers a gutter action");
                ClickExact(first!);
                WaitFor(() => Editor() is { IsFocused: true, Text.Length: 0 } current && !ReferenceEquals(current, stale) &&
                    current.GetVisualAncestors().Any(x => x is ContentControl { DataContext: InspectorFileLine { Number: 1 } }),
                    "surviving line opens a separate empty review draft, never the old third-line text");
                Require(File.ReadAllText(path) == replacement && vm.ComposerText.Length == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "preview reconciliation only reads the authoritative replacement; it never applies or sends either note");
                Console.WriteLine("Native source review: unsent third-line note retires on same-preview shrink; surviving gutter starts empty.");

                FindTextBlock? SourceRow(int line, string text) =>
                    lines.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(row =>
                        row.IsEffectivelyVisible && row.IsSourceLine && row.DataContext is InspectorFileLine state &&
                        state.Number == line && row.Text == text);
                Button? Gutter(int line) => lines.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Name == "SourceLineReviewGutter" &&
                    button.DataContext is InspectorFileLine row && row.Number == line);
                TextBox? Editor() => inspector.GetVisualDescendants().OfType<TextBox>()
                    .SingleOrDefault(text => text.IsEffectivelyVisible && text.Name == "SourceLineReviewEditor");
                void ClickExact(Button control)
                {
                    control.BringIntoView();
                    WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                        control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(Center(control, window)) is Visual hit &&
                        (ReferenceEquals(control, hit) || control.IsVisualAncestorOf(hit)),
                        "actual native pointer hit belongs to " + control.Name);
                    Click(window, control);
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
