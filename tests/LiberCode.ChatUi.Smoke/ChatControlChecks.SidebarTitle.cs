using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
            Require(Title(selected).Foreground is ISolidColorBrush selectedTitle &&
                Title(unselected).Foreground is ISolidColorBrush unselectedTitle && selectedTitle.Color == unselectedTitle.Color,
                "selected and unselected session titles use the same foreground");
            var selectedBackground = ((ISolidColorBrush)Surface(selected).Background!).Color;
            Require(Surface(unselected).Background is not ISolidColorBrush other || other.Color != selectedBackground,
                "the current conversation retains distinct selected background");

            // Exercise the actual running selector without launching a provider.
            selected.Classes.Add("running");
            Pump(40);
            Require(Title(selected).Foreground is ISolidColorBrush busy &&
                Title(unselected).Foreground is ISolidColorBrush idle && busy.Color == idle.Color,
                "working state does not override the session title foreground");
            selected.Classes.Remove("running");
            Click(window, unselected, 380);
            Require(vm.ActiveThread?.ThreadId == prior.ThreadId &&
                Title(Row(prior.ThreadId)).Foreground is ISolidColorBrush newSelected &&
                Title(Row(current.ThreadId)).Foreground is ISolidColorBrush previous && newSelected.Color == previous.Color,
                "clicking a different row transfers selection without changing the title palette");
        }
        finally { window.Close(); }
        Console.WriteLine("Sidebar titles: identical active/inactive/working foreground and distinct selection");
        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(x =>
            x.IsEffectivelyVisible && x.Classes.Contains("threadRow") &&
            x.DataContext is ThreadRow row && row.Thread.ThreadId == id);
        static TextBlock Title(Button button) => button.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Classes.Contains("threadTitle"));
        static ContentPresenter Surface(Button button) => button.GetVisualChildren().OfType<ContentPresenter>().Single();
    }
}
