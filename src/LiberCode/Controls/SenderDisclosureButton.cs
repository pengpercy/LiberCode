using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace LiberCode.Controls;

/// <summary>Reports expansion for the existing received-conversation disclosure.</summary>
public sealed class SenderDisclosureButton : ToggleButton
{
    protected override Type StyleKeyOverride => typeof(ToggleButton);

    protected override AutomationPeer OnCreateAutomationPeer() => new DisclosurePeer(this);

    private sealed class DisclosurePeer : ToggleButtonAutomationPeer, IExpandCollapseProvider
    {
        private readonly SenderDisclosureButton _owner;
        private ExpandCollapseState _lastState;

        public DisclosurePeer(SenderDisclosureButton owner) : base(owner)
        {
            _owner = owner;
            _lastState = ExpandCollapseState;
            owner.PropertyChanged += OnOwnerPropertyChanged;
        }

        public ExpandCollapseState ExpandCollapseState =>
            _owner.IsChecked == true ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        public bool ShowsMenu => false;
        public void Expand() => SetExpanded(true);
        public void Collapse() => SetExpanded(false);

        private void SetExpanded(bool value)
        {
            if (_owner.IsEffectivelyEnabled && _owner.IsEffectivelyVisible &&
                _owner.IsAttachedToVisualTree() && _owner.IsChecked != value)
                _owner.SetCurrentValue(IsCheckedProperty, value);
        }

        private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property != IsCheckedProperty) return;
            var next = ExpandCollapseState;
            if (next == _lastState) return;
            var previous = _lastState;
            _lastState = next;
            RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, previous, next);
        }
    }
}
