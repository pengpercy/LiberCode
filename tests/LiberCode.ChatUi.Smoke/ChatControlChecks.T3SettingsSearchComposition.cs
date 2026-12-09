using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
    internal static void T3SettingsSearchComposition()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var settings = workspace.Settings;
        settings.OpenPage("General");
        var window = new SettingsWindow { DataContext = settings, Width = 920, Height = 720 };
        window.Show();
        try
        {
            Pump(150);
            var search = window.FindControl<TextBox>("SettingsSearch")!;
            var presenter = search.GetVisualDescendants().OfType<TextPresenter>().Single();
            var detail = window.FindControl<Control>("SettingsDetail")!;
            Require(search.IsKeyboardFocusWithin && settings.SelectedPage?.Name == "General" &&
                !settings.GoBackCommand.CanExecute(null), "settings starts with general selected and a focused search");

            const string query = "主题";
            search.Text = query;
            Pump(90);
            Require(search.Text == query && settings.Search == query && settings.SelectedPage?.Name == "Appearance" &&
                !settings.GoBackCommand.CanExecute(null), "search previews the appearance result without committing navigation");

            foreach (var key in new[] { Key.Enter, Key.Escape, Key.Down, Key.Up })
            {
                presenter.PreeditText = "未确定";
                Press(key);
                VerifyNotCommitted();
            }
            presenter.PreeditText = "";
            Press(Key.ImeProcessed);
            VerifyNotCommitted();
            Press(Key.DeadCharProcessed);
            VerifyNotCommitted();
            Press(Key.Enter);
            Require(settings.SelectedPage?.Name == "Appearance" && settings.GoBackCommand.CanExecute(null) &&
                detail.IsKeyboardFocusWithin && search.Text == query,
                "plain Enter commits the selected result and focuses the detail region");

            void VerifyNotCommitted() =>
                Require(window.IsVisible && search.IsKeyboardFocusWithin &&
                    search.Text == query && settings.Search == query && settings.SelectedPage?.Name == "Appearance" &&
                    !settings.GoBackCommand.CanExecute(null),
                    "composing or sentinel key neither commits navigation nor clears the query");

            void Press(Key key)
            {
                window.KeyPress(key, RawInputModifiers.None, default, null);
                if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, default, null);
                Pump(80);
            }
        }
        finally { if (window.IsVisible) window.Close(); }
    }
}
