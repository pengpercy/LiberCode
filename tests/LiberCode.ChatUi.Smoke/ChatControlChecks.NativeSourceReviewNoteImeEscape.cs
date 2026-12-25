using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSourceReviewNoteImeEscape()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated Linux native source review synthetic composition fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(checkout, "source.ts");
        const string source = "const first = 1;\nconst second = 2;\nconst third = 3;";
        const string composerDraft = "Independent original unsent conversation draft.";
        const string inlineNote = "保留未发送的行内评审备注";
        const string modalNote = "保留未复制的文件评审备注";
        const string clipboardSentinel = "Clipboard belongs to the isolated fixture.";
        File.WriteAllText(path, source);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:source-review-ime", checkout);
        var thread = store.CreateThread("source-review-ime", "Fixture", "Source review composition", Selection);
        store.WriteComposerDraft(thread.ThreadId, composerDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var copies = new List<string>();
        var panel = new RightPanelTabs
        {
            DataContext = vm,
            InspectorClipboardWriter = text => { copies.Add(text); return Task.FromResult(true); }
        };
        var window = new Window { Width = 840, Height = 690, DataContext = vm, Content = panel };
        Window? modal = null;
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync(clipboardSentinel).GetAwaiter().GetResult();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("source.ts", path, null, "", ""));
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible &&
                lines.IsEffectivelyVisible && title.IsEffectivelyVisible && title.Text == "source.ts" &&
                lines.GetVisualDescendants().OfType<FindTextBlock>().Any(row =>
                    row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: 2 } &&
                    row.Text == "const second = 2;"), "actual complete current source line and title mount");
            var owner = vm.ActiveInspectorFile!;
            var gutter = lines.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "SourceLineReviewGutter" && button.IsEffectivelyVisible &&
                button.DataContext is InspectorFileLine { Number: 2 });
            Require(gutter is not null, "actual source line two has its existing review gutter");
            ClickOwned(gutter!);
            TextBox? InlineEditor() => lines.GetVisualDescendants().OfType<TextBox>()
                .SingleOrDefault(input => input.Name == "SourceLineReviewEditor" && input.IsEffectivelyVisible);
            WaitFor(() => InlineEditor() is { IsFocused: true, Text.Length: 0 } &&
                vm.HasSourceLineReview && vm.SourceLineReviewLine == 2, "actual physical gutter opens exact focused line-two note");
            var inline = InlineEditor()!;
            window.KeyTextInput(inlineNote);
            WaitFor(() => InlineEditor() == inline && inline.IsFocused && inline.Text == inlineNote &&
                vm.SourceLineReviewText == inlineNote && Unchanged(), "actual physical text retains authored line-two note");
            Console.WriteLine("native source review note IME preflight: actual line-two gutter note, exact separate composer draft and clipboard sentinel");

            ComposeEscape(window, inline);
            var inlinePreserved = InlineEditor() == inline && inline.IsAttachedToVisualTree() && inline.IsFocused &&
                inline.Text == inlineNote && vm.HasSourceLineReview && vm.SourceLineReviewLine == 2 &&
                vm.SourceLineReviewText == inlineNote;
            var inlineLost = InlineEditor() is null && !inline.IsAttachedToVisualTree() &&
                !vm.HasSourceLineReview && vm.SourceLineReviewText == "";
            Require((inlinePreserved || inlineLost) && Unchanged(),
                "raw candidate Escape either preserved exact inline note or demonstrably canceled only that note");
            if (inlinePreserved)
            {
                PressEscape(window);
                WaitFor(() => InlineEditor() is null && !vm.HasSourceLineReview &&
                    vm.SourceLineReviewText == "" && gutter!.IsFocused, "ordinary Escape after synthetic preedit clears only current line note and restores its gutter");
            }
            Require(Unchanged(), "inline note transition does not change source, other draft or clipboard");

            modal = OpenFileReviewDialog();
            var note = Field(modal, "FileReviewNote");
            var first = Field(modal, "ReviewStartLine");
            var last = Field(modal, "ReviewEndLine");
            WaitFor(() => note.IsEffectivelyVisible && note.IsFocused && string.IsNullOrEmpty(note.Text),
                "actual owned title-review dialog has fresh note focus");
            modal.KeyTextInput(modalNote);
            WaitFor(() => note.IsFocused && note.Text == modalNote && first.Text == "1" && last.Text == "1" &&
                Unchanged(), "actual physical text authors separate file-review note and exact range");
            Console.WriteLine("native source review note IME preflight: actual Files title-menu owned review dialog note, current source and unchanged clipboard");

            ComposeEscape(modal, note);
            var modalPreserved = modal.IsVisible && note.IsFocused && note.IsEffectivelyVisible &&
                note.Text == modalNote && first.Text == "1" && last.Text == "1" &&
                ReferenceEquals(window.OwnedWindows.SingleOrDefault(child => child.IsVisible), modal);
            var modalLost = !modal.IsVisible && !window.OwnedWindows.Any(child => child.IsVisible);
            Require((modalPreserved || modalLost) && Unchanged(),
                "raw candidate Escape either preserved exact modal note/range or demonstrably closed only current dialog");
            if (modalPreserved)
            {
                PressEscape(modal);
                WaitFor(() => !modal.IsVisible && !window.OwnedWindows.Any(child => child.IsVisible),
                    "ordinary Escape after synthetic preedit clears only current review modal");
            }
            window.Activate();
            WaitFor(() => window.IsActive && Unchanged(), "original viewer still owns exact source after modal is canceled");
            var reopened = OpenFileReviewDialog();
            modal = reopened;
            var reopenedNote = Field(reopened, "FileReviewNote");
            WaitFor(() => reopened.IsVisible && reopenedNote.IsFocused &&
                string.IsNullOrEmpty(reopenedNote.Text) && !ReferenceEquals(note, reopenedNote),
                "fresh title-review dialog contains no prior canceled note");
            PressEscape(reopened);
            WaitFor(() => !reopened.IsVisible && Unchanged(), "ordinary Escape cancels fresh note without copying or sending");
            if (inlineLost && modalLost)
                throw new InvalidOperationException("native source review note IME red: raw candidate Escape discards both authored inline and title-dialog review notes");
            Require(inlinePreserved && modalPreserved && Unchanged(),
                "active synthetic preedit must not discard either actual authored source review note");
            Console.WriteLine("native source review note IME accepted: synthetic preedit raw Escape retains exact inline and title-dialog notes; ordinary Escape cancels only review and original source/session unchanged");

            bool Unchanged() => ReferenceEquals(vm.ActiveInspectorFile, owner) && vm.IsFileViewerVisible &&
                lines.IsEffectivelyVisible && File.ReadAllText(path) == source && copies.Count == 0 &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == clipboardSentinel &&
                observer.ReadComposerDraft(thread.ThreadId) == composerDraft &&
                observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } && observer.ReadComposerQueue().Count == 0;

            void ComposeEscape(Window host, TextBox input)
            {
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                Require(input.IsFocused && string.IsNullOrEmpty(presenter.PreeditText),
                    "actual focused note presenter starts without synthetic composition");
                presenter.PreeditText = "未确定";
                try
                {
                    Require(input.IsFocused && presenter.PreeditText == "未确定",
                        "actual focused TextPresenter owns synthetic preedit immediately before raw Escape");
                    PressEscape(host);
                }
                finally { presenter.PreeditText = ""; }
            }
            Window OpenFileReviewDialog()
            {
                Point? HitTitle()
                {
                    for (var x = 2; x < Math.Min(40, title.Bounds.Width); x += 2)
                    {
                        if (title.TranslatePoint(new Point(x, title.Bounds.Height / 2), window) is { } at &&
                            ReferenceEquals(window.InputHitTest(at), title)) return at;
                    }
                    return null;
                }
                WaitFor(() => HitTitle().HasValue, "actual painted current file title owns physical context click");
                var point = HitTitle()!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                WaitFor(() => title.ContextMenu?.IsOpen == true, "physical context click opens existing file menu");
                var action = title.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "CopyFileReview");
                Require(action.IsEffectivelyVisible && action.IsEffectivelyEnabled && action.Focus(),
                    "actual file review menu item accepts native keyboard focus");
                var menuHost = TopLevel.GetTopLevel(action)!;
                menuHost.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                menuHost.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => window.OwnedWindows.Count(child => child.IsVisible) == 1 && copies.Count == 0,
                    "actual selected review action opens exactly one owned modal without copying");
                return window.OwnedWindows.Single(child => child.IsVisible);
            }
            void ClickOwned(Button button)
            {
                button.BringIntoView();
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds is { Width: > 0, Height: > 0 } &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "actual source review gutter owns physical button click");
                Click(window, button);
            }
        }
        finally
        {
            if (modal is { IsVisible: true }) modal.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static TextBox Field(Window host, string name) => host.GetVisualDescendants().OfType<TextBox>()
            .Single(input => input.Name == name);
        static void PressEscape(Window host)
        {
            var owner = host.Owner as Window;
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            // Ordinary Escape (and the old failing candidate Escape) closes
            // the modal synchronously; deliver release to its live owner.
            var release = host.IsVisible ? host : owner;
            Require(release is { IsVisible: true }, "actual Escape key release still has a live top-level");
            release!.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(70);
        }
    }
}
