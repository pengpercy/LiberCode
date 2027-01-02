using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed record InspectorEpubImage(string Label, DocxEmbeddedPngPreview Image);
public sealed record InspectorEpubMediaPreview(IReadOnlyList<InspectorEpubImage> Images, bool HasOmissions);

public sealed partial class MainWindowViewModel
{
    private enum ExtendedInspectorFormat { Notebook, Rtf, Ods, Xlsx, Odt, Docx, Odp, Pptx, Epub, Archive, Sqlite }
    private sealed record ExtendedInspectorContent(string Text, StyledTextDocument? Styled = null,
        LocalArchivePreview? Archive = null, InspectorDocxMediaPreview? DocxMedia = null, XlsxPreviewReader.Workbook? Xlsx = null,
        EpubBookPreview? Epub = null, XlsxSheetPreview? XlsxFirst = null, OdsWorkbookPreview? Ods = null, SavedNotebookDocument? Notebook = null, OdtDocumentPreview? Odt = null, IReadOnlyList<WorkspaceSqliteTablePreview>? Sqlite = null);

    public sealed record InspectorDocxMediaPreview(IReadOnlyList<DocxEmbeddedPngPreview> Images, bool HasOmissions)
    {
        public bool HasImages => Images.Count != 0;
    }

    private InspectorDocxMediaPreview? _inspectorDocxMedia;

    public InspectorDocxMediaPreview? InspectorDocxMedia
    {
        get => _inspectorDocxMedia;
        private set
        {
            if (SetProperty(ref _inspectorDocxMedia, value)) OnPropertyChanged(nameof(HasInspectorDocxMedia));
        }
    }

    public bool HasInspectorDocxMedia => InspectorDocxMedia is not null;

    private static ExtendedInspectorFormat? GetExtendedInspectorFormat(string path) =>
        PreviewFileFormat.LiteralKind(path) switch
        {
            PreviewFileKind.Ipynb => ExtendedInspectorFormat.Notebook,
            PreviewFileKind.Sqlite => ExtendedInspectorFormat.Sqlite,
            PreviewFileKind.Rtf => ExtendedInspectorFormat.Rtf,
            PreviewFileKind.Ods => ExtendedInspectorFormat.Ods,
            PreviewFileKind.Xlsx => ExtendedInspectorFormat.Xlsx,
            PreviewFileKind.Odt => ExtendedInspectorFormat.Odt,
            PreviewFileKind.Docx => ExtendedInspectorFormat.Docx,
            PreviewFileKind.Odp => ExtendedInspectorFormat.Odp,
            PreviewFileKind.Pptx => ExtendedInspectorFormat.Pptx,
            PreviewFileKind.Epub => ExtendedInspectorFormat.Epub,
            PreviewFileKind.Archive when Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".tar" or ".gz" or ".tgz" or ".dmg" => ExtendedInspectorFormat.Archive,
            _ => null
        };

