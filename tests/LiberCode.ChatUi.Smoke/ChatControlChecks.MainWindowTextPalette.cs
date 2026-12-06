using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void MainWindowTextPalette()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-palette", "Palette Project", "Palette test", Selection);
        engine.AppendTurn(thread.ThreadId, "Fixture request", "[Fixture URL](https://example.invalid/palette)", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var window = new MainWindow { DataContext = vm, Width = 1220, Height = 870 };
        var outside = new Window();
        window.Show();
        outside.Show();
        try
        {
            foreach (var dark in new[] { false, true })
            {
                var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                window.RequestedThemeVariant = variant;
                outside.RequestedThemeVariant = variant;
                Pump(250);

                var main = dark ? "#F5F5F5" : "#18181B";
                var muted = dark ? "#A1A1A1" : "#71717B";
                var info = dark ? "#51A2FF" : "#1447E6";
                var project = window.GetVisualDescendants().OfType<TextBlock>().Single(x =>
                    x.Classes.Contains("windowTitle") && x.Text == "Palette Project");
                var title = window.GetVisualDescendants().OfType<TextBlock>().Single(x =>
                    x.Classes.Contains("windowTitle") && x.Text == "Palette test");
                var prompt = window.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "MessageInput");
                var chatLink = window.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("chatWebLink"));
                var linkLabel = chatLink.GetVisualDescendants().OfType<TextBlock>().Single();

                Is(project.Foreground, muted, "Header project uses T3 muted ink");
                Is(title.Foreground, main, "Header thread name uses T3 foreground");
                Is(prompt.Foreground, main, "Composer text uses T3 foreground");
                Is(prompt.PlaceholderForeground, muted, "Composer placeholder uses T3 placeholder ink");
                var model = window.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Classes.Contains("modelTriggerLabel"));
                Is(model.Foreground, dark ? "#CCF5F5F5" : "#CC18181B", "Closed composer model uses T3 normal trigger ink");
                vm.IsModelPickerOpen = true;
                Pump(180);
                Is(model.Foreground, main, "Open composer model uses full T3 foreground");
                vm.IsModelPickerOpen = false;
                Pump(120);
                Is(linkLabel.Foreground, info, "Web links use T3 info ink, not the file-chip ink");
                Is(Resource(window, "DiffAdditionTextBrush", variant), dark ? "#00D492" : "#007A55", "Diff additions use T3 emerald ink");
                Is(Resource(window, "DiffDeletionTextBrush", variant), dark ? "#FF6467" : "#C10007", "Diff removals use T3 red ink");
                Is(outside.Foreground, dark ? "#F5F5F7" : "#1C1C1E", "Other windows keep the existing foreground");
            }
        }
        finally
        {
            outside.Close();
            window.Close();
        }
        Console.WriteLine("Main window text: T3 light/dark title, metadata, composer, links, and diff ink; separately scoped settings palette");

        static object? Resource(Window owner, string key, ThemeVariant variant) =>
            owner.TryGetResource(key, variant, out var value) ? value : null;
        static void Is(object? value, string expected, string description) =>
            Require(value is ISolidColorBrush brush && brush.Color == Color.Parse(expected),
                $"{description}: expected {expected}, got {(value as ISolidColorBrush)?.Color}");
    }
}
