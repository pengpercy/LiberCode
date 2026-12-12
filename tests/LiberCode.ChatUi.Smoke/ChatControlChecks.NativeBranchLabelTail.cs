using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeBranchLabelTail()
    {
        const string frozen = "feature/ui-polish";
        const string tail = "ui-polish";
        const string longBranch = "feature/retained-team-and-project-prefix/" + tail;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var view = new ThreadDetails { DataContext = workspace };
        var window = new Window { Width = 470, Height = 740, Content = view };
        window.Show();
        try
        {
            Pump(80);
            // Attach runs a normal Details refresh. Static preview has no real
            // checkout, so supply the inert local branch state after it.
            workspace.DetailsBranchName = frozen;
            workspace.IsDetailsGitAvailable = true;
            Pump(200);
            var button = view.FindControl<Button>("BranchDropdownButton")!;
            var label = button.GetVisualDescendants().OfType<TextBlock>().Single(candidate =>
                candidate.IsEffectivelyVisible && candidate.Text == frozen);
            Require(label.Text == frozen && label.Bounds.Width >= TextWidth(frozen),
                "the mounted native branch picker shows the complete exact branch when there is sufficient room");

            // Force a real measured width with space for the last component
            // but not the full frozen branch. Font widths differ by machine.
            label.MaxWidth = (TextWidth(frozen) + TextWidth("…" + tail)) / 2;
            Pump(180);
            Require(label.Bounds.Width < TextWidth(frozen) && label.Bounds.Width > TextWidth("…" + tail),
                "the frozen branch is constrained to a width where only its full last component can fit");
            Require(label.Text is { } narrow && narrow.EndsWith("…" + tail, StringComparison.Ordinal) &&
                TextWidth(narrow) <= label.Bounds.Width + 1,
                "the narrow native branch label middle-elides its prefix and preserves the entire ui-polish component");
            Require(AutomationProperties.GetName(button) == frozen && ToolTip.GetTip(button) as string == frozen &&
                workspace.DetailsBranchName == frozen,
                "the accessible branch and tooltip retain the full identity instead of copying the shortened label");

            workspace.DetailsBranchName = longBranch;
            Pump(120);
            Require(label.Text is { } longNarrow && longNarrow.EndsWith("…" + tail, StringComparison.Ordinal) &&
                AutomationProperties.GetName(button) == longBranch && workspace.DetailsBranchName == longBranch,
                "a new branch ref uses its exact registered value and refits the suffix without reopening the pane");
            label.MaxWidth = double.PositiveInfinity;
            Pump(180);
            Require(label.Text == longBranch && label.IsEffectivelyVisible,
                "widening the same mounted branch label restores all of its text");

            double TextWidth(string value) => new FormattedText(value, CultureInfo.CurrentCulture, label.FlowDirection,
                new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), label.FontSize,
                label.Foreground ?? Brushes.Black).WidthIncludingTrailingWhitespace;
        }
        finally { window.Close(); }
    }
}