    // Snapshot only bounded, permitted local bytes; none of these formats may
    // execute content, launch a process, fetch resources or expand file scope.
    private static async Task<ExtendedInspectorContent> LoadExtendedInspectorPreviewAsync(string full,
        string root, string[] roots, ExtendedInspectorFormat format)
    {
        if (format == ExtendedInspectorFormat.Sqlite)
            return await LoadWorkspaceSqliteSnapshotAsync(full, root);
        var unavailable = new ExtendedInspectorContent(UiText.T("无法读取当前项目文件"));
        var maximum = format switch
        {
            ExtendedInspectorFormat.Rtf => RtfTextPreview.MaximumBytes,
            ExtendedInspectorFormat.Ods => OdsPreviewReader.MaximumArchiveBytes,
            ExtendedInspectorFormat.Xlsx => XlsxPreviewReader.MaximumArchiveBytes,
            ExtendedInspectorFormat.Odt => OdtPreviewReader.MaximumArchiveBytes,
            ExtendedInspectorFormat.Docx => DocxDocumentPreview.MaximumArchiveBytes,
            ExtendedInspectorFormat.Odp => OdpPreviewReader.MaximumArchiveBytes,
            ExtendedInspectorFormat.Pptx => PptxSlideTextReader.MaximumArchiveBytes,
            ExtendedInspectorFormat.Epub => EpubPreviewReader.MaximumArchiveBytes,
            ExtendedInspectorFormat.Archive => LocalArchivePreview.MaximumArchiveBytes,
            _ => SavedNotebookPreview.MaximumBytes
        };
        var bytes = await ReadVerifiedPreviewBytesAsync(full, root, roots, maximum);
        if (bytes is null) return unavailable;

        if (format == ExtendedInspectorFormat.Archive)
            return new("", Archive: LocalArchivePreview.Open(Path.GetFileName(full), bytes));

        if (format == ExtendedInspectorFormat.Rtf)
        {
            var rich = BoundStyledDisplay(RtfTextPreview.Parse(bytes));
            return new(string.Concat(rich.Runs.Select(item => item.Text)), rich);
        }
        if (format == ExtendedInspectorFormat.Ods)
        {
            using var workbook = new MemoryStream(bytes, writable: false);
            var preview = OdsPreviewReader.Read(workbook);
            return new(RenderOdsPreview(preview), Ods: preview.GridSheets.Count != 0 ? preview : null);
        }
        if (format == ExtendedInspectorFormat.Xlsx)
            return await Task.Run(() =>
            {
                var workbook = XlsxPreviewReader.Open(bytes);
                var first = workbook.ReadFirst();
                return new ExtendedInspectorContent(RenderXlsxSheet(first),
                    Xlsx: workbook, XlsxFirst: first);
            });
        if (format == ExtendedInspectorFormat.Odt)
        {
            using var archive = new MemoryStream(bytes, writable: false);
            var document = OdtPreviewReader.Read(archive);
            var fullRich = ProjectOdtPreview(document);
            var rich = BoundStyledDisplay(fullRich);
            // Never show an image whose surrounding text did not survive the
            // existing native rich display budget.
            if (document.Images.Count != 0 && !fullRich.Runs.SequenceEqual(rich.Runs))
                document = document with { Images = [], HasOmittedImages = true };
            return new(string.Concat(rich.Runs.Select(item => item.Text)), rich,
                Odt: document.Images.Count != 0 || document.HasOmittedImages ? document : null);
        }
        if (format == ExtendedInspectorFormat.Docx)
            return await Task.Run(() =>
            {
                using var archive = new MemoryStream(bytes, writable: false);
                return ProjectDocxPreview(DocxDocumentPreview.Read(archive));
            });
        if (format == ExtendedInspectorFormat.Odp)
        {
            using var archive = new MemoryStream(bytes, writable: false);
            return new(RenderNumberedDocument("OpenDocument Presentation", PresentationText(OdpPreviewReader.Read(archive))));
        }
        if (format == ExtendedInspectorFormat.Pptx)
            return new(RenderNumberedDocument(UiText.T("PowerPoint 演示文稿（文本预览）"),
                PptxText(PptxSlideTextReader.Read(bytes))));
        if (format == ExtendedInspectorFormat.Epub)
        {
            using var archive = new MemoryStream(bytes, writable: false);
            var book = EpubPreviewReader.Read(archive);
            return new(RenderNumberedDocument("EPUB", EpubText(book)), Epub: book.Chapters.Count > 1 ||
                book.Chapters.Any(chapter => chapter.Images.Count != 0 || chapter.HasOmittedImages) ? book : null);
        }
        var notebook = SavedNotebookPreview.Parse(bytes);
        return new(RenderNotebookPreview(notebook), Notebook: notebook.Plots.Count != 0 || notebook.HasOmittedPlots ? notebook : null);
    }

