using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace LiberCode.Controls;

/// <summary>A noninteractive live region; notifications go only through the native automation tree.</summary>
public sealed class AssistantProgressLiveRegion : TextBlock
{
    private sealed class LivePeer(AssistantProgressLiveRegion owner) : ControlAutomationPeer(owner)
    {
        protected override string GetNameCore() => owner.Text ?? "";
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new LivePeer(this);

    internal void Announce(string text)
    {
        var previous = Text ?? "";
        // Distinct reply identities can have the same spoken text. Only the
        // caller deduplicates identities, not the accessibility property value.
        if (previous == text) { Text = ""; previous = ""; }
        Text = text;
        ControlAutomationPeer.CreatePeerForElement(this)
            .RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, previous, text);
    }

    internal void Clear() => Text = "";
}
