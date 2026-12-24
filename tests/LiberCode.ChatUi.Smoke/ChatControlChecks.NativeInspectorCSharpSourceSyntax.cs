using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Source-quality only: frozen ReadOnlySourcePreview.tsx:149-164 uses
    // file-name-aware StyledDiffCodeView. This witness only claims native
    // literal C# color presentation on an already loaded local file.
    internal static void NativeInspectorCSharpSourceSyntax()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-csharp-source-syntax-fixture", draft = "Preserve the unsent draft.";
        const string source = "public class Demo\r\n{\r\n/* block starts\r\npublic int insideComment = 99;\r\n*/ private int count = 42;\r\n\tstring text = @\"first \"\"quoted\"\"\r\npublic class insideString \"\"end\"\"\";\nint resumed = 7;\r\n}\n";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var code = Path.Combine(checkout.FullName, "alpha.cs");
        var plain = Path.Combine(checkout.FullName, "alpha.txt");
        File.WriteAllText(code, source);
        File.WriteAllText(plain, source);
        var original = File.ReadAllBytes(code);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Read-only source syntax", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured providers");
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var field = panel.FindControl<TextBox>("InspectorSourceFind")!;
            var status = panel.FindControl<TextBlock>("InspectorSourceFindStatus")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing local synthetic clipboard.");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            const string sentinel = "clipboard sentinel";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();

            Open("alpha.txt", plain);
            var plainRows = Rows();
            var plainMetrics = Metrics(plainRows);
            Require(plainRows.All(row => Ink(row).All(color => color == DefaultInk(row))),
                "identical unsupported text peer has only its actual ordinary foreground");
            Back(); Open("alpha.cs", code);
            var codeRows = Rows();
            var codeMetrics = Metrics(codeRows);
            Require(SameMetrics(plainMetrics, codeMetrics) && Original() &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "actual code/text peers retain exact literal rows, wrap and caret hit-test geometry without source/session writes");
            var actual = codeRows.Select(Ink).ToArray();
            Console.WriteLine("native C# source syntax preflight: exact mixed-EOL C# and identical text peer mounted, literal rows and measured caret geometry equal, source/draft unchanged");
            if (codeRows.Select((row, i) => actual[i].All(color => color == DefaultInk(row))).All(value => value))
                throw new InvalidOperationException("native C# source syntax red: mounted C# source has only ordinary foreground");
            var dark = codeRows[0].ActualThemeVariant == ThemeVariant.Dark;
            var keyword = Color.FromUInt32(dark ? 0xffff7b72u : 0xffa40e26u);
            var number = Color.FromUInt32(dark ? 0xffffa657u : 0xff953800u);
            var comment = Color.FromUInt32(dark ? 0xff9da7b1u : 0xff57606au);
            var quoted = Color.FromUInt32(dark ? 0xffa5d6ffu : 0xff0a3069u);
            var type = Color.FromUInt32(dark ? 0xff79c0ffu : 0xff0550aeu);
            Require(SpanInk(0, "public", keyword) && SpanInk(0, "class", keyword) &&
                actual[2].All(color => color == comment) && actual[3].All(color => color == comment) &&
                SpanInk(4, "*/", comment) && SpanInk(4, "private", keyword) &&
                SpanInk(4, "int", type) && SpanInk(4, "42", number) &&
                SpanInk(5, "string", type) && SpanInk(5, "@\"first \"\"quoted\"\"", quoted) &&
                SpanInk(6, "public class insideString \"\"end\"\"\"", quoted) &&
                SpanInk(7, "int", type) && SpanInk(7, "7", number),
                "actual shaped C# runs color keywords/types/numbers, keep multiline comment and verbatim-string interiors literal including doubled quotes, and restore code tones after both delimiters");
            bool SpanInk(int row, string token, Color expected)
            {
                var offset = codeRows[row].Text!.IndexOf(token, StringComparison.Ordinal);
                return offset >= 0 && actual[row].Skip(offset).Take(token.Length).SequenceEqual(Enumerable.Repeat(expected, token.Length));
            }

            Require(codeRows[0].Focus(), "actual colored source row accepts focus");
            KeyStroke(Key.F, PhysicalKey.F, "f", primary);
            WaitFor(() => field.IsFocused && field.IsEffectivelyVisible, "physical Mod+F opens native local source Find");
            window.KeyTextInput("insideString");
            WaitFor(() => status.Text == "L7" && Rows()[6].FindQuery == "insideString", "actual Find marks the literal matching colored verbatim string row");
            KeyStroke(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            WaitFor(() => !field.IsEffectivelyVisible && Rows()[6].IsFocused, "Escape restores the exact colored source owner");
            KeyStroke(Key.A, PhysicalKey.A, "a", primary);
            KeyStroke(Key.C, PhysicalKey.C, "c", primary);
            WaitFor(() => !vm.CopyingInspectorContents && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == source,
                "native physical Select All and Copy preserve original CRLF/LF and leading tab");
            Require(Original() && !vm.IsInspectorTextEditing && !vm.IsThreadFindOpen,
                "source coloring and native interaction never edit or submit");
            Back(); Open("alpha.txt", plain);
            Require(Rows().All(row => Ink(row).All(color => color == DefaultInk(row))) && Original(),
                "peer resets to ordinary foreground with no colored stale owner or source mutation");
            Console.WriteLine("native C# source syntax accepted: actual keyword/type/number colors and multiline comment/verbatim-string runs including doubled quotes, identical literal caret geometry, Find and whole-file copy exact, plain peer resets and source/session unchanged");

            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(r => r.IsEffectivelyVisible && r.DataContext is InspectorFileLine { Number: > 0 } row && row.Number <= 9)
                .OrderBy(r => ((InspectorFileLine)r.DataContext!).Number).ToArray();

            void Open(string name, string expected)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("file-tree-row") &&
                    b.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual local Files row mounts " + name);
                Click(window, row!);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == expected && vm.IsFileViewerVisible &&
                    Rows() is { Length: 9 } visible && visible.Select(item => item.Text).SequenceEqual(
                        new[] { "public class Demo", "{", "/* block starts", "public int insideComment = 99;", "*/ private int count = 42;", "\tstring text = @\"first \"\"quoted\"\"", "public class insideString \"\"end\"\"\";", "int resumed = 7;", "}" }) &&
                    visible.All(item => item.TextLayout.TextLines.Count > 0 && item.Bounds.Height > 0),
                    "the exact native source rows and shaped layouts are mounted");
                Pump(100);
            }
            void Back()
            {
                Click(window, panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)));
                WaitFor(() => vm.IsFileTreeVisible && !lines.IsEffectivelyVisible, "actual Files Back retires source owner");
            }
            bool Original() => File.ReadAllBytes(code).SequenceEqual(original) && File.ReadAllBytes(plain).SequenceEqual(original) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0;
            void KeyStroke(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol); Pump(90);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static Color DefaultInk(FindTextBlock row) => (row.Foreground as ISolidColorBrush)?.Color ??
            throw new InvalidOperationException("Expected ordinary native foreground color.");
        static Color[] Ink(FindTextBlock row)
        {
            var runs = row.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                .Where(run => run.Text.Length > 0).ToArray();
            Require(string.Concat(runs.Select(run => run.Text.ToString())) == row.Text,
                "actual shaped text runs retain the exact source literal and logical offsets");
            return runs.SelectMany(run => Enumerable.Repeat(
                (run.Properties?.ForegroundBrush as ISolidColorBrush)?.Color ??
                    throw new InvalidOperationException("Missing shaped run foreground color."), run.Text.Length)).ToArray();
        }
        static (double Height, double Width, Rect[] Carets)[] Metrics(FindTextBlock[] rows) => rows.Select(row =>
            (row.Bounds.Height, row.TextLayout.WidthIncludingTrailingWhitespace, Enumerable.Range(0, row.Text!.Length + 1)
                .Select(i => row.TextLayout.HitTestTextPosition(i)).ToArray())).ToArray();
        static bool SameMetrics((double Height, double Width, Rect[] Carets)[] first,
            (double Height, double Width, Rect[] Carets)[] second) =>
            first.Length == second.Length && first.Zip(second).All(pair =>
                Math.Abs(pair.First.Height - pair.Second.Height) < .5 && Math.Abs(pair.First.Width - pair.Second.Width) < .5 &&
                pair.First.Carets.Length == pair.Second.Carets.Length && pair.First.Carets.Zip(pair.Second.Carets).All(c =>
                    Math.Abs(c.First.X - c.Second.X) < .5 && Math.Abs(c.First.Y - c.Second.Y) < .5 &&
                    Math.Abs(c.First.Height - c.Second.Height) < .5 && Math.Abs(c.First.Width - c.Second.Width) < .5));
    }
}
