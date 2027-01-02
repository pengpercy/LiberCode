using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native-only regression in the existing read-only large Markdown Find
    // route. Related frozen RenderedMarkdownFind.logic.test.ts:13/:28 cover
    // navigation/virtualization, not IME itself. No T3 parity claim here.
    internal static void NativeLargeMarkdownSourceFindIme()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated Linux native large Markdown synthetic composition fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(checkout, "large.md");
        const string near = "**Needle** near";
        const string far = "**Needle** far";
        const string search = "**needle**";
        const string composition = "未确定";
        const string draft = "Independent unsent draft.";
        const string clipboardSentinel = "Clipboard belongs to the isolated fixture.";
        // The same established large Markdown fixture shape, with a far
        // hit beyond the ordinary preview's 1 MiB cap.
        var block = new string('x', 4120) + "\n\n" +
            string.Concat(Enumerable.Repeat("short line\n\n", 16));
        var original = string.Concat(Enumerable.Repeat(block, 30)) + near + "\n\n" +
            string.Concat(Enumerable.Repeat(block, 246)) + far + "\n\n" +
            string.Concat(Enumerable.Repeat(block, 19));
        File.WriteAllText(path, original);
        var authoredMTime = File.GetLastWriteTimeUtc(path);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        const string project = "large-markdown-find-ime";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Read-only source", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        vm.Settings.StopProviderBackgroundRefresh();
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var window = new MainWindow { Width = 1360, Height = 760, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync(clipboardSentinel).GetAwaiter().GetResult();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("large.md", path, null, "", ""));
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
            var rows = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
            var query = panel.FindControl<TextBox>("InspectorMarkdownSourceFind")!;
            var counter = panel.FindControl<TextBlock>("InspectorMarkdownSourceCount")!;
            var snippet = panel.FindControl<TextBlock>("InspectorMarkdownSourceSnippet")!;
            Await(() => toggle.IsEffectivelyVisible && !vm.CanStartInspectorTextEdit &&
                vm.ActiveInspectorFile?.FullPath == path, "actual ordinary truncated source offers read-only Markdown preview");
            var owner = vm.ActiveInspectorFile!;
            vm.IsRightPanelMaximized = true;
            Drive(400);
            var togglePoint = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window);
            Require(togglePoint is { } point && window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, toggle) || toggle.IsVisualAncestorOf(hit)),
                "actual mounted read-only Markdown toggle owns its measured physical hit");
            window.MouseMove(togglePoint!.Value);
            window.MouseDown(togglePoint.Value, MouseButton.Left);
            window.MouseUp(togglePoint.Value, MouseButton.Left);
            Await(() => rows.ItemsPanelRoot is VirtualizingStackPanel && rows.ItemCount > 100 &&
                viewport.IsEffectivelyVisible && viewport.Viewport.Width > 700,
                "wide virtualized read-only source has loaded through its existing route");
            var sections = (IReadOnlyList<ReadOnlyMarkdownPreview>)rows.ItemsSource!;
            var first = Enumerable.Range(0, sections.Count).Single(i => sections[i].Source.Contains(near, StringComparison.Ordinal));
            var last = Enumerable.Range(0, sections.Count).Single(i => sections[i].Source.Contains(far, StringComparison.Ordinal));
            Require(original.IndexOf(far, StringComparison.Ordinal) > 1024 * 1024 &&
                rows.ContainerFromIndex(last) is null && viewport.Focus(),
                "far exact source hit is unmounted before Find, preview viewport owns focus");
            var events = observer.GetEvents(thread.ThreadId).ToArray();

            OpenFind();
            // Ordinary keyboard behavior must already work, even on OLD.
            Step();
            Check(last, far, "2/2");
            Step(back: true);
            Check(first, near, "1/2");
            Escape();
            CheckClosed();
            OpenFind();
            Require(Unchanged(), "ordinary Find completes the exact preflight with no source, draft, clipboard or event mutation");
            Console.WriteLine("Native large Markdown Find IME preflight: actual read-only retained source, focused search field, two exact virtualized hits, ordinary Enter/Shift+Enter/Escape accepted; source unchanged.");

            // Both Enter variants are tested independently from the first hit.
            // OLD must actually navigate to the measured second hit to earn a
            // red marker; a setup/ownership failure is not that defect.
            var enterNavigated = ObserveStep(back: false);
            var shiftNavigated = ObserveStep(back: true);

            // Escape has no send or copy semantics. It either improperly
            // closes this exact active Find bar, or leaves it intact.
            Compose(Key.Escape, KeyModifiers.None, Escape);
            var escapeClosed = !query.IsEffectivelyVisible && !query.IsFocused &&
                string.IsNullOrEmpty(query.Text) && string.IsNullOrEmpty(snippet.Text) &&
                string.IsNullOrEmpty(counter.Text) && viewport.IsEffectivelyVisible;
            var escapePreserved = query.IsEffectivelyVisible && query.IsFocused &&
                query.Text == search && counter.Text == "1/2" &&
                snippet.Text?.Contains(near, StringComparison.Ordinal) == true && Visible(first);
            Require((escapeClosed || escapePreserved) && Unchanged(),
                "candidate Escape either closes only the exact Find or preserves the exact original query and hit");
            if (escapePreserved)
            {
                Escape();
                CheckClosed();
            }
            OpenFind();
            Step();
            Check(last, far, "2/2");
            Step(back: true);
            Check(first, near, "1/2");
            Escape();
            CheckClosed();
            Require(Unchanged(), "ordinary post-preedit keys continue to wrap and close without changing source, owner or storage");
            Console.WriteLine($"Native large Markdown Find IME measured: enterNavigated={enterNavigated}; shiftNavigated={shiftNavigated}; escapeClosed={escapeClosed}; source unchanged.");
            if (enterNavigated && shiftNavigated && escapeClosed)
                Console.WriteLine("Native large Markdown Find IME old outcome: both raw preedit Enter variants navigate the active result and raw preedit Escape closes the actual Find.");
            Require(!enterNavigated && !shiftNavigated && !escapeClosed,
                "Native large Markdown Find IME regression: raw composing Enter, Shift+Enter and Escape must leave the exact active search and hit intact");
            Console.WriteLine("Native large Markdown Find IME accepted: actual focused synthetic preedit defers Enter, Shift+Enter and Escape; ordinary post-preedit keys and source/owner/draft/clipboard unchanged.");

            bool Unchanged() => ReferenceEquals(vm.ActiveInspectorFile, owner) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.IsFileViewerVisible && !vm.IsInspectorTextEditing &&
                viewport.IsEffectivelyVisible && ReferenceEquals(rows.ItemsSource, sections) &&
                rows.GetRealizedContainers().Count() < 50 && !vm.IsThreadFindOpen &&
                File.GetLastWriteTimeUtc(path) == authoredMTime && File.ReadAllText(path) == original &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == clipboardSentinel &&
                observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                observer.GetEvents(thread.ThreadId).SequenceEqual(events) &&
                observer.ReadComposerQueue().Count == 0;

            bool Visible(int index) => rows.ContainerFromIndex(index) is { IsArrangeValid: true, IsEffectivelyVisible: true } section &&
                ReferenceEquals(section.DataContext, sections[index]) && section.Bounds.Height > 0 &&
                section.TranslatePoint(default, viewport) is { } origin &&
                origin.Y < viewport.Viewport.Height && origin.Y + section.Bounds.Height > 0;

            void Check(int index, string marker, string label)
            {
                Await(() => query.IsFocused && query.Text == search && counter.Text == label &&
                    snippet.Text?.Contains(marker, StringComparison.Ordinal) == true && Visible(index),
                    "actual focused query reveals the exact measured source hit " + label);
                Drive(360);
                Require(query.IsFocused && query.Text == search && counter.Text == label &&
                    snippet.Text?.Contains(marker, StringComparison.Ordinal) == true && Visible(index) && Unchanged(),
                    "exact hit remains visible and unchanged after layout " + label);
            }

            void CheckClosed()
            {
                Await(() => !query.IsEffectivelyVisible && !query.IsFocused &&
                    string.IsNullOrEmpty(query.Text) && string.IsNullOrEmpty(counter.Text) &&
                    string.IsNullOrEmpty(snippet.Text) && viewport.IsEffectivelyVisible,
                    "actual ordinary Escape closes Find only");
                Require(Unchanged(), "closing Find keeps current owner and storage");
            }

            void OpenFind()
            {
                Require(viewport.Focus(), "existing retained read-only viewport takes focus");
                Press(Key.F, PhysicalKey.F, "f", RawInputModifiers.Control);
                Require(query.IsFocused && query.IsEffectivelyVisible && !vm.IsThreadFindOpen,
                    "actual physical Mod+F focuses only this source Find");
                window.KeyTextInput(search);
                Check(first, near, "1/2");
            }

            bool ObserveStep(bool back)
            {
                Check(first, near, "1/2");
                Compose(Key.Enter, back ? KeyModifiers.Shift : KeyModifiers.None, () => Step(back));
                // The result label and actual visible section must agree.
                // Native headless timer callbacks are advanced by Drive.
                Await(() => counter.Text == "1/2" && Visible(first) ||
                    counter.Text == "2/2" && Visible(last),
                    "candidate Enter has an actual retained or navigated source hit");
                Drive(360);
                var navigated = counter.Text == "2/2";
                Check(navigated ? last : first, navigated ? far : near, navigated ? "2/2" : "1/2");
                // Reset only through ordinary physical navigation. The
                // first result starts both independent composition cases.
                if (navigated) Step(back: true);
                else
                {
                    Step(back);
                    Check(last, far, "2/2");
                    Step(back: !back);
                }
                Check(first, near, "1/2");
                return navigated;
            }

            void Compose(Key expectedKey, KeyModifiers expectedModifiers, Action physicalKey)
            {
                var presenter = query.GetVisualDescendants().OfType<TextPresenter>().Single();
                Require(query.IsFocused && query.Text == search && presenter.IsAttachedToVisualTree() &&
                    ReferenceEquals(TopLevel.GetTopLevel(presenter), window) &&
                    string.IsNullOrEmpty(presenter.PreeditText), "actual focused query owns an empty native preedit presenter");
                var observations = 0;
                var exactObservations = 0;
                void Observe(object? _, KeyEventArgs args)
                {
                    if (args.Key != expectedKey) return;
                    observations++;
                    if (args.KeyModifiers == expectedModifiers && query.IsFocused && query.Text == search &&
                        presenter.PreeditText == composition && args.Source is Visual source &&
                        (ReferenceEquals(query, source) || query.IsVisualAncestorOf(source)))
                        exactObservations++;
                }
                // Observation only, on the same actual query. The tunnel
                // reaches this owner before its existing bubble key handler.
                // It does not mark events handled or edit input/preedit.
                query.AddHandler(InputElement.KeyDownEvent, Observe, RoutingStrategies.Tunnel,
                    handledEventsToo: true);
                try
                {
                    presenter.PreeditText = composition;
                    Require(query.IsFocused && query.Text == search && presenter.PreeditText == composition &&
                        Unchanged(), "actual focused synthetic preedit present immediately before physical key");
                    physicalKey();
                    Require(observations == 1 && exactObservations == 1,
                        "exact physical key and modifier reached the focused composing query once");
                    Console.WriteLine($"Native large Markdown Find IME routed: key={expectedKey}; modifiers={expectedModifiers}; exact focused query preedit observed.");
                }
                finally
                {
                    query.RemoveHandler(InputElement.KeyDownEvent, Observe);
                    presenter.PreeditText = "";
                }
            }

            void Step(bool back = false) => Press(Key.Enter, PhysicalKey.Enter, "\r",
                back ? RawInputModifiers.Shift : RawInputModifiers.None);
            void Escape() => Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
        }
        finally
        {
            window.Close();
            vm.CloseOrchestration();
        }

        void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(85);
        }

        static void Await(Func<bool> ready, string reason)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(5)) Drive(45);
            Require(ready(), reason);
        }

        static void Drive(int milliseconds)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Pump(8);
                using var expiry = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                Avalonia.Threading.Dispatcher.UIThread.MainLoop(expiry.Token);
                Pump(8);
            } while (elapsed.ElapsedMilliseconds < milliseconds);
        }
    }
}
