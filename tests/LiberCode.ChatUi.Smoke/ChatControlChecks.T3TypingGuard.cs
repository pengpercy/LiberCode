using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
    // T3 15a3ce8 composerTypingGuard.test.ts:12–31 and useComposerTypingGuard.ts:32–49.
    private static void T3NativeTypingGuard()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Pending during typing", Selection);
        var desktop = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = desktop };
        var elsewhere = new Button { Content = "Another focus target" };
        var window = new Window
        {
            Width = 860, Height = 600,
            Content = new StackPanel { Children = { elsewhere, composer } }
        };
        window.Show();
        try
        {
            Pump(130);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var approvalSurface = composer.FindControl<Panel>("ProviderActionSurface")!;
            var questionSurface = composer.FindControl<Panel>("ProviderQuestionSurface")!;
            var alreadySeen = new PendingPreviewAction(true);
            Require(input.Focus(), "real composer editor has keyboard focus");
            window.KeyTextInput("native draft");
            Pump(80);
            Require(input.Text == "native draft", "headless native text input edits the real composer");
            desktop.PendingAction = alreadySeen;
            Pump(80);
            Require(!approvalSurface.IsEffectivelyVisible && desktop.HasPendingPreviewAction && !alreadySeen.DecisionSubmitted,
                "new approval is withheld without resolving it or changing provider ownership");
            Pump(1560);
            Require(approvalSurface.IsEffectivelyVisible && !alreadySeen.DecisionSubmitted, "real idle deadline reveals the exact pending approval");

            window.KeyTextInput(" edit");
            desktop.PendingAction = null;
            desktop.PendingAction = alreadySeen;
            Pump(80);
            Require(approvalSurface.IsEffectivelyVisible, "the same approval remains visible after disappearing and returning during a fresh edit");
            desktop.PendingAction = new PendingPreviewAction(true);
            Pump(60);
            Require(!approvalSurface.IsEffectivelyVisible && elsewhere.Focus(), "a distinct approval is deferred and focus can leave the editor");
            Pump(85);
            Require(approvalSurface.IsEffectivelyVisible, "blur reveals pending approval before idle");
            desktop.PendingAction = null;

            Require(input.Focus(), "composer can restore focus for IME fixture");
            var before = input.Text;
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            presenter.PreeditText = "未上屏";
            Pump(80);
            var requestCtor = typeof(ProviderUserQuestion).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
            var request = (ProviderUserQuestion)requestCtor.Invoke(["fixture",
                (IReadOnlyList<ProviderUserQuestionItem>)[new("one", "Fixture", "Question", true, [new("Yes", "")])]]);
            var modelCtor = typeof(ComposerProviderQuestion).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
            desktop.ProviderQuestion = (ComposerProviderQuestion)modelCtor.Invoke([request, (Func<bool>)(() => true)]);
            Pump(65);
            Require(!questionSurface.IsEffectivelyVisible && desktop.HasProviderQuestion && request.IsPending && input.Text == before,
                "uncommitted native preedit holds a new question without mutating the draft or submitting an answer");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(65);
            Require(!questionSurface.IsEffectivelyVisible && request.IsPending && input.Text == before,
                "candidate Enter is not a send/answer or prompt reveal");
            presenter.PreeditText = "";
            Pump(1560);
            Require(questionSurface.IsEffectivelyVisible && request.IsPending,
                "idle reveals the same unanswered provider question after composition");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 composer typing guard: actual native draft/preedit hold, idle and blur release, same request stays visible.");
    }
}
