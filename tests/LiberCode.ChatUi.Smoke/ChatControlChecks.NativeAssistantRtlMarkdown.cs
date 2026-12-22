using Avalonia;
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
    internal static void NativeAssistantRtlMarkdown()
    {
        const string leadText = "תתקן את זה:";
        const string tailText = "ותריץ שוב";
        const string code = "export function useCheckout(props: CheckoutProps) {\n  return props.items.length;\n}";
        const string fenceSource = leadText + "\n```ts\n" + code + "\n```\n" + tailText;
        const string inlineSource = "לערוך את `apps/web/src/chat.tsx` או להשאיר `useMemo`?";
        const string english = "A final English reply.";
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("native-assistant-prose", "Fixture", "Assistant Markdown", Selection);
        var fenced = engine.AppendTurn(owner.ThreadId, "First", fenceSource, Selection);
        var inline = engine.AppendTurn(owner.ThreadId, "Second", inlineSource, Selection);
        var neighbor = engine.AppendTurn(owner.ThreadId, "Third", english, Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(owner.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 995, Height = 980, Content = timeline, FlowDirection = FlowDirection.LeftToRight };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => Body(fenced.TurnId, fenceSource) is { } f && Body(inline.TurnId, inlineSource) is { } i &&
                Body(neighbor.TurnId, english) is { } e && Prose(f).Length == 2 && Prose(i).Length == 1 &&
                Prose(e).Length == 1 && Code(f).Length == 1 && Pills(i).Length == 2,
                "exact two saved assistant examples and separately owned English neighbor are physically mounted");
            var fBody = Body(fenced.TurnId, fenceSource)!;
            var iBody = Body(inline.TurnId, inlineSource)!;
            var eBody = Body(neighbor.TurnId, english)!;
            var prose = Prose(fBody);
            var mixed = Prose(iBody).Single();
            var normal = Prose(eBody).Single();
            var codeBlock = Code(fBody).Single();
            var pills = Pills(iBody);
            Require(prose.Select(Text).Order(StringComparer.Ordinal).SequenceEqual(
                    new[] { leadText, tailText }.Order(StringComparer.Ordinal)),
                "both complete Hebrew prose blocks are present independently of visual order");
            Require(Text(codeBlock).TrimEnd('\n') == code, "the literal fenced code and indentation are unchanged");
            Require(pills.Select(x => x.Text).Order(StringComparer.Ordinal)
                    .SequenceEqual(new[] { "apps/web/src/chat.tsx", "useMemo" }.Order(StringComparer.Ordinal)),
                "both exact inline code tokens are present independently of visual order");
            WaitFor(() => prose.Append(mixed).Append(normal).All(HasLayout),
                "each realized Hebrew and English paragraph has native text layout");
            Console.WriteLine("Native assistant Hebrew preflight: exact saved fence and both inline code values are mounted.");
            Require(prose.Append(mixed).All(block => block.FlowDirection == FlowDirection.RightToLeft),
                "W1195 red: native assistant Markdown prose must use the code-excluding right-to-left direction");
            Require(codeBlock.FlowDirection == FlowDirection.LeftToRight &&
                pills.All(pill => pill.FlowDirection == FlowDirection.LeftToRight) &&
                normal.FlowDirection == FlowDirection.LeftToRight && timeline.FlowDirection == FlowDirection.LeftToRight &&
                fBody.FlowDirection == FlowDirection.LeftToRight && iBody.FlowDirection == FlowDirection.LeftToRight &&
                engine.GetThread(owner.ThreadId)!.Turns.Select(x => x.AssistantMarkdown).SequenceEqual([fenceSource, inlineSource, english]),
                "fences, inline code, English neighbor, native chrome and exact stored source stay unchanged");
            Console.WriteLine("Native assistant Hebrew accepted: both frozen prose forms are RTL while literal code and neighboring text stay LTR.");
        }
        finally { window.Close(); }

        MarkdownBody? Body(string id, string exact) => timeline.GetVisualDescendants().OfType<MarkdownBody>()
            .SingleOrDefault(b => b.IsEffectivelyVisible && b.Turn?.Record.TurnId == id && b.SourceText == exact);
        static FindTextBlock[] Prose(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
            .Where(x => x.IsEffectivelyVisible && x.Classes.Contains("markdownProse")).ToArray();
        static FindTextBlock[] Code(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
            .Where(x => x.IsEffectivelyVisible && x.Classes.Contains("markdownCodeText")).ToArray();
        static SelectableTextBlock[] Pills(MarkdownBody body) => body.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Where(x => x.IsEffectivelyVisible && x.Classes.Contains("markdownInlineCodeText")).ToArray();
        static string Text(FindTextBlock block) => block.Text ?? block.Inlines?.Text ?? "";
        static bool HasLayout(FindTextBlock block) => block.Bounds.Width > 0 &&
            block.TextLayout.TextLines.Count > 0 && block.TextLayout.HitTestTextPosition(0).Height > 0;
    }
}
