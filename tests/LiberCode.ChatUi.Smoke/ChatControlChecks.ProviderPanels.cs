using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ProviderPanels()
    {
        T3NativePassiveProviderSetup();
        T3NativeProviderStatusProjection();
        PiSettingsCopy();
        LocalDevicePairing();
        OfflineSnapshotExport();
        var sameLabel = new ProviderUserQuestionOption("Yes", "First choice");
        ProviderUserQuestionItem[] questions =
        [
            new("first", "Step 1", "First question?", true, [sameLabel, new("No", "Second choice")]),
            new("second", "Step 2", "Second question?", true, [sameLabel, new("No", "Second choice")])
        ];
        var questionCtor = typeof(ProviderUserQuestion).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var request = (ProviderUserQuestion)questionCtor.Invoke(["42", questions]);
        bool owns = true;
        var modelCtor = typeof(ComposerProviderQuestion).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var model = (ComposerProviderQuestion)modelCtor.Invoke([request, (Func<bool>)(() => owns)]);
        var panel = new ComposerProviderQuestionPanel { DataContext = model };
        var window = new Window { Width = 520, Height = 440, Content = panel };
        window.Show();
        try
        {
            Pump(100);

            Require(!model.NextCommand.CanExecute(null) && !model.SubmitCommand.CanExecute(null), "unanswered question disables navigation and submission");
            Require(ButtonFor(model.Choices[0]).Focus(), "focus first option");
            window.KeyPress(Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, "2");
            window.KeyRelease(Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, "2");
            Pump(100);
            Require(model.Choices[1].IsSelected && !model.Choices[0].IsSelected && model.NextCommand.CanExecute(null) &&
                ButtonFor(model.Choices[1]).Classes.Contains("selected") &&
                AutomationProperties.GetItemStatus(ButtonFor(model.Choices[1])) is "已选中" or "Selected", "focused-panel digit selects one visible row without answering");
            Require(request.IsPending && model.Step.StartsWith("1", StringComparison.Ordinal), "digit never sends or advances");

            var stale = model.Choices[0];
            Activate(ButtonForCommand(model.NextCommand));
            Require(!model.ChooseCommand.CanExecute(stale) && model.Choices.All(choice => !choice.IsSelected), "prior equal option cannot apply to next question");
            model.ChooseCommand.Execute(stale);
            Require(model.Choices.All(choice => !choice.IsSelected), "direct stale command call is harmless");
            Activate(ButtonForCommand(model.PreviousCommand));
            Require(model.Choices[1].IsSelected && !model.Choices[0].IsSelected && request.IsPending,
                "going back restores only the original question's selection");
            Activate(ButtonForCommand(model.NextCommand));
            var input = panel.GetVisualDescendants().OfType<TextBox>().Single();
            Require(input.Focus(), "focus editable custom input");
            window.KeyPress(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            window.KeyRelease(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            Require(model.Choices.All(choice => !choice.IsSelected), "digit over editable input is not intercepted");
            input.Text = "A local synthetic answer";
            Pump(100);
            Require(model.SubmitCommand.CanExecute(null) && request.IsPending, "custom draft never sends without explicit submit");

            owns = false;
            var refresh = typeof(ComposerProviderQuestion).GetMethod("RefreshAvailability", BindingFlags.Instance | BindingFlags.NonPublic)!;
            refresh.Invoke(model, null);
            Pump(100);
            Require(!model.SubmitCommand.CanExecute(null) && !ButtonForCommand(model.SubmitCommand).IsEnabled, "inactive request disables keyboard/button submission");
            model.SubmitCommand.Execute(null);
            Require(request.IsPending, "inactive direct submit does not answer");
            owns = true;
            refresh.Invoke(model, null);
            Pump(100);
            Activate(ButtonForCommand(model.SubmitCommand));
            Require(!request.IsPending && !model.SubmitCommand.CanExecute(null) && model.CustomAnswer.Length == 0 && model.Feedback.Length > 0,
                "explicit submit clears local draft and announces waiting feedback");
            var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var reply = ((Task<string?>)take.Invoke(request, [CancellationToken.None])!).GetAwaiter().GetResult();
            using var document = JsonDocument.Parse(reply!);
            var answers = document.RootElement.GetProperty("answers");
            Require(answers.GetProperty("first").GetProperty("answers")[0].GetString() == "No" &&
                answers.GetProperty("second").GetProperty("answers")[0].GetString() == "A local synthetic answer", "explicit response preserves step identities");

            var approval = new PendingPreviewAction(true);
            var card = new ApprovalCard { DataContext = approval };
            window.Content = card;
            Pump(100);
            var deny = card.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.CommandParameter, "deny"));
            Require(!approval.DecisionSubmitted && deny.IsEffectivelyEnabled, "synthetic approval waits for explicit decision");
            Click(window, deny);
            Require(approval.DecisionSubmitted && !deny.IsEffectivelyEnabled && !approval.WaitAsync(CancellationToken.None).GetAwaiter().GetResult() &&
                card.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                    text.Text is "已提交审批决定，等待智能体继续。" or "Approval decision submitted. Waiting for the agent to continue."),
                "only explicit denial disables decision buttons and shows waiting feedback");
        }
        finally
        {
            window.Close();
        }

        Button ButtonFor(ProviderQuestionChoice choice) => panel.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.CommandParameter, choice));
        Button ButtonForCommand(System.Windows.Input.ICommand command) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, command) && button.IsEffectivelyVisible);
        void Activate(Button button)
        {
            if (!button.Focus()) throw new InvalidOperationException("Could not focus fixture button.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(100);
        }
    }

    private static void PiSettingsCopy()
    {
        var pi = new ProviderInstanceInfo("pi", ProviderDriverKind.Pi, "Pi", "", true, true, []);
        var feedback = new SettingsProvider(pi, ProviderHealth.Ready, "/fixture/pi",
            "Pi 默认模型（{0}）使用 {1}，但 Pi 中没有该提供方的可用模型。请选择其他模型，或检查该提供方的配置和 Pi 启动参数。",
            "1.4.0", ["fixture/m", "fixture"]);
        var uiText = typeof(SettingsViewModel).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var wasEnglish = (bool)uiText.GetProperty("IsEnglish")!.GetValue(null)!;
        void SetLanguage(string language) => uiText.GetMethod("SetLanguage")!.Invoke(null, [language]);
        try
        {
            SetLanguage("English");
            Require(feedback.DetectionFeedback == "Authenticated · pi\nPi 1.4.0\nPi default (fixture/m) uses fixture, which has no available models in Pi. Choose another model, or check that provider's setup and the Pi launch arguments.\n/fixture/pi",
                "Pi settings present the upstream English diagnostic and the resolved model identity");
            Require((feedback with { Health = ProviderHealth.Missing }).StatusText == "Not found" &&
                (feedback with { Health = ProviderHealth.SignedOut }).StatusText == "Not authenticated · pi" &&
                (feedback with { Health = ProviderHealth.ReadyWithUnknownLogin }).StatusText == "Available",
                "Pi provider headings distinguish installation, credentials and discovery");
            var antigravity = new ProviderInstanceInfo("agy", ProviderDriverKind.Antigravity,
                "Antigravity", "", true, false, [], new(LoginMethod: "gemini-api-key"));
            var status = new SettingsProvider(antigravity, ProviderHealth.InstalledWithUncheckedLogin, "/fixture/agy",
                "Antigravity 已安装。请使用 {0} 连接以加载模型。", "1.5.1", ["Gemini API 密钥"]);
            Require(status.DetectionFeedback == "Needs attention\nAntigravity 1.5.1\nAntigravity is installed. Connect with Gemini API key to load models.\n/fixture/agy",
                "Antigravity upstream health details do not imply an authenticated account");
            Require((status with { Health = ProviderHealth.SignedOut }).StatusText == "Not authenticated · Gemini API key",
                "Antigravity shows the actual method when sign-in is confirmed missing");
            SetLanguage("简体中文");
            Require(status.DetectionFeedback.Contains("请使用 Gemini API 密钥 连接以加载模型。", StringComparison.Ordinal),
                "Antigravity diagnostic is localized");
            Require(feedback.DetectionFeedback.Contains("Pi 默认模型（fixture/m）使用 fixture", StringComparison.Ordinal),
                "Pi settings translate the diagnostic without losing the model identity");
        }
        finally { SetLanguage(wasEnglish ? "English" : "简体中文"); }
    }
}
