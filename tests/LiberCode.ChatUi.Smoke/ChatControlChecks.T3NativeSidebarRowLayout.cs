using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native fixed-layout subset of frozen threadRowLayout.test.ts:21, :55.
    internal static void T3NativeSidebarRowLayout()
    {
        const string project = "Row Layout Fixture Project";
        const string device = "Row Layout Fixture Device";
        var seed = new InMemoryOrchestrationEngine();
        var first = seed.CreateThread("row-layout-fixture", project, "First fixture title", Selection)
            with { DeviceLabel = device };
        var second = seed.CreateThread(first.ProjectId, project, "Second fixture title 日本語", Selection)
            with { DeviceLabel = device };
        var engine = new InMemoryOrchestrationEngine([first, second]);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = second };
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Width = 440, Height = 740, Content = sidebar };
        window.Show();
        try
        {
            Pump(225);
            VerifyFixedRows();
            window.Width = 310;
            Pump(130);
            VerifyFixedRows();
            Console.WriteLine("Native sidebar fixed-row layout accepted: original project/title/device line order and exact visible title at wide and narrow widths.");
        }
        finally { window.Close(); }

        void VerifyFixedRows()
        {
            foreach (var thread in new[] { first, second })
            {
                var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow data && data.Thread.ThreadId == thread.ThreadId);
                var visibleLabels = row.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible).ToArray();
                var title = visibleLabels.Single(text => text.Classes.Contains("threadTitle"));
                var projectLabel = visibleLabels.Single(text => text.Text == ((ThreadRow)row.DataContext!).ProjectLabel);
                var deviceLabel = visibleLabels.Single(text => text.Text == device);
                Require(title.Text == thread.Title && title.Bounds.Width > 0 && title.Bounds.Height > 0 &&
                    visibleLabels.Count(text => text.Text == thread.Title) == 1,
                    "each known native row keeps one visible title");
                Require(Y(projectLabel) < Y(title) && Y(title) < Y(deviceLabel),
                    "the existing native project, title, and device lines remain in visual order");

                double Y(TextBlock label) => label.TranslatePoint(default(Point), row)?.Y ??
                    throw new InvalidOperationException("Fixture label is not attached to the row.");
            }
        }
    }
}
