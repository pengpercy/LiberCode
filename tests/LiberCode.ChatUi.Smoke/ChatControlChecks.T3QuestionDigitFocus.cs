using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3QuestionDigitFocus()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var question = (ProviderUserQuestion)typeof(ProviderUserQuestion).GetConstructors(hidden).Single()
            .Invoke(["digit-fixture", new ProviderUserQuestionItem[]
            {
                new("rollout", "Rollout", "How should this ship?", false,
                    [new("Incremental", "One module at a time")], Multiple: true)
            }]);
        var model = (ComposerProviderQuestion)typeof(ComposerProviderQuestion).GetConstructors(hidden).Single()
            .Invoke([question, (Func<bool>)(() => true)]);
        var panel = new ComposerProviderQuestionPanel { DataContext = model };
        var outside = new Button { Content = "Page fixture", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var window = new Window { Width = 560, Height = 460, Content = new StackPanel { Children = { outside, panel } } };
        window.Show();
        try
        {
            Pump(120);
            var option = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, model.ChooseCommand));
            Require(AutomationProperties.GetName(option) == "Incremental" &&
                AutomationProperties.GetHelpText(option) == "One module at a time",
                "option exposes the actual display label and help to accessibility");
            Require(outside.Focus(), "focus is on a sibling outside the native card");
            DigitOne();
            Require(!model.Choices[0].IsSelected && !option.Classes.Contains("selected"),
                "the native card never consumes digits while an unrelated sibling owns focus");

            Require(option.Focus(), "focus is inside the native card");
            DigitOne();
            Require(model.Choices[0].IsSelected && option.Classes.Contains("selected") &&
                AutomationProperties.GetItemStatus(option) is "已选中" or "Selected",
                "the focused digit selects only the local option and exposes selected status");
            DigitOne();
            Require(!model.Choices[0].IsSelected && !option.Classes.Contains("selected") &&
                string.IsNullOrEmpty(AutomationProperties.GetItemStatus(option)) &&
                question.IsPending && !model.CanSubmit,
                "the same digit clears both highlight and accessibility status for a multiple-choice draft; request remains pending");
        }
        finally { window.Close(); }

        void DigitOne()
        {
            window.KeyPress(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            window.KeyRelease(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            Pump(80);
        }
    }
}
