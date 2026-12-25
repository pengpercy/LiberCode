using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen AttachmentFilePreview.browser.test.tsx:390 admits literal PNG
    // data and ASCII line breaks in a sanitized document fragment. The frozen
    // header-only payloads cannot be decoded to pixels; these are complete
    // synthetic 2x3 / 3x2 PNGs, with no browser or resource fetch.
    internal static void NativeHtmlLiteralPng()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string table = "<table><tr><td>Research</td></tr></table>";
        const string list = "<ol start=\"5\" reversed=\"\" type=\"i\"><li value=\"4\">Step</li></ol>";
        const string prefix = "data:image/png;base64,";
        const string pngA = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAEUlEQVR4nGP4L6fxH4QZMBgAt4ENmaLin9cAAAAASUVORK5CYII=";
        const string pngB = "iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAYAAACddGYaAAAAEUlEQVR4nGOQ0/j/H4YZkDkApmQNmWP6DxEAAAAASUVORK5CYII=";
        // Valid IHDR CRC, oversized declared pixel count; tiny payload only.
        const string oversized = "iVBORw0KGgoAAAANSUhEUgAAIAAAACAACAYAAAByqspZAAAAEUlEQVR4nGP4L6fxH4QZMBgAt4ENmaLin9cAAAAASUVORK5CYII=";
        static string Image(string value) => "<img src=\"" + value + "\">";
        const string active = "<script>alert(1)</script><style>@import \"https://fixture.invalid/style.css\";</style><iframe src=\"https://fixture.invalid\"></iframe>";
        var wrapped = pngB.Insert(40, "\r\n").Insert(77, "\n");
        var good = table + "\n" + list + "\n" + active + "\n" +
            Image("https://fixture.invalid/tracker.png") + "\n" + Image("data:image/svg+xml;base64,PHN2Zz4=") + "\n" +
            Image(prefix + pngA) + "\n" + Image(prefix + wrapped) + "\n" + Image(prefix + pngA) + "\n" +
            "<a href=\"https://fixture.invalid\">Results</a>";
        var bad = table + "\n" + list + "\n" + active + "\n" +
            "<img src=\"" + prefix + pngA + "\" onerror=\"alert(1)\">\n" +
            Image(prefix + oversized) + "\n" + Image(prefix + pngB.Insert(40, "\u00a0")) + "\n" +
            Image("https://fixture.invalid/other.png");
        const string draft = "Preserve the independent unsent draft.";
        const string goodName = "01-research.html", badName = "02-negative.html", plainName = "03-peer.txt";
        const string plain = "Ordinary local sibling";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var files = new Dictionary<string, string> { [goodName] = good, [badName] = bad, [plainName] = plain };
        foreach (var (name, source) in files) File.WriteAllText(Path.Combine(checkout.FullName, name), source, new UTF8Encoding(false));
        var snapshots = files.Keys.ToDictionary(name => name, name =>
        {
            var path = Path.Combine(checkout.FullName, name);
            return (Digest: SHA256.HashData(File.ReadAllBytes(path)), Modified: File.GetLastWriteTimeUtc(path));
        });
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-html-literal-png";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Read-only static fragment", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "fixture requires both application update paths disabled before constructing the workspace");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 1000, Height = 850, Content = panel, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var preview = panel.FindControl<InspectorStaticHtml>("InspectorHtmlStaticPreview")!;
            var selectableSource = typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!;
            bool SourceLine(string text) => panel.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                line.IsEffectivelyVisible && line.IsSourceLine && line.Bounds.Height > 0 && line.Text == text);
            InspectorDocxPngImage[] Images() => preview.GetVisualDescendants().OfType<InspectorDocxPngImage>().ToArray();
            bool Structure(string source) => preview is { IsEffectivelyVisible: true, Document: not null } &&
                preview.GetVisualDescendants().OfType<Grid>().Any(grid => grid.Classes.Contains("static-html-table") &&
                    grid.Children.OfType<Border>().Any(cell => cell.Child is TextBlock { Text: "Research", IsEffectivelyVisible: true })) &&
                preview.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == "iv. Step") &&
                selectableSource.GetValue(vm) is string raw && raw == source &&
                SourceLine(table) && SourceLine(list);
            bool Original() => snapshots.All(pair =>
            {
                var path = Path.Combine(checkout.FullName, pair.Key);
                return SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(pair.Value.Digest) &&
                    File.GetLastWriteTimeUtc(path) == pair.Value.Modified;
            }) && vm.ActiveThread?.ThreadId == thread.ThreadId && !vm.IsInspectorTextEditing &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerDraft(thread.ThreadId) == draft &&
                store.ReadComposerQueue().Count == 0 && vm.ComposerText == draft;
            void Open(string name)
            {
                Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEnabled && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name);
                WaitFor(() => Row() is not null, "physical native Files mounts " + name);
                Click(window, Row()!);
                WaitFor(() => vm.IsFilesTab && vm.IsFileViewerVisible &&
                    vm.ActiveInspectorFile?.FullPath == Path.Combine(checkout.FullName, name) &&
                    title.IsEffectivelyVisible && title.Text == name,
                    "physical Files click opens exactly the authorized fixture file");
            }
            void Back()
            {
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Command == vm.BackToInspectorFileTreeCommand);
                Click(window, back);
                WaitFor(() => !vm.IsFileViewerVisible && preview.Document is null,
                    "actual return to Files retires the structured projection");
            }
            Open(badName);
            WaitFor(() => Structure(bad), "actual negative fixture preserves original table, list and source");
            Require(Images().Length == 0 && Original(), "unsafe resource, oversized PNG and NBSP remain inert");
            Back();
            Open(goodName);
            WaitFor(() => Structure(good), "actual admitted local source and passive table/list are mounted");
            Require(Original() && preview.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Results") &&
                preview.GetVisualDescendants().OfType<TextBlock>().All(t =>
                    t.Text?.Contains("https://", StringComparison.Ordinal) != true &&
                    t.Text?.Contains("alert(", StringComparison.Ordinal) != true),
                "pre-existing passive table, list, label and exact original source/draft are preserved");
            Console.WriteLine("native HTML literal PNG preflight: actual local HTML table, list and exact source, negative peer has no image, files and draft unchanged");
            if (Images().Length == 0)
                Console.WriteLine("native HTML literal PNG old outcome: complete literal PNGs are absent from mounted static projection");
            Require(Images().Length == 2,
                "native HTML literal PNG red: mounted canonical static fragment must expose exactly two bounded literal PNG controls");
            WaitFor(() => Images() is [{ Source: Bitmap }, { Source: Bitmap }] && Images().All(i =>
                i.IsEffectivelyVisible && i.Bounds.Width > 0 && i.Bounds.Height > 0), "actual bitmap decode and layout settle");
            var images = Images();
            Require(images[0].Source is Bitmap first && first.PixelSize.Width == 2 && first.PixelSize.Height == 3 &&
                images[1].Source is Bitmap second && second.PixelSize.Width == 3 && second.PixelSize.Height == 2 &&
                images.All(i => !i.IsHitTestVisible && !i.Focusable && !i.IsDecodeUnavailable),
                "actual native decoded pixels preserve both exact dimensions, including CR/LF wrapping; no image activation");
            var firstSource = images[0].Source;
            var secondSource = images[1].Source;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("missing native clipboard");
            clipboard.SetTextAsync("sentinel").GetAwaiter().GetResult();
            var copy = panel.FindControl<Button>("CopyInspectorContents")!;
            Require(copy.IsEffectivelyVisible && copy.IsEnabled, "existing whole-source copy remains available");
            Click(window, copy);
            WaitFor(() => !vm.CopyingInspectorContents && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == good,
                "physical source copy retains every original resource string and CR/LF");
            // Select the real unchanged source, not text from the passive image/table.
            var sourceTable = panel.GetVisualDescendants().OfType<FindTextBlock>().Single(line =>
                line.IsEffectivelyVisible && line.IsSourceLine && line.Text == table);
            var sourceList = panel.GetVisualDescendants().OfType<FindTextBlock>().Single(line =>
                line.IsEffectivelyVisible && line.IsSourceLine && line.Text == list);
            sourceTable.BringIntoView(); Pump(100);
            var from = sourceTable.TranslatePoint(new Point(1, 8), window)!.Value;
            var to = sourceList.TranslatePoint(new Point(1, 8), window)!.Value;
            Require(window.InputHitTest(from) == sourceTable && window.InputHitTest(to) == sourceList,
                "actual unmodified source line endpoints remain reachable below the passive projection");
            clipboard.SetTextAsync("selected-source sentinel").GetAwaiter().GetResult();
            window.MouseMove(from); window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton); window.MouseUp(to, MouseButton.Left); Pump(80);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "selected-source sentinel",
                "source selection alone never writes the clipboard");
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
            window.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
            WaitFor(() => !vm.CopyingInspectorContents && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == table + "\n",
                "physical source selection copies only the original table source line");
            Back();
            WaitFor(() => images.All(i => i.Source is null), "both detached bitmap owners clear source");
            Open(plainName);
            WaitFor(() => SourceLine(plain), "ordinary peer opens exact unstructured source");
            Require(preview.Document is null && images.All(i => i.Source is null), "old image controls cannot survive peer selection");
            Back();
            Open(goodName);
            WaitFor(() => Structure(good) && Images() is [{ Source: Bitmap }, { Source: Bitmap }], "same source on a fresh visit");
            Require(Images().All(i => !images.Contains(i)) && !ReferenceEquals(Images()[0].Source, firstSource) &&
                !ReferenceEquals(Images()[1].Source, secondSource) && images.All(i => i.Source is null) && Original(),
                "fresh owner renders new images; old owner cannot republish, source and draft unchanged");

            // Independent parser cases run on the same accepted implementation;
            // each negative gets a fresh attempt budget so no refusal can be
            // explained by a preceding valid image consuming the two slots.
            var denied = new[]
            {
                Image(prefix + "iVBORw0KGgo="),
                Image(prefix + oversized),
                Image(prefix + pngA.Insert(40, "\u00a0")),
                Image(prefix + pngA.Insert(40, " ")),
                Image(prefix + pngA.Insert(40, "\t")),
                Image(prefix + pngA.Insert(40, "&#10;")),
                Image(prefix + pngA.Replace("CYII=", "CYIJ=")), // noncanonical last base64 bits
                Image(prefix + pngA.Replace("GP4L6", "GP4L7")), // invalid CRC
                Image("https://fixture.invalid/never.png"),
                Image("file:///tmp/never.png"),
                Image("data:image/svg+xml;base64,PHN2Zz4="),
                "<img src=\"" + prefix + pngA + "\" width=\"2\">",
                "<img src=\"" + prefix + pngA + "\" alt=\"inert\">",
                "<img src=\"" + prefix + pngA + "\" onerror=\"alert(1)\">",
                Image("DATA:image/png;base64," + pngA)
            };
            foreach (var fragment in denied)
            {
                var document = StaticHtmlDocument.Parse(table + fragment);
                Require(document is not null && document.Blocks.Count == 1 && document.Blocks[0] is StaticHtmlTable,
                    "each denied literal/resource case leaves exactly the existing inert table");
            }
            Require(StaticHtmlDocument.Parse(table + "<img src=\"" + prefix + pngA + "\" src=\"duplicate\">") is null &&
                StaticHtmlDocument.Parse(table + Image(prefix + new string('A', 4096))) is null &&
                StaticHtmlDocument.Parse(Image(prefix + pngA)) is null,
                "duplicate/over-budget attributes and missing table still fail closed");
            var attemptLimited = StaticHtmlDocument.Parse(table + Image(prefix + "iVBORw0KGgo=") +
                Image(prefix + pngA.Insert(40, "\u00a0")) + Image(prefix + pngB));
            Require(attemptLimited is not null && attemptLimited.Blocks.Count == 1 && attemptLimited.Blocks[0] is StaticHtmlTable,
                "failed literal candidates consume the same two attempt budget");
            // Two independently valid 768-square grayscale rasters each fit,
            // but the second would exceed the aggregate one-million pixel cap.
            const string medium = "iVBORw0KGgoAAAANSUhEUgAAAwAAAAMACAAAAAC26l9SAAACU0lEQVR4nO3BgQAAAADDoPlT3+AEVQEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA8AwDhwABVC5FHwAAAABJRU5ErkJggg==";
            var singleMedium = StaticHtmlDocument.Parse(table + Image(prefix + medium));
            var doubleMedium = StaticHtmlDocument.Parse(table + Image(prefix + medium) + Image(prefix + medium));
            Require(singleMedium?.Blocks.Count == 2 && doubleMedium?.Blocks.Count == 2,
                "per-image geometry accepted, aggregate second raster refused");
            Console.WriteLine("native HTML literal PNG accepted: two actual decoded bounded PNGs, unsafe inputs and attempt overflow omitted, source selection/copy and fresh owner intact");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
