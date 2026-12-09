using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ComposerInlineFeedbackBoundary()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var detail = string.Join(" ", Enumerable.Repeat("Synthetic issue: no attachment was changed.", 9));
        workspace.AttachmentFeedback = detail;
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 520, Height = 640, Content = composer };
        window.Show();
        try
        {
            Pump(125);
            var status = composer.FindControl<TextBlock>("AttachmentFeedbackLabel")!;
            Require(status.IsEffectivelyVisible && status.Text == detail && status.MaxLines == 0 &&
                status.TextWrapping == TextWrapping.Wrap && AutomationProperties.GetLiveSetting(status) == AutomationLiveSetting.Polite,
                "feedback before the composer appears is shown in full and configured as a polite live region");

            const string replacement = "A different synthetic local status";
            workspace.AttachmentFeedback = replacement;
            Pump(80);
            Require(status.IsEffectivelyVisible && status.Text == replacement,
                "later feedback replaces the same inline notice without a global toast");

            workspace.AttachmentFeedback = "";
            Pump(80);
            Require(!status.IsEffectivelyVisible, "cleared feedback leaves no empty notice");
        }
        finally { window.Close(); }
    }
}
