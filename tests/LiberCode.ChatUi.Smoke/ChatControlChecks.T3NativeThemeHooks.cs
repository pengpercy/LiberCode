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
    internal static void T3NativeThemeHooks()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("native-theme-hooks", "Theme fixture", "Theme surface fixture", Selection);
        engine.AppendTurn(thread.ThreadId, "Hook test question", "Hook test reply", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = engine.GetThread(thread.ThreadId),
            ComposerText = "Keep this draft during theme changes"
        };
        var window = new MainWindow { DataContext = workspace, Width = 1100, Height = 830 };
        window.Show();
        try
        {
            window.RequestedThemeVariant = ThemeVariant.Light;
            Pump(210);
            var bubble = Find<Border>(element => element.Name == "SearchUserMessage");
            var markdown = Find<MarkdownBody>(element => element.Classes.Contains("chatMessageBody") &&
                element.SourceText == "Hook test reply");
            var draft = Find<TextBox>(element => element.Name == "MessageInput");
            var markdownProse = markdown.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Check(ThemeVariant.Light, "#EDEDF1", "#3F3F46", "#18181B");
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(180);
            Check(ThemeVariant.Dark, "#343439", "#E0E0E5", "#F5F5F5");
            window.RequestedThemeVariant = ThemeVariant.Light;
            Pump(180);
            Check(ThemeVariant.Light, "#EDEDF1", "#3F3F46", "#18181B");
            Require(ReferenceEquals(bubble, Find<Border>(element => element.Name == "SearchUserMessage")) &&
                ReferenceEquals(markdown, Find<MarkdownBody>(element => element.Classes.Contains("chatMessageBody") &&
                    element.SourceText == "Hook test reply")) &&
                ReferenceEquals(draft, Find<TextBox>(element => element.Name == "MessageInput")) &&
                draft.Text == "Keep this draft during theme changes",
                "the currently mounted native hooks and draft survive the theme round trip");

            void Check(ThemeVariant variant, string bubbleColor, string proseColor, string draftColor)
            {
                Require(bubble.ActualThemeVariant == variant && markdown.ActualThemeVariant == variant &&
                    draft.ActualThemeVariant == variant, "named native chat surfaces inherit the selected window theme");
                Require(IsColor(bubble.Background, bubbleColor) && IsColor(markdownProse.Foreground, proseColor) &&
                    IsColor(draft.Foreground, draftColor), "bubble, chat markdown, and draft restore their scoped theme brushes");
            }

            T Find<T>(Func<T, bool> predicate) where T : Control =>
                window.GetVisualDescendants().OfType<T>().Single(element => element.IsEffectivelyVisible && predicate(element));
        }
        finally { window.Close(); }

        static bool IsColor(IBrush? brush, string hex) => brush is ISolidColorBrush solid && solid.Color == Color.Parse(hex);
    }
}
