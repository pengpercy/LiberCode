using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen DocumentPages.tsx:107,124-147 reading-size +/-/reset. Native
    // styled local DOCX and RTF text only, not browser/page/image zoom.
    internal static void NativeStyledDocumentReadingSize()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-styled-document-reading-size", draft = "Independent unsent draft.";
        const string docx = "01-reading.docx", rtf = "02-reading.rtf", plain = "03-source.txt";
        const string docxText = "ordinary body\nstyled body\n";
        const string rtfText = "ordinary rich\nbold rich\nitalic rich\nraised\nlowered";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        string PathOf(string name) => Path.Combine(checkout.FullName, name);
        using (var package = ZipFile.Open(PathOf(docx), ZipArchiveMode.Create))
        using (var part = package.CreateEntry("word/document.xml").Open())
        {
            part.Write(Encoding.UTF8.GetBytes("""
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
                  <w:p><w:r><w:t>ordinary body</w:t></w:r></w:p>
                  <w:p><w:r><w:rPr><w:b/></w:rPr><w:t>styled body</w:t></w:r></w:p>
                </w:body></w:document>
                """));
        }
        File.WriteAllText(PathOf(rtf), @"{\rtf1\ansi ordinary rich\par\b bold rich\b0\par\i italic rich\i0\par\super raised\nosupersub\par\sub lowered\nosupersub}", Encoding.ASCII);
        File.WriteAllText(PathOf(plain), "ordinary source\n");
        var originals = new[] { docx, rtf, plain }.ToDictionary(PathOf,
            name => (Bytes: File.ReadAllBytes(PathOf(name)), Modified: File.GetLastWriteTimeUtc(PathOf(name))));
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Reading size", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "the actual selected local project has no configured provider");
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 900, Height = 760, Content = panel, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var preview = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing actual native clipboard.");
            // First establish the real independent RTF script/italic parser
            // projection before testing the ordinary DOCX scope.
            Open(rtf);
            WaitFor(() => Exact(rtfText), "actual local RTF mounts all five native styled runs");
            Require(RunOf("bold rich").FontWeight == FontWeight.Bold &&
                RunOf("italic rich").FontStyle == FontStyle.Italic &&
                RunOf("raised").BaselineAlignment == BaselineAlignment.Superscript &&
                RunOf("lowered").BaselineAlignment == BaselineAlignment.Subscript &&
                Math.Abs(RunOf("raised").FontSize - preview.FontSize * .75) < .01 &&
                Math.Abs(RunOf("lowered").FontSize - preview.FontSize * .75) < .01,
                "native RTF actually paints bold/italic and distinct superscript/subscript at their original size ratio");
            var rtfSize = preview.FontSize;
            Require(rtfSize > 0 && Ink() > 0, "the original native rendered RTF has measured glyphs");
            Back();

            Open(docx);
            WaitFor(() => Exact(docxText), "actual ordinary local DOCX mounts both native text runs");
            Require(RunOf("ordinary body").FontWeight != FontWeight.Bold &&
                RunOf("styled body").FontWeight == FontWeight.Bold &&
                !vm.CanEditInspectorText && !vm.IsInspectorTextEditing && Unchanged(),
                "the real DOCX has its supported ordinary/bold native marks and unchanged read-only scope");
            var originalSize = preview.FontSize;
            var originalInk = Ink();
            Require(originalSize > 0 && originalInk > 0 && preview.Bounds.Height > 0 && preview.TextLayout.TextLines.Count >= 2,
                "the real DOCX has measured native text, not a manually assigned control");
            Console.WriteLine("native styled reading size preflight: genuine local DOCX ordinary/bold and independent RTF italic/script runs with actual native glyph metrics; immutable files/draft");

            var toolbar = panel.FindControl<Control>("InspectorStyledReadingToolbar");
            if (toolbar is not { IsEffectivelyVisible: true })
                throw new InvalidOperationException("native styled reading size red: mounted local DOCX has no reading-size controls");
            var bigger = panel.FindControl<Button>("InspectorStyledReadingIncrease")!;
            var smaller = panel.FindControl<Button>("InspectorStyledReadingDecrease")!;
            var reset = panel.FindControl<Button>("InspectorStyledReadingReset")!;
            var readout = panel.FindControl<TextBlock>("InspectorStyledReadingPercent")!;
            var docOwner = preview.Document;
            var docRuns = preview.Inlines.OfType<Run>().ToArray();
            Check(100, originalSize, docxText);
            ClickOwned(bigger);
            Check(125, originalSize, docxText);
            WaitFor(() => Ink() > originalInk * 1.1, "125 percent changes physical native glyph metrics");
            Require(ReferenceEquals(docOwner, preview.Document) && docRuns.SequenceEqual(preview.Inlines.OfType<Run>()) &&
                RunOf("styled body").FontWeight == FontWeight.Bold, "reading size preserves exact cached document and native inline objects/styles");
            SelectAndCopy(docxText);
            ClickOwned(smaller); Check(100, originalSize, docxText);
            ClickOwned(smaller); Check(75, originalSize, docxText);
            WaitFor(() => Ink() < originalInk * .9, "75 percent genuinely reduces physical glyph metrics");
            ClickOwned(smaller); Check(50, originalSize, docxText);
            Require(!smaller.IsEffectivelyEnabled, "minimum reading size refuses further downsizing");
            ClickOwned(reset); Check(100, originalSize, docxText);
            WaitFor(() => Math.Abs(Ink() - originalInk) < 1, "reset restores actual original glyph metrics");
            Require(!reset.IsEffectivelyEnabled, "reset is disabled at original size");
            for (var percent = 125; percent <= 200; percent += 25)
            {
                ClickOwned(bigger); Check(percent, originalSize, docxText);
            }
            Require(!bigger.IsEffectivelyEnabled, "maximum reading size refuses further enlargement");
            Back();
            Require(!toolbar.IsEffectivelyVisible, "leaving the DOCX owner hides its reading-size affordance");

            Open(rtf);
            WaitFor(() => Exact(rtfText), "the independent local RTF owner mounts its own styled text");
            Check(100, rtfSize, rtfText);
            var rtfOwner = preview.Document;
            var rtfRuns = preview.Inlines.OfType<Run>().ToArray();
            ClickOwned(bigger); Check(125, rtfSize, rtfText);
            Require(ReferenceEquals(rtfOwner, preview.Document) && rtfRuns.SequenceEqual(preview.Inlines.OfType<Run>()) &&
                RunOf("bold rich").FontWeight == FontWeight.Bold && RunOf("italic rich").FontStyle == FontStyle.Italic &&
                RunOf("raised").BaselineAlignment == BaselineAlignment.Superscript &&
                RunOf("lowered").BaselineAlignment == BaselineAlignment.Subscript &&
                Math.Abs(RunOf("raised").FontSize - preview.FontSize * .75) < .01 &&
                Math.Abs(RunOf("lowered").FontSize - preview.FontSize * .75) < .01,
                "independent actual RTF preserves all styled inline objects and scaled script ratio");
            SelectAndCopy(rtfText);
            ClickOwned(reset); Check(100, rtfSize, rtfText);
            Require(Math.Abs(RunOf("raised").FontSize - rtfSize * .75) < .01 &&
                Math.Abs(RunOf("lowered").FontSize - rtfSize * .75) < .01, "RTF reset restores its original script ratio");
            Back(); Open(plain);
            WaitFor(() => panel.GetVisualDescendants().OfType<FindTextBlock>().Any(row =>
                row.IsEffectivelyVisible && row.Text == "ordinary source"), "plain peer keeps its ordinary native source route");
            Require(!toolbar.IsEffectivelyVisible && !preview.IsEffectivelyVisible && Unchanged(),
                "reading-size controls do not leak to plain source, edit files, touch draft or send");
            Back(); Open(docx);
            WaitFor(() => Exact(docxText), "DOCX reentry owns the same original text");
            Check(100, originalSize, docxText);
            Require(Unchanged(), "read-only reading changes leave all exact files, mtimes and owning draft unchanged");
            Console.WriteLine("native styled reading size accepted: physical local DOCX 50-200 percent and reset, actual glyph metrics, native selection copy, independent RTF italic/script ratio and plain/peer reset");

            bool Exact(string expected) => preview.IsEffectivelyVisible && preview.Document is { } doc &&
                string.Concat(doc.Runs.Select(run => run.Text)) == expected &&
                (preview.Inlines?.Text ?? preview.Text) == expected &&
                preview.TextLayout.TextLines.Count > 0 && preview.Bounds.Height > 0;
            Run RunOf(string text) => preview.Inlines.OfType<Run>().Single(run => run.Text == text);
            double Ink() => preview.TextLayout.HitTestTextPosition(2).Left - preview.TextLayout.HitTestTextPosition(0).Left;
            bool Unchanged() => originals.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value.Bytes) &&
                File.GetLastWriteTimeUtc(pair.Key) == pair.Value.Modified) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0 &&
                vm.Attachments.Count == 0;
            void Check(int percent, double baseline, string expected)
            {
                WaitFor(() => toolbar.IsEffectivelyVisible && readout.IsEffectivelyVisible &&
                    readout.Text == $"{percent}%" && Math.Abs(preview.FontSize - baseline * percent / 100) < .01 &&
                    Exact(expected), "actual mounted reading scale and original rendered text " + percent);
            }
            void Open(string filename)
            {
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == filename);
                WaitFor(() => Row() is not null, "the real native Files tree offers " + filename);
                ClickOwned(Row()!);
                WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == PathOf(filename),
                    "actual physical row opens only the expected local file");
            }
            void Back()
            {
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Command == vm.BackToInspectorFileTreeCommand);
                ClickOwned(back);
                WaitFor(() => !vm.IsFileViewerVisible, "actual physical Back leaves the current document");
            }
            void ClickOwned(Button button)
            {
                button.BringIntoView();
                Pump(80);
                var position = Center(button, window);
                Require(button.IsEffectivelyEnabled && window.InputHitTest(position) is Visual hit &&
                    (hit == button || button.IsVisualAncestorOf(hit)), "mounted physical pointer belongs to exact native button");
                window.MouseMove(position); window.MouseDown(position, MouseButton.Left); window.MouseUp(position, MouseButton.Left);
                Pump(100);
            }
            void SelectAndCopy(string expected)
            {
                const string sentinel = "unrelated clipboard";
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                preview.BringIntoView();
                Pump(520);
                var from = At(1); var to = At(8);
                Require(window.InputHitTest(from) is Visual hit && (hit == preview || preview.IsVisualAncestorOf(hit)),
                    "the actual native document owns the physical selection pointer");
                window.MouseMove(from); window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton); window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                Pump(70);
                Require(preview.IsFocused && Math.Min(preview.SelectionStart, preview.SelectionEnd) == 1 &&
                    Math.Max(preview.SelectionStart, preview.SelectionEnd) == 8 && preview.SelectedText == expected[1..8],
                    "real physical selection resolves original literal positions at the scaled size");
                window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected[1..8],
                    "the existing native selected-text copy transfers exact visible literal, not raw DOCX/RTF bytes");
            }
            Point At(int position)
            {
                var caret = preview.TextLayout.HitTestTextPosition(position);
                return preview.TranslatePoint(new Point(preview.Padding.Left + caret.Left - .5,
                    preview.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached rendered document.");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
