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
    internal static void NativeFilesInlineMath430()
    {
        const string price = "Tickets cost $5[^1]-$10 and $x[^2]$.";
        const string formula = "$x[^2]$";
        const string foregroundDraft = "Independent conversation draft.";
        const string unsupported = "Read [Guide](https://example.invalid/setup) and $x[^2]$.";
        var filler = string.Concat(Enumerable.Repeat("filler paragraph text.\n\n", 10));
        var source = filler + price + "\n\n" + filler + "[^1]: note\n[^2]: hidden\n";
        var peerSource = unsupported + "\n\n[^2]: Still an ordinary note.\n";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, "frozen.md");
        var peerPath = Path.Combine(checkout.FullName, "peer.md");
        var utf8 = new UTF8Encoding(false, true);
        File.WriteAllText(path, source, utf8);
        File.WriteAllText(peerPath, peerSource, utf8);
        var stamp = File.GetLastWriteTimeUtc(path);
        var peerStamp = File.GetLastWriteTimeUtc(peerPath);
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
        var window = new MainWindow { Width = 1500, Height = 800, DataContext = workspace };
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
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Mounted native clipboard unavailable.");
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(window.IsActive && workspace.Providers.Count == 0 && workspace.ActiveThread?.ThreadId == thread.ThreadId &&
                workspace.ComposerText == foregroundDraft, "actual independent local conversation and no configured provider");

            var initial = Open(path, source);
            AssertOff(initial);
            var offPrice = PriceRow(initial);
            CopyPrice(offPrice);
            Require(Immutable(), "default ordinary inert preview preserves exact original source and clipboard");
            Console.WriteLine("Native Files inline math430 preflight: actual frozen local Markdown preview default OFF with two ordinary footnote origins and returns; exact source and physical Copy retained.");
            var toggle = panel.FindControl<ToggleButton>("InspectorLocalInlineMathToggle");
            if (toggle is null)
                Console.WriteLine("Native Files inline math430 old outcome: no explicit local inline math opt-in control on the actual owned preview.");
            Require(toggle is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsChecked: not true },
                "Native Files inline math430 semantic gap: actual owned Files preview requires an explicit default-OFF inline math toggle.");
            var mathToggle = toggle ?? throw new InvalidOperationException("Expected mounted opt-in control.");
            var on = OptIn(initial);
            var priceRow = PriceRow(on);
            var refs = References(on);
            var backs = BackButtons(on);
            Require(refs.Length == 1 && backs.Length == 1 && refs[0].Content as string == "[1]" &&
                IsReference(refs[0], "1") && IsReturn(backs[0], "1") &&
                Runs(priceRow).Any(run => run.Text == formula && run.FontStyle == FontStyle.Italic) &&
                on.FindRows.Any(row => Words(row).Contains("[^2]: hidden", StringComparison.Ordinal)) &&
                NoActiveLinks(on), "opt-in admits only exact visible price ref1; formula's ref2 and its definition stay literal and unlinked");
            CopyPrice(priceRow);
            Require(Immutable(), "exact raw selected price/math text copied without changing the owner or files");

            var origin = refs[0];
            var returnButton = backs[0];
            origin.BringIntoView();
            Pump(180);
            Console.WriteLine($"Native Files inline math430 navigation geometry before positioning: originHit={Hit(origin) is not null}, returnHit={Hit(returnButton) is not null}, origin={origin.TranslatePoint(default, viewport)}, return={returnButton.TranslatePoint(default, viewport)}, viewport={viewport.Viewport}, extent={viewport.Extent}, offset={viewport.Offset}.");
            if (Hit(origin) is null || Hit(returnButton) is not null)
            {
                // Establish a real measured starting viewport without changing the frozen source.
                if (Hit(returnButton) is not null || viewport.Extent.Height <= viewport.Viewport.Height)
                {
                    window.Height = window.MinHeight;
                    Pump(180);
                }
                var originPosition = origin.TranslatePoint(default, viewport) ?? throw new InvalidOperationException("Exact local ref1 has no measured viewport position.");
                var targetOffset = Math.Clamp(viewport.Offset.Y + originPosition.Y - (viewport.Viewport.Height - origin.Bounds.Height - 24),
                    0, Math.Max(0, viewport.Extent.Height - viewport.Viewport.Height));
                viewport.Offset = new Vector(viewport.Offset.X, targetOffset);
                Pump(180);
            }
            Console.WriteLine($"Native Files inline math430 navigation geometry after positioning: originHit={Hit(origin) is not null}, returnHit={Hit(returnButton) is not null}, origin={origin.TranslatePoint(default, viewport)}, return={returnButton.TranslatePoint(default, viewport)}, viewport={viewport.Viewport}, extent={viewport.Extent}, offset={viewport.Offset}.");
            Await(() => Hit(origin) is not null && Hit(returnButton) is null,
                "actual local ref1 owns visible viewport and exact return destination is below fold");
            var beforeNavigation = viewport.Offset.Y;
            Press(origin);
            Await(() => Hit(returnButton) is not null && viewport.Offset.Y > beforeNavigation,
                "physical ref1 goes only to its same-document destination");
            Press(returnButton);
            Await(() => Hit(origin) is not null && origin.IsKeyboardFocusWithin,
                "physical backlink returns to exact same local origin");
            Require(ReferenceEquals(host.Child, on) && Immutable(), "footnote navigation performs no source or conversation mutation");
            Console.WriteLine("Native Files inline math430 guard: actual explicit ON shows one visible price footnote and exact literal italic formula, navigates and returns locally, physical Copy preserves raw price source.");

            priceRow.BringIntoView();
            Require(priceRow.Focus() && priceRow.IsFocused, "actual rendered price row owns native keyboard before Find");
            PressKey(Key.F, PhysicalKey.F, "f", mod);
            var renderedFind = panel.FindControl<TextBox>("InspectorMarkdownFind")!;
            Await(() => renderedFind.IsEffectivelyVisible && renderedFind.IsFocused && host.IsEffectivelyVisible &&
                !editor.IsEffectivelyVisible && !workspace.IsThreadFindOpen, "actual Mod+F is restricted to rendered Files Find");
            window.KeyTextInput(formula);
            var counter = panel.FindControl<TextBlock>("InspectorMarkdownFindCount")!;
            var exactOffset = price.IndexOf(formula, StringComparison.Ordinal) - ("[^1]".Length - 1);
            Await(() => counter.Text == "1/1" && priceRow.ActiveFindOffset == exactOffset &&
                priceRow.FindSpans().SequenceEqual(new[] { (exactOffset, formula.Length) }),
                "rendered Find locates exact literal formula layout span after the one native footnote slot");
            PressKey(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            Await(() => !renderedFind.IsEffectivelyVisible && host.IsEffectivelyVisible, "Escape leaves rendered preview intact");

            // FINAL-only retained-surface ABA: the ordinary native panel
            // visibility route can hide an editor without retiring its file
            // visit. No dispatcher pump between hide and show may carry the
            // old explicit authorization into the same returned scope.
            var retainedOn = on;
            var retainedOrigin = References(retainedOn).Single();
            var retainedFile = workspace.ActiveInspectorFile;
            var retainedScope = workspace.InspectorTaskScope;
            Require(retainedScope is not null && retainedFile is not null && workspace.IsInspectorTextEditing &&
                workspace.IsRightPanelOpen && workspace.IsFilesTab && mathToggle.IsChecked == true &&
                ReferenceEquals(host.Child, retainedOn) && retainedOn.SourceText == source,
                "actual retained native edit and exact ON body own the visibility guard");
            workspace.IsRightPanelOpen = false;
            Require(!workspace.IsRightPanelOpen && workspace.IsInspectorTextEditing &&
                ReferenceEquals(workspace.ActiveInspectorFile, retainedFile) &&
                workspace.InspectorTaskScope == retainedScope && workspace.InspectorTextDraft == source &&
                mathToggle.IsChecked != true,
                "actual native panel hide retains the edit visit but immediately revokes math opt-in");
            workspace.IsRightPanelOpen = true;
            Require(workspace.IsRightPanelOpen && workspace.IsInspectorTextEditing &&
                ReferenceEquals(workspace.ActiveInspectorFile, retainedFile) &&
                workspace.InspectorTaskScope == retainedScope && workspace.InspectorTextDraft == source &&
                mathToggle.IsChecked != true,
                "same owner visibility ABA before dispatcher does not reacquire retired math opt-in");
            // If the actual old ON presentation survived the synchronous
            // visibility round trip, exercise its retained local event
            // before the deferred OFF rebuild has any chance to replace it.
            // This isolates claim retirement from the later body-detachment
            // guard. Some hosts may already detach/rebuild synchronously;
            // that observed case is separately covered below.
            if (ReferenceEquals(host.Child, retainedOn) && retainedOn.IsAttachedToVisualTree() &&
                retainedOrigin.IsAttachedToVisualTree())
            {
                var visibleBeforeRebuild = host.IsEffectivelyVisible && retainedOrigin.IsEffectivelyVisible;
                var focusBeforeRebuild = window.FocusManager?.GetFocusedElement();
                var offsetBeforeRebuild = viewport.Offset;
                retainedOrigin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(ReferenceEquals(host.Child, retainedOn) && retainedOn.IsAttachedToVisualTree() &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), focusBeforeRebuild) &&
                    viewport.Offset == offsetBeforeRebuild && mathToggle.IsChecked != true &&
                    workspace.InspectorTaskScope == retainedScope &&
                    ReferenceEquals(workspace.ActiveInspectorFile, retainedFile) && workspace.InspectorTextDraft == source,
                    "retired same-attached-body local origin before dispatcher cannot move focus, scroll or restore opt-in");
                Console.WriteLine("Native Files inline math430 pre-dispatch observation: stale event tested on actual retained old ON body, visible=" + visibleBeforeRebuild + ".");
            }
            else
            {
                Require(!ReferenceEquals(host.Child, retainedOn) || !retainedOn.IsAttachedToVisualTree() ||
                    !retainedOrigin.IsAttachedToVisualTree(),
                    "old body already replaced or detached synchronously");
                Console.WriteLine("Native Files inline math430 pre-dispatch observation: actual old ON body already replaced or detached; detached stale event tested after OFF rebuild.");
            }
            Console.WriteLine("Native Files inline math430 pre-dispatch guard: old attached body event refused when retained; otherwise actual synchronous replacement or detachment observed.");
            Await(() => host.IsEffectivelyVisible && mathToggle.IsEffectivelyVisible &&
                mathToggle.IsChecked != true && host.Child is MarkdownBody off &&
                !ReferenceEquals(off, retainedOn) && off.SourceText == source && !retainedOn.IsAttachedToVisualTree(),
                "actual returned same editable preview rebuilds OFF rather than reviving old ON body");
            var retainedOff = (MarkdownBody)host.Child!;
            AssertOff(retainedOff);
            var retainedOffset = viewport.Offset;
            retainedOrigin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(90);
            Require(ReferenceEquals(host.Child, retainedOff) && viewport.Offset == retainedOffset &&
                workspace.InspectorTaskScope == retainedScope && Immutable(),
                "old same-file origin event cannot navigate the newly returned OFF preview");
            on = OptIn(retainedOff);
            Require(References(on).Length == 1 && BackButtons(on).Length == 1 &&
                Runs(PriceRow(on)).Any(run => run.Text == formula && run.FontStyle == FontStyle.Italic) &&
                workspace.InspectorTaskScope == retainedScope && Immutable(),
                "fresh actual explicit opt-in on returned same edit visit remains available");
            Console.WriteLine("Native Files inline math430 retained hide guard: actual panel hide/show before dispatcher preserves exact file/edit visit, retires old ON authority, rebuilds OFF, stale origin inert, fresh explicit ON accepted.");

            Press(eye);
            Await(() => editor.IsEffectivelyVisible && editor.Text == source && !host.IsEffectivelyVisible &&
                !mathToggle.IsEffectivelyVisible && mathToggle.IsChecked != true,
                "leaving preview clears ephemeral math opt-in and retains exact complete raw source");
            Require(editor.Focus() && editor.IsFocused, "actual source editor owns Find");
            PressKey(Key.F, PhysicalKey.F, "f", mod);
            var sourceFind = panel.FindControl<TextBox>("InspectorEditorFind")!;
            Await(() => sourceFind.IsEffectivelyVisible && sourceFind.IsFocused && !workspace.IsThreadFindOpen,
                "actual Mod+F focuses source-only search");
            window.KeyTextInput(formula);
            PressKey(Key.Enter, PhysicalKey.Enter, "\r", RawInputModifiers.None);
            var rawOffset = source.IndexOf(formula, StringComparison.Ordinal);
            Await(() => Math.Min(editor.SelectionStart, editor.SelectionEnd) == rawOffset &&
                Math.Max(editor.SelectionStart, editor.SelectionEnd) == rawOffset + formula.Length &&
                editor.Text == source, "actual raw source Find selects exact original UTF-16 formula range");
            Require(Immutable(), "source Find preserves original bytes and foreground draft");
            PressKey(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            Press(eye);
            Await(() => host.IsEffectivelyVisible && host.Child is MarkdownBody mounted && mounted.SourceText == source &&
                mathToggle.IsEffectivelyVisible && mathToggle.IsChecked != true,
                "re-entering the same raw preview is explicitly default OFF again");
            var reoff = (MarkdownBody)host.Child!;
            AssertOff(reoff);
            var oldOn = OptIn(reoff);
            var oldOrigin = References(oldOn).Single();
            BackToTree();
            var other = Open(peerPath, peerSource);
            Require(mathToggle.IsChecked != true && NoActiveLinks(other) && !oldOn.IsAttachedToVisualTree(),
                "ordinary peer starts OFF and previous exact mounted owner is detached");
            var peerOffset = viewport.Offset;
            var peerToken = workspace.InspectorTaskScope;
            oldOrigin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(90);
            Require(ReferenceEquals(host.Child, other) && workspace.InspectorTaskScope == peerToken &&
                viewport.Offset == peerOffset && Immutable(),
                "retired local reference event cannot navigate peer preview or mutate source");
            var mixed = OptIn(other);
            var mixedRow = mixed.FindRows.Single(row => Words(row).Contains("Guide", StringComparison.Ordinal));
            Require(NoActiveLinks(mixed) && !Runs(mixedRow).Any(run => run.Text == formula && run.FontStyle == FontStyle.Italic) &&
                References(mixed).Length == 1 && IsReference(References(mixed)[0], "2") &&
                BackButtons(mixed).Length == 1 && IsReturn(BackButtons(mixed)[0], "2") && Immutable(),
                "mixed link prose remains ordinary inert representation even after explicit local math opt-in");
            BackToTree();
            var returned = Open(path, source);
            Require(mathToggle.IsChecked != true && Immutable(), "returning to previous file starts OFF, no persistence/scope inheritance");
            AssertOff(returned);
            Console.WriteLine("Native Files inline math430 accepted: exact frozen literal formula/footnote split, physical local navigation and Copy, rendered/raw Find ranges, default OFF on hide/peer/return, mixed-link and stale-owner refusal, file bytes and draft unchanged.");

            MarkdownBody Open(string expectedPath, string text)
            {
                Button? row = null;
                Await(() => (row = tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: false } node &&
                    node.FullPath == expectedPath && ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand))) is not null,
                    "actual current local file tree exposes the exact file row");
                Press(row!);
                Await(() => workspace.ActiveInspectorFile?.FullPath == expectedPath && workspace.CanStartInspectorTextEdit &&
                    workspace.InspectorSelectableSource == text, "actual existing owned file route loads complete source");
                Press(panel.FindControl<Button>("EditInspectorText")!);
                Await(() => editor.IsEffectivelyVisible && editor.Text == text &&
                    eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled && eye.IsChecked != true,
                    "actual local editor exposes normal preview toggle");
                Press(eye);
                Await(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible &&
                    host.Child is MarkdownBody ready && ready.SourceText == text, "actual mounted local preview owns exact source");
                Pump(80);
                return (MarkdownBody)host.Child!;
            }
            MarkdownBody OptIn(MarkdownBody before)
            {
                Require(mathToggle.IsEffectivelyVisible && mathToggle.IsEffectivelyEnabled && mathToggle.IsChecked != true &&
                    ReferenceEquals(host.Child, before), "explicit opt-in belongs to exact mounted OFF preview");
                Press(mathToggle);
                Await(() => mathToggle.IsChecked == true && host.Child is MarkdownBody current &&
                    !ReferenceEquals(current, before) && current.SourceText == before.SourceText &&
                    !before.IsAttachedToVisualTree(), "actual opt-in rebuilds only the exact owner with new preview instance");
                return (MarkdownBody)host.Child!;
            }
            void BackToTree()
            {
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                Press(back);
                Await(() => tree.IsEffectivelyVisible && !workspace.IsInspectorTextEditing && !host.IsEffectivelyVisible &&
                    mathToggle.IsChecked != true, "actual Back closes preview and retires the temporary math owner");
            }
            void CopyPrice(FindTextBlock row)
            {
                row.BringIntoView();
                Await(() => row.IsEffectivelyVisible && row.Bounds.Height > 0, "actual rendered price row mounted for selection");
                Require(row.Focus() && row.IsFocused, "native rendered row accepts keyboard");
                row.SelectionStart = 0;
                row.SelectionEnd = row.TextLength;
                Require(row.CopyText() == price, "native inline selection mapping retains exact original source markers and dollar delimiters");
                clipboard.SetTextAsync("clipboard sentinel").GetAwaiter().GetResult();
                PressKey(Key.C, PhysicalKey.C, "c", mod);
                Await(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == price,
                    "actual platform Copy key writes exact selected raw price sentence");
                row.SelectionStart = row.SelectionEnd = 0;
            }
            void AssertOff(MarkdownBody body)
            {
                var row = PriceRow(body);
                var refs = References(body);
                var backs = BackButtons(body);
                Require(refs.Length == 2 && backs.Length == 2 && refs.Any(b => IsReference(b, "1")) &&
                    refs.Any(b => IsReference(b, "2")) && backs.Any(b => IsReturn(b, "1")) &&
                    backs.Any(b => IsReturn(b, "2")) && NoActiveLinks(body) &&
                    !Runs(row).Any(run => run.Text == formula && run.FontStyle == FontStyle.Italic),
                    "default inert local Markdown retains both existing ordinary footnote controls and no formula emphasis");
            }
            bool Immutable() => File.ReadAllBytes(path).SequenceEqual(utf8.GetBytes(source)) &&
                File.ReadAllBytes(peerPath).SequenceEqual(utf8.GetBytes(peerSource)) &&
                File.GetLastWriteTimeUtc(path) == stamp && File.GetLastWriteTimeUtc(peerPath) == peerStamp &&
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
                            window.InputHitTest(point) is Visual visual && (visual == target || target.IsVisualAncestorOf(visual)))
                            return point;
                return null;
            }
            void Press(Button button)
            {
                button.BringIntoView();
                Await(() => Hit(button) is not null, "actual measured native button owns physical pointer target");
                var point = Hit(button)!.Value;
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
            void PressKey(Key value, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(value, modifiers, physical, symbol);
                window.KeyRelease(value, modifiers, physical, symbol);
                Pump(80);
            }
        }
        finally
        {
            workspace.CloseOrchestration();
            window.Close();
        }

        static FindTextBlock PriceRow(MarkdownBody body) =>
            body.FindRows.Single(row => Words(row).Contains("Tickets cost ", StringComparison.Ordinal));
        static Run[] Runs(FindTextBlock row) => row.Inlines?.OfType<Run>().ToArray() ?? [];
        static string Words(FindTextBlock row) => row.Inlines is { Count: > 0 }
            ? string.Concat(Runs(row).Select(run => run.Text)) : row.Text ?? "";
        static Button[] References(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("file-markdown-footnote-ref")).ToArray();
        static Button[] BackButtons(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("file-markdown-footnote-back")).ToArray();
        static bool IsReference(Button button, string id) => AutomationProperties.GetName(button) ==
            (UiText.IsEnglish ? "Go to footnote " : "跳到脚注 ") + id;
        static bool IsReturn(Button button, string id) => AutomationProperties.GetName(button) ==
            (UiText.IsEnglish ? "Return to footnote reference " : "返回脚注引用 ") + id;
        static bool NoActiveLinks(MarkdownBody body) => !body.GetVisualDescendants().OfType<Button>()
            .Any(button => button.Classes.Contains("chatWebLink")) &&
            !body.GetVisualDescendants().OfType<InlineFileChip>().Any();
        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 180 && !ready(); tick++) Pump(25);
            Require(ready(), reason);
        }
    }
}
