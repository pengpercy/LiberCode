using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Scoped native subset of T3 15a3ce8 composer-text-direction.test.ts:43:
    // the plain editor preserves source, while the shared rendered fence stays LTR.
    internal static void T3NativeComposerTextDirection()
    {
        const string code = "// احسب مجموع القيم هنا";
        const string draft = "اكتب الدالة\n```\n" + code + "\n```\nثم اختبرها";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-composer-direction", "Fixture", "Arabic draft", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread, ComposerText = draft };
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 600, Content = composer };
        window.Show();
        try
        {
            Pump(150);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Text == draft && vm.ComposerText == draft &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the native editor preserves Arabic prose and fenced code literally without submitting it");

            // This is the existing Markdown renderer, not a rich editing surface.
            var markdown = new MarkdownBody { SourceText = draft, FlowDirection = FlowDirection.RightToLeft };
            window.Content = markdown;
            Pump(150);
            var fence = markdown.GetVisualDescendants().OfType<FindTextBlock>().Single(block =>
                block.Classes.Contains("markdownCodeText"));
            Require(fence.FlowDirection == FlowDirection.LeftToRight && fence.Text == code,
                "the rendered fence overrides the host RTL direction and keeps its Arabic source");
        }
        finally { window.Close(); }
    }
}
