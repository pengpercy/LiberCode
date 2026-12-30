using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCitationCommentMidText()
    {
        // Frozen 87957570145108d7: the native note is a text block, not a browser rich chip.
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string project = "native-mid-text-citation";
        const string original = "See world";
        const string peerDraft = "Unrelated conversation draft";
        const string answer = "left quote one; other quote two; left quote two";
        const string note = "note";
        const int insertion = 3;
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("client.composer.sendShortcut", "enter");
        store.WriteSetting("project.location:" + project, directory.Root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Middle citation", Selection);
        var foreign = store.CreateThread(project, "Fixture", "Other conversation", Selection);
        var source = store.AppendTurn(thread.ThreadId, "Source question", answer, Selection);
        store.WriteComposerDraft(thread.ThreadId, original);
        store.WriteComposerDraft(foreign.ThreadId, peerDraft);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId), IsRightPanelOpen = false, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1180, Height = 790, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var noteInput = composer.FindControl<TextBox>("CitationCommentInput")!;
            MarkdownBody? Body() => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.IsEffectivelyVisible && body.SourceText == answer && body.Turn?.Record.TurnId == source.TurnId);
            WaitFor(() => window.IsActive && input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                input.Text == original && Body() is not null, "actual owned composer mounts with the ordinary draft and exact saved assistant source");
            var sourceBlock = Body()!.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(input.IsFocused || input.Focus(), "the real ordinary editor receives native caret movement before selecting quote text");
            Press(Key.Home, PhysicalKey.Home);
            for (var index = 0; index < insertion; index++) Press(Key.Right, PhysicalKey.ArrowRight);
            Require(input.CaretIndex == insertion && input.SelectionStart == insertion && input.SelectionEnd == insertion &&
                observer.ReadComposerDraft(thread.ThreadId) == original,
                "actual arrow keys put an empty caret immediately before the original space and world");

            var from = At(38);
            var to = At(43);
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => sourceBlock.IsFocused && sourceBlock.SelectionStart == 38 && sourceBlock.SelectedText == "quote",
                "a physical assistant text selection owns the exact local range, not the whole reply");
            var firstMenu = OpenQuoteMenu();
            var copy = firstMenu.Items.OfType<MenuItem>().Single(item => item.Name == "CopyAssistantQuote");
            ActivateItem(copy);
            var copyTask = window.Clipboard!.TryGetTextAsync();
            WaitFor(() => copyTask.IsCompletedSuccessfully, "actual assistant quote menu produces its local native marker");
            var marker = copyTask.Result ?? "";
            Require(AssistantQuoteLink.Parse(marker) is { } reference &&
                reference.ThreadId == thread.ThreadId && reference.MessageId == source.TurnId &&
                reference.Selector.Text == "quote" && observer.ReadComposerDraft(thread.ThreadId) == original,
                "the real marker points to the same durable turn and the ordinary prefix/suffix still were not changed");
            var secondMenu = OpenQuoteMenu();
            ActivateItem(secondMenu.Items.OfType<MenuItem>().Single(item => item.Name == "CommentOnAssistantQuote"));
            WaitFor(() => noteInput.IsEffectivelyVisible && noteInput.IsFocused && vm.IsCitationCommentOpen,
                "the actual selection menu opens the independent native note editor and gives it focus");
            window.KeyTextInput(note);
            WaitFor(() => noteInput.Text == note && observer.ReadComposerDraft(thread.ThreadId) == original,
                "the exact annotation is typed but does not alter the ordinary draft before Enter");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => !vm.IsCitationCommentOpen && !noteInput.IsEffectivelyVisible &&
                observer.ReadComposerDraft(thread.ThreadId) is { } saved && saved.Contains(marker, StringComparison.Ordinal) &&
                saved.Contains(note, StringComparison.Ordinal), "plain Enter saves an actual guarded citation note to the existing conversation");
            Console.WriteLine("Native mid-text citation preflight: physical middle caret, exact owned quote, real note and Enter commit.");

            var savedPrefix = "See\n\n" + marker + "\nnote\n\n";
            var focusedAtInsertion = input.IsFocused && input.CaretIndex == savedPrefix.Length &&
                input.SelectionStart == savedPrefix.Length && input.SelectionEnd == savedPrefix.Length;
            var beforeX = input.Text;
            if (focusedAtInsertion)
            {
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(60);
            }
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            if (focusedAtInsertion)
                Require(input.Text == beforeX && observer.GetThread(thread.ThreadId)!.Turns.Count == 1 &&
                    observer.ReadComposerQueue().Count == 0, "holding the saving Enter does not type a newline or start another turn");
            window.KeyPress(Key.X, RawInputModifiers.None, PhysicalKey.X, "x");
            window.KeyTextInput("x");
            window.KeyRelease(Key.X, RawInputModifiers.None, PhysicalKey.X, "x");
            var expected = savedPrefix + "x world";
            Require(focusedAtInsertion && beforeX == savedPrefix + " world" && input.IsFocused &&
                input.Text == expected && vm.ComposerText == expected &&
                input.CaretIndex == savedPrefix.Length + 1 && input.SelectionStart == savedPrefix.Length + 1 &&
                input.SelectionEnd == savedPrefix.Length + 1 && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "physical x immediately updates the exact mounted editor and current draft owner at the insertion caret");
            // The real autosave uses DispatcherTimer (400 ms), not the headless
            // render clock. Run the actual dispatcher loop while awaiting the
            // exact durable ordinary edit; do not invoke the private flush.
            var autosaveWait = System.Diagnostics.Stopwatch.StartNew();
            while (autosaveWait.Elapsed < TimeSpan.FromSeconds(3) &&
                observer.ReadComposerDraft(thread.ThreadId) != expected)
            {
                using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                Dispatcher.UIThread.MainLoop(slice.Token);
                Pump(10);
            }
            Require(focusedAtInsertion && beforeX == savedPrefix + " world" && input.IsFocused &&
                input.Text == expected && vm.ComposerText == expected && observer.ReadComposerDraft(thread.ThreadId) == expected,
                "W1183 red: real Enter and the following x must preserve the original whole suffix at the citation insertion caret");
            Require(observer.GetThread(thread.ThreadId)!.Turns.Count == 1 &&
                observer.GetThread(thread.ThreadId)!.Turns.Single().AssistantMarkdown == answer &&
                observer.ReadComposerDraft(foreign.ThreadId) == peerDraft && observer.ReadComposerQueue().Count == 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId,
                "the mounted editing sequence sends nothing, leaves the source and foreign draft intact and does not change ownership");
            Console.WriteLine("Native mid-text citation accepted: exact refocus, whole original suffix, and durable literal draft.");

            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(30);
            }

            Point At(int offset)
            {
                var caret = sourceBlock.TextLayout.HitTestTextPosition(offset);
                return sourceBlock.TranslatePoint(new Point(sourceBlock.Padding.Left + caret.Left + .5,
                    sourceBlock.Padding.Top + caret.Center.Y), window)
                    ?? throw new InvalidOperationException("The native assistant quote has no physical glyph position.");
            }

            ContextMenu OpenQuoteMenu()
            {
                var at = At(39);
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Right);
                window.MouseUp(at, MouseButton.Right);
                WaitFor(() => window.OpenedPopups.Any(popup => popup.Child is ContextMenu { IsOpen: true }),
                    "actual right click opens the application-owned quote menu");
                return window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(menu => menu.IsOpen);
            }

            static void ActivateItem(MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Missing mounted quote menu root.");
                var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("Missing mounted quote menu item position.");
                popup.MouseMove(point);
                popup.MouseDown(point, MouseButton.Left);
                popup.MouseUp(point, MouseButton.Left);
                Pump(150);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
