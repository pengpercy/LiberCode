using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 apps/web/src/components/chat/composerSubmission.test.ts:
    // oversized correction; send-boundary veto; pending answer with provider-turn disabled.
    private static void T3UiComposerSubmission()
    {
        var engine = new InMemoryOrchestrationEngine();
        var fresh = engine.CreateThread("fixture", "Fixture", "Submit parity", Selection);
        var earlier = engine.AppendTurn(fresh.ThreadId, "Previous request", "Previous reply", Selection);
        var desktop = CreateT3UiWorkspace(engine, engine.GetThread(fresh.ThreadId)!);
        var language = desktop.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "General")
            .Cards.SelectMany(card => card.Rows).Single(row => row.Name == "语言");
        var previousLanguage = language.Value;
        language.Value = "English";
        var composer = new Composer { DataContext = desktop };
        var window = new Window { Width = 940, Height = 620, Content = composer };
        window.Show();
        try
        {
            Pump(100);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var primary = composer.FindControl<Button>("PrimarySendButton")!;
            var oversized = new string('x', ComposerSubmissionValidator.ProviderTurnLimit + 1);
            // Set the real editor while unfocused so preparation doesn't scan the entire string on every keypress.
            editor.Text = oversized;
            Pump(100);
            Click(window, primary);
            Require(editor.Text == oversized && desktop.ComposerText == oversized && desktop.AttachmentFeedback ==
                "Prompt is 1 character over the 120,000-character limit. Shorten or split it before sending." &&
                desktop.ActiveTurns.Count == 1 && !desktop.IsActiveThreadRunning, "oversized submission keeps the editable draft and sends nothing");

            var withinRawLimit = new string('x', ComposerSubmissionValidator.ProviderTurnLimit - 1);
            var cited = new TurnReplyReference(fresh.ThreadId, earlier.TurnId, "Previous reply");
            desktop.ReplyDraft = cited;
            editor.Text = withinRawLimit;
            Pump(100);
            Click(window, primary);
            Require(desktop.ComposerText == withinRawLimit && desktop.ReplyDraft == cited && desktop.AttachmentFeedback.Replace(",", "").Contains("120000", StringComparison.Ordinal) &&
                desktop.ActiveTurns.Count == 1, "composed provider payload exceeds the limit without consuming draft or quote");

            desktop.ReplyDraft = null;
            const string corrected = "Corrected prompt";
            editor.Text = corrected;
            Pump(100);
            Click(window, primary);
            Require(desktop.ActiveTurns.Count == 2 && desktop.ActiveTurns[^1].Record.UserMessage == corrected &&
                desktop.ComposerText == "" && desktop.AttachmentFeedback.Length == 0, "corrected prompt reaches the actual send path once");
            desktop.StopPreviewTurnCommand.Execute(desktop.ActiveComposerStopTarget);
            Pump(170);

            // The already-owned question must remain sendable when the ordinary provider turn is disabled.
            using var source = new CancellationTokenSource();
            var liveRuns = (Dictionary<string, CancellationTokenSource>)typeof(MainWindowViewModel)
                .GetField("_liveRuns", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(desktop)!;
            liveRuns[fresh.ThreadId] = source;
            desktop.ActiveThread = desktop.ActiveThread! with { Status = ThreadStatus.Running };
            desktop.ComposerText = "Keep the ordinary draft";
            var request = (ProviderUserQuestion)Activator.CreateInstance(typeof(ProviderUserQuestion),
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                ["t3-ui-question", new ProviderUserQuestionItem[] { new("one", "Fixture", "Choose", false, [new("one", "only")]) }], null)!;
            var show = typeof(MainWindowViewModel).GetMethod("ShowProviderQuestion", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Require((bool)show.Invoke(desktop, [fresh.ThreadId, source, request])!, "fixture provider owns the in-flight question");
            Pump(110);
            var panel = composer.GetVisualDescendants().OfType<ComposerProviderQuestionPanel>().Single(view => view.IsEffectivelyVisible);
            var model = (ComposerProviderQuestion)panel.DataContext!;
            Require(!composer.FindControl<Button>("FollowUpSendButton")!.IsEnabled && request.IsPending,
                "regular provider-turn sends are blocked while question owns the route");
            var option = panel.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.DataContext, model.Choices[0]) && button.IsEffectivelyVisible);
            Click(window, option);
            var submit = panel.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, model.SubmitCommand) && button.IsEffectivelyVisible);
            Click(window, submit);
            Require(!request.IsPending && desktop.ComposerText == "Keep the ordinary draft",
                "answer submits on its separate live route without consuming the blocked provider draft");
            liveRuns.Remove(fresh.ThreadId);
        }
        finally { window.Close(); language.Value = previousLanguage; }
        Console.WriteLine("T3 composer submission: raw limit, composed limit, corrected send, separate eligible pending answer.");
        T3NativeComposerContextReferences();
        T3NativeAssistantCitation();
        T3NativeComposerContextLegacy();
    }

    private static MainWindowViewModel CreateT3UiWorkspace(InMemoryOrchestrationEngine engine, ThreadRecord thread)
    {
        var desktop = new MainWindowViewModel(engine, staticPreview: true);
        ModelDescriptor[] models =
        [
            new(Selection.ModelId, "Original model", Selection.Driver, ["default", "high"], "default"),
            new("target-model", "Target model", Selection.Driver, ["default"], "default")
        ];
        ProviderInstanceInfo[] catalog = [new(Selection.InstanceId, Selection.Driver, "Offline fixture", "", true, true, models)];
        // Supply provider inventory at the app boundary, not a replacement command or transport.
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(desktop, catalog);
        desktop.ActiveThread = null;
        desktop.ActiveThread = thread;
        Require(desktop.SelectedModel?.Id == Selection.ModelId, "test starts with an available offline fixture model");
        return desktop;
    }

    // T3 15a3ce8 apps/web/src/components/chat/ProviderModelPicker.composition.browser.test.tsx:
    // "keeps composition keys out of model selection and dismissal".
    private static void T3UiModelPickerComposition()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Model parity", Selection);
        var desktop = CreateT3UiWorkspace(engine, thread);
        var window = new MainWindow { DataContext = desktop, Width = 1120, Height = 740 };
        window.Show();
        try
        {
            Pump(130);
            var composer = window.GetVisualDescendants().OfType<Composer>().Single();
            var trigger = composer.FindControl<Button>("ModelPickerButton")!;
            Click(window, trigger);
            var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
            var search = picker.FindControl<TextBox>("ModelSearchField")!;
            var original = desktop.SelectedModel!.Id;
            desktop.SelectEffortCommand.Execute(desktop.PickerEfforts.Single(option => option.Value == "high"));
            Require(desktop.SelectedEffort == "high", "native picker stores the explicit fixture effort");
            if (!desktop.IsModelPickerOpen) Click(window, trigger);
            search.Text = original;
            Pump(110);
            Press(Key.Enter);
            Require(!desktop.IsModelPickerOpen && desktop.SelectedModel?.Id == original && desktop.SelectedEffort == "high",
                "reselecting the same model in the real picker preserves explicit effort");
            Click(window, trigger);
            var target = desktop.SelectedProvider!.Models.First(model => model.Id != original);
            search.Text = target.Id;
            Pump(110);
            Require(search.IsEffectivelyVisible && search.IsFocused && desktop.PickerModels.Any(row => row.Model.Id == target.Id),
                "filter shows target while its search has input focus");
            var presenter = search.GetVisualDescendants().OfType<TextPresenter>().Single();
            foreach (var key in new[] { Key.Enter, Key.Escape })
            {
                presenter.PreeditText = "未上屏";
                Press(key);
                Require(desktop.IsModelPickerOpen && desktop.SelectedModel?.Id == original && search.IsEffectivelyVisible,
                    "IME composition neither selects nor dismisses the real picker");
            }
            presenter.PreeditText = "";
            Press(Key.ImeProcessed);
            Require(desktop.IsModelPickerOpen && desktop.SelectedModel?.Id == original, "platform IME sentinel is not a model command");
            Press(Key.Enter);
            Require(!desktop.IsModelPickerOpen && desktop.SelectedModel?.Id == target.Id && desktop.SelectedEffort == target.DefaultEffort,
                "normal Enter commits and closes without copying the previous model effort");
            Click(window, trigger);
            Require(desktop.IsModelPickerOpen, "picker can reopen after commit");
            Press(Key.Escape);
            Require(!desktop.IsModelPickerOpen, "normal Escape dismisses");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 model picker: active preedit/IME sentinel ignored, plain Enter commits, plain Escape dismisses.");

        void Press(Key key)
        {
            window.KeyPress(key, RawInputModifiers.None, default, null);
            window.KeyRelease(key, RawInputModifiers.None, default, null);
            Pump(110);
        }
    }
}
