using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.ViewModels;
using LiberCode.Views;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> IsStreamingReplyProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(IsStreamingReply));

    public bool IsStreamingReply
    {
        get => GetValue(IsStreamingReplyProperty);
        set => SetValue(IsStreamingReplyProperty, value);
    }

    private bool InsideMarkdownDisclosure { get; init; }
    private int _pendingDisclosureLine = -1;

    private sealed record LiveFold(int Line, int BlockIndex, Action<string, Disclosure> Update);
    private LiveFold? _liveFold;
    private WeakReference<ChatTurnViewModel>? _attemptedDisclosureSettlement;
    private (ChatTurnViewModel Turn, string Source)? _pendingDisclosureSettlement;

    private Control BuildDisclosure(Disclosure occurrence, string source, int? liveLine)
    {
        var label = occurrence.Summary;
        var indicator = new TextBlock { Text = "▸", Width = 14 };
        var header = new MarkdownDisclosureToggle
        {
            Classes = { "ghost", "markdownDisclosureToggle" },
            HorizontalAlignment = HorizontalAlignment.Left, IsChecked = false, Occurrence = occurrence,
            Padding = new Thickness(5, 2),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { indicator, new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } }
            }
        };
        AutomationProperties.SetName(header, label);
        var panel = new StackPanel { Spacing = 4, Children = { header } };
        MarkdownBody? rendered = null;
        if (liveLine is { } line)
            _liveFold = new(line, _renderedBlocks.Count, (text, updated) =>
            {
                source = text;
                header.Occurrence = updated;
                if (header.IsChecked == true) RefreshBody();
            });
        header.IsCheckedChanged += (_, _) =>
        {
            var expanded = header.IsChecked == true;
            if (Name == "StreamingAssistantMessage" && IsStreamingReply)
            {
                header.ExpansionVisit = expanded && Turn is { IsLive: true } live && IsEffectivelyVisible &&
                    this.IsVisualAncestorOf(header) &&
                    this.FindAncestorOfType<MessagesTimeline>() is { } owner &&
                    owner.LiveMarkdownDisclosureVisit(live) is { } visit
                    ? new(new WeakReference<MessagesTimeline>(owner), visit)
                    : null;
            }
            indicator.Text = expanded ? "▾" : "▸";
            if (rendered is not null) rendered.IsVisible = expanded;
            if (expanded) RefreshBody();
        };

        void RefreshBody()
        {
            if (rendered is null)
            {
                // Existing passive Markdown renderer: no URL, file chip, image
                // loading or provider action gets enabled by disclosure markup.
                rendered = new MarkdownBody
                {
                    InertAttachment = true, InsideMarkdownDisclosure = true, JoinGitLabProse = JoinGitLabProse,
                    Margin = new Thickness(19, 0, 0, 4), SourceText = source
                };
                panel.Children.Add(rendered);
            }
            else rendered.SourceText = source;
            foreach (var text in rendered._findBlocks)
                text.IsTabStop = false; // text still selectable by pointer
        }
        return panel;
    }

    private void ScheduleSettledDisclosureTransfer(string source)
    {
        if (Name != "SettledAssistantMessage" || IsStreamingReply ||
            Turn is not { } turn || source.Length == 0)
            return;

        // The generated-image projection may publish the final text before
        // Complete flips IsLive. Use the newest actual render in this frame.
        var alreadyQueued = _pendingDisclosureSettlement is not null;
        _pendingDisclosureSettlement = (turn, source);
        if (alreadyQueued) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var pending = _pendingDisclosureSettlement;
            _pendingDisclosureSettlement = null;
            if (pending is { } candidate && ReferenceEquals(Turn, candidate.Turn) &&
                string.Equals(SourceText, candidate.Source, StringComparison.Ordinal) &&
                string.Equals(_renderedSource, candidate.Source, StringComparison.Ordinal))
                ApplySettledDisclosureTransfer(candidate.Source);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void ApplySettledDisclosureTransfer(string source)
    {
        if (Name != "SettledAssistantMessage" || IsStreamingReply ||
            Turn is not { IsLive: false } turn || !ReferenceEquals(_renderedTurn, turn) ||
            (_attemptedDisclosureSettlement?.TryGetTarget(out var attempted) == true && ReferenceEquals(attempted, turn)) ||
            !string.Equals(source, turn.AssistantDisplayMarkdown, StringComparison.Ordinal) ||
            this.FindAncestorOfType<MessagesTimeline>() is not { } timeline ||
            timeline.LiveMarkdownDisclosureVisit(turn) is not { } visit ||
            this.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(panel => panel.Name == "TurnContent") is not { } row ||
            row.GetVisualDescendants().OfType<MarkdownBody>().FirstOrDefault(body => body.Name == "StreamingAssistantMessage")
                is not { IsStreamingReply: true } streaming ||
            !ReferenceEquals(streaming.Turn, turn) || !ReferenceEquals(streaming._renderedTurn, turn))
            return;

        _attemptedDisclosureSettlement = new(turn);
        var matchingSource = string.Equals(source, streaming._renderedSource, StringComparison.Ordinal) &&
            string.Equals(source, streaming.SourceText, StringComparison.Ordinal);
        foreach (var header in streaming.RenderedDisclosureHeaders())
        {
            if (header.ExpansionVisit is not { } recordedVisit) continue;
            // This is a one-way handoff, even when the first settled source no
            // longer matches. Later edits must not replay the old choice.
            header.ExpansionVisit = null;
            if (!matchingSource || recordedVisit.Visit != visit || header.IsChecked != true ||
                !recordedVisit.Owner.TryGetTarget(out var owner) || !ReferenceEquals(owner, timeline))
                continue;
            var match = RenderedDisclosureHeaders().FirstOrDefault(candidate => candidate.Occurrence == header.Occurrence);
            if (match is not null) match.IsChecked = true;
        }
    }

    private IEnumerable<MarkdownDisclosureToggle> RenderedDisclosureHeaders() =>
        _renderedBody?.Children.OfType<StackPanel>()
            .Select(panel => panel.Children.FirstOrDefault()).OfType<MarkdownDisclosureToggle>() ?? [];

    private sealed record DisclosureVisit(WeakReference<MessagesTimeline> Owner, long Visit);

    private sealed class MarkdownDisclosureToggle : ToggleButton
    {
        public Disclosure Occurrence { get; set; }
        public DisclosureVisit? ExpansionVisit { get; set; }

        protected override Type StyleKeyOverride => typeof(ToggleButton);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!e.Handled && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                if (IsEffectivelyEnabled) IsChecked = IsChecked != true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
