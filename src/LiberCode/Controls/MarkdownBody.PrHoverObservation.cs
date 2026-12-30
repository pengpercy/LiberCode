using System.ComponentModel;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private Button BuildOrdinaryInlineWebLink(FindTextBlock paragraph, string label, Uri uri)
    {
        var link = ChatBrowserLink.Build(paragraph, label, uri, OpenChatLinksExternally ? null : OpenInPreview, RoutePlainChatLinkAsync);
        // Only an already-rendered ordinary explicit #N chat hyperlink can
        // show this literal local metadata. Reference syntax, bare URLs,
        // imported/PR/file Markdown, images, and navigation are unchanged.
        if (!OpenChatLinksExternally || Turn is null || label.Length < 2 || label[0] != '#' ||
            !int.TryParse(label.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number <= 0 || label != "#" + number.ToString(CultureInfo.InvariantCulture) ||
            uri.Scheme != "https" || uri.IdnHost != "github.com" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return link;
        var original = uri.AbsoluteUri;
        var exact = uri.OriginalString;
        MainWindowViewModel? observedOwner = null;
        MainWindowViewModel.LocalPrHoverObservation? observation = null;
        long visit = 0;
        ChatTurnViewModel? observedTurn = null;
        var retiring = false;

        (MainWindowViewModel Owner, ChatTurnViewModel Turn, MainWindowViewModel.LocalPrHoverObservation Receipt)? Current()
        {
            if (Name != "SettledAssistantMessage" || IsStreamingReply || InertAttachment || InsideMarkdownDisclosure || _renderDirty ||
                !IsEffectivelyVisible || !link.IsAttachedToVisualTree() || !link.IsEffectivelyVisible || !link.IsEffectivelyEnabled ||
                !ReferenceEquals(paragraph.SelectionOwner, this) || !this.IsVisualAncestorOf(paragraph) ||
                !paragraph.IsVisualAncestorOf(link) || paragraph.Inlines?.Any(inline =>
                    inline is InlineUIContainer container && ReferenceEquals(container.Child, link)) != true ||
                Turn is not { IsLive: false, IsReadOnlyConversation: false, HasFinalReply: true } turn || turn.Record.IsInherited ||
                !ReferenceEquals(DataContext, turn) || !ReferenceEquals(_renderedTurn, turn) || SourceText != _renderedSource ||
                SourceText != turn.AssistantDisplayMarkdown || TopLevel.GetTopLevel(link) is not MainWindow window ||
                this.FindAncestorOfType<MessagesTimeline>() is not { } timeline ||
                !ReferenceEquals(window.FindControl<MessagesTimeline>("Timeline"), timeline) ||
                window.DataContext is not MainWindowViewModel owner || !ReferenceEquals(timeline.DataContext, owner) ||
                owner.LoadedQuoteThread(turn) is null || owner.ObserveLocalPrHover(exact, number) is not { } receipt) return null;
            return (owner, turn, receipt);
        }

        void Retire(bool close)
        {
            if (retiring) return;
            retiring = true;
            try
            {
                if (observedOwner is { } owner)
                {
                    owner.PropertyChanged -= Changed;
                    owner.InspectorRecentPullRequests.CollectionChanged -= RowsChanged;
                }
                if (observedTurn is { } turn) turn.PropertyChanged -= Changed;
                PropertyChanged -= BodyChanged;
                observedOwner = null;
                observedTurn = null;
                observation = null;
                if (close && ToolTip.GetIsOpen(link)) ToolTip.SetIsOpen(link, false);
                if (!Equals(ToolTip.GetTip(link), original)) ToolTip.SetTip(link, original);
            }
            finally { retiring = false; }
        }
        void CheckCurrent()
        {
            if (observedOwner is null || observation is null) return;
            var current = Current();
            if (current is not { } live || !ReferenceEquals(live.Owner, observedOwner) ||
                !ReferenceEquals(live.Turn, observedTurn) || live.Owner.ComposerDraftVisit != visit ||
                !ReferenceEquals(live.Receipt.Row, observation.Row) || live.Receipt.Text != observation.Text) Retire(close: true);
        }
        void Changed(object? sender, PropertyChangedEventArgs args) => CheckCurrent();
        void RowsChanged(object? sender, NotifyCollectionChangedEventArgs args) => CheckCurrent();
        void BodyChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs args) => CheckCurrent();
        ToolTip.AddToolTipOpeningHandler(link, (_, _) =>
        {
            Retire(close: false);
            if (Current() is not { } current) return;
            observedOwner = current.Owner;
            observedTurn = current.Turn;
            visit = current.Owner.ComposerDraftVisit;
            observation = current.Receipt;
            observedOwner.PropertyChanged += Changed;
            observedOwner.InspectorRecentPullRequests.CollectionChanged += RowsChanged;
            observedTurn.PropertyChanged += Changed;
            PropertyChanged += BodyChanged;
            // Literal string only, not a new Markdown/link/card activation.
            ToolTip.SetTip(link, current.Receipt.Text);
            CheckCurrent();
        });
        // Avalonia's Open internally calls Close before creating its popup.
        // That can raise ToolTipClosing while IsOpen is still true. Retire
        // only an actual attached IsOpen=false transition, not that internal
        // pre-open notification (otherwise freshly set literal Tip is lost).
        link.PropertyChanged += (_, args) =>
        {
            if (args.Property == ToolTip.IsOpenProperty && !ToolTip.GetIsOpen(link))
                Retire(close: false);
        };
        link.DetachedFromVisualTree += (_, _) => Retire(close: true);
        link.DataContextChanged += (_, _) => { if (observedOwner is not null) Retire(close: true); };
        return link;
    }
}
