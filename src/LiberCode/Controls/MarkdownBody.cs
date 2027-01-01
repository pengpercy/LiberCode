using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody : ContentControl
{
    private static void SetRenderedHeadingSemantics(FindTextBlock heading, int level)
    {
        heading.SelectionHeadingLevel = level;
        AutomationProperties.SetHeadingLevel(heading, level);
        var visibleLabel = heading.VisibleMarkdownCellText();
        if (!string.IsNullOrWhiteSpace(visibleLabel)) AutomationProperties.SetName(heading, visibleLabel);
    }

    // Zero means the opt-in is disabled; the existing desktop density stays
    // unchanged. Only settled main-transcript headings consume this value.
    public static readonly AttachedProperty<double> TranscriptHeadingBaseSizeProperty =
        AvaloniaProperty.RegisterAttached<MarkdownBody, Control, double>(
            "TranscriptHeadingBaseSize", 0, inherits: true,
            validate: value => value == 0 || double.IsFinite(value) && value is >= 11 and <= 22);

    private void SetHeadingTypography(FindTextBlock heading, int level)
    {
        void Update()
        {
            var basis = heading.GetValue(TranscriptHeadingBaseSizeProperty);
            if (basis == 0 || !Classes.Contains("mainTranscriptSelection"))
            {
                heading.FontSize = level == 1 ? 18 : 15;
                return;
            }
            // T3 resolves headings from the opt-in base independently of
            // the code and terminal overrides. Native legacy sizes are above.
            var (normal, minimum) = level switch
            {
                1 => (21, 16), 2 => (19, 14), 3 => (17, 13), _ => (15, 12)
            };
            heading.FontSize = Math.Max(minimum, Math.Floor(normal * basis / 16 + 0.5));
        }
        Update();
        heading.PropertyChanged += (_, change) =>
        {
            if (change.Property == TranscriptHeadingBaseSizeProperty) Update();
        };
    }

    public static readonly AttachedProperty<double> CodeBlockFontSizeProperty =
        AvaloniaProperty.RegisterAttached<MarkdownBody, Control, double>(
            "CodeBlockFontSize", 12, inherits: true,
            validate: value => double.IsFinite(value) && value is >= 8 and <= 18);

    public static readonly AttachedProperty<bool> CodeWordBreakProperty =
        AvaloniaProperty.RegisterAttached<MarkdownBody, Control, bool>("CodeWordBreak", inherits: true);

    public static readonly StyledProperty<ChatTurnViewModel?> TurnProperty =
        AvaloniaProperty.Register<MarkdownBody, ChatTurnViewModel?>(nameof(Turn));

    public static readonly StyledProperty<string> SourceTextProperty =
        AvaloniaProperty.Register<MarkdownBody, string>(nameof(SourceText), "");

    public static readonly StyledProperty<string?> FindQueryProperty =
        AvaloniaProperty.Register<MarkdownBody, string?>(nameof(FindQuery));

    public static readonly StyledProperty<bool> OpenChatLinksExternallyProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(OpenChatLinksExternally));

    public static readonly StyledProperty<bool> RouteConversationIssueLinksProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(RouteConversationIssueLinks));

    public static readonly StyledProperty<bool> OfferCodexArtifactTemplatesProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(OfferCodexArtifactTemplates));

    public bool OfferCodexArtifactTemplates
    {
        get => GetValue(OfferCodexArtifactTemplatesProperty);
        set => SetValue(OfferCodexArtifactTemplatesProperty, value);
    }

    public static readonly StyledProperty<bool> PreviewMarkdownFencesProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(PreviewMarkdownFences));

    public bool PreviewMarkdownFences
    {
        get => GetValue(PreviewMarkdownFencesProperty);
        set => SetValue(PreviewMarkdownFencesProperty, value);
    }

    public bool RouteConversationIssueLinks
    {
        get => GetValue(RouteConversationIssueLinksProperty);
        set => SetValue(RouteConversationIssueLinksProperty, value);
    }

    public bool OpenChatLinksExternally
    {
        get => GetValue(OpenChatLinksExternallyProperty);
        set => SetValue(OpenChatLinksExternallyProperty, value);
    }

    public static readonly StyledProperty<bool> EnableSettledAssistantListDirectionProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(EnableSettledAssistantListDirection));

    public bool EnableSettledAssistantListDirection
    {
        get => GetValue(EnableSettledAssistantListDirectionProperty);
        set => SetValue(EnableSettledAssistantListDirectionProperty, value);
    }

    private bool _renderedAssistantListDirection;

    private readonly List<FindTextBlock> _findBlocks = [];
    private readonly List<(int NextLine, int FindCount)> _renderedBlocks = [];
    private readonly List<Bitmap> _ownedBitmaps = [];
    private readonly Dictionary<(int Line, string Language), bool> _fenceWrapOverrides = [];
    private (int First, int Last)? _selectedBlocks;
    private StackPanel? _renderedBody;
    private string _renderedSource = "";
    private int _renderedFrontmatterEnd;
    private int _renderedLineCount;
    private IReadOnlyList<InlineFileReference>? _renderedFiles;
    private bool _renderedOpenExternally;
    private bool _renderedPreviewMarkdownFences;
    private bool _renderedStreamingReply;
    private bool _renderedArtifactTemplates;
    private int _firstArtifactActionBlock = -1;
    private ChatTurnViewModel? _renderedTurn;
    private IEnumerable<ProviderInstanceInfo>? _renderedModelProviders;
    private bool _renderDirty;
    private bool _canReusePrefix = true;

    internal bool HasBlockSelection => _selectedBlocks is not null;

    internal bool CanCopyBlockSelection
    {
        get
        {
            if (_selectedBlocks is not { } range) return false;
            for (var index = range.First; index <= range.Last; index++)
                if (_findBlocks[index].CanCopy) return true;
            return false;
        }
    }

    internal bool ExtendSelection(FindTextBlock anchor, int start, Point position, IPointer pointer)
    {
        ClearExplicitBlankEndpoints();
        if (_findBlocks.Count < 2 || anchor.TranslatePoint(default, this) is not { } origin) return false;
        if (!HasBlockSelection && new Rect(origin, anchor.Bounds.Size).Contains(position)) return false;

        var drag = _explicitBlankDrag;
        var blank = drag is not null && drag.Owns(anchor, pointer)
            ? HitExplicitTrailingBlank(anchor, start, position) : null;
        var nearest = blank ?? FindNearestBlock(position);
        if (nearest is null || (!HasBlockSelection && ReferenceEquals(nearest, anchor))) return false;
        var end = this.TranslatePoint(position, nearest);
        if (end is null) return false;
        var first = _findBlocks.IndexOf(anchor);
        var last = _findBlocks.IndexOf(nearest);
        if (!SelectBlocks(first, start, last, blank is null ? nearest.OffsetAt(end.Value) : 0)) return false;
        if (blank is not null && ReferenceEquals(_explicitBlankDrag, drag) &&
            ReferenceEquals(pointer.Captured, anchor) && _selectedBlocks == (first, last) &&
            ReferenceEquals(HitExplicitTrailingBlank(anchor, start, position), blank))
            _pendingExplicitBlankEndpoint = blank;
        return true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // Text blocks already handle their own presses. Start a drag from the nearest block in the gaps.
        if (!e.Handled && e.Pointer.Type == PointerType.Mouse &&
            !InlineFileChip.IsEditorCitationPointerSource(e.Source) &&
            !InlineCodeSelection.OwnsInput(e.Source) &&
            e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
            FindNearestBlock(e.GetPosition(this))?.BeginSelectionFromGap(e);
    }

    private FindTextBlock? FindNearestBlock(Point position)
    {
        FindTextBlock? nearest = null;
        var distance = double.PositiveInfinity;
        foreach (var block in _findBlocks)
        {
            if (block.TranslatePoint(default, this) is not { } topLeft) continue;
            var bounds = new Rect(topLeft, block.Bounds.Size);
            var dx = Math.Max(0, Math.Max(bounds.X - position.X, position.X - bounds.Right));
            var dy = Math.Max(0, Math.Max(bounds.Y - position.Y, position.Y - bounds.Bottom));
            var squaredDistance = dx * dx + dy * dy;
            if (squaredDistance >= distance) continue;
            nearest = block;
            distance = squaredDistance;
            if (distance == 0) break;
        }

        return nearest;
    }

    internal void SelectAllBlocks()
    {
        EnsureRendered();
        if (_findBlocks.Count > 0)
            SelectBlocks(0, 0, _findBlocks.Count - 1, _findBlocks[^1].TextLength);
    }

    private bool SelectBlocks(int anchor, int start, int extent, int end)
    {
        ClearExplicitBlankEndpoints();
        if (TranscriptSelectionRange.Normalize(_findBlocks.Count, anchor, start, extent, end) is not { } range ||
            range.Start > _findBlocks[range.First].TextLength || range.End > _findBlocks[range.Last].TextLength)
            return false;
        (anchor, start, extent, end) = range;
        var previous = _selectedBlocks ?? (anchor, extent);
        _selectedBlocks = (anchor, extent);

        // Formatters and embedded controls keep their own layouts. Paint a single range across them in reading order.
        for (var index = Math.Min(previous.First, anchor); index <= Math.Max(previous.Last, extent); index++)
        {
            var block = _findBlocks[index];
            if (index < anchor || index > extent)
                block.ClearSelection();
            else
            {
                block.SetCurrentValue(SelectableTextBlock.SelectionStartProperty, index == anchor ? start : 0);
                block.SetCurrentValue(SelectableTextBlock.SelectionEndProperty, index == extent ? end : block.TextLength);
            }
        }
        return true;
    }

    internal void ClearBlockSelection()
    {
        RetireExplicitBlankDrag();
        if (_selectedBlocks is not { } range) return;
        _selectedBlocks = null;
        for (var index = range.First; index <= range.Last; index++)
            _findBlocks[index].ClearSelection();
    }

    internal void ClearUnfocusedSelection()
    {
        if (!IsKeyboardFocusWithin && !_findBlocks.Any(block => block.ContextMenu?.IsOpen == true))
            ClearBlockSelection();
    }

    internal string? CopyBlockSelection()
    {
        if (_selectedBlocks is not { } range) return null;
        var copied = new System.Text.StringBuilder();
        for (var index = range.First; index <= range.Last; index++)
        {
            var block = _findBlocks[index];
            var text = block.CopyText();
            if (index < range.Last && _findBlocks[index + 1] is { } quotedCode &&
                ReferenceEquals(quotedCode.QuotedFenceLead, block) && text.Length > 0 &&
                block.SelectionStart == 0 && block.SelectionEnd == block.TextLength &&
                quotedCode.TextLength > 0 && quotedCode.SelectionStart == 0 && quotedCode.SelectionEnd == quotedCode.TextLength)
            {
                if (copied.Length > 0) copied.Append(block.SelectionSeparator);
                copied.Append("> ").Append(text).Append("\n>");
                var code = quotedCode.CopyText().AsSpan();
                foreach (var line in code.Split('\n'))
                {
                    copied.Append("\n>");
                    var literal = code[line];
                    if (!literal.IsEmpty) copied.Append(' ').Append(literal);
                }
                index++;
                continue;
            }
            if (copied.Length > 0 && (text.Length > 0 || index < range.Last)) copied.Append(block.SelectionSeparator);
            // Only a complete fence selected together with its own list marker
            // is a continuation. A code-only drag must still yield literal text.
            var lead = block.ListCodeLeadIndex;
            if (lead >= range.First && lead < index && block.SelectionEnd == block.TextLength &&
                _findBlocks[lead] is { SelectionStart: 0, SelectionEnd: > 0, SelectionListMarker: { } marker })
            {
                // Align after the bullet, not a task checkbox. Never pad blank lines.
                var indent = marker.IndexOf(' ') + 1;
                foreach (var line in text.AsSpan().Split('\n'))
                {
                    if (line.Start.Value != 0) copied.Append('\n');
                    var literal = text.AsSpan()[line];
                    if (!literal.IsEmpty) copied.Append(' ', indent).Append(literal);
                }
            }
            else copied.Append(text);
        }
        return copied.ToString();
    }

    public string? FindQuery
    {
        get => GetValue(FindQueryProperty);
        set => SetValue(FindQueryProperty, value);
    }

    // The standalone owned attachment preview does not activate inline links,
    // file chips, commands or images, even when ordinary chat would.
    internal bool InertAttachment { get; init; }
    internal bool JoinGitLabProse { get; init; }
    internal bool RenderSavedAttachmentHardBreaks { get; init; }

    // Local Files previews opt in independently of assistant transcript layout.
    internal bool LocalFilesListDirection { get; init; }
    internal bool WrapLocalFileTableText { get; init; }

    // Only the local Files editor provides an owner-bound mutation for a complete draft.
    internal Func<int, bool, bool>? EditLocalTask { get; init; }
    internal Func<string, Image?>? LocalImageSlot { get; init; }
    internal bool ReadOnlyLocalTasks { get; init; }

    internal int CountFindOccurrences()
    {
        EnsureRendered();
        return _findBlocks.Sum(block => block.FindSpans().Length);
    }

    internal (FindTextBlock Text, Rect Bounds)? FindOccurrence(int occurrence)
    {
        EnsureRendered();
        foreach (var block in _findBlocks)
        {
            var spans = block.FindSpans();
            if (occurrence < spans.Length) return (block, block.BoundsForOffset(spans[occurrence].Offset));
            occurrence -= spans.Length;
        }
        return null;
    }

    internal IReadOnlyList<FindTextBlock> FindRows
    {
        get { EnsureRendered(); return _findBlocks; }
    }

    public string SourceText
    {
        get => GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public ChatTurnViewModel? Turn
    {
        get => GetValue(TurnProperty);
        set => SetValue(TurnProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TurnProperty || change.Property == SourceTextProperty ||
            change.Property == DataContextProperty || change.Property == IsVisibleProperty)
            RetireExplicitBlankDrag();
        if (change.Property == TurnProperty || change.Property == SourceTextProperty ||
            change.Property == DataContextProperty || change.Property == IsVisibleProperty ||
            change.Property == FindQueryProperty || change.Property == SettledFindMarkProperty ||
            change.Property == IsStreamingReplyProperty)
            ClearSettledFindMark();
        base.OnPropertyChanged(change);
        if (change.Property == TurnProperty || change.Property == SourceTextProperty ||
            change.Property == IsStreamingReplyProperty || change.Property == EnableSettledChatDataPngProperty)
            RetireChatDataPngs();
        if (change.Property == PullRequestDescriptionProperty)
        {
            _canReusePrefix = false;
            var body = PullRequestDescription is not { } detail ? "" : string.IsNullOrWhiteSpace(detail.Body) ? UiText.T("暂无描述。") : detail.Body;
            if (!string.Equals(SourceText, body, StringComparison.Ordinal))
                SetCurrentValue(SourceTextProperty, body);
            else
            {
                _renderDirty = true;
                if (IsVisible) EnsureRendered();
            }
            return;
        }
        if (change.Property == ModelProvidersProperty && SourceText?.Contains("model:", StringComparison.Ordinal) == true)
        {
            // A catalogue can arrive after the text or change with the active project.
            _canReusePrefix = false;
            _renderDirty = true;
            if (IsVisible) EnsureRendered();
        }
        else if (change.Property == TurnProperty || change.Property == SourceTextProperty ||
            change.Property == OpenChatLinksExternallyProperty || change.Property == PreviewMarkdownFencesProperty ||
            change.Property == IsStreamingReplyProperty || change.Property == OfferCodexArtifactTemplatesProperty ||
            change.Property == EnableSettledChatDataPngProperty ||
            change.Property == EnableSettledChatPlainPreProperty || change.Property == SettledChatPlainPreRecordProperty ||
            change.Property == DataContextProperty && (EnableSettledChatPlainPre || _renderedPlainPre is not null) ||
            change.Property == EnableWebReferenceLinksProperty || change.Property == EnablePlainEqualsHeadingsProperty ||
            change.Property == EnablePlainThematicDividersProperty || change.Property == EnableSettledChatFootnotesProperty ||
            change.Property == EnableSettledAssistantListDirectionProperty)
        {
            if (change.Property == TurnProperty || string.IsNullOrEmpty(SourceText)) _fenceWrapOverrides.Clear();
            if (change.Property != SourceTextProperty) _canReusePrefix = false;
            _renderDirty = true;
            QueueSettledFootnoteOwnerRefresh();
            QueueSettledPlainPreRefresh();
            if (!IsVisible) return;
            // During container recycling, Turn updates before SourceText on the same DataContext change.
            // Deferring one render tick lets SourceText arrive first so we never re-render the old turn's markdown.
            if (change.Property == TurnProperty && change.OldValue is not null && this.IsAttachedToVisualTree())
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(EnsureRendered, Avalonia.Threading.DispatcherPriority.Render);
                return;
            }
            EnsureRendered();
        }
        else if (change.Property == IsVisibleProperty && IsVisible && _renderDirty)
        {
            EnsureRendered();
        }
        else if (change.Property == FindQueryProperty)
        {
            // Updating find should paint the realized text again without rebuilding Markdown or file links.
            if (!_renderDirty)
                foreach (var block in _findBlocks) block.FindQuery = FindQuery;
        }
        if (change.Property == SettledFindMarkProperty || change.Property == FindQueryProperty ||
            change.Property == DataContextProperty || change.Property == IsVisibleProperty)
        {
            RefreshSettledFindMark();
            QueueSettledFindMarkRefresh();
        }
    }

    private void EnsureRendered()
    {
        if (!_renderDirty) return;
        ClearSettledFindMark();
        _renderDirty = false;
        var source = SourceText ?? "";
        var files = Turn?.Record.ReferencedFiles ?? [];
        var openExternally = OpenChatLinksExternally;
        var turn = Turn;
        var pullRequest = PullRequestDescription;
        var plainPre = ReadSettledPlainPre(source);
        var webReferencesEnabled = plainPre is null && CanRenderWebReferences(source);
        var chatFootnoteOwner = plainPre is null ? CaptureSettledFootnoteOwner(source) : null;
        var prFootnoteOwner = CapturePrSummaryFootnoteOwner(source);
        var plainSettledReply = !IsStreamingReply && !InertAttachment && !InsideMarkdownDisclosure &&
            turn is { SupportsCompletedWebReferences: true } && !source.Contains('<');
        var plainEqualsHeadings = EnablePlainEqualsHeadings && plainSettledReply;
        var plainThematicDividers = EnablePlainThematicDividers && plainSettledReply;
        // The existing whole-reply direction remains the fallback. Only the
        // actual completed ordinary assistant surface opts into an additional
        // per-list prose direction, without inserting directional characters.
        var assistantListDirection = EnableSettledAssistantListDirection && Name == "SettledAssistantMessage" &&
            Classes.Contains("assistantMarkdownDirection") && !IsStreamingReply && !InertAttachment &&
            !InsideMarkdownDisclosure && pullRequest is null && source.Length is > 0 and <= 128_000 &&
            turn is { IsLive: false, IsReadOnlyConversation: false, SupportsCompletedWebReferences: true } &&
            !turn.Record.IsInherited && turn.Record.Execution is not { Status: not ThreadStatus.Completed } &&
            string.Equals(turn.AssistantDisplayMarkdown, source, StringComparison.Ordinal);
        if (!_chatDataPngNeedsRebuild && _renderedBody is not null && ReferenceEquals(_renderedPullRequestDescription, pullRequest) &&
            (ReferenceEquals(_renderedModelProviders, ModelProviders) || !source.Contains("model:", StringComparison.Ordinal)) &&
            string.Equals(_renderedSource, source, StringComparison.Ordinal) &&
            ReferenceEquals(_renderedFiles, files) &&
            _renderedOpenExternally == openExternally &&
            _renderedPreviewMarkdownFences == PreviewMarkdownFences &&
            _renderedStreamingReply == IsStreamingReply && _renderedArtifactTemplates == OfferCodexArtifactTemplates &&
            _renderedWebReferencesEnabled == webReferencesEnabled && _renderedPlainPre == plainPre && _renderedPlainEqualsHeadings == plainEqualsHeadings &&
            _renderedPlainThematicDividers == plainThematicDividers &&
            _renderedAssistantListDirection == assistantListDirection &&
            SameSettledFootnoteOwner(_renderedChatFootnoteOwner, chatFootnoteOwner) &&
            ReferenceEquals(_renderedPrSummaryFootnoteOwner, prFootnoteOwner) &&
            (!(IsStreamingReply || OfferCodexArtifactTemplates) || ReferenceEquals(_renderedTurn, turn)) &&
            (!openExternally || ReferenceEquals(_renderedTurn, turn) ||
                !source.Contains("t3-thread://", StringComparison.Ordinal) && !source.Contains("://file/", StringComparison.Ordinal) &&
                !source.Contains(NativeThreadLinks.HostedPrefix, StringComparison.Ordinal)))
        {
            _canReusePrefix = true;
            ScheduleSettledDisclosureTransfer(source);
            RefreshSettledFindMark();
            return;
        }
        if (source.Length == 0 && _renderedBody is null)
        {
            _canReusePrefix = true;
            _renderedSource = "";
            _renderedFiles = files;
            _renderedOpenExternally = openExternally;
            _renderedTurn = turn;
            ScheduleSettledDisclosureTransfer(source);
            RefreshSettledFindMark();
            return;
        }
        var held = CaptureLiveSelection();
        var reuse = _canReusePrefix && plainPre is null && _renderedPlainPre is null && _renderedPlainEqualsHeadings == plainEqualsHeadings &&
            _renderedPlainThematicDividers == plainThematicDividers &&
            _renderedAssistantListDirection == assistantListDirection &&
            ReferenceEquals(_renderedPullRequestDescription, pullRequest);
        _renderedPullRequestDescription = pullRequest;
        _renderedModelProviders = ModelProviders;
        _canReusePrefix = true;
        _renderedOpenExternally = openExternally;
        _renderedTurn = turn;
        _renderedPreviewMarkdownFences = PreviewMarkdownFences;
        _renderedStreamingReply = IsStreamingReply;
        _renderedWebReferencesEnabled = webReferencesEnabled;
        _renderedPlainPre = plainPre;
        _renderedPlainEqualsHeadings = plainEqualsHeadings;
        _renderedPlainThematicDividers = plainThematicDividers;
        _renderedAssistantListDirection = assistantListDirection;
        _renderedArtifactTemplates = OfferCodexArtifactTemplates;
        _renderedChatFootnoteOwner = chatFootnoteOwner;
        _renderedPrSummaryFootnoteOwner = prFootnoteOwner;
        _previousTypeScriptFence = _currentTypeScriptFence;
        _currentTypeScriptFence = null;
        try
        {
            Content = Render(source, files, reusePrefix: reuse, retainPanel: held is not null);
            if (Classes.Contains("assistantMarkdownDirection"))
            {
                var rtl = ResolveProseDirection(source) == ProseDirection.RightToLeft;
                // Direction belongs to assistant prose, not the whole
                // Markdown body or its code and controls.
                foreach (var block in _findBlocks)
                    block.Classes.Set("assistantRtlProse", rtl && block.Classes.Contains("markdownProse"));
            }
        }
        finally { _previousTypeScriptFence = null; }
        if (held is not null) RestoreLiveSelection(held);
        ScheduleSettledDisclosureTransfer(source);
        RefreshSettledFindMark();
        QueueSettledFindMarkRefresh();
    }

    private int _pendingQuotedFenceLine = -1;

    private StackPanel Render(string source, IReadOnlyList<InlineFileReference> files, bool reusePrefix, bool retainPanel)
    {
        RetireExplicitBlankDrag();
        // Preserve settled native controls, but reconsider boundaries affected
        // by the mutable final line or a parser's one-line lookahead.
        if (ResetChatDataPngRender(source)) reusePrefix = false;
        var maskedSource = MaskMarkdownFrontmatter(source, out var frontmatterEnd);
        var previousReferences = _webReferences;
        _webReferences = _renderedWebReferencesEnabled && maskedSource.Contains("]:", StringComparison.Ordinal)
            ? ReadWebReferenceLinks(maskedSource) : null;
        _localPassiveReferences = EnableLocalPassiveReferences && InertAttachment && OwnsLocalFootnotePreview is not null &&
            !IsStreamingReply && !InsideMarkdownDisclosure && maskedSource.Contains("]:", StringComparison.Ordinal)
            ? ReadPassiveReferenceLinks(maskedSource) : null;
        // Reference definitions may resolve earlier text, so an append is not
        // safe if either revision has one. Streaming never enters this branch.
        var hadLocalFootnotes = _localFootnotes is not null;
        var append = reusePrefix && !hadLocalFootnotes && OwnsLocalFootnotePreview is null &&
            _renderedChatFootnoteOwner is null && _renderedPrSummaryFootnoteOwner is null &&
            _webReferences is not { Definitions.Count: > 0 } &&
            previousReferences is not { Definitions.Count: > 0 } &&
            _renderedBody is not null && ReferenceEquals(files, _renderedFiles) &&
            _renderedFrontmatterEnd == frontmatterEnd &&
            source.StartsWith(_renderedSource, StringComparison.Ordinal);
        var lines = SplitLines(maskedSource);
        _localFootnotes = OwnsLocalFootnotePreview is not null &&
            (source.Contains("[^", StringComparison.Ordinal) || EnableOwnedLocalInlineMath)
            ? new LocalFootnoteRender(EnableOwnedLocalInlineMath ? ReadOwnedLocalMathFootnotes(source)
                : InertAttachment ? ReadOwnedLocalMathOffFootnotes(source) : ReadFootnotes(source), source, lines)
            : _renderedChatFootnoteOwner is { } chatOwner && ReadStandaloneSettledFootnotes(source) is { References.Count: > 0 } notes &&
                !notes.Definitions.Any(note => _webReferences?.IsDefinitionLine(note.Line) == true)
                ? new LocalFootnoteRender(notes, source, lines, chatOwner)
            : _renderedPrSummaryFootnoteOwner is { } prOwner && ReadStandaloneSettledFootnotes(source) is { References.Count: > 0 } prNotes &&
                !prNotes.Definitions.Any(note => _webReferences?.IsDefinitionLine(note.Line) == true)
                ? new LocalFootnoteRender(prNotes, source, lines, prSummaryOwner: prOwner) : null;
        if (_webReferences is { Definitions.Count: > 0 } references)
            for (var row = 0; row < lines.Length; row++)
                if (references.IsDefinitionLine(row)) lines[row] = "";
        if (_localPassiveReferences is { Definitions.Count: > 0 } passiveReferences)
            for (var row = 0; row < lines.Length; row++)
                if (passiveReferences.IsDefinitionLine(row)) lines[row] = "";
        var keep = append ? Math.Max(0, _renderedBlocks.Count - 1) : 0;
        // An enabled template button is bound to the exact authored reply.
        // Keep the unrelated prefix, but never retain an action across a reply revision.
        if (_firstArtifactActionBlock >= 0) keep = Math.Min(keep, _firstArtifactActionBlock);
        _firstArtifactActionBlock = -1;
        while (keep > 0 && _renderedBlocks[keep - 1].NextLine >= _renderedLineCount - 1)
            keep--;
        if (keep > 0)
        {
            // A just-completed display may start before the usual one-line lookback.
            var horizon = Math.Max(0, _renderedLineCount - NativeDisplayMathLineLimit - 1);
            for (var row = horizon; row < _renderedBlocks[keep - 1].NextLine; row++)
                if (TryReadNativeDisplayMath(lines, row, out _, out var after) && after >= _renderedLineCount)
                {
                    while (keep > 0 && _renderedBlocks[keep - 1].NextLine > row) keep--;
                    break;
                }
        }
        if (_pendingDisclosureLine >= 0)
            while (keep > 0 && _renderedBlocks[keep - 1].NextLine > _pendingDisclosureLine) keep--;
        if (_pendingQuotedFenceLine >= 0)
            while (keep > 0 && _renderedBlocks[keep - 1].NextLine > _pendingQuotedFenceLine) keep--;
        _pendingQuotedFenceLine = -1;
        // The renderer reconsiders trailing blocks even after a closing tag
        // with a newline. Keep the exact header through the next prose delta,
        // but only when the same fold still parses at the first rebuilt block.
        IReadOnlyDictionary<int, Disclosure>? disclosures = null;
        var previousFold = _liveFold;
        _liveFold = null;
        if (append && previousFold is not null && keep == previousFold.BlockIndex &&
            (disclosures = ReadDisclosures(maskedSource, streaming: true)).TryGetValue(previousFold.Line, out var tail))
        {
            previousFold.Update(source[tail.Body], tail);
            _renderedBlocks[keep] = (tail.NextLine, _renderedBlocks[keep].FindCount);
            keep++;
            _liveFold = previousFold;
        }
        _pendingDisclosureLine = -1;
        var (startLine, findCount) = keep == 0 ? (0, 0) : _renderedBlocks[keep - 1];
        if (_selectedBlocks is { } range && range.Last >= findCount) ClearBlockSelection();

        var body = append || retainPanel ? _renderedBody! : new StackPanel { Spacing = 8, Classes = { "markdownTextSurface" } };
        if (!append) DisposeOwnedBitmaps();
        while (body.Children.Count > keep) body.Children.RemoveAt(body.Children.Count - 1);
        _findBlocks.RemoveRange(findCount, _findBlocks.Count - findCount);
        _renderedBlocks.RemoveRange(keep, _renderedBlocks.Count - keep);
        _renderedBody = body;
        _renderedSource = source;
        _renderedFrontmatterEnd = frontmatterEnd;
        _renderedFiles = files;

        _renderedLineCount = lines.Length;
        if (_renderedPlainPre is { } literalPre)
        {
            // The exact plain body is one existing, selectable code surface.
            // The reply itself retains its original raw Markdown for copying.
            body.Children.Add(BuildCode("", literalPre, openingLine: 0, isClosed: true));
            _renderedBlocks.Add((lines.Length, _findBlocks.Count));
            return body;
        }
        var threadLiteralLines = OpenChatLinksExternally && Turn is not null &&
            (maskedSource.Contains("t3-thread://", StringComparison.Ordinal) ||
             maskedSource.Contains(NativeThreadLinks.HostedPrefix, StringComparison.Ordinal))
            ? NativeThreadLinks.LiteralLines(lines) : null;
        for (var lineIndex = startLine; lineIndex < lines.Length;)
        {
            var line = lines[lineIndex].Trim();
            if (line.Length == 0)
            {
                lineIndex++;
                continue;
            }

            if (IsOwnedLeadingPrSummaryComment(source, lines[lineIndex], lineIndex))
            {
                lineIndex++;
                continue;
            }

            var openingLine = lineIndex;
            if (ReadFenceBlock(lines, ref lineIndex) is { } fence)
            {
                var card = BuildCode(fence.Language, fence.Text, openingLine, fence.IsClosed);
                for (var depth = 0; depth < fence.QuoteDepth; depth++)
                {
                    var quote = new Border
                    {
                        Padding = new Thickness(9, 0, 0, 0), BorderThickness = new Thickness(1, 0, 0, 0),
                        Child = card, Classes = { "markdownCodeQuote" }
                    };
                    quote[!Border.BorderBrushProperty] = new DynamicResourceExtension("DetailsBorderBrush");
                    card = quote;
                }
                body.Children.Add(card);
            }
            else if (!InsideMarkdownDisclosure && IsDisclosureStart(lines[lineIndex]) &&
                     (disclosures ??= ReadDisclosures(maskedSource, IsStreamingReply)).TryGetValue(lineIndex, out var disclosure))
            {
                body.Children.Add(BuildDisclosure(disclosure, source[disclosure.Body],
                    IsStreamingReply ? lineIndex : null));
                lineIndex = disclosure.NextLine;
            }
            else if (TryReadNativeDisplayMath(lines, lineIndex, out var tex, out var next))
            {
                body.Children.Add(BuildNativeDisplayMath(tex));
                lineIndex = next;
            }
            else if (TryReadCodexArtifactCard(lines[lineIndex], 0, out var template))
            {
                body.Children.Add(BuildCodexArtifactTemplate(template, source));
                lineIndex++;
            }
            else if (ReadInsight(lines, ref lineIndex) is { } insight)
            {
                body.Children.Add(BuildInsight(insight));
            }
            else if (ReadGithubAlert(lines, ref lineIndex) is { } alert)
            {
                body.Children.Add(BuildGithubAlert(alert, files));
            }
            else if (ReadQuotedFenceGroup(lines, lineIndex, out var pendingQuote) is { } quoted)
            {
                var lead = InlineText(quoted.Lead, files, inert: true);
                var beforeCode = _findBlocks.Count;
                var card = BuildCode(quoted.Fence.Language, quoted.Fence.Text, quoted.FenceLine, quoted.Fence.IsClosed);
                if (_findBlocks.Count == beforeCode + 1 && _findBlocks[beforeCode].Classes.Contains("markdownCodeText"))
                    _findBlocks[beforeCode].QuotedFenceLead = lead;
                var contents = new StackPanel { Spacing = 8, Children = { lead, card } };
                var quote = new Border
                {
                    Padding = new Thickness(9, 0, 0, 0), BorderThickness = new Thickness(1, 0, 0, 0),
                    Child = contents, Classes = { "markdownCodeQuote" }
                };
                quote[!Border.BorderBrushProperty] = new DynamicResourceExtension("DetailsBorderBrush");
                body.Children.Add(quote);
                lineIndex = quoted.NextLine;
            }
            else if (_localFootnotes is { } footnotes &&
                     footnotes.Definitions.TryGetValue(lineIndex, out var footnote))
            {
                var definition = footnote.Literal is { } literal ? FootnoteLiteral(literal) : InlineText(line, files);
                body.Children.Add(LocalFootnoteDefinition(footnotes, footnote.Note, definition));
                lineIndex = footnote.After;
            }
            else if (_localFootnotes is { } localNotes && IsRenderedLocalDuplicateFootnote(localNotes, lineIndex))
            {
                // No rendered block or Find ordinal is allocated for a
                // duplicate definition. The original source and line offsets
                // remain untouched, including the source editor's raw Find.
                lineIndex++;
                continue;
            }
            else if (IsTableStart(lines, lineIndex))
            {
                body.Children.Add(BuildTable(lines, ref lineIndex, files));
            }
            else if (ListMarker(lines[lineIndex]) is not null)
            {
                body.Children.Add(BuildList(lines, ref lineIndex, files));
            }
            else if (_renderedPlainThematicDividers && IsPlainThematicDivider(lines, lineIndex))
            {
                var divider = new Border
                {
                    Name = "NativePlainMarkdownDivider", Height = 1, Margin = new Thickness(0, 5),
                    IsHitTestVisible = false
                };
                divider[!Border.BackgroundProperty] = new DynamicResourceExtension("DetailsBorderBrush");
                body.Children.Add(divider);
                lineIndex++;
            }
            else if (_renderedPlainEqualsHeadings && TryReadPlainEqualsHeading(lines, lineIndex, out var title, out var afterTitle))
            {
                var heading = InlineText(title, files, isProse: false, inert: true);
                SetRenderedHeadingSemantics(heading, 1);
                SetHeadingTypography(heading, 1);
                heading.FontWeight = FontWeight.SemiBold;
                heading.Margin = new Thickness(0, 5, 0, 0);
                body.Children.Add(heading);
                lineIndex = afterTitle;
            }
            else if (HeadingLevel(line) is var level && level > 0)
            {
                var heading = InlineText(line[(level + 1)..], files, isProse: false, allowWebReferences: true);
                SetRenderedHeadingSemantics(heading, level);
                SetHeadingTypography(heading, level);
                heading.FontWeight = FontWeight.SemiBold;
                heading.Margin = new Thickness(0, 5, 0, 0);
                body.Children.Add(heading);
                lineIndex++;
            }
            else if (TryReadStandaloneImage(line, out var imageAlt, out var imageTarget))
            {
                if (!InertAttachment) body.Children.Add(TryBuildSettledChatDataPng(lines[lineIndex], imageAlt, imageTarget, source)
                    ?? BuildImageCard(imageAlt, imageTarget));
                else
                {
                    // Keep the selectable/searchable caption even when the Files preview can show a raster.
                    var caption = InlineText(imageAlt, [], inert: true);
                    body.Children.Add(LocalImageSlot?.Invoke(imageTarget) is { } thumbnail
                        ? new StackPanel { Children = { thumbnail, caption } } : caption);
                }
                lineIndex++;
            }
            else
            {
                if (pendingQuote && _pendingQuotedFenceLine < 0)
                    _pendingQuotedFenceLine = lineIndex;
                if (!InsideMarkdownDisclosure && IsDisclosureStart(lines[lineIndex]) &&
                    lines.Length - lineIndex <= MaxDisclosureLines && _pendingDisclosureLine < 0)
                    _pendingDisclosureLine = lineIndex;
                var firstParagraphLine = lineIndex;
                var paragraph = new List<string> { line };
                while (++lineIndex < lines.Length && !string.IsNullOrWhiteSpace(lines[lineIndex]) &&
                       !IsFenceBlockStart(lines[lineIndex]) && !IsQuotedFenceGroupStart(lines, lineIndex) &&
                       (InsideMarkdownDisclosure || !IsDisclosureStart(lines[lineIndex])) &&
                       !TryReadNativeDisplayMath(lines, lineIndex, out _, out _) && !TryReadCodexArtifactCard(lines[lineIndex], 0, out _) &&
                       !IsGithubAlertStart(lines, lineIndex) &&
                       _localFootnotes?.Definitions.ContainsKey(lineIndex) != true &&
                       HeadingLevel(lines[lineIndex].Trim()) == 0 && ListMarker(lines[lineIndex]) is null && !IsTableStart(lines, lineIndex) &&
                       !TryReadStandaloneImage(lines[lineIndex].Trim(), out _, out _))
                    paragraph.Add(lines[lineIndex].Trim());
                var prose = InertAttachment && JoinGitLabProse && paragraph.Count > 1
                    ? GitLabParagraph(lines, firstParagraphLine, paragraph)
                    : InertAttachment && RenderSavedAttachmentHardBreaks && paragraph.Count > 1
                        ? SavedAttachmentParagraph(lines, firstParagraphLine, paragraph)
                        : string.Join('\n', paragraph);
                var literalExponent = !InertAttachment && !InsideMarkdownDisclosure && files.Count == 0 && source == prose
                    ? LiteralNumericExponentOffset(prose) : null;
                // The same physical source line and exact admitted spans drive
                // both footnote indexing and display; never style an inferred
                // substring of a differently normalized paragraph.
                var localMath = EnableOwnedLocalInlineMath && OwnsLocalFootnotePreview is not null &&
                    lineIndex == firstParagraphLine + 1 && lines[firstParagraphLine] == prose &&
                    _localFootnotes?.InlineMath.GetValueOrDefault(firstParagraphLine) is { } mathLine &&
                    mathLine.Source == prose ? mathLine.Spans : null;
                var paragraphControl = InlineText(prose, files,
                    localMath: localMath, threadLiteralLines: threadLiteralLines, threadFirstLine: firstParagraphLine, allowWebReferences: true,
                    localFootnotes: MapLocalFootnoteReferences(lines, firstParagraphLine, lineIndex), literalExponent: literalExponent);
                paragraphControl.IsRichListParagraph = !InertAttachment;
                body.Children.Add(paragraphControl);
            }
            _renderedBlocks.Add((lineIndex, _findBlocks.Count));
        }

        return body;
    }

    // This is a display-only, bounded subset for the owned read-only
    // attachment window. Do not project markup, paths, escaped pairs, or a
    // final line as an authored hard break, and never change SourceText.
    private static string SavedAttachmentParagraph(string[] lines, int first, List<string> paragraph)
    {
        if (paragraph.Count > 128) return string.Join('\n', paragraph);
        var hard = new bool[paragraph.Count];
        for (var i = 0; i < paragraph.Count; i++)
        {
            var authored = lines[first + i];
            if (authored.Length is 0 or > 4096 || !char.IsLetter(authored[0]))
                return string.Join('\n', paragraph);
            var prefix = authored.AsSpan().TrimEnd('\\');
            // Exclude embedded backslashes/paths, indented, structured,
            // HTML, link, code, emphasis and other ambiguous syntax.
            foreach (var ch in prefix)
                if (!char.IsLetterOrDigit(ch) && ch is not (' ' or ',' or '.' or ';' or '!' or '?' or '\'' or '"'))
                    return string.Join('\n', paragraph);
            hard[i] = i + 1 < paragraph.Count && (authored.Length - prefix.Length) % 2 == 1;
        }
        if (!hard.Contains(true)) return string.Join('\n', paragraph);
        return string.Join('\n', paragraph.Select((line, i) => hard[i] ? line[..^1] : line));
    }

    // Only plain GitLab paragraph continuations fold. Preserve authored Markdown hard breaks
    // using the original (untrimmed) lines; list items, fenced code and other hosts stay separate.
    private static string GitLabParagraph(string[] lines, int first, List<string> paragraph)
    {
        var text = new System.Text.StringBuilder(paragraph[0]);
        for (var i = 1; i < paragraph.Count; i++)
        {
            var previous = lines[first + i - 1];
            var escaped = (previous.Length - previous.TrimEnd('\\').Length) % 2 == 1;
            if (escaped) text.Length--;
            var hard = escaped || previous.EndsWith("  ", StringComparison.Ordinal) ||
                paragraph[i - 1].StartsWith('>') || paragraph[i].StartsWith('>');
            text.Append(hard ? '\n' : ' ').Append(paragraph[i]);
        }
        return text.ToString();
    }

    private Control BuildGithubAlert(GithubAlert alert, IReadOnlyList<InlineFileReference> files)
    {
        var (zh, en, brush) = alert.Kind switch
        {
            GithubAlertKind.Tip => ("提示", "Tip", "SuccessBrush"),
            GithubAlertKind.Important => ("重要", "Important", "PurpleBrush"),
            GithubAlertKind.Warning => ("警告", "Warning", "WarningBrush"),
            GithubAlertKind.Caution => ("当心", "Caution", "DangerBrush"),
            _ => ("注意", "Note", "AccentBrush")
        };
        var header = new TextBlock { Classes = { "markdownGithubAlertLabel" }, Text = UiText.IsEnglish ? en : zh,
            FontWeight = FontWeight.SemiBold };
        header[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(brush);
        var content = new StackPanel { Spacing = 5, Children = { header } };
        foreach (var block in alert.Blocks)
        {
            FindTextBlock text;
            if (block.Literal)
            {
                text = new FindTextBlock { SelectionOwner = this, FindQuery = FindQuery, Text = block.Text,
                    Classes = { "mono" }, TextWrapping = TextWrapping.Wrap };
                _findBlocks.Add(text);
            }
            else text = InlineText(block.Text, files, isProse: block.HeadingLevel == 0, inert: true);
            if (block.HeadingLevel > 0)
            {
                text.Classes.Add("markdownGithubAlertHeading");
                SetHeadingTypography(text, block.HeadingLevel);
                text.FontWeight = FontWeight.SemiBold;
            }
            content.Children.Add(text);
        }
        var card = new Border { Child = content, BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(10, 3, 0, 3), Classes = { "markdownGithubAlert", $"markdownGithubAlert-{alert.Kind.ToString().ToLowerInvariant()}" } };
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension(brush);
        return card;
    }

    private Control BuildInsight(IReadOnlyList<InsightParagraph> insight)
    {
        var paragraphs = new StackPanel { Spacing = 3 };
        foreach (var paragraph in insight)
        {
            var text = new FindTextBlock
            {
                SelectionOwner = this, FindQuery = FindQuery, Text = paragraph.Text, TextWrapping = TextWrapping.Wrap
            };
            if (paragraphs.Children.Count > 0) text.SelectionSeparator = "\n";
            _findBlocks.Add(text);
            Control node = text;
            for (var level = 0; level < paragraph.QuoteDepth; level++)
            {
                var quote = new Border
                {
                    Padding = new Thickness(9, 0, 0, 0), BorderThickness = new Thickness(1, 0, 0, 0),
                    Child = node, Classes = { "transcriptInsightQuote" }
                };
                quote[!Border.BorderBrushProperty] = new DynamicResourceExtension("DetailsBorderBrush");
                node = quote;
            }
            paragraphs.Children.Add(node);
        }
        var card = new Border
        {
            Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2, 0, 0, 0), Child = paragraphs, Classes = { "transcriptInsight" }
        };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("SubtleSurfaceBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("AccentBrush");
        return card;
    }

    private Control BuildCode(string language, string code, int openingLine, bool? isClosed = null)
    {
        var title = new TextBlock
        {
            Text = language.Equals("csharp", StringComparison.OrdinalIgnoreCase) ? "C#" : language.Length == 0 ? UiText.T("代码") : language,
            FontSize = 11, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.Classes.Add("muted");
        var copyIcon = new SymbolIcon { IconKey = "CopyIcon", Classes = { "icon" }, Width = 10, Height = 10 };
        var copy = new Button
        {
            Content = copyIcon, Width = 24, Height = 23, Padding = new Thickness(0), CornerRadius = new CornerRadius(5),
            Cursor = new Cursor(StandardCursorType.Hand), Classes = { "markdownCodeCopy" }
        };
        copy.Classes.Add("ghost");
        copy.Classes.Add("tool");
        ToolTip.SetTip(copy, UiText.T("复制代码"));
        AutomationProperties.SetName(copy, UiText.T("复制代码"));
        var copying = false;
        copy.Click += async (_, args) =>
        {
            args.Handled = true;
            if (copying || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            copying = true;
            try
            {
                await clipboard.SetTextAsync(code);
                copyIcon.IconKey = "CheckIcon";
                await Task.Delay(900);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or System.Runtime.InteropServices.ExternalException)
            {
                // Clipboard availability is transient; no content is logged.
            }
            finally
            {
                copyIcon.IconKey = "CopyIcon";
                copying = false;
            }
        };
        var text = new FindTextBlock
        {
            SelectionOwner = this, FindQuery = FindQuery,
            TextWrapping = TextWrapping.NoWrap, Classes = { "mono" }
        };
        _findBlocks.Add(text);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title } };
        text.FlowDirection = FlowDirection.LeftToRight;
        text.Classes.Add("markdownCodeText");
        MarkdownCodePresentation.ApplySyntax(text, language, code, OwnTypeScriptFence(language, openingLine, isClosed));
        var scroll = HorizontalScroller(text);
        var gutter = new MarkdownCodeGutter(text, code);
        var codeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { gutter, scroll } };
        Grid.SetColumn(scroll, 1);

        var wrapIcon = new SymbolIcon { IconKey = "CodeWrapIcon", Classes = { "icon" }, Width = 12, Height = 12 };
        var key = (openingLine, language);
        var wrap = new ToggleButton
        {
            Content = wrapIcon, Width = 24, Height = 23, Padding = new Thickness(0), CornerRadius = new CornerRadius(5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Classes = { "ghost", "tool", "markdownCodeWrap" }
        };
        var applyingDefault = false;
        UpdateCodeFont();
        UpdateWrapFromSettings();
        text.PropertyChanged += (_, change) =>
        {
            if (change.Property == CodeBlockFontSizeProperty) UpdateCodeFont();
            else if (change.Property == CodeWordBreakProperty) UpdateWrapFromSettings();
        };
        wrap.IsCheckedChanged += (_, _) =>
        {
            if (applyingDefault) return;
            var enabled = wrap.IsChecked == true;
            _fenceWrapOverrides[key] = enabled;
            ApplyWrap(enabled);
        };

        void UpdateCodeFont()
        {
            var size = text.GetValue(CodeBlockFontSizeProperty);
            text.FontSize = size;
            text.LineHeight = size * 1.5;
            gutter.InvalidateMeasure();
            gutter.InvalidateVisual();
        }

        void UpdateWrapFromSettings()
        {
            var enabled = _fenceWrapOverrides.TryGetValue(key, out var manual)
                ? manual
                : text.GetValue(CodeWordBreakProperty);
            applyingDefault = true;
            try { wrap.IsChecked = enabled; }
            finally { applyingDefault = false; }
            ApplyWrap(enabled);
        }

        void ApplyWrap(bool enabled)
        {
            text.TextWrapping = enabled ? TextWrapping.Wrap : TextWrapping.NoWrap;
            scroll.HorizontalScrollBarVisibility = enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            if (enabled) scroll.Offset = new Vector(0, scroll.Offset.Y);
            var label = UiText.T(enabled ? "关闭自动换行" : "自动换行");
            ToolTip.SetTip(wrap, label);
            AutomationProperties.SetName(wrap, label);
            gutter.InvalidateVisual();
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { wrap, copy } };
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        var content = new StackPanel { Spacing = 6, Children = { header, codeRow } };
        if (PreviewMarkdownFences && !InertAttachment && code.Length <= 128 * 1024 &&
            (language.Equals("markdown", StringComparison.OrdinalIgnoreCase) ||
             language.Equals("md", StringComparison.OrdinalIgnoreCase)))
        {
            var icon = new SymbolIcon { IconKey = "FileIcon", Classes = { "icon" }, Width = 11, Height = 11 };
            var toggle = new ToggleButton
            {
                Content = icon, Width = 24, Height = 23, Padding = new Thickness(0), CornerRadius = new CornerRadius(5),
                Cursor = new Cursor(StandardCursorType.Hand), Classes = { "ghost", "tool", "markdownFencePreviewToggle" }
            };
            actions.Children.Insert(0, toggle);
            MarkdownBody? rendered = null;
            toggle.IsCheckedChanged += (_, _) => UpdatePreview();
            UpdatePreview();

            void UpdatePreview()
            {
                var show = toggle.IsChecked == true;
                if (show && rendered is null)
                {
                    // Preview is a passive rendering of the exact code string,
                    // never a second active conversation or attachment surface.
                    rendered = new MarkdownBody { InertAttachment = true, SourceText = code, Classes = { "markdownFenceRendered" } };
                    content.Children.Add(rendered);
                }
                if (rendered is not null) rendered.IsVisible = show;
                wrap.IsVisible = codeRow.IsVisible = !show;
                icon.IconKey = show ? "CodeIcon" : "FileIcon";
                var label = UiText.T(show ? "显示 Markdown 源码" : "显示渲染后的 Markdown");
                AutomationProperties.SetName(toggle, label);
                ToolTip.SetTip(toggle, label);
            }
        }
        var card = new Border { Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Child = content, Classes = { "card", "markdownCodeBlock" } };
        if (isClosed is { } closed) card.Classes.Add(closed ? "markdownCodeClosed" : "markdownCodeOpen");
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("ComposerControlBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("DetailsBorderBrush");
        return card;
    }

    private Control BuildTable(string[] lines, ref int index, IReadOnlyList<InlineFileReference> files)
    {
        var columns = SplitCells(lines[index]);
        var separators = SplitCells(lines[index + 1]);
        var table = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", columns.Select(_ => "Auto"))) };
        var tableRows = new List<FindTextBlock[]>();
        var rectangular = true;
        var lastLiteralCellEmpty = false;
        // Only explicitly hosted local file previews share the native chat's
        // bounded word-wrapped table layout. Other inert attachments, embedded
        // views and chat behavior stay unchanged.
        var wrapText = Turn is not null && OpenChatLinksExternally && !InertAttachment ||
            WrapLocalFileTableText && InertAttachment;
        var wrappingCells = new List<Border>();
        var copying = false;
        Func<Task> copyPng = CopyPng;
        Func<bool> canCopyPng = () => !copying && TablePngSize(table, out _, out _);
        AddRow(columns, index, isHeader: true);
        index += 2;
        while (index < lines.Length && lines[index].Contains('|') && SplitCells(lines[index]) is { Length: > 0 } cells)
        {
            AddRow(cells, index, isHeader: false);
            index++;
        }
        if (rectangular && lastLiteralCellEmpty && tableRows.Count >= 2 && tableRows[^1][^1] is { RichTableCell: { } lastCell, TextLength: 0, Inlines.Count: 0 } blankCell)
            blankCell.RichTableCell = lastCell with { ExplicitTrailingBlank = true };
        var scroller = HorizontalScroller(table);
        if (wrappingCells.Count > 0)
        {
            scroller.SizeChanged += (_, change) =>
            {
                if (change.PreviousSize.Width == change.NewSize.Width || !double.IsFinite(change.NewSize.Width)
                    || change.NewSize.Width <= 0) return;
                // Auto columns keep their natural short widths. The scroll viewer still owns
                // tables whose minimum column widths exceed the chat lane.
                var width = Math.Clamp(Math.Floor(change.NewSize.Width / columns.Length), 72, 384);
                foreach (var cell in wrappingCells) cell.MaxWidth = width;
            };
        }
        return scroller;

        void AddRow(string[] cells, int sourceRow, bool isHeader)
        {
            rectangular &= cells.Length == columns.Length;
            lastLiteralCellEmpty = cells.Length == columns.Length && cells[^1].Length == 0;
            var row = table.RowDefinitions.Count;
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var visibleCells = new FindTextBlock[columns.Length];
            tableRows.Add(visibleCells);
            for (var column = 0; column < columns.Length; column++)
            {
                var localNotes = !isHeader && cells.Length == columns.Length
                    ? MapLocalFootnoteTableCellReferences(lines, sourceRow, cells, column) : null;
                var text = InlineText(column < cells.Length ? cells[column] : "", files, isProse: !isHeader,
                    localFootnotes: localNotes, tableBreaks: true);
                visibleCells[column] = text;
                text.RichTableCell = new(table, row, column, column < separators.Length ? separators[column] : "");
                text.CopyTableCsv = () => CopyTable(false);
                text.CopyTableForChat = () => CopyTable(true);
                text.CopyTablePng = copyPng;
                text.CanCopyTablePng = canCopyPng;
                text.CopyTableHtml = CopyHtml;
                text.TextWrapping = TextWrapping.NoWrap;
                if (column > 0) text.SelectionSeparator = "\t";
                else if (row > 0) text.SelectionSeparator = "\n";
                if (isHeader)
                    text.FontWeight = FontWeight.SemiBold;
                var cell = new Border
                {
                    Child = text,
                    MinWidth = 72,
                    Padding = new Thickness(8, 6),
                    BorderThickness = new Thickness(0, 0, 0, 1)
                };
                // The native text layout also supplies the pixels to Copy table as PNG.
                // Keep embedded controls at their natural width instead of clipping them.
                if (wrapText && (text.Inlines is not { } inlines || !inlines.Any(inline => inline is InlineUIContainer)))
                {
                    text.TextWrapping = TextWrapping.Wrap;
                    text.VerticalAlignment = VerticalAlignment.Top;
                    cell.MaxWidth = 384;
                    wrappingCells.Add(cell);
                }
                cell[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderHairlineBrush");
                Grid.SetColumn(cell, column);
                Grid.SetRow(cell, row);
                table.Children.Add(cell);
            }
        }

        async Task CopyPng()
        {
            if (copying || TopLevel.GetTopLevel(table)?.Clipboard is not { } clipboard ||
                !TablePngSize(table, out var pixels, out var scale)) return;
            copying = true;
            try
            {
                using var bitmap = CaptureTablePng(table, pixels, scale);
                await ChatImageInteraction.WritePngClipboardAsync(clipboard, bitmap);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or
                NotSupportedException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
            {
                // Keep clipboard rendering best effort without logging message text.
            }
            finally { copying = false; }
        }

        async Task CopyHtml()
        {
            if (copying || TopLevel.GetTopLevel(table)?.Clipboard is not { } clipboard) return;
            copying = true;
            try
            {
                var (html, plain) = MarkdownTableHtml.Serialize(tableRows.Select(row =>
                    row.Select(cell => cell.IsVisible ? cell.VisibleMarkdownCellText() : "")), separators);
                await WriteHtmlTableClipboardAsync(clipboard, html, plain);
            }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or NotSupportedException or IOException)
            {
                // Clipboard access is best effort; do not log table content.
            }
            finally { copying = false; }
        }

        async Task CopyTable(bool forChat)
        {
            if (copying || TopLevel.GetTopLevel(table)?.Clipboard is not { } clipboard) return;
            copying = true;
            try
            {
                var visible = tableRows.Select(row =>
                    row.Select(cell => cell.IsVisible ? cell.VisibleMarkdownCellText() : ""));
                var text = forChat ? MarkdownTableChatText.Serialize(visible, separators) : MarkdownTableCsv.Serialize(visible);
                await clipboard.SetTextAsync(text);
            }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
            {
                // Clipboard access is best effort; do not log table content.
            }
            finally { copying = false; }
        }
    }

    private static ScrollViewer HorizontalScroller(Control content) => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = content
    };

    private Control BuildList(string[] lines, ref int index, IReadOnlyList<InlineFileReference> files)
    {
        var levels = new List<(int Indent, int? Number, int? Displayed)>();
        var items = new StackPanel { Spacing = 4 };
        var hasPriorBlock = false;
        while (index < lines.Length)
        {
            var sourceRow = index;
            if (ReadNativeListItem(lines, ref index) is not { } item) break;
            while (levels.Count > 0 && levels[^1].Indent > item.Indent)
                levels.RemoveAt(levels.Count - 1);
            if (levels.Count == 0 || levels[^1].Indent < item.Indent)
                levels.Add((item.Indent, item.Number, null));
            var previous = levels[^1].Number;
            int? number = item.Number is null ? null : previous ?? item.Number;
            levels[^1] = (item.Indent, number is < int.MaxValue ? number + 1 : number, number);
            var marker = item.TaskChecked is { } done ? done ? "☑" : "☐" : number is null ? "•" : $"{number}.";
            var copyMarker = item.TaskChecked is { } isCheckedForCopy ? isCheckedForCopy ? "- [x] " : "- [ ] "
                : number is { } displayedNumber ? FormattableString.Invariant($"{displayedNumber}. ") : "- ";
            var markersWidth = Math.Max(20, marker.Length * 9);
            var row = new Grid
            {
                Classes = { "markdownListRow" },
                ColumnDefinitions = new ColumnDefinitions($"{markersWidth},*"),
                Margin = new Thickness((levels.Count - 1) * 19, 0, 0, 0)
            };
            if (InertAttachment && Turn is null && (ReadOnlyLocalTasks || EditLocalTask is not null) &&
                item.TaskChecked is { } checkedState && item.Blocks.Count > 0)
            {
                var box = new CheckBox
                {
                    IsEnabled = !ReadOnlyLocalTasks, IsChecked = checkedState, MinHeight = 20, MinWidth = 20, Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                AutomationProperties.SetName(box, item.Blocks[0].Text);
                if (!ReadOnlyLocalTasks && EditLocalTask is { } edit)
                {
                    BindLocalTask(box, edit, sourceRow, checkedState, lines[sourceRow], item, index);
                }
                row.Children.Add(box);
            }
            else
            {
                var gutter = new TextBlock { Text = marker, VerticalAlignment = VerticalAlignment.Top, Classes = { "markdownProse" } };
                if (item.TaskChecked is { } isChecked)
                {
                    gutter.Classes.Add("markdownTaskState");
                    gutter.Classes.Add(isChecked ? "markdownTaskChecked" : "markdownTaskUnchecked");
                    gutter[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(isChecked ? "SuccessBrush" : "DetailsBorderBrush");
                    AutomationProperties.SetName(gutter, UiText.IsEnglish
                        ? isChecked ? "Completed task" : "Incomplete task"
                        : isChecked ? "已完成任务" : "未完成任务");
                }
                row.Children.Add(gutter);
            }
            var content = new StackPanel { Spacing = 5 };
            var itemLead = _findBlocks.Count;
            var firstItemBlock = true;
            foreach (var block in item.Blocks)
            {
                var before = _findBlocks.Count;
                var control = block.FenceLanguage is { } language
                    ? BuildCode(language, block.Text, block.OpeningLine)
                    : InlineText(block.Text, files, rtlListProse:
                        (_renderedAssistantListDirection || LocalFilesListDirection && InertAttachment && Turn is null) &&
                        ResolveProseDirection(block.Text) == ProseDirection.RightToLeft);
                if (_findBlocks.Count > before)
                {
                    if (hasPriorBlock) _findBlocks[before].SelectionSeparator = "\n";
                    if (firstItemBlock && block.FenceLanguage is null)
                    {
                        _findBlocks[before].SelectionListMarker = copyMarker;
                        if (!InertAttachment && item.TaskChecked is null && item.Blocks.Count == 1)
                            _findBlocks[before].RichListOrdinals = levels.Select(entry => entry.Displayed).ToArray();
                    }
                    else if (!firstItemBlock && block.FenceLanguage is not null) _findBlocks[before].ListCodeLeadIndex = itemLead;
                }
                firstItemBlock = false;
                hasPriorBlock = true;
                content.Children.Add(control);
            }
            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            items.Children.Add(row);
        }
        return items;
    }

    private FindTextBlock InlineText(string text, IReadOnlyList<InlineFileReference> files, bool isProse = true, bool inert = false,
        bool[]? threadLiteralLines = null, int threadFirstLine = -1, bool rtlListProse = false,
        bool allowWebReferences = false, IReadOnlyDictionary<int, FootnoteReference>? localFootnotes = null, bool tableBreaks = false,
        int? literalExponent = null, IReadOnlyDictionary<int, int>? localMath = null)
    {
        inert |= InertAttachment;
        var block = new FindTextBlock { SelectionOwner = this, FindQuery = FindQuery, TextWrapping = TextWrapping.Wrap, Inlines = new InlineCollection() };
        if (rtlListProse) block.FlowDirection = FlowDirection.RightToLeft;
        if (isProse) block.Classes.Add("markdownProse");
        _findBlocks.Add(block);
        // In an unbound or non-prose chat block a hosted thread URL must stay text;
        // never hand it off to the system browser just because its owner is missing.
        var readThreads = threadLiteralLines is not null ||
            OpenChatLinksExternally && text.Contains(NativeThreadLinks.HostedPrefix, StringComparison.Ordinal);
        var plain = new System.Text.StringBuilder();
        var offset = 0;
        for (var index = 0; index < text.Length;)
        {
            var end = index;
            Inline? inline = null;
            string? inlineLabel = null;
            int? textLength = null;
            if (inert && localMath?.TryGetValue(index, out var localMathEnd) == true &&
                localMathEnd > index && localMathEnd <= text.Length)
            {
                // Pure typographic emphasis of the exact raw span keeps
                // selection, Find and clipboard UTF-16 geometry unchanged.
                end = localMathEnd;
                inline = new Run(text[index..end]) { FontStyle = FontStyle.Italic };
            }
            else if (_localFootnotes is { } footnotes && localFootnotes?.TryGetValue(index, out var reference) == true &&
                text.AsSpan(index).StartsWith("[^" + reference.Id + "]", StringComparison.OrdinalIgnoreCase))
            {
                end = index + reference.Id.Length + 3;
                inline = CreateLocalFootnoteReference(footnotes, reference);
                inlineLabel = text[index..end]; // Preserve the original marker in selection/copy.
            }
            else if (!inert && readThreads &&
                TryBuildNativeThreadInline(block, text, index, threadLiteralLines, threadFirstLine, out inline, out inlineLabel, out end))
            {
                // A transcript reference is never delegated to URL/file navigation.
            }
            else if (tableBreaks && TryReadTableLineBreak(text, index, out var breakEnd))
            {
                inline = new LineBreak();
                end = breakEnd;
            }
            else if ((tableBreaks || inert || OpenChatLinksExternally) && ChatWebUrls.EndOfInertTag(text, index) is var tagEnd && tagEnd > index)
            {
                plain.Append(text, index, tagEnd - index);
                index = tagEnd;
                continue;
            }
            else if (TryReadInlineCode(text, index, out var codeText, out var codeEnd))
            {
                var code = BuildInlineCodePill(block, codeText);
                if (rtlListProse || Classes.Contains("assistantMarkdownDirection"))
                    code.FlowDirection = FlowDirection.LeftToRight;
                if (!inert && !InertAttachment && OpenChatLinksExternally && Turn is { } owner &&
                    owner.Record.ReferencedFiles.Count > 0 && codeText is { Length: > 0 and <= 4096 })
                {
                    var literal = code;
                    var surface = new Grid { Children = { literal } };
                    MainWindowViewModel? workspace = null;
                    InlineFileChip? chip = null;
                    surface.AttachedToVisualTree += (_, _) =>
                    {
                        workspace = TopLevel.GetTopLevel(surface)?.DataContext as MainWindowViewModel;
                        if (workspace is not null) workspace.PropertyChanged += OwnerChanged;
                        Refresh();
                    };
                    surface.DetachedFromVisualTree += (_, _) =>
                    {
                        if (workspace is not null) workspace.PropertyChanged -= OwnerChanged;
                        workspace = null;
                        Refresh();
                    };

                    void OwnerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread)) Refresh();
                    }

                    void Refresh()
                    {
                        var file = ReferenceEquals(Turn, owner) && workspace is { } vm
                            ? vm.MatchRawEditorCitation(owner, codeText) : null;
                        if (file is not null && workspace?.BindLocalEditorCitation(owner, codeText, file, raw: true) is null)
                            file = null;
                        if (file is not null && chip?.File == file) return;
                        if (chip is not null) surface.Children.Remove(chip);
                        chip = file is null ? null : new InlineFileChip
                        {
                            EditorCitation = (this, owner, codeText), RawCodeSpelling = codeText, File = file
                        };
                        literal.IsVisible = chip is null;
                        if (chip is not null) surface.Children.Add(chip);
                    }

                    block.AddRawCitation(offset + plain.Length,
                        () => chip?.Content is Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true });
                    code = surface;
                }
                inline = new InlineUIContainer(code)
                {
                    BaselineAlignment = BaselineAlignment.Center
                };
                inlineLabel = codeText;
                end = codeEnd;
            }
            else if (!inert && text[index] == 'm' &&
                     TryBuildModelMention(block, text, index, out inline, out inlineLabel, out end))
            {
                // Preserve the original spelling for transcript search and selection copy.
            }
            else if (index == literalExponent)
            {
                plain.Append("**");
                index += 2;
                continue;
            }
            else if (text.AsSpan(index).StartsWith("**", StringComparison.Ordinal) &&
                     text.IndexOf("**", index + 2, StringComparison.Ordinal) is var boldEnd && boldEnd > index + 2)
            {
                inline = new Run(text[(index + 2)..boldEnd]) { FontWeight = FontWeight.SemiBold };
                end = boldEnd + 2;
            }
            else if (TryReadStrike(text, index, out var strike, out var strikeEnd))
            {
                inline = new Run(strike) { TextDecorations = TextDecorations.Strikethrough };
                end = strikeEnd;
            }
            else if (InertAttachment && TryReadInlineImage(text, index, out var inertAlt, out _, out var inertImageEnd))
            {
                inline = new Run(inertAlt);
                end = inertImageEnd;
            }
            else if (InertAttachment && TryReadInlineLink(text, index, out var inertLink))
            {
                inline = new Run(inertLink.Label);
                end = inertLink.End;
            }
            else if (!inert && TryReadInlineImage(text, index, out var imageAlt, out var imageTarget, out var imageEnd))
            {
                inline = new InlineUIContainer(BuildImageCard(imageAlt, imageTarget, maxWidth: 320, maxHeight: 240));
                inlineLabel = imageAlt;
                end = imageEnd;
            }
            else if (!inert && TryReadInlineLink(text, index, out var link))
            {
                var label = link.Label;
                var href = link.Destination;
                if (OpenChatLinksExternally && Turn is { } owner && ResolveEditorCitation(href, files) is { } editorFile)
                {
                    inline = new InlineUIContainer(new InlineFileChip { EditorCitation = (this, owner, href), File = editorFile });
                    inlineLabel = FileReferenceLabel(editorFile);
                }
                else
                {
                    var file = ResolveChatFileReference(href, files, out var shortened);
                    // Shortened references get the owner-bound, inspector-only citation route, not external actions.
                    inline = file is not null ? new InlineUIContainer(new InlineFileChip { CitationOnly = shortened, File = file })
                        : ChatWebUrls.TryCreate(href, out var uri)
                            ? new InlineUIContainer(BuildOrdinaryInlineWebLink(block, label, uri))
                            : TryBuildLocalImageLink(block, label, href) is { } imageLink
                                ? new InlineUIContainer(imageLink)
                                : new Run(label);
                    if (inline is InlineUIContainer) inlineLabel = file is null ? label : FileReferenceLabel(file);
                }
                end = link.End;
            }

            else if (!inert && allowWebReferences && _webReferences is { Definitions.Count: > 0 } references &&
                     references.TryReadLink(text, index, out var webReference) &&
                     ChatWebUrls.TryCreate(webReference.Destination, out var webDestination))
            {
                // Reference syntax can only enter the explicit browser-link
                // route, never a local file, issue fetch, or attachment action.
                inlineLabel = webReference.Label;
                inline = new InlineUIContainer(ChatBrowserLink.Build(block, inlineLabel, webDestination));
                end = webReference.End;
            }
            else if (InertAttachment && allowWebReferences && _localPassiveReferences is { Definitions.Count: > 0 } localReferences &&
                     localReferences.TryReadLink(text, index, out var localReference))
            {
                // Plain text plus an exact literal tooltip. No button, URI
                // target, browser, filesystem or image route is created.
                var label = new TextBlock
                {
                    Text = localReference.Label, Focusable = false,
                    Classes = { "file-markdown-passive-reference" }
                };
                ToolTip.SetTip(label, localReference.Destination);
                AutomationProperties.SetName(label, localReference.Label);
                AutomationProperties.SetHelpText(label, localReference.Destination);
                inlineLabel = localReference.Label;
                inline = new InlineUIContainer(label);
                end = localReference.End;
            }
            else if (!inert && TryReadCodexFollowUp(text, index, out var followUpLabel, out var followUpEnd))
            {
                var span = new Avalonia.Controls.Documents.Span();
                var length = 0;
                foreach (var (runText, isBold) in CodexFollowUpLabelRuns(followUpLabel))
                {
                    span.Inlines.Add(isBold ? new Run(runText) { FontWeight = FontWeight.SemiBold } : new Run(runText));
                    length += runText.Length;
                }
                inline = span;
                textLength = length;
                end = followUpEnd;
            }
            else if (!inert && TryReadCodexFileCitation(text, index, out var citation))
            {
                var citedFile = ResolveCodexFileCitation(citation, files);
                inline = citedFile is null ? new Run(citation.Label)
                    : new InlineUIContainer(new InlineFileChip { CitationOnly = true, File = citedFile });
                if (citedFile is not null) inlineLabel = FileReferenceLabel(citedFile);
                end = citation.End;
            }
            else if (!inert && OpenChatLinksExternally && ChatWebUrls.TryReadBare(text, index, out var urlEnd, out var bare))
            {
                inlineLabel = text[index..urlEnd];
                inline = new InlineUIContainer(ChatBrowserLink.Build(block, inlineLabel, bare, routePlainChatLink: RoutePlainChatLinkAsync));
                end = urlEnd;
            }
            else if (!inert && OpenChatLinksExternally && isProse && TryReadPullRequestIssue(text, index, out var issueEnd, out var issue))
            {
                inlineLabel = text[index..issueEnd];
                inline = new InlineUIContainer(ChatBrowserLink.Build(block, inlineLabel, issue));
                end = issueEnd;
            }
            else if (TryReadWindowsProsePath(text, index, out var windowsPath, out var windowsEnd))
            {
                inline = new Run(windowsPath);
                end = windowsEnd;
            }
            else if (!inert && !OpenChatLinksExternally && ChatWebUrls.TryReadBare(text, index, out var plainUrlEnd, out _))
            {
                plain.Append(text, index, plainUrlEnd - index);
                index = plainUrlEnd;
                continue;
            }
            else if (!inert && TryReadNativeMath(text, index, out var math))
            {
                inline = new Run(math.Tex) { FontStyle = FontStyle.Italic };
                end = math.End;
            }
            else if (!inert && TryReadMathProseEscape(text, index, out var mathText, out var mathEnd))
            {
                plain.Append(mathText);
                index = mathEnd;
                continue;
            }
            else if (TryReadProseEmphasisEscape(text, index, out var escaped))
            {
                plain.Append(escaped);
                index += 2;
                continue;
            }

            if (inline is null)
            {
                plain.Append(text[index++]);
                continue;
            }

            if (plain.Length > 0)
            {
                block.Inlines!.Add(new Run(plain.ToString()));
                offset += plain.Length;
                plain.Clear();
            }
            if (inlineLabel is not null) block.AddInlineLabel(offset, inlineLabel);
            block.Inlines!.Add(inline);
            offset += textLength ?? (inline is Run run ? run.Text?.Length ?? 0 : 1);
            index = end;
        }
        if (plain.Length > 0)
            block.Inlines!.Add(new Run(plain.ToString()));
        return block;
    }

    private Task<bool> RoutePlainChatLinkAsync(Uri uri)
    {
        if (uri.Fragment.StartsWith("#issuecomment-", StringComparison.Ordinal) &&
            this.FindAncestorOfType<RightPanelTabs>()?.TryRevealLoadedIssueComment(this, uri) == true)
            return Task.FromResult(true);
        return RouteConversationIssueLinks && this.FindAncestorOfType<MessagesTimeline>()?.DataContext is MainWindowViewModel workspace
            ? workspace.TryOpenConversationIssueAsync(uri, Turn)
            : Task.FromResult(false);
    }

    private void OpenInPreview(Uri uri)
    {
        if (TopLevel.GetTopLevel(this)?.DataContext is not MainWindowViewModel workspace) return;
        workspace.PreviewAddress = uri.AbsoluteUri;
        workspace.RefreshPreviewCommand.Execute(null);
        workspace.SelectInspectorTabCommand.Execute("Preview");
    }

    private string? ResolveWorkspaceDirectory() =>
        this.FindAncestorOfType<MessagesTimeline>()?.DataContext is MainWindowViewModel workspace
            ? workspace.ComposerDirectory(workspace.ActiveThread) : null;

    private void DisposeOwnedBitmaps()
    {
        foreach (var bitmap in _ownedBitmaps) bitmap.Dispose();
        _ownedBitmaps.Clear();
    }

    private const int CachedLocalImageLimit = 32;
    private static readonly Dictionary<(string Path, long WriteTicks, long Length), LinkedListNode<((string Path, long WriteTicks, long Length) Key, Bitmap Image)>> LocalImageCache = [];
    private static readonly LinkedList<((string Path, long WriteTicks, long Length) Key, Bitmap Image)> LocalImageLru = new();

    private static Bitmap? TryGetCachedLocalImage(string path, out (string Path, long WriteTicks, long Length) cacheKey)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                cacheKey = default;
                return null;
            }
            cacheKey = (path, info.LastWriteTimeUtc.Ticks, info.Length);
            if (LocalImageCache.TryGetValue(cacheKey, out var node))
            {
                LocalImageLru.Remove(node);
                LocalImageLru.AddFirst(node);
                return node.Value.Image;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            cacheKey = default;
        }
        return null;
    }

    private static void CacheLocalImage((string Path, long WriteTicks, long Length) cacheKey, Bitmap image)
    {
        if (string.IsNullOrEmpty(cacheKey.Path)) return;
        if (LocalImageCache.TryGetValue(cacheKey, out var existing))
        {
            LocalImageLru.Remove(existing);
            LocalImageCache.Remove(cacheKey);
        }
        var node = LocalImageLru.AddFirst((cacheKey, image));
        LocalImageCache[cacheKey] = node;
        while (LocalImageLru.Count > CachedLocalImageLimit)
        {
            var oldest = LocalImageLru.Last!;
            LocalImageLru.RemoveLast();
            LocalImageCache.Remove(oldest.Value.Key);
        }
    }

    private Control BuildImageCard(string alt, string target, double maxWidth = 420, double maxHeight = 350)
    {
        // A data spelling never becomes a generated or workspace file path,
        // including malformed/oversized data that a URI parser may refuse.
        if (target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return BuildUnavailableImageCard(string.IsNullOrWhiteSpace(alt) ? UiText.T("图片") : alt);
        var workspaceDir = ResolveWorkspaceDirectory();
        var generated = Turn?.ResolveGeneratedImageRenderTarget(target);
        Bitmap? preview = generated?.Preview;
        string? resolvedPath = generated?.ValidatedLocalPath;
        if (generated is null && Turn?.IsDirectManagedImagePath(target, workspaceDir) != true)
        {
            var candidatePath = LocalMarkdownImage.ResolveLocalPath(target, workspaceDir);
            var cacheKey = default((string Path, long WriteTicks, long Length));
            if (candidatePath is not null && TryGetCachedLocalImage(candidatePath, out cacheKey) is { } cached)
            {
                resolvedPath = candidatePath;
                preview = cached;
            }
            else if (LocalMarkdownImage.TryOpenRaster(target, workspaceDir, out var stream, out resolvedPath))
            {
                try
                {
                    using (stream) preview = ComposerAttachment.DecodePreview(stream, 550);
                    if (preview is not null)
                    {
                        if (!string.IsNullOrEmpty(resolvedPath) && cacheKey.Path != resolvedPath)
                            TryGetCachedLocalImage(resolvedPath, out cacheKey);
                        if (!string.IsNullOrEmpty(cacheKey.Path))
                            CacheLocalImage(cacheKey, preview);
                        else
                            _ownedBitmaps.Add(preview);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    preview = null;
                }
            }
        }

        var fallbackName = string.IsNullOrWhiteSpace(alt)
            ? (resolvedPath is not null ? Path.GetFileName(resolvedPath) : UiText.T("图片"))
            : alt;

        if (preview is null) return BuildUnavailableImageCard(fallbackName);

        var image = new Image
        {
            Source = preview,
            Stretch = Stretch.Uniform,
            MaxWidth = maxWidth,
            MaxHeight = maxHeight
        };
        var frame = new Border
        {
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            Child = image
        };
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(3),
            Margin = new Thickness(0, 2, 0, 3),
            Content = frame
        };
        button.Classes.Add("soft");
        button.Classes.Add("assistantImage");
        ToolTip.SetTip(button, fallbackName);
        AutomationProperties.SetName(button, fallbackName);
        FileStream? OpenRaster() => generated is not null
            ? (generated.TryOpenPreview(out var generatedRaster) ? generatedRaster : null)
            : OpenUnmanaged();
        FileStream? OpenUnmanaged()
        {
            var currentWorkspace = ResolveWorkspaceDirectory();
            return Turn?.IsDirectManagedImagePath(target, currentWorkspace) != true &&
                LocalMarkdownImage.TryOpenRaster(target, currentWorkspace, out var raster, out _) ? raster : null;
        }
        string? ResolveFullPath() => generated is not null
            ? generated.ValidatedLocalPath
            : Turn?.IsDirectManagedImagePath(target, ResolveWorkspaceDirectory()) != true
                ? LocalMarkdownImage.ResolveLocalPath(target, ResolveWorkspaceDirectory()) : null;
        ChatImageInteraction.Attach(button, OpenRaster, ResolveFullPath, () => fallbackName);
        button.Click += async (_, args) =>
        {
            args.Handled = true;
            await ChatImageInteraction.PreviewImageAsync(button, OpenRaster, ResolveFullPath, fallbackName);
        };
        return button;
    }

    private static Control BuildUnavailableImageCard(string fallbackName)
    {
        var unavailable = new TextBlock
        {
            Text = $"{fallbackName}（{UiText.T("图片不可用")}）",
            FontSize = 12,
            Margin = new Thickness(8, 5),
            TextWrapping = TextWrapping.Wrap
        };
        unavailable.Classes.Add("muted");
        var placeholder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Child = unavailable
        };
        placeholder[!Border.BackgroundProperty] = new DynamicResourceExtension("SubtleSurfaceBrush");
        placeholder[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderHairlineBrush");
        return placeholder;
    }

    private Control? TryBuildLocalImageLink(FindTextBlock paragraph, string label, string href)
    {
        var workspaceDir = ResolveWorkspaceDirectory();
        if (Turn?.IsDirectManagedImagePath(href, workspaceDir) == true ||
            !LocalMarkdownImage.TryOpenRaster(href, workspaceDir, out var probe, out _))
            return null;
        probe.Dispose();

        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var icon = new SymbolIcon
        {
            IconKey = "ImageFileIcon", Classes = { "icon" },
            Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center
        };
        icon[!SymbolIcon.StrokeProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var link = new InlineLinkButton(text)
        {
            Classes = { "inlineWebLink" },
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { icon, text } },
            Padding = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center
        };
        link[!ForegroundProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        ToolTip.SetTip(link, href);
        AutomationProperties.SetName(link, label);
        link.Click += async (_, args) =>
        {
            args.Handled = true;
            await ChatImageInteraction.PreviewImageAsync(link,
                () => LocalMarkdownImage.TryOpenRaster(href, ResolveWorkspaceDirectory(), out var raster, out string? _) ? raster : null,
                () => LocalMarkdownImage.ResolveLocalPath(href, ResolveWorkspaceDirectory()),
                label);
        };
        return link;
    }

    private static Control BuildInlineCodePill(FindTextBlock paragraph, string codeText)
    {
        var label = new InlineCodeSelection(paragraph)
        {
            Text = codeText,
            Classes = { "markdownInlineCodeText" },
            Focusable = true,
            IsTabStop = false,
            FontSize = Math.Max(10.5, paragraph.FontSize * 0.88),
            VerticalAlignment = VerticalAlignment.Center
        };
        label[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("CodeFont");
        var pill = new Border
        {
            Child = label,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1),
            Margin = new Thickness(2, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        pill[!Border.BackgroundProperty] = new DynamicResourceExtension("SubtleSurfaceBrush");
        return pill;
    }
}
