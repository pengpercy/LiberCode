using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using System.Text;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesMathOffTableFootnotes522()
    {
        const string prose = "Tickets cost $5[^1]-$10 and $x[^2]+y$.";
        const string firstCell = @"\([^1]\)";
        const string secondCell = "$[^2]$";
        const string table = "| a | b |\n| --- | --- |\n| " + firstCell + " | " + secondCell + " |";
        const string ragged = "| a | b |\n| --- | --- |\n| $x|y|[^2]z$ |\n\nSee[^1].";
        const string foregroundDraft = "Independent table footnotes conversation draft.";
        var filler = string.Concat(Enumerable.Repeat("filler paragraph text.\n\n", 10));
        string Source(string body) => filler + body + "\n\n" + filler + "[^1]: note\n[^2]: other\n";
        var proseSource = Source(prose);
        var tableSource = Source(table);
        var raggedSource = Source(ragged);
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var prosePath = Path.Combine(checkout.FullName, "prose.md");
        var tablePath = Path.Combine(checkout.FullName, "table.md");
        var raggedPath = Path.Combine(checkout.FullName, "ragged.md");
        var sources = new Dictionary<string, string> { [prosePath] = proseSource, [tablePath] = tableSource, [raggedPath] = raggedSource };
        var utf8 = new UTF8Encoding(false, true);
        foreach (var (path, text) in sources) File.WriteAllText(path, text, utf8);
        var stamps = sources.Keys.ToDictionary(path => path, File.GetLastWriteTimeUtc);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        var project = Guid.NewGuid().ToString("N");
        Require(store.TryRegisterLocalProject(project, checkout.FullName, out _), "actual registered local project");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Independent Files preview", Selection);
        store.WriteComposerDraft(thread.ThreadId, foregroundDraft);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId), IsRightPanelOpen = true };
        workspace.Settings.StopProviderBackgroundRefresh();
        var window = new MainWindow { Width = 1500, Height = 570, DataContext = workspace };
        window.Show(); window.Activate();
        try
        {
            Pump(200);
            workspace.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var tree = panel.FindControl<ItemsControl>("InspectorFileTreeRows")!;
            var host = panel.FindControl<Border>("InspectorMarkdownHost")!;
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            var eye = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var mathToggle = panel.FindControl<ToggleButton>("InspectorLocalInlineMathToggle")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Mounted native clipboard unavailable.");
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(window.IsActive && workspace.Providers.Count == 0 && workspace.ActiveThread?.ThreadId == thread.ThreadId &&
                workspace.ComposerText == foregroundDraft, "actual independent local conversation and no configured provider");

            var ordinary = Open(prosePath, proseSource);
            Require(Refs(ordinary).Select(Id).SequenceEqual(new[] { "1", "2" }) &&
                Backs(ordinary).Select(BackId).SequenceEqual(new[] { "1", "2" }) && DefaultOff(ordinary),
                "frozen price prose retains the two ordinary references with default math OFF");
            var proseRow = ordinary.FindRows.Single(row => Words(row).Contains("Tickets cost ", StringComparison.Ordinal));
            Copy(proseRow, prose);
            Require(Immutable(), "default OFF prose copy leaves all original source and independent conversation unchanged");
            BackToTree();

            var body = Open(tablePath, tableSource);
            var a = Cell(body, 1, 0);
            var b = Cell(body, 1, 1);
            Require(a.RichTableCell is { } first && b.RichTableCell is { } second &&
                ReferenceEquals(first.Grid, second.Grid) && DefaultOff(body) &&
                body.FindRows.Count(row => row.RichTableCell is not null) == 4,
                "actual exact frozen rectangular two-column table mounts four cells with math OFF");
            Copy(a, firstCell);
            Copy(b, secondCell);
            Require(Immutable(), "both exact table cells are physically copyable before the new footnote behavior");
            Console.WriteLine("Native math-OFF table footnotes522 preflight: exact frozen prose two refs and literal table four cells, math OFF, physical raw Copy and source unchanged.");
            if (Refs(body).Length == 0)
                Console.WriteLine("Native math-OFF table footnotes522 old outcome: exact literal table cells have no same-document footnote origins.");
            Require(Refs(body).Select(Id).SequenceEqual(new[] { "1", "2" }) &&
                Backs(body).Select(BackId).SequenceEqual(new[] { "1", "2" }) &&
                Refs(body)[0].FindAncestorOfType<FindTextBlock>() == a && Refs(body)[1].FindAncestorOfType<FindTextBlock>() == b,
                "Native math-OFF table footnotes522 semantic gap: both exact observed cells need distinct local footnote origins and returns.");

            var firstOrigin = Refs(body)[0];
            var secondOrigin = Refs(body)[1];
            Require(firstOrigin.Content as string == "[1]" && secondOrigin.Content as string == "[2]" &&
                DefaultOff(body), "ordinary footnote order and formula delimiters stay literal, no math opt-in");
            Navigate(firstOrigin, Backs(body)[0]);
            Navigate(secondOrigin, Backs(body)[1]);
            Require(ReferenceEquals(host.Child, body) && Immutable(), "actual local footnote navigation never changes source or conversation");
            Copy(a, firstCell);
            Copy(b, secondCell);
            Console.WriteLine("Native math-OFF table footnotes522 guard: physical navigation and return for each exact distinct cell; raw backslash, dollar and footnote spelling preserved by physical Copy.");

            Press(eye);
            Await(() => editor.IsEffectivelyVisible && editor.Text == tableSource && !host.IsEffectivelyVisible,
                "actual source editor preserves raw frozen table");
            Require(editor.Focus(), "actual current source editor owns keyboard");
            PressKey(Key.F, PhysicalKey.F, "f", mod);
            var find = panel.FindControl<TextBox>("InspectorEditorFind")!;
            Await(() => find.IsEffectivelyVisible && find.IsFocused && !workspace.IsThreadFindOpen,
                "actual source editor owns Find");
            window.KeyTextInput(secondCell);
            PressKey(Key.Enter, PhysicalKey.Enter, "\r", RawInputModifiers.None);
            var position = tableSource.IndexOf(secondCell, StringComparison.Ordinal);
            Await(() => Math.Min(editor.SelectionStart, editor.SelectionEnd) == position &&
                Math.Max(editor.SelectionStart, editor.SelectionEnd) == position + secondCell.Length &&
                editor.Text == tableSource, "actual source Find selects exact UTF-16 raw second cell");
            PressKey(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            Press(eye);
            Await(() => host.IsEffectivelyVisible && host.Child is MarkdownBody fresh && !ReferenceEquals(fresh, body),
                "actual returning preview is a new exact local owner");
            var freshTable = (MarkdownBody)host.Child!;
            Require(DefaultOff(freshTable) && Refs(freshTable).Select(Id).SequenceEqual(new[] { "1", "2" }) && Immutable(),
                "return to exact frozen table preserves default OFF and controls");
            // Explicit math ON remains the already-approved narrow prose route;
            // it must not borrow the new math-OFF ordinary table mapping.
            Press(mathToggle);
            Await(() => mathToggle.IsChecked == true && host.Child is MarkdownBody on && !ReferenceEquals(on, freshTable) &&
                !freshTable.IsAttachedToVisualTree(), "actual ON switches to an independent existing preview instance");
            var onTable = (MarkdownBody)host.Child!;
            Require(Refs(onTable).Length == 0 && Backs(onTable).Length == 0 && Immutable(),
                "explicit ON does not broaden prior table math/footnote rules");
            Copy(Cell(onTable, 1, 0), firstCell);
            Copy(Cell(onTable, 1, 1), secondCell);
            Press(mathToggle);
            Await(() => mathToggle.IsChecked != true && host.Child is MarkdownBody off && !ReferenceEquals(off, onTable) &&
                !onTable.IsAttachedToVisualTree(), "actual OFF returns to the independent ordinary table mapping");
            var offTable = (MarkdownBody)host.Child!;
            Require(DefaultOff(offTable) && Refs(offTable).Select(Id).SequenceEqual(new[] { "1", "2" }) && Immutable(),
                "fresh explicit OFF restores exact ordinary table refs, never transfers ON scope");
            Console.WriteLine("Native math-OFF table footnotes522 mode guard: actual physical ON leaves the existing strict table route untouched; fresh OFF restores exact ordinary local origins and raw Copy.");
            BackToTree();

            var refused = Open(raggedPath, raggedSource);
            Require(DefaultOff(refused) && Refs(refused).Select(Id).SequenceEqual(new[] { "1" }) &&
                Backs(refused).Select(BackId).SequenceEqual(new[] { "1" }) &&
                Refs(refused)[0].FindAncestorOfType<FindTextBlock>()?.RichTableCell is null &&
                refused.FindRows.Any(row => Words(row).Contains("[^2]: other", StringComparison.Ordinal)),
                "frozen ragged extra cell is not granted an origin or a hidden definition; only outside See note gets navigation");
            var peerOrigin = Refs(refused)[0];
            peerOrigin.BringIntoView();
            Await(() => Hit(peerOrigin) is not null && peerOrigin.Focus(), "current ragged peer owns its real ordinary note");
            Pump(150);
            var peerOffset = viewport.Offset;
            firstOrigin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            secondOrigin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Require(!body.IsAttachedToVisualTree() && ReferenceEquals(host.Child, refused) &&
                viewport.Offset == peerOffset && peerOrigin.IsKeyboardFocusWithin && Immutable(),
                "old retired table origins cannot navigate or steal focus in new local file");
            BackToTree();
            var returned = Open(tablePath, tableSource);
            Require(DefaultOff(returned) && Refs(returned).Select(Id).SequenceEqual(new[] { "1", "2" }) &&
                !ReferenceEquals(Refs(returned)[0], firstOrigin) && Immutable(),
                "fresh returned owner still admits only exact ordinary table with math OFF");
            Console.WriteLine("Native math-OFF table footnotes522 accepted: exact frozen prose/table/ragged vectors, raw source Find, physical local navigation and Copy, stale-owner refusal and immutable files/draft.");

            MarkdownBody Open(string expectedPath, string expectedText)
            {
                Button? row = null;
                Await(() => (row = tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: false } node &&
                    node.FullPath == expectedPath && ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand))) is not null,
                    "actual current local file tree exposes the exact file row");
                Press(row!);
                Await(() => workspace.ActiveInspectorFile?.FullPath == expectedPath && workspace.CanStartInspectorTextEdit &&
                    workspace.InspectorSelectableSource == expectedText, "actual exact local file loaded");
                Press(panel.FindControl<Button>("EditInspectorText")!);
                Await(() => editor.IsEffectivelyVisible && editor.Text == expectedText &&
                    eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled && eye.IsChecked != true,
                    "actual current local editor exposes preview toggle");
                Press(eye);
                Await(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible &&
                    host.Child is MarkdownBody ready && ready.SourceText == expectedText && mathToggle.IsChecked != true,
                    "actual mounted local preview owns exact source and math remains OFF");
                Pump(80);
                return (MarkdownBody)host.Child!;
            }
            bool DefaultOff(MarkdownBody body) => mathToggle.IsEffectivelyVisible && mathToggle.IsChecked != true &&
                !body.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("chatWebLink")) &&
                !body.GetVisualDescendants().OfType<InlineFileChip>().Any() &&
                !body.FindRows.Any(row => row.Inlines?.OfType<Run>().Any(run => run.FontStyle == FontStyle.Italic) == true);
            void BackToTree()
            {
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                Press(back);
                Await(() => tree.IsEffectivelyVisible && !workspace.IsInspectorTextEditing && !host.IsEffectivelyVisible &&
                    mathToggle.IsChecked != true, "actual Back retires local source owner");
            }
            void Copy(FindTextBlock row, string exact)
            {
                row.BringIntoView();
                Await(() => row.IsEffectivelyVisible && row.Bounds.Height > 0, "actual rendered row mounted for selection");
                Require(row.Focus() && row.IsFocused, "actual rendered row accepts keyboard");
                row.SelectionStart = 0; row.SelectionEnd = row.TextLength;
                Require(row.CopyText() == exact, "native selection maps exact original footnote markers and delimiters");
                clipboard.SetTextAsync("clipboard sentinel").GetAwaiter().GetResult();
                PressKey(Key.C, PhysicalKey.C, "c", mod);
                Await(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == exact,
                    "actual platform Copy key writes exact selected raw text");
                row.SelectionStart = row.SelectionEnd = 0;
            }
            void Navigate(Button origin, Button destination)
            {
                // A prior native popup may own the next outside click. Let
                // the existing UI close it normally before measuring this
                // independent navigation gesture; never disable a popup.
                ObservePopups("before neutral departure");
                window.MouseMove(new Point(10, 10));
                Pump(120);
                ObservePopups("after neutral departure");
                Await(() => !ToolTip.GetIsOpen(eye), "prior preview eye tip closes on physical departure");
                if (window.OpenedPopups.Any(popup => popup.IsLightDismissEnabled))
                {
                    PressKey(Key.Escape, PhysicalKey.Escape, "", RawInputModifiers.None);
                    Await(() => !window.OpenedPopups.Any(popup => popup.IsLightDismissEnabled),
                        "prior native light-dismiss popup closes with physical Escape");
                    ObservePopups("after physical Escape");
                }
                origin.BringIntoView();
                Pump(180);
                if (Hit(origin) is null || Hit(destination) is not null)
                {
                    var p = origin.TranslatePoint(default, viewport) ?? throw new InvalidOperationException("Exact origin not in actual viewport.");
                    viewport.Offset = new Vector(viewport.Offset.X, Math.Clamp(viewport.Offset.Y + p.Y -
                        (viewport.Viewport.Height - origin.Bounds.Height - 24), 0,
                        Math.Max(0, viewport.Extent.Height - viewport.Viewport.Height)));
                    Pump(180);
                }
                Console.WriteLine($"Native math-OFF table footnotes522 navigation geometry: originHit={Hit(origin) is not null}, destinationHit={Hit(destination) is not null}, origin={origin.TranslatePoint(default, viewport)}, destination={destination.TranslatePoint(default, viewport)}, viewport={viewport.Viewport}, extent={viewport.Extent}, offset={viewport.Offset}.");
                Await(() => Hit(origin) is not null && Hit(destination) is null, "exact origin alone owns actual pointer viewport");
                var before = viewport.Offset.Y;
                var clicks = 0;
                var focuses = 0;
                EventHandler<RoutedEventArgs> observeClick = (_, _) => clicks++;
                EventHandler<FocusChangedEventArgs> observeFocus = (_, _) => focuses++;
                origin.AddHandler(Button.ClickEvent, observeClick, handledEventsToo: true);
                destination.GotFocus += observeFocus;
                void Trace(string tag, object? sender, PointerEventArgs e)
                {
                    var fromOrigin = e.Source is Visual source && (ReferenceEquals(source, origin) || origin.IsVisualAncestorOf(source));
                    Console.WriteLine($"Native math-OFF table footnotes522 pointer {tag}: sender={sender?.GetType().Name}, source={e.Source?.GetType().Name}, originSource={fromOrigin}, captured={e.Pointer.Captured?.GetType().Name}, capturedOrigin={ReferenceEquals(e.Pointer.Captured, origin)}, handled={e.Handled}.");
                }
                EventHandler<PointerPressedEventArgs> down = (sender, e) => Trace("down", sender, e);
                EventHandler<PointerReleasedEventArgs> up = (sender, e) => Trace("up", sender, e);
                window.AddHandler(InputElement.PointerPressedEvent, down, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                window.AddHandler(InputElement.PointerReleasedEvent, up, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                origin.AddHandler(InputElement.PointerPressedEvent, down, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                origin.AddHandler(InputElement.PointerReleasedEvent, up, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                var originBody = origin.FindAncestorOfType<MarkdownBody>();
                var destinationBody = destination.FindAncestorOfType<MarkdownBody>();
                Console.WriteLine($"Native math-OFF table footnotes522 owner preflight: originOwner={originBody?.OwnsLocalFootnotePreview?.Invoke()}, destinationOwner={destinationBody?.OwnsLocalFootnotePreview?.Invoke()}, sameBody={ReferenceEquals(originBody, destinationBody)}, destinationVisible={destination.IsEffectivelyVisible}.");
                try
                {
                    var point = Hit(origin)!.Value;
                    window.MouseMove(point);
                    Pump(80);
                    ObservePopups("at actual origin before press");
                    Require(Hit(origin) is not null && !window.OpenedPopups.Any(popup => popup.IsLightDismissEnabled),
                        "actual local note is the pointer target without an unrelated native popup");
                    Press(origin);
                    Await(() => clicks == 1 && Hit(destination) is not null && destination.IsKeyboardFocusWithin && viewport.Offset.Y > before,
                        "actual physical cell reference lands on its exact footnote destination");
                }
                finally
                {
                    Console.WriteLine($"Native math-OFF table footnotes522 post-click geometry: clicks={clicks}, destinationFocusEvents={focuses}, originHit={Hit(origin) is not null}, destinationHit={Hit(destination) is not null}, originFocused={origin.IsKeyboardFocusWithin}, destinationFocused={destination.IsKeyboardFocusWithin}, owner={originBody?.OwnsLocalFootnotePreview?.Invoke()}, before={before}, offset={viewport.Offset}, destination={destination.TranslatePoint(default, viewport)}.");
                    origin.RemoveHandler(Button.ClickEvent, observeClick);
                    destination.GotFocus -= observeFocus;
                    window.RemoveHandler(InputElement.PointerPressedEvent, down);
                    window.RemoveHandler(InputElement.PointerReleasedEvent, up);
                    origin.RemoveHandler(InputElement.PointerPressedEvent, down);
                    origin.RemoveHandler(InputElement.PointerReleasedEvent, up);
                }
                Press(destination);
                Await(() => Hit(origin) is not null && origin.IsKeyboardFocusWithin,
                    "actual physical backlink returns to its exact table cell");
            }
            void ObservePopups(string phase)
            {
                Console.WriteLine($"Native math-OFF table footnotes522 popups {phase}: " +
                    string.Join(" | ", window.OpenedPopups.Select(popup =>
                        $"child={popup.Child?.GetType().Name}, target={popup.PlacementTarget?.GetType().Name}, targetName={(popup.PlacementTarget as Control)?.Name}, lightDismiss={popup.IsLightDismissEnabled}")));
            }
            bool Immutable() => sources.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(utf8.GetBytes(pair.Value)) &&
                    File.GetLastWriteTimeUtc(pair.Key) == stamps[pair.Key]) &&
                workspace.ActiveThread?.ThreadId == thread.ThreadId && workspace.ComposerText == foregroundDraft &&
                reader.ReadComposerDraft(thread.ThreadId) == foregroundDraft && reader.ReadComposerQueue().Count == 0 &&
                reader.GetThread(thread.ThreadId) is { Turns.Count: 0 } && workspace.Attachments.Count == 0;
            Point? Hit(Control target)
            {
                if (!target.IsEffectivelyVisible || !target.IsEffectivelyEnabled || target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
                    return null;
                foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                        if (target.TranslatePoint(new Point(target.Bounds.Width * x, target.Bounds.Height * y), window) is { } point &&
                            window.InputHitTest(point) is Visual visual && (visual == target || target.IsVisualAncestorOf(visual))) return point;
                return null;
            }
            void Press(Button button)
            {
                button.BringIntoView();
                Await(() => Hit(button) is not null, "actual measured native button owns physical pointer target");
                var p = Hit(button)!.Value;
                window.MouseMove(p); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left);
                Pump(100);
            }
            void PressKey(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(80);
            }
        }
        finally
        {
            workspace.CloseOrchestration();
            window.Close();
        }

        static string Words(FindTextBlock row) => row.Inlines is { Count: > 0 }
            ? string.Concat(row.Inlines.OfType<Run>().Select(run => run.Text)) : row.Text ?? "";
        static FindTextBlock Cell(MarkdownBody body, int row, int column) => body.FindRows.Single(block =>
            block.RichTableCell is { } cell && cell.Row == row && cell.Column == column);
        static Button[] Refs(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("file-markdown-footnote-ref")).ToArray();
        static Button[] Backs(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("file-markdown-footnote-back")).ToArray();
        static string Id(Button button) => (AutomationProperties.GetName(button) ?? "").Split(' ').Last();
        static string BackId(Button button) => (AutomationProperties.GetName(button) ?? "").Split(' ').Last();
        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 180 && !ready(); tick++) Pump(25);
            Require(ready(), reason);
        }
    }
}
