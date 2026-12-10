using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeUpdateNoOffer()
    {
        var workspace = UpdateFixture(motion: false);
        SetRelease(workspace, null);
        SetUpdatePhase(workspace, "Current");

        // Mount the same card that the sidebar uses, without the flyout's
        // Opening callback (which can check for an update).
        var card = new AppUpdateCard { DataContext = workspace };
        var window = new Window { Width = 420, Height = 450, Content = card };
        window.Show();
        try
        {
            Pump(75);
            var status = card.FindControl<TextBlock>("UpdateStatusLabel")!;
            var actions = card.FindControl<Grid>("UpdateActionRow")!;
            var check = actions.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.CheckForUpdateCommand));
            Require(status.IsEffectivelyVisible && status.Text == workspace.UpdateStatusText &&
                    !workspace.UpdateHasVersion && check.IsEffectivelyEnabled,
                "a synthetic current-version card has an explicit check action without an available update offer");
            Require(!HasPrimaryAction(), "an empty candidate does not display a download or install action");

            SetUpdatePhase(workspace, "Checking");
            Pump(75);
            Require(status.Text == workspace.UpdateStatusText && !check.IsEffectivelyEnabled && !HasPrimaryAction(),
                "a synthetic checking status disables duplicate checks without revealing a package action");
            SetUpdatePhase(workspace, "Current");
            Pump(75);
            Require(check.IsEffectivelyEnabled && !HasPrimaryAction(),
                "returning to current restores only the check affordance");
        }
        finally { window.Close(); }

        bool HasPrimaryAction() => card.GetVisualDescendants().OfType<Button>()
            .Any(button => button.IsEffectivelyVisible && button.Classes.Contains("primary"));
    }
}
