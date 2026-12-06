using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void SidebarTitleForeground()
    {
        var engine = new InMemoryOrchestrationEngine();
        var prior = engine.CreateThread("sidebar-fixture", "Fixture", "First conversation", Selection);
        var current = engine.CreateThread("sidebar-fixture", "Fixture", "Second conversation", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = current };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 440, Height = 740, Content = sidebar };
        window.Show();
        try
        {
            Pump(260);
            var selected = Row(current.ThreadId);
            var unselected = Row(prior.ThreadId);
            Require(selected.Classes.Contains("selected") && !unselected.Classes.Contains("selected"),
                "the sidebar contains one active and one inactive conversation");
            var foreground = window.ActualThemeVariant == ThemeVariant.Dark ? Color.Parse("#F1F3F7") : Color.Parse("#18181B");
            var receded = Color.FromArgb(191, foreground.R, foreground.G, foreground.B);
            Require(TitleColor(selected) == foreground && TitleColor(unselected) == receded,
                "active cards use the T3 sidebar foreground, read inactive cards use that same color at 75%");
            var selectedBackground = ((ISolidColorBrush)Surface(selected).Background!).Color;
            Require(Surface(unselected).Background is not ISolidColorBrush other || other.Color != selectedBackground,
                "the current conversation retains its existing selected background");

            window.MouseMove(Center(unselected, window));
            Pump(100);
            Require(TitleColor(unselected) == foreground, "hover restores the full T3 foreground on an inactive card");
            window.MouseMove(default);
            Pump(100);
            Require(TitleColor(unselected) == receded, "leaving the row restores the read inactive foreground");
            vm.MarkUnread(prior);
            Pump(100);
            Require(TitleColor(Row(prior.ThreadId)) == foreground, "an unread inactive card stays bright like T3");
            Click(window, Row(prior.ThreadId), 380);
            Require(vm.ActiveThread?.ThreadId == prior.ThreadId &&
                TitleColor(Row(prior.ThreadId)) == foreground && TitleColor(Row(current.ThreadId)) == receded,
                "clicking a different row transfers the active title color and dims the previous read title");
        }
        finally { window.Close(); }
        Console.WriteLine("Sidebar titles: T3 active/read/unread/hover foregrounds and existing selection");
        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(x =>
            x.IsEffectivelyVisible && x.Classes.Contains("threadRow") &&
            x.DataContext is ThreadRow row && row.Thread.ThreadId == id);
        static Color TitleColor(Button button) => ((ISolidColorBrush)button.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Classes.Contains("threadTitle")).Foreground!).Color;
        static ContentPresenter Surface(Button button) => button.GetVisualChildren().OfType<ContentPresenter>().Single();
    }
}
