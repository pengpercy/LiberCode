using System.Reflection;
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
    internal static void T3NativePaletteComposition()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("palette-composition", "Fixture", "Composition fixture", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var type = typeof(MainWindow).Assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", throwOnError: true)!;
        var constructor = type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, types: [typeof(MainWindowViewModel), typeof(Action), typeof(Action)], modifiers: null)!;
        var palette = (Window)constructor.Invoke([workspace, null, null]);
        // Deliberately not the main window's command-executing continuation.
        // This shows the real input/results window; a failed guard can only close it.
        palette.Show();
        try
        {
            Pump(140);
            var query = palette.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "PaletteSearchBox");
            var results = palette.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "PaletteResults");
            query.Text = "sidebar";
            Pump(100);
            Require(query.IsKeyboardFocusWithin && results.ItemCount == 1 && results.SelectedIndex == 0,
                "the real palette has a selectable candidate while its input owns keyboard focus");
            var selected = results.SelectedItem!;
            var presenter = query.GetVisualDescendants().OfType<TextPresenter>().Single();
            foreach (var key in new[] { Key.Enter, Key.Escape })
            {
                presenter.PreeditText = "未确定";
                Press(key);
                Require(palette.IsVisible && ReferenceEquals(selected, results.SelectedItem) && query.Text == "sidebar",
                    "partially composed input does not choose a result, close the palette, or replace the committed query");
            }

            presenter.PreeditText = "";
            Press(Key.ImeProcessed);
            Press(Key.DeadCharProcessed);
            Require(palette.IsVisible && ReferenceEquals(selected, results.SelectedItem),
                "platform IME and dead-key sentinels are not palette commands");

            Press(Key.Escape);
            Require(!palette.IsVisible && workspace.IsSidebarOpen &&
                workspace.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "plain Escape still closes normally, without running an action or changing the fixture thread");
        }
        finally { if (palette.IsVisible) palette.Close(); }

        void Press(Key key)
        {
            palette.KeyPress(key, RawInputModifiers.None, default, null);
            if (palette.IsVisible) palette.KeyRelease(key, RawInputModifiers.None, default, null);
            Pump(90);
        }
    }
}
