using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 ComposerPendingUserInputPanel.browser.test.tsx:152.
    private static void TimelineQuestionShortcut()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("question-digit", "Inert fixture", "Timeline question", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var owner = new CancellationTokenSource();
        var runs = (Dictionary<string, CancellationTokenSource>)typeof(MainWindowViewModel)
            .GetField("_liveRuns", hidden)!.GetValue(vm)!;
        runs[thread.ThreadId] = owner;
        var providerCtor = typeof(ProviderUserQuestion).GetConstructors(hidden).Single();
        var request = (ProviderUserQuestion)providerCtor.Invoke(["timeline-shortcut-fixture", new ProviderUserQuestionItem[]
        {
            new("question", "Fixture question", "How should the implementation proceed?", false,
                [new("Incremental", "Use a small first step")])
        }]);
        var show = typeof(MainWindowViewModel).GetMethod("ShowProviderQuestion", hidden)!;
        Require(show.Invoke(vm, [thread.ThreadId, owner, request]) is true, "an owned question was shown in the real composer");
        var question = vm.ProviderQuestion!;
        var window = new MainWindow { Width = 960, Height = 700, DataContext = vm };
        window.Show();
        try
        {
            Pump(280);
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var disclosure = composer.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "QuestionDisclosureButton");

            ClickTimeline();
            Press(Key.D1, PhysicalKey.Digit1, "1");
            Require(question.Choices.Single().IsSelected && request.IsPending && vm.ComposerText.Length == 0,
                "Typing an active option number on the real timeline selects once before typing into the main draft.");
            Require(!input.IsFocused && scroll.IsFocused, "the consumed choice digit does not move focus into the composer");
            Press(Key.D2, PhysicalKey.Digit2, "2");
            Press(Key.A, PhysicalKey.A, "a");
            Require(input.IsFocused && vm.ComposerText == "2a" && question.Choices.Single().IsSelected,
                "unassigned option digits and ordinary text transfer into the main draft in order");

            Click(window, disclosure);
            Require(question.IsCollapsed, "the real disclosure control hides the active choice");
            ClickTimeline();
            Press(Key.D1, PhysicalKey.Digit1, "1");
            Require(vm.ComposerText == "2a1" && question.Choices.Single().IsSelected && request.IsPending,
                "with the question hidden the same digit goes only into the ordinary draft");
            Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "these shortcuts neither answer the request nor send the ordinary draft");

            var clear = typeof(MainWindowViewModel).GetMethod("ClearProviderQuestion", hidden)!;
            Require(clear.Invoke(vm, [thread.ThreadId, null]) is true, "the previous question is retired");
            request = (ProviderUserQuestion)providerCtor.Invoke(["unselected-shortcut-fixture", request.Questions]);
            Require(show.Invoke(vm, [thread.ThreadId, owner, request]) is true,
                "a separate unanswered question is owned by the same live fixture");
            question = vm.ProviderQuestion!;
            Pump(80);
            Require(!question.IsCollapsed && !question.Choices.Single().IsSelected,
                "the expanded guard fixture begins with no selected option");

            ClickTimeline();
            window.KeyPress(Key.D1, RawInputModifiers.Control, PhysicalKey.Digit1, "1");
            window.KeyRelease(Key.D1, RawInputModifiers.Control, PhysicalKey.Digit1, "1");
            Pump(80);
            Require(scroll.IsFocused && vm.ComposerText == "2a1" && !question.Choices.Single().IsSelected,
                "a modified digit cannot choose an unanswered option or move the timeline focus");

            window.KeyPress(Key.ImeProcessed, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            window.KeyRelease(Key.ImeProcessed, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            Pump(80);
            Require(scroll.IsFocused && vm.ComposerText == "2a1" && !question.Choices.Single().IsSelected,
                "an IME-processed digit cannot choose an unanswered option or move the timeline focus");

            vm.OpenThreadFindCommand.Execute(null);
            Pump(140);
            var search = timeline.FindControl<TextBox>("ThreadFindField")!;
            Require(search.Focus(), "the actual thread search input is focusable");
            Press(Key.D1, PhysicalKey.Digit1, "1");
            Require(search.IsFocused && search.Text == "1" && vm.ComposerText == "2a1" &&
                !question.Choices.Single().IsSelected && request.IsPending,
                "a focused thread search field receives its digit without the question shortcut stealing it");

            void ClickTimeline()
            {
                // The right-hand padding is in the scroll viewport, not on
                // selectable message text, links, scrollbar, or an editor.
                var point = scroll.TranslatePoint(new Point(scroll.Bounds.Width - 18, 38), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(80);
            }

            void Press(Key key, PhysicalKey physical, string text)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, text);
                window.KeyTextInput(text);
                window.KeyRelease(key, RawInputModifiers.None, physical, text);
                Pump(80);
            }
        }
        finally
        {
            runs.Remove(thread.ThreadId);
            request.TryCancel();
            window.Close();
        }
    }
}
