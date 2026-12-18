using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>A response surface that can receive a citation jump without becoming a Tab stop.</summary>
public sealed class CitationResponseTarget : Border
{
    internal void FocusCitation()
    {
        Focusable = true;
        if (!Focus()) Focusable = false;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (!IsFocused) Focusable = false;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Focusable = false;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ResponsePeer(this);

    private sealed class ResponsePeer(CitationResponseTarget owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string GetNameCore()
        {
            // Use a visible rendered label, never raw Markdown, hidden
            // destinations, or a clipboard citation excerpt.
            if (owner.Child is MarkdownBody body)
                foreach (var block in body.GetVisualDescendants().OfType<TextBlock>())
                {
                    if (!block.IsEffectivelyVisible) continue;
                    var label = block.Text;
                    if (string.IsNullOrWhiteSpace(label) && block.Inlines is { } inlines)
                        label = string.Concat(inlines.OfType<Run>().Select(run => run.Text));
                    if (!string.IsNullOrWhiteSpace(label))
                        return label.Length <= 240 ? label : label[..(char.IsHighSurrogate(label[239]) ? 239 : 240)];
                }
            return UiText.T("回复");
        }
    }
}
