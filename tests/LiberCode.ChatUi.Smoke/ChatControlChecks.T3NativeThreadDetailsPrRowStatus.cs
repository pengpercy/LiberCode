using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Adjacent native presentation only; none of the T3 row commands is invoked.
    internal static void T3NativeThreadDetailsPrRowStatus()
    {
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Width = 610, Height = 720, Content = details };
        var open = Make(1, "Ready for review", "OPEN");
        var closed = Make(2, "Closed review", "CLOSED");
        var merged = Make(3, "Merged review", "MERGED");
        window.Show();
        try
        {
            // Static preview's attachment refresh cannot query Git. Seed the
            // resulting view state after attachment, with no author/avatar.
            vm.IsDetailsGitAvailable = true;
            foreach (var entry in new[] { open, closed, merged })
                vm.VisibleDetailsPullRequests.Add(entry);
            Pump(100);
            var openTint = AssertRow(open);
            var closedTint = AssertRow(closed);
            var mergedTint = AssertRow(merged);
            Require(new[] { openTint, closedTint, mergedTint }.Distinct().Count() == 3,
                "the native Thread Details row exposes different icon tints for open, closed, and merged");
        }
        finally { window.Close(); }

        Color AssertRow(PullRequestItemViewModel entry)
        {
            var button = details.GetVisualDescendants().OfType<Button>().Single(control =>
                control.IsEffectivelyVisible && ReferenceEquals(control.CommandParameter, entry));
            Require(button.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    block.Inlines is { } inlines &&
                    string.Concat(inlines.OfType<Run>().Select(run => run.Text)) == $"#{entry.Number}: {entry.Title}"),
                "the actual Thread Details row binds number and title");
            var icon = button.GetVisualDescendants().OfType<SymbolIcon>().Single();
            Require(icon.Stroke is ISolidColorBrush brush && entry.StateForeground is ISolidColorBrush expected &&
                    brush.Color == expected.Color, "the actual row binds its status tint");
            return ((ISolidColorBrush)icon.Stroke!).Color;
        }

        static PullRequestItemViewModel Make(int id, string title, string state) => new(new PullRequestDetail(
            id, title, state, "", "fixture/repository", "head", "base", "", 0, 0, 0, "", null));
    }
}
