using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesDuplicateFootnote()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-local-duplicate-footnote";
        const string duplicate = "Duplicate ignored.";
        var paragraphs = Enumerable.Range(0, 60).Select(index =>
            $"Paragraph {index}. {string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet, consectetur adipiscing elit. ", 2))}").ToArray();
        var lines = new List<string>
        {
            "A footnote reference.[^1] Escaped \\[^1], code `[^1]`, [link](https://example.com/[^1]).", ""
        };
        lines.AddRange(paragraphs.Take(35).SelectMany(paragraph => new[] { paragraph, "" }));
        lines.AddRange(["Second ref[^note] and repeat[^1].", ""]);
        lines.AddRange(paragraphs.Skip(35).SelectMany(paragraph => new[] { paragraph, "" }));
        lines.AddRange(["```md", "[^fake]: inside code fence", "```", "", "[^1]: The footnote text.",
            "    Second paragraph of footnote 1.", "", "[^note]: First note definition.", "", "[^note]: " + duplicate]);
        var source = string.Join('\n', lines);
        var footnotes = TranscriptMarkdown.ReadFootnotes(source);
        Require(footnotes.Definitions.Select(note => source[note.Source]).SequenceEqual(new[] {
            "[^1]: The footnote text.\n    Second paragraph of footnote 1.", "[^note]: First note definition." }) &&
            footnotes.References.Select(note => (note.Id, note.Number, note.Occurrence)).SequenceEqual(new[] {
                ("1", 1, 1), ("note", 2, 1), ("1", 1, 2) }) &&
            footnotes.References.Select(note => source[note.Source]).SequenceEqual(new[] { "[^1]", "[^note]", "[^1]" }),
            "exact frozen original first definitions and source reference spans");

        const string guardSource = "A reference[^n].\n\n[^n]: First ordinary.\n\n[^n]: **Structured duplicate stays.**\n\n" +
            "[^n]: Long duplicate stays.\n    Continued duplicate stays.\n\n" +
            "[^unused]: No reference.\n\n[^unused]: Unreferenced duplicate stays.\n\n" +
            "```md\n[^n]: Fenced duplicate stays.\n```\n\n> [^n]: Nested duplicate stays.\n\nUnknown[^missing].";
        var folder = Directory.CreateTempSubdirectory("lc-native-files-duplicate-footnote-");
        try
        {
            var checkout = folder.CreateSubdirectory("checkout");
            var path = Path.Combine(checkout.FullName, "frozen.md");
            var guardPath = Path.Combine(checkout.FullName, "guards.md");
            var utf8 = new UTF8Encoding(false, true);
            File.WriteAllText(path, source, utf8);
            File.WriteAllText(guardPath, guardSource, utf8);
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Local duplicate footnote", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var writes = 0;
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = (_, _, _) =>
            {
                Interlocked.Increment(ref writes);
                return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
            };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(workspace, writer);
            var pane = new RightPanelTabs { DataContext = workspace };
            var window = new Window { Width = 1100, Height = 730, Content = pane, DataContext = workspace };
            try
            {
                window.Show(); window.Activate();
                workspace.SelectInspectorTabCommand.Execute("Files");
                var tree = pane.FindControl<ItemsControl>("InspectorFileTreeRows")!;
                var host = pane.FindControl<Border>("InspectorMarkdownHost")!;
                var edit = pane.FindControl<Button>("EditInspectorText")!;
                var editor = pane.FindControl<TextBox>("InspectorTextEditor")!;
                var eye = pane.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
                var body = Open(path, source);
                var refs = body.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.Classes.Contains("file-markdown-footnote-ref")).ToArray();
                var returns = body.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.Classes.Contains("file-markdown-footnote-back")).ToArray();
                Require(refs.Select(button => button.Content).SequenceEqual(new object[] { "[1]", "[2]", "[1]" }) &&
                    returns.Length == 2 && Visible(body, "The footnote text.") &&
                    Visible(body, "Second paragraph of footnote 1.") && Visible(body, "First note definition.") &&
                    Visible(body, "[^fake]: inside code fence"),
                    "exact local frozen source mounts three reference origins, two first definitions, continued and fenced text");
                var first = refs[0];
                var repeated = refs[2];
                var firstReturn = returns.Single(button => Avalonia.Automation.AutomationProperties.GetName(button) is
                    "Return to footnote reference 1" or "返回脚注引用 1");
                repeated.BringIntoView();
                WaitFor(() => PointerTarget(repeated) && !PointerTarget(first) && !PointerTarget(firstReturn),
                    "the second occurrence alone owns the mounted viewport");
                Click(window, repeated);
                WaitFor(() => PointerTarget(firstReturn), "physical repeated reference follows the first-definition destination");
                Click(window, firstReturn);
                WaitFor(() => PointerTarget(repeated) && !PointerTarget(first),
                    "physical return restores the exact second origin, not the first");
                Require(ReferenceEquals(host.Child, body) && workspace.InspectorTextDraft == source && Durable(),
                    "the normal physical navigation does not alter local source or durable state");
                Console.WriteLine("Native duplicate footnote preflight: frozen three physical origins and two first definitions, exact repeated-origin return, original file unchanged.");
                Require(!Visible(body, duplicate),
                    "native duplicate footnote red: an ordinary later duplicate must not render beside its already rendered first destination");

                Click(window, eye);
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source && !host.IsEffectivelyVisible,
                    "the normal source editor retains all raw authored bytes including the ignored duplicate");
                Require(editor.SelectionStart == 0 && editor.SelectionEnd == 12,
                    "rendered navigation preserves the source editor selection");
                Require(editor.Focus() && editor.IsFocused &&
                    Equals(typeof(RightPanelTabs).GetMethod("TryFocusInspectorEditorFind", hidden)!.Invoke(pane, [editor]), true),
                    "the existing editor Find command admits only the mounted native source input");
                var find = pane.FindControl<TextBox>("InspectorEditorFind")!;
                find.Text = duplicate;
                Require(find.Focus(), "the existing source Find input owns the keyboard");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                var offset = source.IndexOf(duplicate, StringComparison.Ordinal);
                WaitFor(() => editor.SelectionStart == offset && editor.SelectionEnd == offset + duplicate.Length,
                    "actual source Find selects exact original duplicate UTF-16 offsets");
                Require(Durable(), "preview suppression and raw source Find perform no file or session writes");
                Console.WriteLine("Native duplicate footnote source vector: raw editor Find and original UTF-16 duplicate range preserved.");

                var back = pane.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                Click(window, back);
                WaitFor(() => tree.IsEffectivelyVisible && !workspace.IsInspectorTextEditing,
                    "existing Back closes the exact source visit before opening guard file");
                var guard = Open(guardPath, guardSource);
                Require(new[] { "Structured duplicate stays.", "Long duplicate stays.", "Continued duplicate stays.",
                    "Unreferenced duplicate stays.", "Fenced duplicate stays.", "Nested duplicate stays.", "Unknown" }
                    .All(text => Visible(guard, text)), "structured, multiline, unreferenced, fenced, nested and unknown content stays visible");
                Require(guard.GetVisualDescendants().OfType<Button>().Count(button =>
                    button.Classes.Contains("file-markdown-footnote-ref")) == 1 && Durable(),
                    "only the existing recognized reference remains interactive, both source files unchanged");
                Console.WriteLine("Native duplicate footnote accepted: first-definition projection hides only the ordinary duplicate; physical return, raw source Find and unsupported guards are preserved.");

                MarkdownBody Open(string expectedPath, string expectedText)
                {
                    Button? file = null;
                    WaitFor(() => (file = tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: false } node &&
                        node.FullPath == expectedPath && ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand))) is not null,
                        "the actual registered local Files tree owns the exact file row");
                    Click(window, file!);
                    WaitFor(() => workspace.ActiveInspectorFile?.FullPath == expectedPath && workspace.CanStartInspectorTextEdit &&
                        typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(workspace) is string raw &&
                        raw == expectedText, "the exact owned local file has loaded through its existing route");
                    Click(window, edit);
                    WaitFor(() => editor.IsEffectivelyVisible && editor.Text == expectedText && eye.IsEffectivelyVisible &&
                        eye.IsEffectivelyEnabled && eye.IsChecked != true, "the actual editor exposes its normal Markdown render action");
                    editor.SelectionStart = 0; editor.SelectionEnd = 12;
                    Click(window, eye);
                    WaitFor(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible &&
                        host.Child is MarkdownBody mounted && mounted.SourceText == expectedText, "the actual local Markdown preview mounted exact bytes");
                    Pump(150);
                    return (MarkdownBody)host.Child!;
                }
                bool PointerTarget(Control target) => target.IsEffectivelyVisible &&
                    target.Bounds is { Width: > 0, Height: > 0 } &&
                    target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window) is { } point &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(target, hit) || target.IsVisualAncestorOf(hit));
                bool Durable() => writes == 0 && File.ReadAllBytes(path).SequenceEqual(utf8.GetBytes(source)) &&
                    File.ReadAllBytes(guardPath).SequenceEqual(utf8.GetBytes(guardSource)) &&
                    reader.GetThread(thread.ThreadId) is { Turns.Count: 0 } && reader.ReadComposerQueue().Count == 0 &&
                    reader.ReadComposerDraft(thread.ThreadId) is null or "";
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            }
        }
        finally { folder.Delete(recursive: true); }

        static bool Visible(MarkdownBody body, string text) =>
            body.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                (block.Text ?? block.Inlines?.Text ?? "").Contains(text, StringComparison.Ordinal));
        static void WaitFor(Func<bool> ready, string message)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), message);
        }
    }
}