    private static ExtendedInspectorContent ProjectDocxPreview(DocxDocumentPreview document)
    {
        var runs = new List<DocumentTextRun>();
        foreach (var line in document.Lines)
        {
            var marks = line.Bold ? DocumentTextMarks.Bold : DocumentTextMarks.None;
            foreach (var part in line.Text.ReplaceLineEndings("\n").Split('\n'))
            {
                if (part.Length != 0) runs.Add(new(part, marks));
                runs.Add(new("\n", DocumentTextMarks.None));
            }
        }
        var rich = BoundStyledDisplay(new StyledTextDocument(runs), document.HasTruncatedBody
            ? UiText.T("内容过长，预览已截断。") : null);
        var media = document.EmbeddedPngs.Count != 0 || document.HasOmittedEmbeddedImages
            ? new InspectorDocxMediaPreview(document.EmbeddedPngs, document.HasOmittedEmbeddedImages) : null;
        return new(string.Concat(rich.Runs.Select(item => item.Text)), rich, DocxMedia: media);
    }

    private sealed record InspectorFileVersion(string Path, string Identity, long Length, DateTime Modified);

    private static async Task<byte[]?> ReadVerifiedPreviewBytesAsync(string full, string root, string[] roots,
        int maximum, InspectorFileVersion? expected = null, CancellationToken token = default)
    {
        if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, roots, token) is not { } identity)
            return null;
        var modified = File.GetLastWriteTimeUtc(full);
        if (expected is not null && (expected.Identity != identity || expected.Modified != modified)) return null;
        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length;
        if (length <= 0 || length > maximum || expected is not null && expected.Length != length) return null;
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, token);
        if (await stream.ReadAsync(new byte[1], token) != 0 || modified != File.GetLastWriteTimeUtc(full) ||
            await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, roots, token) != identity)
            return null;
        return bytes;
    }

    private static StyledTextDocument ProjectOdtPreview(OdtDocumentPreview document)
    {
        var runs = new List<DocumentTextRun>();
        foreach (var block in document.Blocks)
        {
            if (block.Kind == OdtBlockKind.Divider)
                runs.Add(new("────────", DocumentTextMarks.None));
            else
            {
                foreach (var fragment in block.Runs)
                {
                    var marks = DocumentTextMarks.None;
                    if (fragment.Style.Bold ?? block.Kind == OdtBlockKind.Heading) marks |= DocumentTextMarks.Bold;
                    if (fragment.Style.Italic == true) marks |= DocumentTextMarks.Italic;
                    if (fragment.Style.Underline == true) marks |= DocumentTextMarks.Underline;
                    if (fragment.Style.Strikethrough == true) marks |= DocumentTextMarks.Strike;
                    if (fragment.Superscript) marks |= DocumentTextMarks.Superscript;
                    var parts = fragment.Text.ReplaceLineEndings("\n").Split('\n');
                    for (var index = 0; index < parts.Length; index++)
                    {
                        if (index != 0) runs.Add(new("\n", DocumentTextMarks.None));
                        if (parts[index].Length > 0) runs.Add(new(parts[index], marks));
                    }
                }
            }
            runs.Add(new("\n", DocumentTextMarks.None));
        }
        if (document.Truncated) runs.Add(new("…", DocumentTextMarks.None));
        return new(runs);
    }

    private static IEnumerable<string> PptxText(PptxPresentationText presentation)
    {
        foreach (var (slide, index) in presentation.Slides.Select((slide, index) => (slide, index)))
        {
            yield return string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("幻灯片 {0}"), index + 1);
            foreach (var paragraph in slide.Paragraphs) yield return paragraph;
        }
    }

    private static IEnumerable<string> PresentationText(OdpPresentationPreview presentation)
    {
        foreach (var (page, index) in presentation.Pages.Select((page, index) => (page, index)))
        {
            yield return string.IsNullOrWhiteSpace(page.Title) ? (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : page.Title;
            foreach (var paragraph in page.Paragraphs) yield return paragraph;
        }
    }

    public sealed record InspectorEpubChoice(int Ordinal, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record InspectorEpub(EpubBookPreview Book, InlineFileReference File, string ProjectId,
        string Root, int Request, long Visit, string WholeText, IReadOnlyList<InspectorEpubChoice> Choices);
    private InspectorEpub? _inspectorEpub;
    private InspectorEpubChoice? _selectedInspectorEpubChapter;
    private bool _updatingEpubChoices;

    public InspectorEpubMediaPreview? InspectorEpubMedia
    {
        get
        {
            if (_inspectorEpub is not { } owner || !IsMountedInspectorEpub(owner)) return null;
            var selected = _selectedInspectorEpubChapter?.Ordinal ?? -1;
            var images = new List<InspectorEpubImage>();
            var omitted = false;
            for (var ordinal = 0; ordinal < owner.Book.Chapters.Count; ordinal++)
            {
                if (selected >= 0 && selected != ordinal) continue;
                var chapter = owner.Book.Chapters[ordinal];
                omitted |= chapter.HasOmittedImages;
                foreach (var image in chapter.Images)
                    images.Add(new($"{ordinal + 1}. {UiText.T("嵌入图片")}", image));
            }
            return images.Count != 0 || omitted ? new(images.AsReadOnly(), omitted) : null;
        }
    }
    public bool HasInspectorEpubMedia => InspectorEpubMedia is not null;

    private void NotifyInspectorEpubMedia()
    {
        OnPropertyChanged(nameof(InspectorEpubMedia));
        OnPropertyChanged(nameof(HasInspectorEpubMedia));
    }

    public bool HasInspectorEpubChoices => _selectedInspectorEpubChapter is not null;
    public IReadOnlyList<InspectorEpubChoice> InspectorEpubChoices =>
        HasInspectorEpubChoices && _inspectorEpub is { } owner ? owner.Choices : [];
    public InspectorEpubChoice? SelectedInspectorEpubChapter
    {
        get => _selectedInspectorEpubChapter;
        set
        {
            if (_updatingEpubChoices || value is null || ReferenceEquals(value, _selectedInspectorEpubChapter) ||
                _inspectorEpub is not { } owner || !IsMountedInspectorEpub(owner) ||
                !owner.Choices.Any(choice => ReferenceEquals(choice, value))) return;
            _selectedInspectorEpubChapter = value;
            OnPropertyChanged(nameof(SelectedInspectorEpubChapter));
            if (!IsMountedInspectorEpub(owner) || !ReferenceEquals(_selectedInspectorEpubChapter, value)) return;
            var text = value.Ordinal < 0 ? owner.WholeText : RenderNumberedDocument("EPUB",
                ChapterText(owner.Book.Chapters[value.Ordinal], owner.Book.Truncated));
            PublishInspectorEpubText(text);
            NotifyInspectorEpubMedia();
        }
    }

    private bool OwnsInspectorEpub(InspectorEpub owner) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.ProjectId &&
        owner.Request == _fileRequest && owner.Visit == ComposerDraftVisit &&
        ReferenceEquals(ActiveInspectorFile, owner.File) && InspectorWorkingDirectory == owner.Root;

    private bool IsMountedInspectorEpub(InspectorEpub owner) =>
        ReferenceEquals(_inspectorEpub, owner) && OwnsInspectorEpub(owner) &&
        IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && !IsInspectorTextEditing;

    private void InstallInspectorEpub(EpubBookPreview book, InlineFileReference file, string projectId,
        string root, int request, long visit, string wholeText)
    {
        var choices = new List<InspectorEpubChoice>(book.Chapters.Count + 1) { new(-1, UiText.T("全部章节")) };
        foreach (var (chapter, ordinal) in book.Chapters.Select((chapter, ordinal) => (chapter, ordinal)))
        {
            var label = new string(chapter.Title.Take(100).Where(ch => !char.IsControl(ch)).ToArray()).Trim();
            if (label.Length > 0 && char.IsHighSurrogate(label[^1])) label = label[..^1];
            choices.Add(new(ordinal, label.Length == 0 ? (ordinal + 1).ToString() : $"{ordinal + 1}. {label}"));
        }
        var owner = new InspectorEpub(book, file, projectId, root, request, visit, wholeText, choices);
        if (!OwnsInspectorEpub(owner)) return;
        _inspectorEpub = owner;
        RefreshInspectorEpubScope();
    }

    private void ResetInspectorEpub()
    {
        _inspectorEpub = null;
        SetInspectorEpubChoice(null);
        NotifyInspectorEpubMedia();
    }

    private void RefreshInspectorEpubScope()
    {
        if (_inspectorEpub is not { } owner) return;
        if (!OwnsInspectorEpub(owner))
        {
            ResetInspectorEpub();
            return;
        }
        if (!IsMountedInspectorEpub(owner))
        {
            if (!HasInspectorEpubChoices)
            {
                NotifyInspectorEpubMedia();
                return;
            }
            SetInspectorEpubChoice(null);
            if (ReferenceEquals(_inspectorEpub, owner) && OwnsInspectorEpub(owner))
                PublishInspectorEpubText(owner.WholeText);
        }
        else if (!HasInspectorEpubChoices && owner.Book.Chapters.Count > 1)
            SetInspectorEpubChoice(owner.Choices[0]);
        NotifyInspectorEpubMedia();
    }

    private void SetInspectorEpubChoice(InspectorEpubChoice? choice)
    {
        if (ReferenceEquals(_selectedInspectorEpubChapter, choice)) return;
        _selectedInspectorEpubChapter = choice;
        _updatingEpubChoices = true;
        try
        {
            OnPropertyChanged(nameof(InspectorEpubChoices));
            OnPropertyChanged(nameof(SelectedInspectorEpubChapter));
            OnPropertyChanged(nameof(HasInspectorEpubChoices));
        }
        finally { _updatingEpubChoices = false; }
    }

    private void PublishInspectorEpubText(string text)
    {
        _liveFileText = text;
        OnPropertyChanged(nameof(InspectorFileText));
        OnPropertyChanged(nameof(InspectorFileLines));
    }

    private static IEnumerable<string> ChapterText(EpubChapterPreview chapter, bool bookTruncated = false)
    {
        if (!string.IsNullOrWhiteSpace(chapter.Title)) yield return chapter.Title;
        yield return chapter.Text;
        if (bookTruncated) yield return "…";
    }

    private static IEnumerable<string> EpubText(EpubBookPreview book)
    {
        foreach (var chapter in book.Chapters)
            foreach (var line in ChapterText(chapter)) yield return line;
        if (book.Truncated) yield return "…";
    }

    private static string RenderNumberedDocument(string title, IEnumerable<string> chunks)
    {
        var result = new StringBuilder();
        var number = 0;
        foreach (var part in new[] { title }.Concat(chunks))
        {
            foreach (var line in part.ReplaceLineEndings("\n").Split('\n'))
            {
                var available = 128 * 1024 - result.Length - 8;
                if (available <= 0 || ++number > 2000)
                    return result.AppendLine("…").ToString();
                result.Append($"{number,4}  ");
                var length = Math.Min(available, line.Length);
                if (length < line.Length && char.IsHighSurrogate(line[length - 1])) length--;
                foreach (var character in line.AsSpan(0, length))
                    if (character == '\t' || !char.IsControl(character)) result.Append(character);
                if (length < line.Length) return result.AppendLine("…").ToString();
                result.Append('\n');
            }
        }
        return result.ToString();
    }

    private static StyledTextDocument BoundStyledDisplay(StyledTextDocument document, string? finalNotice = null)
    {
        var runs = new List<DocumentTextRun>();
        // A native DOCX paragraph stop has its own user-facing notice. Reserve
        // one run plus space for it, its newline and any generic ellipsis.
        var remaining = 128 * 1024 - (finalNotice is null ? 0 : finalNotice.Length + 2);
        var runBudget = finalNotice is null ? 2_000 : 1_998;
        foreach (var run in document.Runs)
        {
            if (runs.Count >= runBudget || remaining == 0)
            {
                runs.Add(new("…", DocumentTextMarks.None));
                break;
            }
            if (run.Text.Length > remaining)
            {
                var length = char.IsHighSurrogate(run.Text[remaining - 1]) ? remaining - 1 : remaining;
                if (length != 0) runs.Add(run with { Text = run.Text[..length] });
                runs.Add(new("…", DocumentTextMarks.None));
                break;
            }
            runs.Add(run);
            remaining -= run.Text.Length;
        }
        if (finalNotice is not null) runs.Add(new("\n" + finalNotice, DocumentTextMarks.None));
        return new(runs);
    }

    private static string RenderOdsPreview(OdsWorkbookPreview workbook) =>
        RenderWorkbookPreview(workbook.Sheets.Select(sheet => (sheet.Name, sheet.Rows, sheet.Truncated)),
            workbook.Truncated, "OpenDocument Spreadsheet");

    private static string RenderWorkbookPreview(
        IEnumerable<(string Name, IReadOnlyList<IReadOnlyList<string>> Rows, bool Truncated)> sheets,
        bool truncated, string heading)
    {
        var result = new StringBuilder();
        var number = 0;
        Add(heading);
        foreach (var sheet in sheets)
        {
            if (!Add(sheet.Name)) break;
            foreach (var row in sheet.Rows)
            {
                var values = row.Select(value => new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray()));
                if (!Add(string.Join('\t', values))) break;
            }
            if (sheet.Truncated && !Add("…")) break;
        }
        if (truncated || result.Length >= 128 * 1024) result.AppendLine("…");
        return result.ToString();

        bool Add(string value)
        {
            var allowed = 128 * 1024 - result.Length - 8;
            if (allowed <= 0)
            {
                result.AppendLine("…");
                return false;
            }
            result.Append($"{++number,4}  ");
            if (value.Length > allowed)
            {
                if (char.IsHighSurrogate(value[allowed - 1])) allowed--;
                result.Append(value.AsSpan(0, allowed)).AppendLine("…");
                return false;
            }
            result.AppendLine(value);
            return true;
        }
    }

    private static string RenderNotebookPreview(SavedNotebookDocument document)
    {
        var result = new StringBuilder();
        int line = 0;
        const int lineLimit = 2_000;
        const int characterLimit = 128 * 1024;
        var stopped = false;
        Add($"Jupyter Notebook · {document.Language}");
        for (var index = 0; index < document.Cells.Count && !stopped; index++)
        {
            var cell = document.Cells[index];
            Add(cell.Kind switch
            {
                SavedNotebookCellKind.Code => $"In [{index + 1}]",
                SavedNotebookCellKind.Markdown => $"Markdown [{index + 1}]",
                _ => $"Raw [{index + 1}]"
            });
            Add(cell.Source);
            foreach (var output in cell.Outputs)
            {
                Add(output.Kind == SavedNotebookOutputKind.HtmlSource ? "Out · HTML source" : "Out");
                Add(output.Text);
                if (stopped) break;
            }
        }
        if (stopped) result.AppendLine("…");
        return result.ToString();

        void Add(string value)
        {
            if (stopped) return;
            foreach (var row in value.ReplaceLineEndings("\n").Split('\n'))
            {
                if (++line > lineLimit || row.Length + result.Length > characterLimit)
                {
                    stopped = true;
                    break;
                }
                result.Append($"{line,4}  ");
                foreach (var character in row)
                    if (character == '\t' || !char.IsControl(character)) result.Append(character);
                result.Append('\n');
            }
        }
    }
}
