using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen apps/mobile/src/lib/markdownTextDirection.test.ts:6–21 (831525d477b52124).
    internal static void NativeFilesMarkdownListBidi()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-local-markdown-bidi";
        const string heading = "للنمو والتقوية";
        const string firstTail = "، Haarserum 100 مل، 14,95 €. سيروم مخصص للشعر الطويل بالكافيين، أغلى واحد في القائمة.";
        const string secondTail = "، زيت إكليل الجبل للفروة والشعر، موجه للشعر اللي بيخف.";
        const string first = "Plantur" + firstTail;
        const string second = "Bali Curls" + secondTail;
        const string source = "## " + heading + "\n\n- **Plantur**" + firstTail + "\n- **Bali Curls**" + secondTail;
        const string visibleCopy = heading + "\n\n- " + first + "\n- " + second;
        const string code = "const a = 'مرحبا';";
        const string taskProse = "npm تشغيل الأوامر من المجلد الرئيسي ";
        const string guardSource = "- A plain English list item\n\n" +
            "- [ ] " + taskProse + "`npm --version` [دليل](guide.md)\n\n" + "```\n" + code + "\n```";
        const string referenceText = "First footnote reference";
        const string definitionText = "The original note definition.";
        const string multilineIntro = "The footnote text.";
        const string multilineContinuation = "Second paragraph of footnote 1.";
        const string precedingProse = "Independent prose before multiline note.";
        const string followingProse = "Independent prose after multiline note.";
        var padding = string.Join("\n\n", Enumerable.Range(0, 30).Select(index => $"Filler paragraph {index}."));
        var footnoteSource = referenceText + "[^note].\n\n" + padding +
            "\n\nSecond footnote reference[^note].\n\nEscaped \\[^note], code `[^note]`, [link](https://example.invalid/[^note])." +
            "\n\n" + padding + "\n\n```md\n[^note]: fence is literal\n```\n\n[^note]: " + definitionText + "\n";
        footnoteSource += "\n" + padding + "\n\nFirst multiline reference[^1].\n\n" + padding +
            "\n\nSecond multiline reference[^1].\n\n" + padding + "\n\n" + precedingProse +
            "\n\n[^1]: " + multilineIntro + "\n    " + multilineContinuation + "\n\n" + followingProse + "\n";
        var utf8 = new UTF8Encoding(false, true);
        var folder = Directory.CreateTempSubdirectory("lc-native-files-list-bidi-");
        try
        {
            var checkout = folder.CreateSubdirectory("checkout");
            var path = Path.Combine(checkout.FullName, "mixed.md");
            var nextPath = Path.Combine(checkout.FullName, "guards.md");
            var footnotePath = Path.Combine(checkout.FullName, "footnotes.md");
            const string duplicateHeading = "Repeated topic";
            var headingsPath = Path.Combine(checkout.FullName, "headings.md");
            var headingsSource = "# " + duplicateHeading + "\n\nFirst section.\n\n" + padding +
                "\n\n```md\n# This is literal fenced code\n```\n\n# " + duplicateHeading +
                "\n\nSecond section.\n\n" + padding + "\n";
            var headingsBytes = utf8.GetBytes(headingsSource);
            File.WriteAllBytes(headingsPath, headingsBytes);
            var largeHeadingsPath = Path.Combine(checkout.FullName, "large-headings.md");
            var largeHeadingsBytes = utf8.GetBytes("# Large first heading\n\n" +
                string.Concat(Enumerable.Repeat(new string('k', 120) + "\n\n", 8704)) + "# Large last heading\n");
            File.WriteAllBytes(largeHeadingsPath, largeHeadingsBytes);
            byte[] exact = utf8.GetBytes(source), guardBytes = utf8.GetBytes(guardSource);
            File.WriteAllBytes(path, exact);
            File.WriteAllBytes(nextPath, guardBytes);
            File.WriteAllText(footnotePath, footnoteSource, utf8);
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Local Markdown reading", Selection);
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
            var window = new Window
            {
                Width = 1100, Height = 730, Content = pane, DataContext = workspace, FlowDirection = FlowDirection.LeftToRight
            };
            try
            {
                window.Show();
                window.Activate();
                workspace.SelectInspectorTabCommand.Execute("Files");
                var tree = pane.FindControl<ItemsControl>("InspectorFileTreeRows")!;
                var host = pane.FindControl<Border>("InspectorMarkdownHost")!;
                var edit = pane.FindControl<Button>("EditInspectorText")!;
                var editor = pane.FindControl<TextBox>("InspectorTextEditor")!;
                var eye = pane.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
                var body = OpenPreview(path, source);
                WaitFor(() => Find(body, first) is { } a && ValidLayout(a) &&
                              Find(body, second) is { } b && ValidLayout(b),
                    "both exact frozen Latin-leading Arabic list rows have native text layout in the owned Files preview");
                var frozen = new[] { (Find(body, first)!, "Plantur"), (Find(body, second)!, "Bali Curls") };
                Require(frozen.All(pair => pair.Item1.Inlines!.OfType<Run>().Any(run =>
                    run.Text == pair.Item2 && run.FontWeight == FontWeight.SemiBold)),
                    "each real list keeps the exact styled Latin name before the Arabic text");
                var clipboard = window.Clipboard!;
                CopyVisible(visibleCopy);
                Require(File.ReadAllBytes(path).SequenceEqual(exact) && workspace.InspectorTextDraft == source,
                    "visible rendered copy adds no directional controls and the authored Markdown bytes stay intact");
                Console.WriteLine("Native local Markdown list preflight: exact two frozen rows with bold names, physical selection/copy, unchanged source.");

                Require(frozen.All(pair => pair.Item1.FlowDirection == FlowDirection.RightToLeft),
                    "W-local-bidi red: both Latin-leading Arabic list rows need native right-to-left prose layout");

                foreach (var (row, _) in frozen)
                {
                    var a = row.TextLayout.HitTestTextPosition(0).Center;
                    var b = row.TextLayout.HitTestTextPosition(1).Center;
                    Require(a.X < b.X && Math.Abs(a.Y - b.Y) < 1, "the first Latin letters lay out left to right within each RTL row");
                    var grid = row.GetVisualAncestors().OfType<Grid>().First(g => g.Classes.Contains("markdownListRow"));
                    var gutter = grid.Children.OfType<TextBlock>().Single();
                    Require(gutter.Text == "•" && Grid.GetColumn(gutter) == 0 && grid.FlowDirection == FlowDirection.LeftToRight &&
                            gutter.FlowDirection == FlowDirection.LeftToRight,
                        "only the list text changes direction, not the gutter, indentation grid or native pane");
                }
                CopyVisible(visibleCopy);
                Click(window, eye);
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source && !host.IsEffectivelyVisible,
                    "switching back displays the exact unmodified Markdown in its existing native source editor");

                var back = pane.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                Click(window, back);
                WaitFor(() => tree.IsEffectivelyVisible && !workspace.IsInspectorTextEditing && !workspace.IsFileViewerVisible,
                    "the normal Files back button leaves source editing and exposes the original owned tree");
                var guard = OpenPreview(nextPath, guardSource);
                FindTextBlock? english = null, task = null, fence = null;
                SelectableTextBlock? pill = null;
                CheckBox? box = null;
                WaitFor(() => (english = Find(guard, "A plain English list item")) is not null &&
                    (task = guard.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(x =>
                        x.Classes.Contains("markdownProse") && Text(x).StartsWith(taskProse.TrimEnd(), StringComparison.Ordinal))) is not null &&
                    (fence = guard.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(x =>
                        x.Classes.Contains("markdownCodeText") && Text(x).TrimEnd('\n') == code)) is not null &&
                    (pill = guard.GetVisualDescendants().OfType<SelectableTextBlock>().SingleOrDefault(x =>
                        x.Classes.Contains("markdownInlineCodeText") && x.Text == "npm --version")) is not null &&
                    (box = guard.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault()) is not null,
                    "the next owned file mounts the English item, RTL task, literal inline and fenced code, and original checkbox");
                Require(english!.FlowDirection == FlowDirection.LeftToRight && task!.FlowDirection == FlowDirection.RightToLeft &&
                        fence!.FlowDirection == FlowDirection.LeftToRight && pill!.FlowDirection == FlowDirection.LeftToRight &&
                        guard.FlowDirection == FlowDirection.LeftToRight && box is { IsChecked: false, IsEnabled: true,
                            FlowDirection: FlowDirection.LeftToRight },
                    "a reading-direction change never mirrors English text, code, the list container or checkbox");
                Require(task!.Inlines!.OfType<Run>().Any(run => run.Text == "دليل") &&
                        !task.GetVisualDescendants().OfType<Button>().Any(),
                    "the relative Markdown link is still an inert styled-preview label, not a navigation action");
                Pump(550);
                Require(writes == 0 && File.ReadAllBytes(path).SequenceEqual(exact) &&
                        File.ReadAllBytes(nextPath).SequenceEqual(guardBytes) && workspace.InspectorTextDraft == guardSource &&
                        reader.GetThread(thread.ThreadId) is { Turns.Count: 0 } && reader.ReadComposerQueue().Count == 0 &&
                        reader.ReadComposerDraft(thread.ThreadId) is null or "",
                    "opening, rendering and copying do not write files or submit a message");

                Console.WriteLine("Native local Markdown list accepted: both frozen RTL rows, native Latin glyph order, exact clipboard and source, LTR gutter/code/tasks unchanged.");

                back = pane.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                Click(window, back);
                WaitFor(() => tree.IsEffectivelyVisible && !workspace.IsInspectorTextEditing,
                    "the existing Back action restores the owned Files tree before opening footnotes");
                var footnotes = OpenPreview(footnotePath, footnoteSource, selectPrefix: referenceText.Length);
                var viewport = pane.FindControl<ScrollViewer>("InspectorFileViewport")!;
                var referenceButtons = footnotes.GetVisualDescendants().OfType<Button>()
                    .Where(item => item.Classes.Contains("file-markdown-footnote-ref") &&
                        AutomationProperties.GetName(item) is "Go to footnote note" or "跳到脚注 note").ToArray();
                var definitionRows = footnotes.GetVisualDescendants().OfType<Control>()
                    .Where(item => item.Classes.Contains("file-markdown-footnote-definition") && item.GetVisualDescendants().OfType<Button>()
                        .Any(button => AutomationProperties.GetName(button) is "Return to footnote reference note" or "返回脚注引用 note")).ToArray();
                Require(referenceButtons.Length == 2 && definitionRows.Length == 1,
                    "Files footnote red: two real in-document references navigate to one definition, while the escaped/code/link/fence shapes stay passive");
                var definition = definitionRows.Single();
                var footnoteBack = definition.GetVisualDescendants().OfType<Button>()
                    .Single(item => item.Classes.Contains("file-markdown-footnote-back"));
                Require(referenceButtons.All(item =>
                        AutomationProperties.GetName(item) is "Go to footnote note" or "跳到脚注 note") &&
                    AutomationProperties.GetName(footnoteBack) is "Return to footnote reference note" or "返回脚注引用 note",
                    "reference and return buttons announce the local footnote id");
                Require(definition.GetVisualDescendants().Prepend(definition).OfType<TextBlock>().Any(row =>
                    (row.Text ?? row.Inlines?.Text ?? "").Contains(definitionText, StringComparison.Ordinal)),
                    "the single owned destination displays the actual definition body");

                var firstReference = referenceButtons[0];
                var secondReference = referenceButtons[1];
                secondReference.BringIntoView();
                WaitFor(() => IsPointerTarget(secondReference) && !IsPointerTarget(firstReference) && !IsPointerTarget(footnoteBack),
                    "the second occurrence and neither the first reference nor its far-away definition is in view");
                var secondOffset = viewport.Offset.Y;
                Click(window, secondReference);
                WaitFor(() => IsPointerTarget(footnoteBack) && viewport.Offset.Y > secondOffset + 100,
                    "physically activating the second reference scrolls the same preview to the definition");
                Click(window, footnoteBack);
                WaitFor(() => IsPointerTarget(secondReference) && !IsPointerTarget(firstReference),
                    "the real Back pointer action returns to the second occurrence, not the first reference");
                firstReference.BringIntoView();
                WaitFor(() => IsPointerTarget(firstReference), "the first reference is a real native pointer target");
                Click(window, firstReference);
                WaitFor(() => IsPointerTarget(footnoteBack), "the first reference navigates to the same owned definition");
                Click(window, footnoteBack);
                WaitFor(() => IsPointerTarget(firstReference) && !IsPointerTarget(secondReference),
                    "the same Back action now remembers and returns to the first exact occurrence");
                var multilineReferences = footnotes.GetVisualDescendants().OfType<Button>()
                    .Where(item => item.Classes.Contains("file-markdown-footnote-ref") &&
                        AutomationProperties.GetName(item) is "Go to footnote 1" or "跳到脚注 1").ToArray();
                Require(multilineReferences.Length == 2,
                    "native multiline Markdown footnote red: a real Files preview exposes both authored references to the continued definition");
                var multilineReturn = footnotes.GetVisualDescendants().OfType<Button>()
                    .Single(item => item.Classes.Contains("file-markdown-footnote-back") &&
                        AutomationProperties.GetName(item) is "Return to footnote reference 1" or "返回脚注引用 1");
                var multilineDefinition = multilineReturn.GetVisualAncestors().OfType<Control>()
                    .First(item => item.Classes.Contains("file-markdown-footnote-definition"));
                var multilineFirst = multilineReferences[0];
                var multilineSecond = multilineReferences[1];
                multilineSecond.BringIntoView();
                WaitFor(() => IsPointerTarget(multilineSecond) && !IsPointerTarget(multilineFirst) && !IsPointerTarget(multilineReturn),
                    "the second multiline reference is the only physically reachable occurrence before following it");
                var multilineOffset = viewport.Offset.Y;
                Click(window, multilineSecond);
                WaitFor(() => IsPointerTarget(multilineReturn) && viewport.Offset.Y > multilineOffset + 100 &&
                    DefinitionText(multilineIntro) && DefinitionText(multilineContinuation),
                    "the second clickable reference brings both original source lines of footnote 1 into the mounted viewport");
                Require(IndependentParagraph(precedingProse) && IndependentParagraph(followingProse),
                    "neighboring unindented prose remains outside the multiline footnote");
                Click(window, multilineReturn);
                WaitFor(() => IsPointerTarget(multilineSecond) && !IsPointerTarget(multilineFirst),
                    "the multiline destination returns to the exact second occurrence");
                multilineFirst.BringIntoView();
                WaitFor(() => IsPointerTarget(multilineFirst) && !IsPointerTarget(multilineSecond),
                    "the first multiline occurrence is also a separate real pointer target");
                Click(window, multilineFirst);
                WaitFor(() => IsPointerTarget(multilineReturn), "the first reference follows to the same multiline definition");
                Click(window, multilineReturn);
                WaitFor(() => IsPointerTarget(multilineFirst) && !IsPointerTarget(multilineSecond),
                    "following the first reference changes the destination's return to that exact first occurrence");

                bool DefinitionText(string text) => multilineDefinition.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    (block.Text ?? block.Inlines?.Text ?? "").Contains(text, StringComparison.Ordinal) &&
                    block.IsEffectivelyVisible && block.TranslatePoint(default, viewport) is { Y: var top } &&
                    top >= 0 && top + block.Bounds.Height <= viewport.Viewport.Height);
                bool IndependentParagraph(string text) => footnotes.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    !multilineDefinition.IsVisualAncestorOf(block) && (block.Text ?? block.Inlines?.Text) == text);

                Require(ReferenceEquals(host.Child, footnotes) && workspace.ActiveInspectorFile?.FullPath == footnotePath &&
                    workspace.ActiveThread?.ThreadId == thread.ThreadId && workspace.InspectorTextDraft == footnoteSource,
                    "navigation changes only the local rendered viewport, not the file, visit, or draft");
                Click(window, eye);
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == footnoteSource && !host.IsEffectivelyVisible,
                    "return to the existing source editor without rewriting its Markdown");
                Require(editor.SelectionStart == 0 && editor.SelectionEnd == referenceText.Length,
                    "preview footnote navigation preserves the existing source selection");
                Require(editor.Focus() && editor.IsFocused, "the existing source editor owns keyboard input for raw copy");
                clipboard.SetTextAsync("previous clipboard").GetAwaiter().GetResult();
                var sourceMods = Application.Current?.PlatformSettings?.HotkeyConfiguration.SelectAll
                    .FirstOrDefault(key => key.Key == Key.A)?.KeyModifiers;
                Require(sourceMods is KeyModifiers.Meta or KeyModifiers.Control, "the source editor has a real Select All gesture");
                Press(Key.A, PhysicalKey.A, sourceMods == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
                Press(Key.C, PhysicalKey.C, ClipboardModifier(Key.C));
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == footnoteSource,
                    "the existing source copy returns the exact original footnote syntax and literal guards");
                Require(writes == 0 && File.ReadAllBytes(footnotePath).SequenceEqual(utf8.GetBytes(footnoteSource)) &&
                    reader.GetThread(thread.ThreadId) is { Turns.Count: 0 } && reader.ReadComposerQueue().Count == 0,
                    "navigating and copying footnotes neither writes the file nor submits activity");

                BackToTree();
                var headingBody = OpenPreview(headingsPath, headingsSource);
                var headings = headingBody.GetVisualDescendants().OfType<FindTextBlock>()
                    .Where(block => Text(block) == duplicateHeading).ToArray();
                WaitFor(() => headings.Length == 2 &&
                    headings[0].TranslatePoint(default, viewport) is { Y: >= 0 } firstPlace && firstPlace.Y < viewport.Viewport.Height &&
                    headings[1].TranslatePoint(default, viewport) is { Y: var secondTop } && secondTop > viewport.Viewport.Height,
                    "the real small Files preview renders equal headings in source order with only the first in the initial viewport");
                var navigation = pane.FindControl<Button>("InspectorMarkdownHeadingNavigation");
                Require(navigation is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Flyout: Flyout },
                    "native Files Markdown heading navigation red: the real current rendered file has a mounted heading navigation action");
                var jump = (Flyout)navigation!.Flyout!;
                PhysicalClick(navigation);
                Button[] choices = [];
                WaitFor(() => jump.IsOpen && jump.Content is Control popup &&
                    (choices = popup.GetVisualDescendants().OfType<Button>()
                        .Where(button => button.Name == "InspectorMarkdownHeadingTarget" && button.IsEffectivelyVisible).ToArray()).Length == 2,
                    "the physically opened heading menu presents the two actual headings, excluding the literal fenced line");
                Require(choices.All(button => button.Content is TextBlock { Text: duplicateHeading }),
                    "both same-caption targets remain separately selectable in order");
                var beforeHeadingJump = viewport.Offset.Y;
                var currentFiles = workspace.OpenFiles.ToArray();
                PhysicalClick(choices[1]);
                WaitFor(() => !jump.IsOpen && headings[1].IsFocused && viewport.Offset.Y > beforeHeadingJump + 100 &&
                    headings[1].TranslatePoint(default, viewport) is { Y: var reached } && reached >= 0 &&
                    reached + headings[1].Bounds.Height <= viewport.Viewport.Height &&
                    headings[0].TranslatePoint(default, viewport) is { Y: < -10 },
                    "choosing the second actual popup row focuses the exact second heading inside the current viewport, not its identical title");
                Require(ReferenceEquals(host.Child, headingBody) && workspace.ActiveInspectorFile?.FullPath == headingsPath &&
                    workspace.OpenFiles.SequenceEqual(currentFiles) && workspace.InspectorTextDraft == headingsSource &&
                    File.ReadAllBytes(headingsPath).SequenceEqual(headingsBytes),
                    "heading navigation opens no other file and leaves the original bytes and draft untouched");
                Click(window, eye);
                WaitFor(() => editor.IsEffectivelyVisible && !navigation.IsEffectivelyVisible && !jump.IsOpen,
                    "returning to source hides the rendered heading menu and its old popup");
                BackToTree();
                _ = OpenPreview(nextPath, guardSource);
                Require(!navigation.IsEffectivelyVisible && !jump.IsOpen,
                    "a different ordinary preview without headings cannot offer the prior file's heading targets");
                BackToTree();
                Button? largeRow = null;
                WaitFor(() => (largeRow = tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.DataContext is FileTreeNode node && node.FullPath == largeHeadingsPath)) is not null,
                    "the actual registered local Files tree exposes the larger Markdown file");
                Click(window, largeRow!);
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == largeHeadingsPath &&
                    eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled && !workspace.CanStartInspectorTextEdit,
                    "the real large Markdown owner has existing scoped read-only preview but cannot use the small editor");
                Click(window, eye);
                var full = pane.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
                var sections = pane.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
                WaitFor(() => full.IsEffectivelyVisible && sections.ItemCount > 0 && !navigation.IsEffectivelyVisible &&
                    !jump.IsOpen && !host.IsEffectivelyVisible,
                    "the existing mounted large-file preview never advertises stale small-document heading navigation");
                Require(writes == 0 && File.ReadAllBytes(headingsPath).SequenceEqual(headingsBytes) &&
                    File.ReadAllBytes(largeHeadingsPath).SequenceEqual(largeHeadingsBytes) &&
                    reader.GetThread(thread.ThreadId) is { Turns.Count: 0 } && reader.ReadComposerQueue().Count == 0,
                    "local heading traversal and document switches leave bytes, messages, and queue unchanged");

                void BackToTree()
                {
                    var backButton = pane.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                    Click(window, backButton);
                    WaitFor(() => tree.IsEffectivelyVisible && !workspace.IsInspectorTextEditing && !workspace.IsFileViewerVisible,
                        "actual Back returns to the current Files tree and releases the old preview");
                }

                static void PhysicalClick(Button button)
                {
                    var top = TopLevel.GetTopLevel(button) ?? throw new InvalidOperationException("The heading control is not mounted.");
                    Point? point = null;
                    WaitFor(() =>
                    {
                        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                            button.Bounds is not { Width: > 0, Height: > 0 }) return false;
                        foreach (var x in new[] { .5, .25, .75 })
                        foreach (var y in new[] { .5, .25, .75 })
                        {
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), top) is { } at &&
                                top.InputHitTest(at) is Visual hit && (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)))
                            {
                                point = at;
                                return true;
                            }
                        }
                        return false;
                    }, "the real heading control owns the popup's physical pointer hit");
                    top.MouseMove(point!.Value);
                    top.MouseDown(point.Value, MouseButton.Left);
                    top.MouseUp(point.Value, MouseButton.Left);
                }

                bool IsPointerTarget(Control target)
                {
                    if (!target.IsEffectivelyVisible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0 ||
                        target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window) is not { } point ||
                        window.InputHitTest(point) is not Visual hit) return false;
                    return ReferenceEquals(target, hit) || target.IsVisualAncestorOf(hit);
                }


                MarkdownBody OpenPreview(string expectedPath, string expectedText, int selectPrefix = 0)
                {
                    Button? file = null;
                    WaitFor(() => (file = tree.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(button => button.IsEffectivelyVisible &&
                            button.DataContext is FileTreeNode { IsDirectory: false } node && node.FullPath == expectedPath &&
                            ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand))) is not null,
                        "the real Files tree exposes the exact registered checkout file");
                    Click(window, file!);
                    WaitFor(() => workspace.ActiveInspectorFile?.FullPath == expectedPath && workspace.CanStartInspectorTextEdit &&
                        typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(workspace) is string raw && raw == expectedText,
                        "the exact owned local file loads without an editor or stale result");
                    Click(window, edit);
                    WaitFor(() => editor.IsEffectivelyVisible && editor.Text == expectedText && eye.IsEffectivelyVisible &&
                        eye.IsEffectivelyEnabled && eye.IsChecked != true,
                        "the actual source editor owns the precise disk text and the normal preview action");
                    if (selectPrefix != 0)
                    {
                        editor.SelectionStart = 0;
                        editor.SelectionEnd = selectPrefix;
                    }
                    Click(window, eye);
                    WaitFor(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible &&
                        host.Child is MarkdownBody mounted && mounted.SourceText == expectedText,
                        "the owned native Files render action opens the correct file revision");
                    return (MarkdownBody)host.Child!;
                }

                void CopyVisible(string expected)
                {
                    var row = frozen[0].Item1;
                    Require(row.Focus() && row.IsFocused, "the actual selectable list prose owns keyboard focus");
                    clipboard.SetTextAsync("previous clipboard").GetAwaiter().GetResult();
                    var mods = Application.Current?.PlatformSettings?.HotkeyConfiguration.SelectAll
                        .FirstOrDefault(key => key.Key == Key.A)?.KeyModifiers;
                    Require(mods is KeyModifiers.Meta or KeyModifiers.Control, "a simple real Select All gesture is available");
                    Press(Key.A, PhysicalKey.A, mods == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
                    Press(Key.C, PhysicalKey.C, ClipboardModifier(Key.C));
                    WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                        "real Select All plus Copy returns exact literal rendered text in logical order");
                }

                void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
                {
                    window.KeyPress(key, modifiers, physical, null);
                    window.KeyRelease(key, modifiers, physical, null);
                    Pump(70);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            }
        }
        finally { folder.Delete(recursive: true); }

        static FindTextBlock? Find(MarkdownBody body, string literal) =>
            body.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(x =>
                x.IsEffectivelyVisible && x.Classes.Contains("markdownProse") && Text(x) == literal);

        static string Text(FindTextBlock block) => block.Text ?? block.Inlines?.Text ?? "";
        static bool ValidLayout(FindTextBlock block) => block.Bounds.Width > 0 && block.TextLayout.TextLines.Count > 0 &&
            block.TextLayout.HitTestTextPosition(0).Height > 0;
    }
}
