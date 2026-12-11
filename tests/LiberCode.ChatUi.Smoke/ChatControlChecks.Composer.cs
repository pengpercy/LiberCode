using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ComposerSend()
    {
        ComposerQueueRace();
        NativePlainSendWhileStopping();
        RestartNativeWorkFollowsExactProvider();
        TimelineQuestionShortcut();
        T3NativeQueuedComposerEdit();
        T3NativeTypingGuard();
        T3NativeLiteralComposerInput();
        T3ComposerWorkspaceFileLinks();
        T3NativeComposerInlineSkills();
        var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Send row fixture", model);
        var desktop = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = desktop };
        var window = new Window { Width = 930, Height = 560, Content = composer };
        window.Show();
        Pump(125);
        try
        {
            var primary = composer.FindControl<Button>("PrimarySendButton")!;
            var followUp = composer.FindControl<Button>("FollowUpSendButton")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var primaryPresenter = primary.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var icon = (SymbolIcon)primary.Content!;
            var disabledFill = BrushColor(primaryPresenter.Background);
            var disabledIcon = BrushColor(icon.Stroke);
            Require(!primary.IsEnabled && primary.IsEffectivelyVisible && !followUp.IsEffectivelyVisible,
                "empty idle draft has a neutral disabled primary circle");
            desktop.ComposerText = " \t";
            Pump(125);
            Require(!primary.IsEnabled, "whitespace is not sendable");
            desktop.ComposerText = "Send contents";
            Pump(125);
            var sendFill = BrushColor(primaryPresenter.Background);
            Require(primary.IsEnabled && sendFill != disabledFill && BrushColor(icon.Stroke) != disabledIcon,
                "actual compiled binding enables text drafts and brightens fill and glyph");
            var point = Center(primary, window);
            window.MouseMove(point);
            Pump(125);
            Require(primary.IsPointerOver && BrushColor(primaryPresenter.Background) == sendFill && primaryPresenter.Opacity is > 0.9 and < 0.95,
                "hover uses the send color with a light highlight");
            window.MouseDown(point, MouseButton.Left);
            Pump(125);
            Require(primaryPresenter.Opacity is > 0.8 and < 0.86, "pressed style wins while pointer is over");
            desktop.ComposerText = "";
            Pump(125);
            Require(!primary.IsEnabled && BrushColor(primaryPresenter.Background) == disabledFill &&
                BrushColor(icon.Stroke) == disabledIcon && primaryPresenter.Opacity == 1,
                "disabling under a press clears the pressed presentation");
            window.MouseUp(point, MouseButton.Left);
            Pump(125);
            Require(desktop.ComposerText == "" && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "releasing the disabled button never sends");

            var fixtureFile = Task.Run(async () =>
            {
                using var data = new MemoryStream("fixture attachment"u8.ToArray());
                return await ComposerAttachment.ReadAsync("offline fixture.txt", data);
            }).GetAwaiter().GetResult();
            desktop.Attachments.Add(fixtureFile);
            Pump(125);
            Require(primary.IsEnabled, "attachment-only draft enables the send row without fabricated text");
            desktop.Attachments.Remove(fixtureFile);
            Pump(125);
            Require(!primary.IsEnabled, "removing last attachment restores disabled appearance");
            using var sourceRun = new CancellationTokenSource();
            var runs = (Dictionary<string, CancellationTokenSource>)typeof(MainWindowViewModel)
                .GetField("_liveRuns", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(desktop)!;
            runs[thread.ThreadId] = sourceRun;
            desktop.ActiveThread = thread with { Status = ThreadStatus.Running };
            Pump(125);
            Require(followUp.IsEffectivelyVisible && !followUp.IsEnabled, "visible follow-up does not accept an empty draft");
            desktop.ComposerText = "Keep this separate draft";
            Pump(125);
            Require(followUp.IsEnabled, "follow-up enables when the active run owns the route and draft has content");
            var request = (ProviderUserQuestion)Activator.CreateInstance(typeof(ProviderUserQuestion),
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                ["row-fixture", new ProviderUserQuestionItem[] { new("one", "Fixture", "Choose", false, [new("one", "only")]) }], null)!;
            var shown = typeof(MainWindowViewModel).GetMethod("ShowProviderQuestion", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Require((bool)shown.Invoke(desktop, [thread.ThreadId, sourceRun, request])!, "synthetic owned provider question shown");
            Pump(125);
            Require(!followUp.IsEnabled && desktop.HasProviderQuestion, "pending provider question disables only ordinary follow-up");
            editor.Focus();
            var chat = desktop.Settings.VisibleGroups.SelectMany(g => g.Pages).Single(p => p.Name == "Chat");
            var sendPreference = chat.Cards.SelectMany(c => c.Rows).First(r => r.Name == "发送消息");
            sendPreference.Value = "Enter";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(125);
            Require(request.IsPending && desktop.ComposerText == "Keep this separate draft",
                "configured direct Enter does not answer a provider question or overwrite its separate ordinary draft");
            Console.WriteLine("Composer send: empty / inactive / hover / press / attachment-only / pending question keyboard guard");
        }
        finally { window.Close(); }
        ComposerStructuredEditing();
        T3UiComposerSubmission();
        T3UiModelPickerComposition();
    }

    private static Color BrushColor(IBrush? brush) => brush is ISolidColorBrush solid ? solid.Color : default;
}
