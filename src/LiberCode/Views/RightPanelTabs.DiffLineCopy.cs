using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private bool _diffLineReviewMenuWired;
    private Control? _pendingKeyboardDiffReviewMenu;
    // Set by the mounted smoke only when diagnosing physical keyboard delivery.
    internal Action<string>? DiffLineReviewKeyboardTrace { get; set; }

    private void InitializeDiffLine(object? sender, RoutedEventArgs args)
    {
        if (sender is not Grid row) return;
        row.DataContextChanged -= RefreshDiffLineCutNote;
        row.DataContextChanged += RefreshDiffLineCutNote;
        RefreshDiffLineCutNote(row, EventArgs.Empty);
        WireDiffLineReviewCopy(row);
        InitializeDiffWrapRow(row);
        InitializeDiffSyntaxRow(row);
    }

    private void WireDiffLineReviewCopy(Grid row)
    {
        if (row.Children.OfType<TextBlock>().FirstOrDefault(child => Grid.GetColumn(child) == 1) is { } gutter)
            gutter.Classes.Set("diffReviewLineGutter", true);
        if (_diffLineReviewMenuWired) return;
        _diffLineReviewMenuWired = true;
        AddHandler(ContextRequestedEvent, RequestDiffLineReview, RoutingStrategies.Bubble);
        AddHandler(KeyUpEvent, RequestDiffLineReviewFromKey, RoutingStrategies.Tunnel);
    }

    private void RequestDiffLineReview(object? sender, ContextRequestedEventArgs args)
    {
        if (args.Handled || args.Source is not Control source) return;
        var pointer = args.TryGetPosition(source, out _);
        if ((!pointer && ReferenceEquals(_pendingKeyboardDiffReviewMenu, source)) ||
            TryOpenDiffLineReviewMenu(source, pointer))
            args.Handled = true;
    }

    private void RequestDiffLineReviewFromKey(object? sender, KeyEventArgs args)
    {
        if (args.Source is not SelectableTextBlock source) return;
        var platformChords = Application.Current?.PlatformSettings?.HotkeyConfiguration.OpenContextMenu;
        if (!(args.Key == Key.F10 && args.KeyModifiers == KeyModifiers.Shift) &&
            platformChords?.Any(chord => chord.Key == args.Key && chord.KeyModifiers == args.KeyModifiers) != true)
        {
            DiffLineReviewKeyboardTrace?.Invoke("key-not-matched");
            return;
        }
        if (args.Handled || !source.IsFocused)
        {
            DiffLineReviewKeyboardTrace?.Invoke(args.Handled ? "key-handled-before-view" : "text-not-focused");
            return;
        }
        DiffLineReviewKeyboardTrace?.Invoke("key-matched");
        if (TryOpenDiffLineReviewMenu(source, pointer: false, afterKeyRelease: true)) args.Handled = true;
    }

    private bool TryOpenDiffLineReviewMenu(Control source, bool pointer, bool afterKeyRelease = false)
    {
        if (source.GetVisualAncestors().OfType<Grid>().FirstOrDefault(parent => parent.Name == "DiffChangeLineRow")
                is not { DataContext: DiffLine line } row ||
            row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow")
                is not { DataContext: DiffFileGroupViewModel file } fileView ||
            _workspace is not { } vm || TopLevel.GetTopLevel(source) is not Window owner)
            return Refuse("row-owner");

        // Mouse requests target just the line number; keep the source text's
        // own mouse gestures. Keyboard uses its existing focus, adding no stop.
        if (pointer)
        {
            if (source is not TextBlock gutter || !gutter.Classes.Contains("diffReviewLineGutter") ||
                !row.Children.Contains(gutter)) return false;
        }
        else if (source is not SelectableTextBlock { IsFocused: true } body ||
                 !row.Children.Contains(body) || Grid.GetColumn(body) != 2 ||
                 !ReferenceEquals(owner.FocusManager?.GetFocusedElement(), body))
            return Refuse("focus-owner");

        var review = vm.CaptureDiffLineReview(file, line);
        var deleted = review is null ? vm.CaptureDeletedDiffReview(file, line) : null;
        if (review is null && deleted is null) return Refuse("source-receipt");
        var visit = _reviewViewGeneration;
        bool Current() => ReferenceEquals(_workspace, vm) && ReferenceEquals(DataContext, vm) &&
            ReferenceEquals(row.DataContext, line) && ReferenceEquals(fileView.DataContext, file) &&
            fileView.IsVisualAncestorOf(row) && row.IsVisualAncestorOf(source) &&
            this.IsVisualAncestorOf(fileView) && ReferenceEquals(TopLevel.GetTopLevel(source), owner) &&
            source.IsEffectivelyVisible && (review?.Current() ?? deleted!.Current());
        if (!Current()) return Refuse("mounted-receipt");

        var action = new MenuItem
        {
            Name = deleted is null ? "CopyDiffLineReview" : "CopyDeletedDiffReview",
            Header = deleted is null
                ? UiText.IsEnglish ? "Copy review note for this line…" : "复制此行评审备注…"
                : UiText.IsEnglish ? "Copy review note for deleted line…" : "复制删除行评审备注…"
        };
        var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        menu.Items.Add(action);
        if (deleted is null) action.Click += CopyReview;
        else
        {
            bool MountedDeleted() => visit == _reviewViewGeneration && Current();
            WireGuardedDiffReviewAction(menu, action, owner, visit, MountedDeleted, source, row, [], owns =>
            {
                var label = UiText.IsEnglish
                    ? FormattableString.Invariant($"Before L{deleted.OldNumber} (deleted)")
                    : FormattableString.Invariant($"变更前 L{deleted.OldNumber}（已删除）");
                return new(vm, deleted.Path, 0, deleted.OldNumber, owns,
                    token => Task.FromResult(!token.IsCancellationRequested && owns()),
                    (first, last, note) => first == deleted.OldNumber && last == first ? deleted.Create(note) : null,
                    FixedLabel: label, GuardedHandoff: true);
            });
        }
        if (vm.CaptureDiffRangeReview(file, line) is { } range)
        {
            var rangeAction = new MenuItem
            {
                Name = "CopyDiffRangeReview",
                Header = UiText.IsEnglish ? "Copy review note for a line range…" : "复制行范围评审备注…"
            };
            menu.Items.Add(rangeAction);
            // A range receipt is not restored by hiding/re-showing or recycling
            // its original mounted row while the modal is open.
            var watched = new List<Visual>();
            var rangeRetired = false;
            var dialogOwnsWatch = false;
            void VisibilityChanged(object? _, AvaloniaPropertyChangedEventArgs change)
            {
                if (change.Property == Visual.IsVisibleProperty) rangeRetired = true;
            }
            void Detached(object? _, VisualTreeAttachmentEventArgs __) => rangeRetired = true;
            void ContextChanged(object? _, EventArgs __) => rangeRetired = true;
            void StopWatch()
            {
                foreach (var visual in watched)
                {
                    visual.PropertyChanged -= VisibilityChanged;
                    visual.DetachedFromVisualTree -= Detached;
                }
                watched.Clear();
                source.DataContextChanged -= ContextChanged;
            }
            menu.Opened += (_, _) =>
            {
                if (watched.Count != 0 || rangeRetired || !Current() || !range.Current())
                {
                    rangeRetired = true;
                    return;
                }
                watched.Add(source);
                watched.AddRange(source.GetVisualAncestors());
                foreach (var visual in watched)
                {
                    visual.PropertyChanged += VisibilityChanged;
                    visual.DetachedFromVisualTree += Detached;
                }
                source.DataContextChanged += ContextChanged;
            };
            menu.Closed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!dialogOwnsWatch && !menu.IsOpen)
                {
                    rangeRetired = true;
                    StopWatch();
                }
            });
            rangeAction.Click += async (_, _) =>
            {
                bool OwnsRange() => !rangeRetired && watched.Count != 0 && Current() && range.Current();
                if (dialogOwnsWatch || !OwnsRange()) return;
                dialogOwnsWatch = true;
                try
                {
                    await ShowReviewCopyDialogAsync(owner, new(vm, range.Path, 0, null, OwnsRange,
                        token => Task.FromResult(!token.IsCancellationRequested && OwnsRange()), range.Create,
                        RangeFirst: range.First, RangeLast: range.Last, InitialLine: range.Anchor), visit);
                }
                finally
                {
                    rangeRetired = true;
                    StopWatch();
                }
            };
        }
        AddDiffReplacementReviewAction(menu, source, row, fileView, vm, file, line, owner, visit, Current);
        if (!pointer)
        {
            menu.Closed += (_, _) => DiffLineReviewKeyboardTrace?.Invoke("menu-closed");
            menu.Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (menu.IsOpen && Current() && action.IsEffectivelyVisible)
                {
                    DiffLineReviewKeyboardTrace?.Invoke("menu-loaded");
                    var focused = action.Focus();
                    DiffLineReviewKeyboardTrace?.Invoke(focused ? "menu-focus-ok" : "menu-focus-refused");
                }
                else DiffLineReviewKeyboardTrace?.Invoke("menu-not-mounted");
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        if (afterKeyRelease)
        {
            // Let this event finish on the focused source. Opening on key-down
            // transfers focus while the corresponding key release is still pending.
            _pendingKeyboardDiffReviewMenu = source;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_pendingKeyboardDiffReviewMenu, source)) return;
                _pendingKeyboardDiffReviewMenu = null;
                if (visit == _reviewViewGeneration && Current() && source.IsFocused &&
                    ReferenceEquals(owner.FocusManager?.GetFocusedElement(), source))
                    Open();
                else DiffLineReviewKeyboardTrace?.Invoke("keyboard-owner-lost-before-open");
            }, Avalonia.Threading.DispatcherPriority.Input);
        }
        else Open();
        return true;

        void Open()
        {
            menu.Open(source);
            if (!pointer) DiffLineReviewKeyboardTrace?.Invoke(menu.IsOpen ? "menu-open" : "menu-open-rejected");
        }

        bool Refuse(string stage)
        {
            if (!pointer) DiffLineReviewKeyboardTrace?.Invoke(stage);
            return false;
        }

        async void CopyReview(object? item, RoutedEventArgs clicked)
        {
            action.Click -= CopyReview;
            if (review is null) return;
            await ShowReviewCopyDialogAsync(owner, new(vm, review.Path, 0, review.Number, Current, token =>
                Task.FromResult(!token.IsCancellationRequested && Current()), (first, _, note) =>
                    FileReviewComment.CreateSingleReviewedLine(review.Path, first, review.Source, note)), visit);
        }
    }

    private void RefreshDiffLineCutNote(object? sender, EventArgs args)
    {
        if (sender is not Grid row) return;
        // Rebuild only the needed slots. The original source stays row 0;
        // passive EOF evidence and clipping actions each have their own row.
        // Ordinary rows retain the implicit single-row layout after recycling.
        if (row.Children.LastOrDefault() is StackPanel { Name: "DiffLineCutActions" } previous)
            row.Children.Remove(previous);
        if (row.RowDefinitions.Count != 0) row.RowDefinitions.Clear();
        if (row.DataContext is not DiffLine line) return;
        var note = line.CutNote;
        if (line.HasMissingNewline || note is not null)
            row.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        if (line.HasMissingNewline)
            row.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        if (note is null) return;
        var copy = new Button
        {
            Name = "CopyCompleteDiffLine", Classes = { "ghost" }, FontSize = 11.5,
            Padding = new Thickness(4, 2), Content = UiText.T("复制整行"), Tag = line
        };
        copy.Click += CopyCompleteDiffLineClick;
        var actions = new StackPanel
        {
            Name = "DiffLineCutActions", Orientation = Orientation.Horizontal,
            Spacing = 6, Margin = new Thickness(4, 0, 10, 2),
            Children =
            {
                new TextBlock { Name = "DiffLineCutNote", Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 11.5, Text = note },
                copy
            }
        };
        row.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetColumn(actions, 2);
        Grid.SetRow(actions, line.HasMissingNewline ? 2 : 1);
        row.Children.Add(actions);
    }

    private async void CopyCompleteDiffLineClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Tag: DiffLine line } button ||
            _workspace is not { } vm || TopLevel.GetTopLevel(this) is not Window owner ||
            button.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow")
                ?.DataContext is not DiffFileGroupViewModel file) return;
        bool Current() => ReferenceEquals(_workspace, vm) && ReferenceEquals(button.DataContext, line) &&
            this.IsVisualAncestorOf(button) && ReferenceEquals(TopLevel.GetTopLevel(button), owner) &&
            button.IsEffectivelyVisible && vm.OwnsDiffLineCopy(file, line);

        if (!Current()) return;
        args.Handled = true;
        button.IsEnabled = false;
        try
        {
            // No later disk read; never put a shortened value on the clipboard.
            if (!Current()) return;
            if (!GitHunkLinePreview.FitsClipboard(line.Source))
                button.Content = UiText.T("本行超过 1 MiB，未复制");
            else
            {
                bool copied;
                try { copied = await WriteInspectorClipboardAsync(owner, line.Source); }
                catch (Exception) { copied = false; }
                if (!Current()) return;
                button.Content = UiText.T(copied ? "已复制整行" : "复制失败，请重试");
            }
            await Task.Delay(1100);
        }
        finally
        {
            button.Content = UiText.T("复制整行");
            button.IsEnabled = true;
        }
    }
}
