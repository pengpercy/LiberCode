using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void AddDiffReplacementReviewAction(ContextMenu menu, Control source, Grid row, StackPanel fileView,
        MainWindowViewModel vm, DiffFileGroupViewModel file, DiffLine line, Window owner, long visit, Func<bool> current)
    {
        if (vm.CaptureDiffReplacementReview(file, line) is not { } replacement) return;
        var oldRows = fileView.GetVisualDescendants().OfType<Grid>().Where(candidate =>
            candidate.Name == "DiffChangeLineRow" && ReferenceEquals(candidate.DataContext, replacement.Before)).Take(2).ToArray();
        if (oldRows.Length != 1) return;
        var beforeRow = oldRows[0];
        bool Mounted() => visit == _reviewViewGeneration && current() && replacement.Current() &&
            ReferenceEquals(row.DataContext, replacement.After) &&
            ReferenceEquals(beforeRow.DataContext, replacement.Before) &&
            fileView.IsVisualAncestorOf(beforeRow) && beforeRow.IsEffectivelyVisible &&
            beforeRow.Bounds is { Width: > 0, Height: > 0 } &&
            ReferenceEquals(TopLevel.GetTopLevel(beforeRow), owner);
        if (!Mounted()) return;

        var action = new MenuItem
        {
            Name = "CopyDiffReplacementReview",
            Header = UiText.IsEnglish ? "Copy before/after review note…" : "复制变更前后评审备注…"
        };
        menu.Items.Add(action);
        WireGuardedDiffReviewAction(menu, action, owner, visit, Mounted, source, row, [beforeRow], owns =>
        {
            var label = UiText.IsEnglish
                ? FormattableString.Invariant($"Before L{replacement.OldNumber} → after L{replacement.NewNumber}")
                : FormattableString.Invariant($"变更前 L{replacement.OldNumber} → 变更后 L{replacement.NewNumber}");
            return new(vm, replacement.Path, 0, replacement.NewNumber, owns,
                token => Task.FromResult(!token.IsCancellationRequested && owns()),
                (first, last, note) => first == replacement.NewNumber && last == first ? replacement.Create(note) : null,
                FixedLabel: label, GuardedHandoff: true);
        });
    }

    // Exact mounted-row lifetime and guarded clipboard handoff are shared by
    // passive original-side review actions. A visually restored row cannot
    // restore a retired grant, including during synchronous clipboard Starting.
    private void WireGuardedDiffReviewAction(ContextMenu menu, MenuItem action, Window owner, long visit,
        Func<bool> mounted, Control source, Grid row, Grid[] extraRows,
        Func<Func<bool>, ReviewCopyDialogSource> dialogSource)
    {
        var watched = new HashSet<Visual>(ReferenceEqualityComparer.Instance);
        var retired = false;
        var dialogOwnsWatch = false;
        void VisibilityChanged(object? _, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Visual.IsVisibleProperty) retired = true;
        }
        void Detached(object? _, VisualTreeAttachmentEventArgs __) => retired = true;
        void ContextChanged(object? _, EventArgs __) => retired = true;
        void StopWatch()
        {
            foreach (var visual in watched)
            {
                visual.PropertyChanged -= VisibilityChanged;
                visual.DetachedFromVisualTree -= Detached;
            }
            watched.Clear();
            source.DataContextChanged -= ContextChanged;
            row.DataContextChanged -= ContextChanged;
            foreach (var extra in extraRows) extra.DataContextChanged -= ContextChanged;
        }
        menu.Opened += (_, _) =>
        {
            if (watched.Count != 0 || retired || !mounted()) { retired = true; return; }
            watched.Add(source);
            watched.UnionWith(source.GetVisualAncestors());
            foreach (var extra in extraRows)
            {
                watched.Add(extra);
                watched.UnionWith(extra.GetVisualAncestors());
            }
            foreach (var visual in watched)
            {
                visual.PropertyChanged += VisibilityChanged;
                visual.DetachedFromVisualTree += Detached;
            }
            source.DataContextChanged += ContextChanged;
            row.DataContextChanged += ContextChanged;
            foreach (var extra in extraRows) extra.DataContextChanged += ContextChanged;
        };
        menu.Closed += (_, _) =>
        {
            // Physical activation consumes the menu while it is still open.
            // Dismissal must synchronously retire an unconsumed retained item.
            if (!dialogOwnsWatch)
            {
                retired = true;
                StopWatch();
            }
        };
        action.Click += async (_, _) =>
        {
            bool OwnsPair() => !retired && watched.Count != 0 && mounted();
            if (dialogOwnsWatch || !menu.IsOpen || !OwnsPair()) return;
            dialogOwnsWatch = true;
            try
            {
                await ShowReviewCopyDialogAsync(owner, dialogSource(OwnsPair), visit);
            }
            finally
            {
                retired = true;
                StopWatch();
            }
        };
    }
}
