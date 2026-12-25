using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInlineReviewInputSendIsolation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated Linux native source review input fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(checkout, "source.ts");
        const string source = "const first = 1;\nconst second = 2;\nconst third = 3;";
        const string mainDraft = "Original unsent main conversation draft.";
        const string note = "Review the actual source line two.";
        const string second = "Keep the review separate.";
        const string sentinel = "Original isolated clipboard.";
        File.WriteAllText(path, source);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:inline-review-send-isolation", checkout);
        var thread = store.CreateThread("inline-review-send-isolation", "Fixture", "Inline review input isolation", Selection);
        store.WriteComposerDraft(thread.ThreadId, mainDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var attempts = new List<(string? Owner, string Text, string? Action)>();
        var capture = new AsyncRelayCommand<string?>(action =>
        {
            // The actual send command is inert before any control binds.
            // This records the route only: no provider, write or submission.
            attempts.Add((vm.ActiveThread?.ThreadId, vm.ComposerText, action));
            return Task.CompletedTask;
        });
        var original = vm.SendPromptCommand;
        typeof(MainWindowViewModel).GetFields(hidden).Single(field => ReferenceEquals(field.GetValue(vm), original))
            .SetValue(vm, capture);
        Require(ReferenceEquals(vm.SendPromptCommand, capture), "the actual generated main command is inert before mounting");
        var chat = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Chat");
        chat.Cards.SelectMany(card => card.Rows).Single(row => row.Name == "发送消息").Value = "⌘Enter";
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var main = composer.FindControl<TextBox>("MessageInput")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var copies = new List<string>();
            panel.InspectorClipboardWriter = text => { copies.Add(text); return Task.FromResult(true); };
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            WaitFor(() => main.IsEffectivelyVisible && main.Text == mainDraft && vm.ComposerText == mainDraft &&
                ReferenceEquals(send.Command, capture) && window.IsActive,
                "actual main composer binds the inert command and exact independent persisted draft");
            vm.SelectInspectorTabCommand.Execute("Files");
            Button? TreeFile() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode { Name: "source.ts" });
            WaitFor(() => TreeFile() is { IsEffectivelyEnabled: true }, "actual Files tree mounts real owned local source");
            ClickOwned(TreeFile()!);
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible &&
                lines.IsEffectivelyVisible && lines.GetVisualDescendants().OfType<FindTextBlock>().Any(row =>
                    row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: 2 } &&
                    row.Text == "const second = 2;"), "actual selected local source mounts exact numbered line two");
            var owner = vm.ActiveInspectorFile!;
            var gutter = lines.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Name == "SourceLineReviewGutter" && button.IsEffectivelyVisible &&
                button.DataContext is InspectorFileLine { Number: 2 });
            ClickOwned(gutter);
            TextBox? NoteInput() => lines.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(input =>
                input.Name == "SourceLineReviewEditor" && input.IsEffectivelyVisible);
            WaitFor(() => NoteInput() is { IsFocused: true, Text.Length: 0 } &&
                vm.HasSourceLineReview && vm.SourceLineReviewLine == 2, "physical gutter opens exact focused dynamic inline note");
            var input = NoteInput()!;
            window.KeyTextInput(note);
            WaitFor(() => NoteInput() == input && Focused(input) && input.Text == note && vm.SourceLineReviewText == note,
                "real keyboard input authors only the current line-two review");
            Require(input.GetVisualParent() is StackPanel body && body.Children.Contains(input) &&
                input.GetVisualAncestors().OfType<ContentControl>().FirstOrDefault(host => host.Name == "SourceLineReviewHost")
                    is { DataContext: InspectorFileLine { Number: 2 } row } host &&
                ReferenceEquals(host.Content, body) && ReferenceEquals(host.DataContext, row) &&
                lines.IsVisualAncestorOf(host) && Unchanged() && attempts.Count == 0,
                "the actual mounted dynamic review editor belongs to exact line two with unrelated main draft and zero capture");
            var caret = input.CaretIndex;
            var selection = (input.SelectionStart, input.SelectionEnd);
            Console.WriteLine("native inline review input send isolation preflight: physical owned line-two note, actual focus and separate original main draft with inert command");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            var wrong = attempts.Count == 1 && attempts[0] == (thread.ThreadId, mainDraft, null);
            Require(wrong || attempts.Count == 0, "raw Mod+Enter either made one exact unrelated main command capture or was isolated");
            Require(NoteInput() == input && Focused(input) && input.Text == note && vm.SourceLineReviewText == note &&
                vm.HasSourceLineReview && vm.SourceLineReviewLine == 2 && input.CaretIndex == caret &&
                (input.SelectionStart, input.SelectionEnd) == selection && Unchanged(),
                "raw Mod+Enter never submits or copies review, inserts phantom newline, changes source, or loses note ownership");

            var beforeLocal = attempts.Count;
            // Normal editor newline still belongs to the note, not chat.
            input.CaretIndex = input.SelectionStart = input.SelectionEnd = input.Text!.Length;
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None, "\r");
            window.KeyTextInput(second);
            WaitFor(() => Focused(input) && input.Text!.Replace("\r\n", "\n", StringComparison.Ordinal) == note + "\n" + second &&
                vm.SourceLineReviewText == input.Text && attempts.Count == beforeLocal && Unchanged(),
                "ordinary local Enter and physical text remain in exact current inline review note");
            Press(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            WaitFor(() => NoteInput() is null && !vm.HasSourceLineReview && vm.SourceLineReviewText == "" &&
                gutter.IsFocused && attempts.Count == beforeLocal && Unchanged(),
                "ordinary Escape cancels only the current inline review and returns to its own gutter");
            ClickOwned(gutter);
            WaitFor(() => NoteInput() is { IsFocused: true, Text.Length: 0 } fresh && !ReferenceEquals(fresh, input),
                "fresh same-line note has no prior canceled review or captured main text");
            Press(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            WaitFor(() => !vm.HasSourceLineReview && Unchanged(), "fresh review cancels without copy or mutation");

            var beforeMain = attempts.Count;
            ClickOwned(main);
            WaitFor(() => Focused(main) && main.Text == mainDraft, "physical focus returns to exact main composer");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Require(attempts.Count == beforeMain + 1 && attempts[^1] == (thread.ThreadId, mainDraft, null) && Unchanged(),
                "actual main composer keeps its ordinary Mod+Enter route exactly once to inert command");
            if (wrong && attempts.Count == 2)
                throw new InvalidOperationException("native inline review input send isolation red: physical local review Mod+Enter invokes exact unrelated main draft command");
            Require(!wrong && attempts.Count == 1 && Unchanged(),
                "only actual main composer, never current inline review note, invokes the main command");
            Console.WriteLine("native inline review input send isolation accepted: physical local note Mod+Enter isolated, ordinary local newline and cancel plus exact main route preserved");

            bool Focused(TextBox input) => input.IsFocused && input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), input);
            bool Unchanged() => ReferenceEquals(vm.ActiveInspectorFile, owner) && vm.IsFileViewerVisible &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == mainDraft && main.Text == mainDraft &&
                observer.ReadComposerDraft(thread.ThreadId) == mainDraft && observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                observer.ReadComposerQueue().Count == 0 && File.ReadAllText(path) == source && copies.Count == 0 &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && !vm.IsThreadFindOpen;
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers, string? symbol = null)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(70);
            }
            void ClickOwned(Control control)
            {
                control.BringIntoView();
                Point? Hit()
                {
                    if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || !control.IsArrangeValid ||
                        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window) is not { } point ||
                        window.InputHitTest(point) is not Visual hit ||
                        !(ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit))) return null;
                    return point;
                }
                WaitFor(() => Hit().HasValue, "actual mounted control owns physical pointer target");
                var point = Hit()!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(70);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
