using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarSearchRetention()
    {
        var store = new InMemoryOrchestrationEngine();
        var first = store.CreateThread("search-retention-fixture", "Fixture", "search-first", Selection);
        var second = store.CreateThread("search-retention-fixture", "Fixture", "search-second", Selection);
        var workspace = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = second };
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Width = 440, Height = 680, Content = sidebar };
        var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
        var results = sidebar.FindControl<ItemsControl>("ThreadSearchList")!;
        window.Show();
        try
        {
            Pump(100);
            search.Focus();
            search.Text = "search-";
            Pump(80);
            var expected = new[] { first.ThreadId, second.ThreadId };
            Require(PassiveResults().Select(row => row.Row.Thread.ThreadId).ToHashSet().SetEquals(expected),
                "both title-matched native rows are attached before opening a result");
            var target = results.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.DataContext is SidebarSearchRow row && row.Row.Thread.ThreadId == first.ThreadId);
            var open = target.Command ?? throw new InvalidOperationException("The native result is not bound.");
            open.Execute(target.CommandParameter);
            Pump(80);
            Require(workspace.ActiveThread?.ThreadId == first.ThreadId && search.Text == "search-" &&
                PassiveResults().Select(row => row.Row.Thread.ThreadId).ToHashSet().SetEquals(expected),
                "opening an in-memory title result retains the exact search and both visible rows");
            search.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(80);
            Require(string.IsNullOrEmpty(search.Text) && !results.IsEffectivelyVisible &&
                workspace.SearchResults.Count == 0 && workspace.ActiveThread?.ThreadId == first.ThreadId,
                "Escape clears only the native search, not the selected fixture thread");
        }
        finally { window.Close(); }

        IEnumerable<SidebarSearchRow> PassiveResults() => results.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("searchResult"))
            .Select(button => (SidebarSearchRow)button.DataContext!);
    }
}
