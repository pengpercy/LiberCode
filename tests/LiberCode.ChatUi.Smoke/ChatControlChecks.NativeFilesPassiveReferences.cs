using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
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
    // Exact source from frozen markdownChunks.test.ts:298. The native local
    // Files preview does not split DOM chunks or grant path authority.
    internal static void NativeFilesPassiveReferences()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-files-passive-reference";
        var source = "[id]: /first\n\n" + new string('x', 4100) + "\n\n# Next\n[id]: /later\n\n[id]";
        const string guardSource = """
            [valid] [Read docs][web] [blocked] [file] [badpath] [fenced] [nested] [cont] ![image][valid] `[valid]`.

            [valid]: /valid
            [web]: https://example.invalid/docs

            [blocked]: javascript:ignored

            [blocked]: /later

            [file]: file:///fixture/private

            [badpath]: /a/../b

            ```md
            [fenced]: /inside-code
            ```

            > [nested]: /quoted

            continuing paragraph
            [cont]: /not-a-definition
            """;
        var folder = Directory.CreateTempSubdirectory("lc-native-files-passive-reference-");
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
            var thread = store.CreateThread(project, "Fixture", "Passive references", Selection);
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
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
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
                Require(Visible(body, new string('x', 70)) && Visible(body, "Next") && Durable(),
                    "exact frozen owned local document rendered long body and heading; raw source and session intact");
                Console.WriteLine("Native passive reference preflight: actual local Files Markdown preview mounted exact frozen long source, raw bytes unchanged.");
                var parser = typeof(TranscriptMarkdown).GetMethod("ReadPassiveReferenceLinks",
                    BindingFlags.Static | BindingFlags.Public);
                if (parser is null)
                {
                    Require(Labels(body).Length == 0 && Visible(body, "[id]: /first") && Visible(body, "[id]: /later"),
                        "old real local preview retains raw reference declarations and no passive rendered label");
                    Console.WriteLine("Native passive reference red: first-definition reference syntax is literal rather than resolved in local Files preview.");
                    Require(false, "passive reference projection missing");
                }

                var parsed = (TranscriptMarkdown.WebReferenceLinks)parser!.Invoke(null, [source, CancellationToken.None])!;
                var definition = parsed.Definitions.Single();
                var offset = source.LastIndexOf("[id]", StringComparison.Ordinal);
                Require(definition.Id == "id" && definition.Destination == "/first" && source[definition.Source] == "[id]: /first" &&
                    parsed.TryReadLink(source, offset, out var resolved) && resolved.Label == "id" &&
                    resolved.Destination == "/first" && resolved.End == source.Length &&
                    parsed.IsDefinitionLine(0) && parsed.IsDefinitionLine(5),
                    "exact first document definition ahead of later duplicate, original source spans preserved");
                var label = Labels(body).Single();
                Require(label.Text == "id" && Equals(ToolTip.GetTip(label), "/first") &&
                    AutomationProperties.GetName(label) == "id" && AutomationProperties.GetHelpText(label) == "/first" &&
                    !label.Focusable && !Visible(body, "[id]: /first") && !Visible(body, "[id]: /later"),
                    "real mounted inert native label and tooltip retain first rendered definition only");
                label.BringIntoView();
                Pump(150);
                PressLabel(label);
                Pump(60);
                Require(ReferenceEquals(host.Child, body) && workspace.ActiveInspectorFile?.FullPath == path &&
                    launches.Count == 0 && Durable(), "physical passive label press cannot dispatch URI, open path or mutate source");
                Console.WriteLine("Native passive reference vector: exact original first /first over later /later; mounted inert label, literal tooltip and physical press no navigation.");

                Click(window, eye);
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source, "raw editor retains exact original definition bytes");
                Require(editor.Focus() && Equals(typeof(RightPanelTabs).GetMethod("TryFocusInspectorEditorFind", hidden)!.Invoke(pane, [editor]), true),
                    "actual source Find owns native editor");
                var find = pane.FindControl<TextBox>("InspectorEditorFind")!;
                find.Text = "/later";
                Require(find.Focus(), "actual source Find input owns keyboard");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                var later = source.IndexOf("/later", StringComparison.Ordinal);
                WaitFor(() => editor.SelectionStart == later && editor.SelectionEnd == later + "/later".Length,
                    "source Find selects original later definition at exact UTF-16 offset");
                Require(Durable(), "preview suppression and raw source Find are read-only");

                var back = pane.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                Click(window, back);
                WaitFor(() => tree.IsEffectivelyVisible && !workspace.IsInspectorTextEditing, "actual Back retires old local preview");
                var guard = Open(guardPath, guardSource);
                Require(!ReferenceEquals(body, guard) && !body.IsAttachedToVisualTree(), "old owner and visual labels retired on new file");
                var labels = Labels(guard);
                Require(labels.Select(item => (item.Text, ToolTip.GetTip(item) as string)).SequenceEqual(
                    new (string?, string?)[] { ("valid", "/valid"), ("Read docs", "https://example.invalid/docs") }) &&
                    labels.All(item => !item.Focusable) &&
                    new[] { "[blocked]: javascript:ignored", "[blocked]: /later", "[file]: file:///fixture/private",
                        "[badpath]: /a/../b", "[fenced]: /inside-code", "[nested]: /quoted", "[cont]: /not-a-definition" }
                    .All(text => Visible(guard, text)),
                    "safe inert root/web labels only, unsupported first declaration reserves ID, fenced/nested/continuation definitions remain literal");
                labels[1].BringIntoView();
                Pump(100); PressLabel(labels[1]); Pump(60);
                Require(ReferenceEquals(host.Child, guard) && workspace.ActiveInspectorFile?.FullPath == guardPath &&
                    launches.Count == 0 && Durable(), "ordinary HTTPS reference remains inert, never invokes browser or path route");
                var over = string.Join('\n', Enumerable.Range(0, 129).Select(index => $"[label-{index}]: /root-{index}"));
                var refused = (TranscriptMarkdown.WebReferenceLinks)parser.Invoke(null, [over, CancellationToken.None])!;
                Require(refused.Definitions.Count == 0, "passive over-limit roster does not expose partial references");
                var ambiguous = "[choice]\n\n[choice]: javascript:literal\n\n[choice]: https://example.invalid/later";
                var blocked = (TranscriptMarkdown.WebReferenceLinks)parser.Invoke(null, [ambiguous, CancellationToken.None])!;
                Require(blocked.Definitions.Count == 0 && !blocked.TryReadLink(ambiguous, 0, out _) &&
                    TranscriptMarkdown.ReadWebReferenceLinks(ambiguous).TryReadLink(ambiguous, 0, out var web) &&
                    web.Destination == "https://example.invalid/later",
                    "new local passive first-definition behavior does not change existing settled web-only parser");
                // Existing native attachment flag is internal init-only; set it before source/mount.
                var loose = new MarkdownBody();
                var inertFlag = typeof(MarkdownBody).GetProperty("InertAttachment", hidden)!;
                inertFlag.SetValue(loose, true);
                Require(inertFlag.GetValue(loose) is true, "exact independently mounted inert attachment mode before source");
                loose.SourceText = guardSource;
                var looseWindow = new Window { Width = 600, Height = 500, Content = loose };
                try
                {
                    looseWindow.Show(); Pump(100);
                    Require(loose.IsAttachedToVisualTree() && Labels(loose).Length == 0 &&
                        Visible(loose, "[valid]: /valid"),
                        "actual independently mounted unowned attachment does not import local Files reference mode");
                }
                finally { looseWindow.Close(); }
                Console.WriteLine("Native passive reference controls: raw Find exact later offset, new owner, invalid/nested/image/code and over-limit guards, existing web parser unchanged, no action.");
                Console.WriteLine("Native passive reference accepted: bounded first-definition projection in actual owned local Files Markdown, inert labels and raw source preserved.");

                MarkdownBody Open(string expectedPath, string expectedText)
                {
                    Button? file = null;
                    WaitFor(() => (file = tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: false } node &&
                        node.FullPath == expectedPath && ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand))) is not null,
                        "actual registered local Files row");
                    Click(window, file!);
                    WaitFor(() => workspace.ActiveInspectorFile?.FullPath == expectedPath && workspace.CanStartInspectorTextEdit &&
                        typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(workspace) is string raw &&
                        raw == expectedText, "exact owned local file loaded by existing route");
                    Click(window, edit);
                    WaitFor(() => editor.IsEffectivelyVisible && editor.Text == expectedText && eye.IsEffectivelyVisible &&
                        eye.IsEffectivelyEnabled && eye.IsChecked != true, "normal local editor offers Markdown render");
                    Click(window, eye);
                    WaitFor(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible &&
                        host.Child is MarkdownBody mounted && mounted.SourceText == expectedText, "actual local preview mounted exact bytes");
                    Pump(150);
                    return (MarkdownBody)host.Child!;
                }
                void PressLabel(TextBlock target)
                {
                    WaitFor(() => target.IsEffectivelyVisible && target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(Center(target, window)) is Avalonia.Visual hit &&
                        (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit) ||
                         hit is FindTextBlock && hit.IsVisualAncestorOf(target)),
                        "actual mounted passive label hit point is in the current local preview");
                    var point = Center(target, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(80);
                }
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

        static TextBlock[] Labels(MarkdownBody body) => body.GetVisualDescendants().OfType<TextBlock>()
            .Where(item => item.IsEffectivelyVisible && item.Classes.Contains("file-markdown-passive-reference")).ToArray();
        static bool Visible(MarkdownBody body, string text) => body.GetVisualDescendants().OfType<TextBlock>().Any(block =>
            block.IsEffectivelyVisible && (block.Text ?? block.Inlines?.Text ?? "").Contains(text, StringComparison.Ordinal));
        static void WaitFor(Func<bool> ready, string description)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), description);
        }
    }
}
