using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed record VisibleContentHit(string Path, int LineNumber, IReadOnlyList<FileWordRange> MatchRanges)
{
    public string FileMatchCount { get; init; } = "";
    public bool HasFileMatchCount => FileMatchCount.Length > 0;
    public string Location => $"{Path}:{LineNumber}:{MatchRanges[0].Start + 1}";
}

public sealed partial class MainWindowViewModel
{
    // Read only the current Files projection on explicit submit. Never walk the directory,
    // persist a content index, or use a displayed relative path as permission to open a file.
    private const int VisibleContentFileLimit = 64;
    private const int VisibleContentLineLimit = 200;
    private const int VisibleContentTargetLimit = 100;
    private const int VisibleContentByteLimit = 64 * 1024;
    private sealed record ContentOwner(WorkspaceTextCreationOwner Checkout, long Visit);
    private sealed record ContentTarget(FileTreeNode Node, byte[] Digest);
    private readonly Dictionary<VisibleContentHit, ContentTarget> _contentTargets = new(ReferenceEqualityComparer.Instance);
    private sealed record ContentPreview(string Source, string Numbered, bool IsUtf8);
    private (InlineFileReference File, ContentPreview Preview)? _openingContent;
    private ContentOwner? _contentOwner;
    private CancellationTokenSource? _contentRead;
    [ObservableProperty] private string _visibleContentQuery = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VisibleContentHint))]
    private bool _visibleContentUseRegex;
    [ObservableProperty] private bool _visibleContentMatchCase;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VisibleContentHint))]
    private bool _visibleContentWholeWord = true;
    public string VisibleContentHint => VisibleContentUseRegex
        ? UiText.T("在可见文件中查找正则表达式")
        : VisibleContentWholeWord ? UiText.T("在可见文件中查找整词") : UiText.T("在可见文件中查找文本");
    [ObservableProperty] private string _visibleContentStatus = "";
    [ObservableProperty] private IReadOnlyList<VisibleContentHit> _visibleContentResults = [];

    private ContentOwner? CurrentContentOwner() =>
        CurrentWorkspaceTextCreationOwner() is { } scope && scope.Root == _fileTreeLoadedRoot &&
        (ActiveThread is not { } thread ||
            !_archivedThreads.Contains(thread.ThreadId) && _delegations.FindByChild(thread.ThreadId) is null)
            ? new(scope, ComposerDraftVisit) : null;

    partial void OnVisibleContentQueryChanged(string value) => ResetVisibleContents();
    partial void OnVisibleContentUseRegexChanged(bool value) => ResetVisibleContents();
    partial void OnVisibleContentMatchCaseChanged(bool value) => ResetVisibleContents();
    partial void OnVisibleContentWholeWordChanged(bool value) => ResetVisibleContents();

    private void ResetVisibleContents(bool clearQuery = false)
    {
        var prior = _contentRead;
        _contentRead = null;
        prior?.Cancel();
        _contentOwner = null;
        _contentTargets.Clear();
        VisibleContentResults = [];
        VisibleContentStatus = "";
        if (clearQuery) VisibleContentQuery = "";
        else if (VisibleContentQuery.Length > 0) _contentOwner = CurrentContentOwner();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task FindVisibleContentsAsync()
    {
        ResetVisibleContents();
        var query = VisibleContentQuery;
        var useRegex = VisibleContentUseRegex;
        var wholeWord = VisibleContentWholeWord;
        var matchCase = VisibleContentMatchCase;
        if (CurrentContentOwner() is not { } owner || string.IsNullOrWhiteSpace(query) ||
            query.Length > VisibleFileContents.MaximumWordLength || query.Any(char.IsControl)) return;
        _contentOwner = owner;
        var root = owner.Checkout.Root;
        var candidates = VisibleFileTreeNodes.Take(513).ToArray();
        var ignored = _gitignoreNames;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _contentRead = work;
        work.CancelAfter(TimeSpan.FromSeconds(5));
        VisibleContentStatus = UiText.T("正在搜索项目文件…");
        var targets = new Dictionary<VisibleContentHit, ContentTarget>(ReferenceEqualityComparer.Instance);
        bool Current() => ReferenceEquals(_contentRead, work) && owner == CurrentContentOwner();
        var literalFallback = false;
        try
        {
            var partial = await Task.Run(async () =>
            {
                var pattern = useRegex ? new VisibleFilePattern(query, wholeWord, matchCase) : null;
                literalFallback = pattern?.IsLiteralFallback == true;
                var limited = candidates.Length > 512;
                var files = 0;
                foreach (var node in candidates.Take(512))
                {
                    work.Token.ThrowIfCancellationRequested();
                    if (node.IsDirectory || node.IsDimmed || node.Name.EndsWith(".env", StringComparison.OrdinalIgnoreCase) ||
                        node.RelativePath.Split(Path.DirectorySeparatorChar)
                            .Any(part => part.StartsWith('.') || DefaultDimmedNames.Contains(part) || ignored.Contains(part)) ||
                        PreviewFileFormat.Classify(node.Name) is not (PreviewFileKind.Text or PreviewFileKind.Markdown or
                            PreviewFileKind.Html or PreviewFileKind.Mermaid) || DelimitedPreviewReader.DelimiterFor(node.Name) is not null)
                        continue;
                    if (++files > VisibleContentFileLimit) return true;
                    var bytes = await ReadVisibleSourceAsync(node, root, work.Token);
                    if (bytes is null) { limited = true; continue; }
                    var decoded = DecodeVisibleContentText(bytes);
                    if (decoded.Failure != InspectorTextFailure.None) { limited = true; continue; }
                    var lines = PreviewTextDecoder.SplitSourceLines(decoded.Text);
                    // Count matching lines, not spans. When the click budget fills, finish
                    // only this snapshot's addressable rows; never retain extra targets.
                    var moreLines = lines.Length > VisibleContentLineLimit;
                    limited |= moreLines;
                    var matchedLines = 0;
                    var path = node.RelativePath.Replace(Path.DirectorySeparatorChar, '/');
                    List<VisibleContentHit> rows = [];
                    for (var i = 0; i < Math.Min(VisibleContentLineLimit, lines.Length); i++)
                    {
                        work.Token.ThrowIfCancellationRequested();
                        var ranges = pattern is null
                            ? VisibleFileContents.FindLiteral(lines[i], query, wholeWord, matchCase, out var clipped)
                            : pattern.Find(lines[i], out clipped, work.Token);
                        if (ranges.Count == 0) continue;
                        if (targets.Count == VisibleContentTargetLimit) return true;
                        limited |= clipped;
                        matchedLines++;
                        if (targets.Count + rows.Count < VisibleContentTargetLimit)
                            rows.Add(new(path, i + 1, ranges));
                    }
                    if (rows.Count == 0) continue;
                    rows[0] = rows[0] with
                    {
                        FileMatchCount = matchedLines.ToString(CultureInfo.CurrentCulture) + (moreLines ? "+" : "")
                    };
                    var target = new ContentTarget(node, SHA256.HashData(bytes));
                    foreach (var row in rows) targets.Add(row, target);
                    if (matchedLines > rows.Count) return true;
                }
                return limited;
            }, work.Token);
            if (!Current()) return;
            work.Token.ThrowIfCancellationRequested();
            foreach (var pair in targets) _contentTargets.Add(pair.Key, pair.Value);
            VisibleContentResults = targets.Keys.ToArray();
            VisibleContentStatus = targets.Count.ToString(CultureInfo.CurrentCulture) +
                (partial ? UiText.T("（仅部分文件或行）") : "") +
                (literalFallback ? " · " + UiText.T("正则表达式无效，已按字面文本搜索。") : "");
        }
        catch (NotSupportedException) when (useRegex)
        {
            if (Current()) VisibleContentStatus = UiText.T("不支持此正则表达式。");
        }
        catch (RegexMatchTimeoutException) when (useRegex)
        {
            if (Current()) VisibleContentStatus = UiText.T("正则表达式搜索超时。");
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            if (Current()) VisibleContentStatus = UiText.T("查找失败");
        }
        finally { if (ReferenceEquals(_contentRead, work)) _contentRead = null; }
    }

    private static async Task<byte[]?> ReadVisibleSourceAsync(FileTreeNode node, string root, CancellationToken token)
    {
        try { return await ReadVerifiedPreviewBytesAsync(node.FullPath, root, [root], VisibleContentByteLimit, token: token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static InspectorTextSnapshot DecodeVisibleContentText(ReadOnlySpan<byte> bytes)
    {
        var decoded = DecodeInspectorText(bytes, truncated: false);
        if (decoded.Failure == InspectorTextFailure.None)
            return decoded with { IsUtf8 = HasInspectorUtf8Encoding(bytes) };

        // Only this complete, size-limited search snapshot may be displayed
        // lossily. Never reinterpret a malformed explicit encoding or binary.
        if (decoded.Failure != InspectorTextFailure.InvalidEncoding ||
            bytes.Length is < 16 or > VisibleContentByteLimit ||
            !HasInspectorUtf8Encoding(bytes) || bytes.StartsWith("\uFEFF"u8) ||
            bytes.StartsWith("MZ"u8) || bytes.StartsWith("%PDF-"u8) ||
            bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8) ||
            bytes.StartsWith("RIFF"u8))
            return decoded;

        var ascii = 0;
        foreach (var value in bytes)
        {
            if (value is >= 0x20 and <= 0x7e or (byte)'\t' or (byte)'\r' or (byte)'\n')
                ascii++;
            else if (value < 0xa0) // C0, DEL, or C1 controls
                return decoded;
        }
        if ((long)ascii * 100 < (long)bytes.Length * 85) return decoded;

        // T3's match ranges refer to its UTF-8 replacement text, not a
        // guessed Latin-1 encoding. Search and opening use this same string;
        // the original bytes remain the only identity and never get edited.
        return new(Encoding.UTF8.GetString(bytes), false, IsUtf8: false);
    }

    private static async Task<ContentPreview?> PrepareContentPreviewAsync(ContentTarget target, string root, CancellationToken token)
    {
        var bytes = await ReadVisibleSourceAsync(target.Node, root, token);
        if (bytes is null || !SHA256.HashData(bytes).AsSpan().SequenceEqual(target.Digest)) return null;
        var snapshot = DecodeVisibleContentText(bytes);
        return snapshot.Failure == InspectorTextFailure.None
            ? new(snapshot.Text, FormatInspectorText(snapshot), snapshot.IsUtf8) : null;
    }

    [RelayCommand]
    private async Task OpenVisibleContentAsync(VisibleContentHit? hit)
    {
        if (hit is null || !_contentTargets.TryGetValue(hit, out var target) || _contentOwner is not { } owner) return;
        bool Current() => _contentTargets.ContainsKey(hit) && owner == CurrentContentOwner() &&
            VisibleFileTreeNodes.Contains(target.Node) && !_hostLifetime.IsCancellationRequested;
        if (!Current()) return;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _contentRead = work;
        work.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var preview = await Task.Run(() => PrepareContentPreviewAsync(target, owner.Checkout.Root, work.Token), work.Token);
            if (!Current()) return;
            if (preview is null)
            {
                ResetVisibleContents();
                VisibleContentStatus = UiText.T("文件已更改，请重新搜索。");
                return;
            }
            work.Token.ThrowIfCancellationRequested();
            await OpenFileInRightPanelCoreAsync(new InlineFileReference(target.Node.Name, target.Node.FullPath,
                hit.LineNumber.ToString(CultureInfo.InvariantCulture), "", "", hit.MatchRanges[0].Start + 1), Current, preview);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            if (Current()) VisibleContentStatus = UiText.T("查找失败");
        }
        finally { if (ReferenceEquals(_contentRead, work)) _contentRead = null; }
    }
}
