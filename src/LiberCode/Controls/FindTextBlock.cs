using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using LiberCode.Core.Orchestration;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class FindTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<string?> FindQueryProperty =
        AvaloniaProperty.Register<FindTextBlock, string?>(nameof(FindQuery));

    private (int Offset, int Length)[]? _findSpans;
    private List<(int Offset, string Label)>? _inlineLabels;
    private int? _dragStart;
    private IPointer? _hardBreakSelectionPointer;
    private List<(int Offset, Func<bool> Active)>? _rawCitations;
    internal bool IsSelectingText => _dragStart is not null;
    private Control[]? _quoteActions;
    private MenuItem? _copyMenuItem;
    private MenuItem? _refillPromptMenuItem;
    private Separator? _refillPromptSeparator;

    public static readonly StyledProperty<bool> CanRefillPromptProperty =
        AvaloniaProperty.Register<FindTextBlock, bool>(nameof(CanRefillPrompt));

    public bool CanRefillPrompt
    {
        get => GetValue(CanRefillPromptProperty);
        set => SetValue(CanRefillPromptProperty, value);
    }

    public event EventHandler<RoutedEventArgs>? RefillPromptRequested;

    static FindTextBlock() => AffectsRender<FindTextBlock>(FindQueryProperty);

    public FindTextBlock()
    {
        ContextRequested += ShowTextMenu;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    // File lines keep native selection, keyboard and context-menu behavior. The preview
    // supplies a single literal range in display coordinates, without chat text folding.
    public bool IsSourceLine { get; set; }

    internal void MarkPreviewSpan(string? query, int offset = 0)
    {
        FindQuery = query;
        MarkActiveFindOffset(query is null ? null : offset);
        _findSpans = query is null ? null : [(offset, query.Length)];
    }

    internal MarkdownBody? SelectionOwner { get; init; }
    internal string SelectionSeparator { get; set; } = "\n\n";
    internal string? SelectionListMarker { get; set; }
    internal int SelectionHeadingLevel { get; set; }
    internal int ListCodeLeadIndex { get; set; } = -1;
    internal FindTextBlock? QuotedFenceLead { get; set; }
    internal int TextLength => Text?.Length ?? Inlines?.Text?.Length ?? 0;

    public string? FindQuery
    {
        get => GetValue(FindQueryProperty);
        set => SetValue(FindQueryProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == FindQueryProperty || change.Property == TextProperty)
            _findSpans = null;
        if (change.Property == DataContextProperty || change.Property == TextProperty)
            _sourceSelectionMark = null;
        if (change.Property == DataContextProperty && _authoredHardBreaks is not null)
            RetireHardBreakSelection();
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty || change.Property == TextProperty) RetireSourceSyntaxIfChanged();
        if (change.Property == ChatPlainTextProperty)
        {
            ApplyChatPlainTextDirection();
            RenderChatPlainText(ChatPlainText);
        }
        else if (change.Property == UseChatProseDirectionProperty)
            ApplyChatPlainTextDirection();
        else if (change.Property == RenderAuthoredStrikethroughProperty)
            RenderChatPlainText(ChatPlainText);
        else if (change.Property == WorkLogOutputProperty)
            RenderWorkLogOutput();
        else if (change.Property == DataContextProperty && _workLogOutputActive)
        {
            // A recycled row must not transfer a selection to its new owner.
            SelectionStart = SelectionEnd = 0;
            _findSpans = null;
        }
    }

    internal (int Offset, int Length)[] FindSpans()
    {
        if (_findSpans is not null) return _findSpans;
        if (IsSourceLine) return [];
        var query = FindQuery?.Trim();
        if (string.IsNullOrEmpty(query)) return [];
        // A native follow-up's formatting spans are text, not an embedded
        // control. Only controls take a replacement-character layout slot.
        var text = Text ?? string.Concat(Inlines?.Select(LayoutText) ?? []);
        return _findSpans = ThreadFind.LayoutOccurrences(text, query, _inlineLabels,
            ordinaryProse: ChatPlainText is not null).ToArray();

        static string LayoutText(Inline inline) => inline switch
        {
            Run run => run.Text ?? "",
            Avalonia.Controls.Documents.Span span => string.Concat(span.Inlines.Select(LayoutText)),
            _ => "\uFFFC",
        };
    }

    // The Files preview marks one active hit without changing the native text selection.
    internal int? ActiveFindOffset { get; private set; }

    internal void MarkActiveFindOffset(int? offset)
    {
        if (ActiveFindOffset == offset) return;
        ActiveFindOffset = offset;
        InvalidateVisual();
    }

    internal Rect BoundsForOffset(int offset) => TextLayout.HitTestTextPosition(offset);

    internal int OffsetAt(Point position)
    {
        var hit = TextLayout.HitTestPoint(position - new Point(Padding.Left, Padding.Top));
        return Math.Clamp(hit.TextPosition, 0, TextLength);
    }

    internal void AddRawCitation(int offset, Func<bool> active) =>
        (_rawCitations ??= []).Add((offset, active));

    internal void AddInlineLabel(int offset, string label)
    {
        (_inlineLabels ??= []).Add((offset, label));
        _findSpans = null;
    }

    internal string CopyText()
    {
        var selected = SelectedText;
        if (selected.Length == 0) return selected;
        var start = Math.Min(SelectionStart, SelectionEnd);
        if (_authoredContextLabels is { } contextLabels)
            return contextLabels.CopyRawRange(AuthoredDisplayOffset(start), AuthoredDisplayOffset(Math.Max(SelectionStart, SelectionEnd)));
        if (_authoredWebLinks is { } webLinks)
            return webLinks.CopyRawRange(AuthoredDisplayOffset(start), AuthoredDisplayOffset(Math.Max(SelectionStart, SelectionEnd)));
        if (_authoredFileCode is { } fileCode)
            return fileCode.CopyRawRange(AuthoredDisplayOffset(start), AuthoredDisplayOffset(Math.Max(SelectionStart, SelectionEnd)));
        if (_authoredStrike is { } authored)
            return authored.CopyRawRange(AuthoredDisplayOffset(start), AuthoredDisplayOffset(Math.Max(SelectionStart, SelectionEnd)));
        if (_authoredHardBreaks is { } hardBreaks)
            return hardBreaks.CopyRawRange(start, Math.Max(SelectionStart, SelectionEnd));
        // The gutter isn't a selected character. Include the displayed item
        // marker only when the user selected from the start of this item.
        var marker = start == 0 ? SelectionListMarker : null;
        if (_inlineLabels is null) return marker is null ? selected : marker + selected;

        // TextLayout reserves one character for each embedded file chip or link.
        var copied = new System.Text.StringBuilder().Append(marker);
        var consumed = 0;
        foreach (var (offset, label) in _inlineLabels)
        {
            var index = offset - start;
            if (index < 0) continue;
            if (index >= selected.Length) break;
            copied.Append(selected, consumed, index - consumed).Append(label);
            consumed = index + 1;
        }
        return copied.Append(selected, consumed, selected.Length - consumed).ToString();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        // An enabled citation button owns its press, including the drag
        // threshold. Do not move text selection capture onto the parent.
        if (InlineFileChip.IsEditorCitationPointerSource(e.Source) || InlineCodeSelection.OwnsInput(e.Source) ||
            OwnsAuthoredFilePillPointerSource(e.Source)) return;
        var pointer = e.GetCurrentPoint(this).Properties;
        // The selectable paragraph would otherwise capture the right press
        // and receive the menu request instead of the exact embedded link.
        if (pointer.PointerUpdateKind == PointerUpdateKind.RightButtonPressed &&
            ChatBrowserLink.OwnsMarkdownCopyPointerSource(this, e.Source)) return;
        var isLeft = pointer.IsLeftButtonPressed;
        if (isLeft) SelectionOwner?.ClearBlockSelection();
        base.OnPointerPressed(e);
        if (!IsSourceLine && isLeft && e.ClickCount == 3 && e.Pointer.Type == PointerType.Mouse &&
            _rawCitations is { Count: > 0 })
        {
            var hit = OffsetAt(e.GetPosition(this));
            var lines = TextLayout.TextLines;
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var start = line.FirstTextSourceIndex;
                var end = Math.Min(TextLength, start + line.Length - line.NewLineLength);
                if (hit < start || hit >= end && (i != lines.Count - 1 || hit != end)) continue;
                if (hit >= end || !_rawCitations.Any(c => c.Offset >= start && c.Offset < end && c.Active())) break;
                SetCurrentValue(SelectionStartProperty, start);
                SetCurrentValue(SelectionEndProperty, end);
                e.Handled = true;
                break;
            }
        }
        if (_authoredHardBreaks is not null && isLeft && e.Pointer.Captured == this)
            _hardBreakSelectionPointer = e.Pointer;
        _dragStart = isLeft && e.ClickCount == 1 && e.Pointer.Type == PointerType.Mouse ? SelectionStart : null;
        if (_dragStart is { } blankStart) SelectionOwner?.BeginExplicitBlankDrag(this, e.Pointer, blankStart);
    }

    internal void BeginSelectionFromGap(PointerPressedEventArgs e)
    {
        Focus(NavigationMethod.Pointer);
        OnPointerPressed(e);
    }

    internal static void DismissSelectionOnBackgroundPress(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is FindTextBlock || InlineCodeSelection.OwnsInput(e.Source) || sender is not Control surface ||
            e.GetCurrentPoint(surface).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            TopLevel.GetTopLevel(surface)?.FocusManager?.GetFocusedElement() is not FindTextBlock focused)
            return;

        focused.SelectionOwner?.ClearBlockSelection();
        focused.ClearSelection();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragStart is { } start && e.Pointer.Captured == this && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            SelectionOwner?.ExtendSelection(this, start, e.GetPosition(SelectionOwner), e.Pointer) == true)
        {
            e.Handled = true;
            return;
        }
        base.OnPointerMoved(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var selectedByMouse = _dragStart is not null && e.InitialPressMouseButton == MouseButton.Left;
        if (selectedByMouse && _dragStart is { } start && SelectionOwner is { } owner)
            owner.ConfirmExplicitBlankRelease(this, start, e.Pointer, e.GetPosition(owner));
        else SelectionOwner?.LoseExplicitBlankCapture(this, e.Pointer);
        _dragStart = null;
        if (ReferenceEquals(_hardBreakSelectionPointer, e.Pointer)) _hardBreakSelectionPointer = null;
        // Right-click opens the text menu without moving the selection.
        if (!IsSourceLine && e.InitialPressMouseButton == MouseButton.Right && e.Pointer.Captured == this)
            e.Pointer.Capture(null);
        base.OnPointerReleased(e);
        if (selectedByMouse && SelectionStart != SelectionEnd && CanCopy && !IsSourceLine &&
            Classes.Contains("markdownProse") && SelectionOwner is { HasBlockSelection: false } &&
            TopLevel.GetTopLevel(this) is MainWindow window)
            window.ShowTranscriptSelectionAction(this, e.GetPosition(this));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (ReferenceEquals(_hardBreakSelectionPointer, e.Pointer)) _hardBreakSelectionPointer = null;
        SelectionOwner?.LoseExplicitBlankCapture(this, e.Pointer);
        base.OnPointerCaptureLost(e);
    }

    private void RetireHardBreakSelection()
    {
        var pointer = _hardBreakSelectionPointer;
        _hardBreakSelectionPointer = null;
        _dragStart = null;
        if (pointer?.Captured == this) pointer.Capture(null);
        SelectionStart = SelectionEnd = 0;
        _findSpans = null;
        MarkActiveFindOffset(null);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        var (start, end) = (SelectionStart, SelectionEnd);
        base.OnLostFocus(e);
        if (SelectionOwner is { HasBlockSelection: true } owner)
        {
            SetCurrentValue(SelectionStartProperty, start);
            SetCurrentValue(SelectionEndProperty, end);
            Dispatcher.UIThread.Post(owner.ClearUnfocusedSelection);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsSourceLine) { base.OnKeyDown(e); return; }
        var shortcuts = Application.Current?.PlatformSettings?.HotkeyConfiguration;
        if (shortcuts?.Copy.Any(gesture => gesture.Matches(e)) == true)
        {
            CopySelection();
            e.Handled = true;
        }
        else if (shortcuts?.SelectAll.Any(gesture => gesture.Matches(e)) == true)
        {
            SelectMessageText();
            e.Handled = true;
        }
        else
            base.OnKeyDown(e);
    }

    private void ShowTextMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (IsSourceLine || e.Source != this || TextLength == 0 && CopyTableCsv is null) return;
        if (ContextMenu is null)
        {
            var selectAllGesture = Application.Current?.PlatformSettings?.HotkeyConfiguration.SelectAll.FirstOrDefault();
            var selectAll = TextMenuItem("全选", selectAllGesture);
            selectAll.Click += (_, _) => SelectMessageText();
            _copyMenuItem = TextMenuItem("复制", TextBox.CopyGesture);
            _copyMenuItem.Click += (_, _) => CopySelection();
            ContextMenu = new ContextMenu
            {
                Items =
                {
                    TextMenuItem("剪切", TextBox.CutGesture, isEnabled: false),
                    _copyMenuItem,
                    TextMenuItem("粘贴", TextBox.PasteGesture, isEnabled: false),
                    selectAll
                }
            };
            if (CopyTableCsv is { } copyTableCsv)
            {
                var copyCsv = new MenuItem
                {
                    Name = "MarkdownCopyTableCsv",
                    Header = LiberCode.ViewModels.UiText.IsEnglish ? "Copy table as CSV" : "复制表格为 CSV"
                };
                copyCsv.Click += async (_, _) => await copyTableCsv();
                ContextMenu.Items.Add(new Separator());
                ContextMenu.Items.Add(copyCsv);
                if (CopyTableHtml is { } copyTableHtml)
                {
                    var copyHtml = new MenuItem
                    {
                        Name = "MarkdownCopyTableHtml",
                        Header = LiberCode.ViewModels.UiText.IsEnglish ? "Copy table as HTML" : "复制表格为 HTML"
                    };
                    copyHtml.Click += async (_, _) => await copyTableHtml();
                    ContextMenu.Items.Add(copyHtml);
                }
                if (CopyTablePng is { } copyTablePng)
                {
                    _copyTablePngMenuItem = new MenuItem
                    {
                        Name = "MarkdownCopyTablePng",
                        Header = LiberCode.ViewModels.UiText.IsEnglish ? "Copy table as PNG" : "复制表格为 PNG"
                    };
                    _copyTablePngMenuItem.Click += async (_, _) => await copyTablePng();
                    ContextMenu.Items.Add(_copyTablePngMenuItem);
                }
                if (CopyTableForChat is { } copyTableForChat)
                {
                    var copyChat = new MenuItem
                    {
                        Name = "MarkdownCopyTableForChat",
                        Header = LiberCode.ViewModels.UiText.IsEnglish ? "Copy table for chat" : "复制聊天用表格"
                    };
                    copyChat.Click += async (_, _) => await copyTableForChat();
                    ContextMenu.Items.Add(copyChat);
                }
            }
            if (RefillPromptRequested is not null)
            {
                _refillPromptSeparator = new Separator();
                _refillPromptMenuItem = TextMenuItem("在输入框编辑此提示词", null);
                _refillPromptMenuItem.Click += (_, args) => RefillPromptRequested?.Invoke(this, args);
                ContextMenu.Items.Add(_refillPromptSeparator);
                ContextMenu.Items.Add(_refillPromptMenuItem);
            }
        }
        if (_copyTablePngMenuItem is not null)
            _copyTablePngMenuItem.IsEnabled = CanCopyTablePng?.Invoke() == true;
        if (_refillPromptMenuItem is not null && _refillPromptSeparator is not null)
            _refillPromptMenuItem.IsVisible = _refillPromptSeparator.IsVisible = CanRefillPrompt;

        // Restore focus to the message when the menu closes so Copy works after Select All.
        if (SelectionOwner?.IsKeyboardFocusWithin != true && !IsFocused)
            Focus(NavigationMethod.Pointer);
        if (_copyMenuItem is not null)
            _copyMenuItem.IsEnabled = CanCopy || SelectionOwner?.CanCopyBlockSelection == true;
        // Rebuild the contextual actions for the current selection and owner;
        // merely opening the menu never reads or writes clipboard contents.
        if (_quoteActions is not null)
            foreach (var item in _quoteActions) ContextMenu.Items.Remove(item);
        _quoteActions = SelectionOwner?.QuoteActions(this, ContextMenu);
        if (_quoteActions is not null)
            foreach (var item in _quoteActions) ContextMenu.Items.Add(item);
        ContextMenu.Placement = e.TryGetPosition(this, out _) ? PlacementMode.Pointer : PlacementMode.Bottom;
        ContextMenu.Open(this);
        e.Handled = true;
    }

    private static MenuItem TextMenuItem(string label, KeyGesture? gesture, bool isEnabled = true)
    {
        var item = new MenuItem { InputGesture = gesture, IsEnabled = isEnabled };
        item[!MenuItem.HeaderProperty] = new DynamicResourceExtension("ui:" + label);
        return item;
    }

    private void SelectMessageText()
    {
        if (SelectionOwner is { } owner)
            owner.SelectAllBlocks();
        else
            SelectAll();
    }

    internal async void CopySelection()
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } owner) return;
        if ((TryGetRichListClipboard() ?? SelectionOwner?.TryBuildRichTableSelection(this)) is { } rich)
        {
            if (!await WindowClipboardWrites.For(owner).TryCopyTextAsync(rich.Text,
                    value => MarkdownBody.WriteHtmlTableClipboardAsync(clipboard, rich.Html, value)))
                System.Diagnostics.Trace.TraceWarning("Unable to copy chat selection.");
            return;
        }
        if (SelectionOwner?.HasBlockSelection != true && _inlineLabels is null && _authoredStrike is null && _authoredContextLabels is null &&
            _authoredHardBreaks is null && SelectionListMarker is null)
        {
            if (!CanCopy) return;
            WindowClipboardWrites.For(owner).NotifyStart();
            Copy();
            return;
        }

        var text = SelectionOwner?.CopyBlockSelection() ?? CopyText();
        if (text.Length > 0 && !await WindowClipboardWrites.TryCopyTextAsync(owner, clipboard, text))
            System.Diagnostics.Trace.TraceWarning("Unable to copy chat selection.");
    }

    private (int Start, int Length)? _sourceSelectionMark;

    internal void MarkSourceSelection(int start, int length)
    {
        (int, int)? mark = length > 0 ? (start, length) : null;
        if (mark == _sourceSelectionMark) return;
        _sourceSelectionMark = mark;
        InvalidateVisual();
    }

    internal int SourceCaretAt(Point position)
    {
        var hit = TextLayout.HitTestPoint(position - new Point(Padding.Left, Padding.Top)).CharacterHit;
        var offset = Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, TextLength);
        return Text is { } text && offset > 0 && offset < text.Length &&
            char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]) ? offset - 1 : offset;
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        if (IsSourceLine && _findSpans is null && _sourceSelectionMark is null) { base.RenderTextLayout(context, origin); return; }
        var query = IsSourceLine ? FindQuery : FindQuery?.Trim();
        if (query is { Length: > 0 } &&
            this.TryFindResource("WarningSurfaceBrush", ActualThemeVariant, out var resource) && resource is IBrush brush)
        {
            foreach (var (offset, matchLength) in FindSpans())
                foreach (var rect in TextLayout.HitTestTextRange(offset, matchLength))
                {
                    var bounds = new Rect(rect.X + origin.X, rect.Y + origin.Y, rect.Width, rect.Height);
                    context.FillRectangle(brush, bounds);
                    if (ActiveFindOffset == offset && this.TryFindResource("AccentBrush", ActualThemeVariant, out var accent) && accent is IBrush underline)
                        context.FillRectangle(underline, new Rect(bounds.X, bounds.Bottom - 2, bounds.Width, 2));
                }
        }
        // Draw the selection behind the text with rounded corners while retaining Avalonia's text layout.
        var (start, length) = _sourceSelectionMark ??
            (Math.Min(SelectionStart, SelectionEnd), Math.Abs(SelectionEnd - SelectionStart));
        if (length > 0 && SelectionBrush is { } selectionBrush)
            foreach (var rect in TextLayout.HitTestTextRange(start, length))
                context.FillRectangle(selectionBrush, rect.Translate(new Vector(origin.X, origin.Y)), cornerRadius: 2);

        TextLayout.Draw(context, origin);
    }
}
