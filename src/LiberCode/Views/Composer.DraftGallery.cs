using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private CancellationTokenSource? _draftGalleryLifetime;

    private sealed record DraftGalleryMember(Button Button, Image Image, ComposerAttachment Attachment, Bitmap Bitmap);
    private sealed record DraftGalleryOffer(MainWindowViewModel Workspace, Window Owner, ItemsControl List,
        DraftGalleryMember[] Members, ImagePreviewWindow.ViewedFrame[] Frames, int Selected, Func<bool> Current);

    private void AddDraftImageGalleryAction(Button button, ContextMenu menu)
    {
        var browse = new MenuItem { Name = "BrowseDraftImages" };
        menu.Items.Add(browse);
        DraftGalleryOffer? offered = null;
        Action? releaseOffer = null;
        void ClearOffer()
        {
            offered = null;
            releaseOffer?.Invoke();
            releaseOffer = null;
            browse.IsEnabled = false;
        }

        menu.Opening += (_, _) =>
        {
            ClearOffer();
            browse.Header = UiText.IsEnglish ? "Browse draft images…" : "浏览草稿中的图片…";
            offered = CaptureDraftGallery(button);
            browse.IsVisible = browse.IsEnabled = offered is not null;
            if (offered is { } receipt)
            {
                // An intervening move/removal/rebind permanently retires this
                // offer, even if the same objects are mounted again before click.
                releaseOffer = ObserveDraftGallery(receipt, ClearOffer);
                if (!receipt.Current()) ClearOffer();
            }
        };
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!menu.IsOpen) ClearOffer();
        });
        browse.Click += async (_, args) =>
        {
            if (offered is not { } receipt || _draftGalleryLifetime is not null || !receipt.Current()) return;
            ClearOffer();
            args.Handled = true;
            using var lifetime = new CancellationTokenSource();
            _draftGalleryLifetime = lifetime;
            var release = ObserveDraftGallery(receipt, lifetime.Cancel);
            try
            {
                if (receipt.Current())
                    await ImagePreviewWindow.ShowViewedGalleryAsync(receipt.Owner, receipt.Frames, receipt.Selected, lifetime.Token);
            }
            finally
            {
                release();
                if (ReferenceEquals(_draftGalleryLifetime, lifetime)) _draftGalleryLifetime = null;
            }
        };
    }

    private Action ObserveDraftGallery(DraftGalleryOffer receipt, Action invalidate)
    {
        receipt.Owner.Closed += OwnerClosed;
        receipt.Workspace.PropertyChanged += OwnerChanged;
        receipt.Workspace.Attachments.CollectionChanged += AttachmentsChanged;
        DataContextChanged += Rebound;
        DetachedFromVisualTree += Detached;
        receipt.List.DataContextChanged += Rebound;
        receipt.List.DetachedFromVisualTree += Detached;
        foreach (var member in receipt.Members)
        {
            member.Button.DataContextChanged += Rebound;
            member.Button.DetachedFromVisualTree += Detached;
            member.Image.DataContextChanged += Rebound;
            member.Image.DetachedFromVisualTree += Detached;
        }

        // Avalonia computes effective visibility from public IsVisible
        // values on the exact mounted visual chain. Observe only those
        // ancestors, once each, instead of an inaccessible framework event.
        var visuals = new HashSet<Visual>(ReferenceEqualityComparer.Instance) { receipt.Owner };
        WatchChain(this);
        WatchChain(receipt.List);
        foreach (var member in receipt.Members)
        {
            WatchChain(member.Button);
            WatchChain(member.Image);
        }
        foreach (var visual in visuals) visual.PropertyChanged += VisualChanged;

        void WatchChain(Visual visual)
        {
            visuals.Add(visual);
            foreach (var ancestor in visual.GetVisualAncestors())
            {
                visuals.Add(ancestor);
                if (ReferenceEquals(ancestor, receipt.Owner)) break;
            }
        }

        return () =>
        {
            foreach (var visual in visuals) visual.PropertyChanged -= VisualChanged;
            foreach (var member in receipt.Members)
            {
                member.Image.DetachedFromVisualTree -= Detached;
                member.Image.DataContextChanged -= Rebound;
                member.Button.DetachedFromVisualTree -= Detached;
                member.Button.DataContextChanged -= Rebound;
            }
            receipt.List.DetachedFromVisualTree -= Detached;
            receipt.List.DataContextChanged -= Rebound;
            DetachedFromVisualTree -= Detached;
            DataContextChanged -= Rebound;
            receipt.Workspace.Attachments.CollectionChanged -= AttachmentsChanged;
            receipt.Workspace.PropertyChanged -= OwnerChanged;
            receipt.Owner.Closed -= OwnerClosed;
        };

        void OwnerClosed(object? sender, EventArgs closed) => invalidate();

        void OwnerChanged(object? sender, PropertyChangedEventArgs changed)
        {
            if (!receipt.Current()) invalidate();
        }

        // Collection changes retire even a remove-then-reinsert of the
        // same object. A fresh right-click is required for a new snapshot.
        void AttachmentsChanged(object? sender, NotifyCollectionChangedEventArgs changed) => invalidate();
        void Rebound(object? sender, EventArgs changed) => invalidate();
        void Detached(object? sender, VisualTreeAttachmentEventArgs detached) => invalidate();
        void VisualChanged(object? sender, AvaloniaPropertyChangedEventArgs changed)
        {
            // The ancestor's own false visibility is decisive even if
            // notification arrives before descendants recompute visibility.
            if (changed.Property == Visual.IsVisibleProperty && sender is Visual { IsVisible: false })
                invalidate();
            else if ((changed.Property == Image.SourceProperty || changed.Property == ItemsControl.ItemsSourceProperty) &&
                     !receipt.Current())
                invalidate();
        }
    }

    private DraftGalleryOffer? CaptureDraftGallery(Button button)
    {
        if (_draftGalleryLifetime is not null || DataContext is not MainWindowViewModel workspace ||
            workspace.ComposerContextId is not { } context || TopLevel.GetTopLevel(this) is not Window owner ||
            button.DataContext is not ComposerAttachment selected || !selected.IsImage ||
            !button.Classes.Contains("draftGalleryImage") ||
            button.GetVisualAncestors().OfType<ItemsControl>().FirstOrDefault(list => list.Name == "DraftAttachmentList")
                is not { } attachmentList ||
            !ReferenceEquals(attachmentList.ItemsSource, workspace.Attachments))
            return null;
        var visit = workspace.ComposerDraftVisit;
        var cards = workspace.Attachments.ToArray();
        if (cards.Length is < 2 or > ComposerAttachment.MaxCount) return null;
        var mounted = new Dictionary<ComposerAttachment, Button>(ReferenceEqualityComparer.Instance);
        foreach (var cardButton in attachmentList.GetVisualDescendants().OfType<Button>())
        {
            if (cardButton.Classes.Contains("draftGalleryImage") && cardButton.IsEffectivelyVisible &&
                cardButton.DataContext is ComposerAttachment card && !mounted.TryAdd(card, cardButton))
                return null;
        }

        var members = new List<DraftGalleryMember>();
        var index = -1;
        var seen = new HashSet<ComposerAttachment>(ReferenceEqualityComparer.Instance);
        foreach (var card in cards)
        {
            if (!seen.Add(card)) return null;
            if (!card.IsImage) continue;
            // Never materialize a lazy thumb, read an attachment, or silently
            // describe an incomplete set as the full current draft gallery.
            if (members.Count == 32 || !mounted.TryGetValue(card, out var cardButton) ||
                card.CachedPreview is not { } bitmap ||
                cardButton.GetVisualDescendants().OfType<Image>().Where(image => image.IsEffectivelyVisible).Take(2).ToArray()
                    is not [var image] ||
                !ReferenceEquals(image.Source, bitmap)) return null;
            if (ReferenceEquals(card, selected) && ReferenceEquals(cardButton, button)) index = members.Count;
            members.Add(new(cardButton, image, card, bitmap));
        }

        bool Current() => workspace.IsAssistantProgressHostOpen && ReferenceEquals(DataContext, workspace) && workspace.ComposerContextId == context &&
            workspace.ComposerDraftVisit == visit &&
            owner.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner) && IsEffectivelyVisible &&
            attachmentList.IsEffectivelyVisible && this.IsVisualAncestorOf(attachmentList) &&
            ReferenceEquals(attachmentList.DataContext, workspace) &&
            ReferenceEquals(attachmentList.ItemsSource, workspace.Attachments) &&
            workspace.Attachments.SequenceEqual(cards, ReferenceEqualityComparer.Instance) &&
            members.All(member => member.Button.IsEffectivelyVisible && member.Image.IsEffectivelyVisible &&
                attachmentList.IsVisualAncestorOf(member.Button) && member.Button.IsVisualAncestorOf(member.Image) &&
                ReferenceEquals(member.Button.DataContext, member.Attachment) &&
                ReferenceEquals(member.Image.DataContext, member.Attachment) &&
                ReferenceEquals(member.Attachment.CachedPreview, member.Bitmap) &&
                ReferenceEquals(member.Image.Source, member.Bitmap));

        return index >= 0 && members.Count >= 2 && Current()
            ? new(workspace, owner, attachmentList, members.ToArray(),
                members.Select(member => new ImagePreviewWindow.ViewedFrame(member.Attachment.DisplayName, member.Bitmap)).ToArray(), index, Current)
            : null;
    }
}
