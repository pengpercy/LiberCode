using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTranscriptNumericExponentFrozen816()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "transcript-numeric-exponent";
        const string source = "Is `2**10` or 2 ** 10 slow, **really**?";
        const string expected = "Is 2**10 or 2 ** 10 slow, really?";
        const string legacy = "Is 2**10 or 2  10 slow, really**?";
        const string ordinary = "Plain **ordinary** [visible](https://fixture.invalid/ordinary) :codex-file-citation{path=\"unlisted.txt\"}";
        const string ordinaryText = "Plain ordinary visible unlisted.txt";
        const string mixed = "Is `2**10` or 2 ** 10 [guard](https://fixture.invalid/guard) :codex-file-citation{path=\"guard.txt\"} slow, **really**?";
        const string mixedLegacy = "Is 2**10 or 2  10 [guard](https://fixture.invalid/guard) :codex-file-citation{path=\"guard.txt\"} slow, really**?";
        const string find = "2 ** 10";
        // Each negative is an exact existing projection, not a parallel parser.
        (string Raw, string Visible)[] negatives =
        [
            ("Is `2**10` or 3 ** 10 slow, **really**?", "Is 2**10 or 3  10 slow, really**?"),
            ("Is `2**10` or 2  ** 10 slow, **really**?", "Is 2**10 or 2   10 slow, really**?"),
            ("Is `2**10` or 2 ** 10 slow, **really** and **bold**?", "Is 2**10 or 2  10 slow, really and bold**?"),
            ("Is `2**10` or 2 *** 10 slow, **really**?", "Is 2**10 or 2 * 10 slow, really**?"),
            (source + "\nTail", legacy + "\nTail"),
            (source + "\n\nTail", legacy + "\nTail"),
            ("Is `2**10` or 2 ** 10", "Is 2**10 or 2 ** 10"),
            ("# " + source, legacy),
            ("- " + source, legacy),
            (mixed, mixedLegacy),
            (ordinary, ordinaryText)
        ];
        Require(negatives.All(pair => ThreadFind.VisibleMarkdown(pair.Raw) == pair.Visible),
            "ordinary bold/link/citation and mismatched numeric, multiple markup, spacing, heading/list and multiline projections retain their exact prior behavior");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(fixture.Root.FullName, "workspace.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var thread = store.CreateThread(project, "Local", "Numeric comparison", Selection);
        var control = store.AppendTurn(thread.ThreadId, "Ordinary control", ordinary, Selection);
        var refusal = store.AppendTurn(thread.ThreadId, "Mixed control", mixed, Selection);
        var answer = store.AppendTurn(thread.ThreadId, "Exact frozen comparison", source, Selection);
        store.WriteComposerDraft(thread.ThreadId, "untouched draft");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        var original = Records();
        var indexBefore = Index();
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId),
            IsRightPanelOpen = false, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1280, Height = 950, DataContext = vm };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        var visibleText = typeof(FindTextBlock).GetMethod("VisibleMarkdownCellText", hidden)!;
        var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
        try
        {
            window.Show(); window.Activate();
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var field = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => Body(answer.TurnId, source) is { } actual && Block(actual) is { } paragraph &&
                paragraph.Bounds.Width > 0 && paragraph.TextLayout.TextLines.Count > 0 &&
                Body(control.TurnId, ordinary) is not null && Body(refusal.TurnId, mixed) is not null,
                "three exact completed native assistant controls are mounted and target layout exists");
            var body = Body(answer.TurnId, source)!;
            var row = Block(body)!;
            // The original caret-edge sample can be outside the current
            // viewport's actual hit plane even when the virtual row is mounted.
            // Reveal through the public native route, then measure the actual
            // first two rendered glyphs on the current exact mounted owner.
            row.BringIntoView();
            Point? firstPoint = null;
            try
            {
                WaitFor(() =>
                {
                    if (Body(answer.TurnId, source) is not { } currentBody || Block(currentBody) is not { } currentRow ||
                        !currentRow.IsAttachedToVisualTree() || !currentRow.IsEffectivelyVisible ||
                        Body(control.TurnId, ordinary) is null || Body(refusal.TurnId, mixed) is null) return false;
                    body = currentBody; row = currentRow;
                    foreach (var glyphRange in row.TextLayout.HitTestTextRange(0, 2))
                    {
                        if (glyphRange.Width <= 0 || glyphRange.Height <= 0 ||
                            row.TranslatePoint(new Point(glyphRange.Center.X + row.Padding.Left, glyphRange.Center.Y + row.Padding.Top), window) is not { } candidate)
                            continue;
                        if (window.InputHitTest(candidate) is not Visual hit ||
                            !ReferenceEquals(hit, row) && !row.IsVisualAncestorOf(hit)) continue;
                        firstPoint = candidate;
                        return true;
                    }
                    return false;
                }, "the revealed exact mounted paragraph owns the real first rendered glyph-range interior hit");
            }
            finally
            {
                if (firstPoint is null)
                    Console.WriteLine($"Native exponent reveal diagnostic: rowBounds={row.Bounds}, visible={row.IsEffectivelyVisible}, attached={row.IsAttachedToVisualTree()}, glyphRanges={string.Join("|", row.TextLayout.HitTestTextRange(0, 2))}, windowActive={window.IsActive}");
            }
            var ordinaryBody = Body(control.TurnId, ordinary)!;
            var refusalBody = Body(refusal.TurnId, mixed)!;
            var ordinaryRow = Block(ordinaryBody)!;
            var refusalRow = Block(refusalBody)!;
            var pill = body.GetVisualDescendants().OfType<SelectableTextBlock>().Single(control =>
                control.IsEffectivelyVisible && control.Classes.Contains("markdownInlineCodeText") && control.Text == "2**10");
            Require(firstPoint is { } physicalPoint && window.InputHitTest(physicalPoint) is Visual pointerHit &&
                (ReferenceEquals(pointerHit, row) || row.IsVisualAncestorOf(pointerHit)) &&
                pill.Bounds.Width > 0 && pill.Bounds.Height > 0 &&
                ReferenceEquals(body.Turn, vm.ActiveTurns.Single(turn => turn.Record.TurnId == answer.TurnId)) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && Visible(ordinaryRow) == ordinaryText &&
                Bold(ordinaryRow).SequenceEqual(["ordinary"]) &&
                ordinaryBody.GetVisualDescendants().OfType<Button>().Count(button => button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink")) == 1 &&
                Visible(refusalRow) == mixedLegacy &&
                Bold(refusalRow).SequenceEqual([" 10 [guard](https://fixture.invalid/guard) :codex-file-citation{path=\"guard.txt\"} slow, "]) &&
                !refusalBody.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink")) &&
                !refusalBody.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                Durable(), "actual inline code, ordinary bold/link/citation and mixed legacy no-new-action controls retain exact mounted display and durable source");
            Console.WriteLine("Native transcript exponent preflight: exact owned completed paragraph and numeric code pill mounted; ordinary and mixed link/citation controls plus durable raw records unchanged.");
            if (Visible(row) == legacy && Bold(row).SequenceEqual([" 10 slow, "]) && ThreadFind.VisibleMarkdown(source) == legacy)
                Console.WriteLine("Native transcript exponent OLD red: real spaced decimal operator consumes the later opening bold delimiter and hides literal stars.");
            Require(Visible(row) == expected && Bold(row).SequenceEqual(["really"]) && ThreadFind.VisibleMarkdown(source) == expected,
                "native transcript exponent red: actual ordinary operator and true emphasis must match visible Find projection");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing actual clipboard.");
            clipboard.SetTextAsync("before numeric comparison").GetAwaiter().GetResult();
            if (firstPoint is not { } selectionPoint) throw new InvalidOperationException("Missing actual paragraph hit position.");
            window.MouseMove(selectionPoint); window.MouseDown(selectionPoint, MouseButton.Left);
            window.MouseUp(selectionPoint, MouseButton.Left);
            Require(row.IsFocused, "the physical paragraph click owns keyboard selection");
            var hotkeys = Application.Current!.PlatformSettings!.HotkeyConfiguration;
            var select = hotkeys.SelectAll.First(key => key.Key == Key.A).KeyModifiers;
            var copy = hotkeys.Copy.First(key => key.Key == Key.C).KeyModifiers;
            Require((select is KeyModifiers.Control or KeyModifiers.Meta) && (copy is KeyModifiers.Control or KeyModifiers.Meta),
                "native primary selection and copy gestures are available");
            Press(Key.A, PhysicalKey.A, Raw(select)); Press(Key.C, PhysicalKey.C, Raw(copy));
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                "actual native selection and copy include inline code and spaced literal exponent with only true emphasis marks removed");
            Require(composer.Focus(), "the actual ordinary composer owns physical Find shortcut");
            Press(Key.F, PhysicalKey.F, Raw(select));
            WaitFor(() => field.IsFocused && vm.IsThreadFindOpen, "physical Mod+F opens exact conversation Find");
            window.KeyTextInput(find);
            var logical = expected.IndexOf(find, StringComparison.Ordinal);
            var layoutOffset = logical - ("2**10".Length - 1);
            WaitFor(() => !vm.IsThreadFindPending && vm.ActiveThreadFindHit is { IsUser: false } hit &&
                hit.TurnId == answer.TurnId && hit.Offset == logical && vm.ThreadFindCount == "1/1" &&
                Body(answer.TurnId, source) is { } current && Block(current) is { } actual && actual.FindQuery == find,
                "physical Find returns the exact single literal spaced operator at its logical source projection offset");
            row = Block(Body(answer.TurnId, source)!)!;
            var spans = ((int Offset, int Length)[])findSpans.Invoke(row, null)!;
            Require(spans.SequenceEqual([(layoutOffset, find.Length)]) &&
                row.TextLayout.HitTestTextRange(layoutOffset, find.Length).Any(rect => rect.Width > 0 && rect.Height > 0) &&
                Visible(row) == expected && Durable() && launches.Count == 0 && !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null,
                "actual rendered Find glyph span accounts for the existing one-slot code pill and no file or browser route changed");
            Console.WriteLine("Native transcript exponent accepted: physical exact copy and Find glyph range retain literal operator, real bold and code; raw source, index, and ordinary/mixed controls unchanged.");

            MarkdownBody? Body(string id, string raw) => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(control =>
                control.IsEffectivelyVisible && control.Name == "SettledAssistantMessage" && control.SourceText == raw && control.Turn?.Record.TurnId == id);
            static FindTextBlock? Block(MarkdownBody owner) => owner.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(control =>
                control.IsEffectivelyVisible && control.Classes.Contains("markdownProse"));
            string Visible(FindTextBlock control) => (string)visibleText.Invoke(control, null)!;
            static string[] Bold(FindTextBlock control) => control.Inlines!.OfType<Run>().Where(run => run.FontWeight == FontWeight.SemiBold)
                .Select(run => run.Text ?? "").ToArray();
            static RawInputModifiers Raw(KeyModifiers modifiers) => modifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            void Press(Key key, PhysicalKey physical, RawInputModifiers mods)
            {
                window.KeyPress(key, mods, physical, null); window.KeyRelease(key, mods, physical, null); Pump(55);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        string[] Records() => observer.GetThread(thread.ThreadId)!.Turns.Select(turn =>
            JsonSerializer.Serialize(turn, LiberCodeJsonContext.Default.ChatTurnRecord)).ToArray();
        string Index()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT content FROM threads_fts WHERE thread_id=$id";
            command.Parameters.AddWithValue("$id", thread.ThreadId);
            return (string)command.ExecuteScalar()!;
        }
        bool Durable() => Records().SequenceEqual(original) && Index() == indexBefore &&
            observer.ReadComposerDraft(thread.ThreadId) == "untouched draft" && observer.ReadComposerQueue().Count == 0 &&
            observer.ListThreads().Count == 1 && !checkout.EnumerateFileSystemInfos().Any();
    }
}
