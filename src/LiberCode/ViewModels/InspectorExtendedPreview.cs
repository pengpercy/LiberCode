using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private enum ExtendedInspectorFormat { Notebook, Rtf, Ods }
    private sealed record ExtendedInspectorContent(string Text, RtfTextDocument? Rtf = null);

    private static ExtendedInspectorFormat? GetExtendedInspectorFormat(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ipynb" => ExtendedInspectorFormat.Notebook,
            ".rtf" => ExtendedInspectorFormat.Rtf,
            ".ods" => ExtendedInspectorFormat.Ods,
            _ => null
        };

    // Snapshot only bounded, permitted local bytes; none of these formats may
    // execute content, launch a process, fetch resources or expand file scope.
    private static async Task<ExtendedInspectorContent> LoadExtendedInspectorPreviewAsync(string full,
        string root, string[] roots, ExtendedInspectorFormat format)
    {
        var unavailable = new ExtendedInspectorContent(UiText.T("无法读取当前项目文件"));
        if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, roots) is not { } identity)
            return unavailable;
        var modified = File.GetLastWriteTimeUtc(full);
        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var maximum = format switch
        {
            ExtendedInspectorFormat.Rtf => RtfTextPreview.MaximumBytes,
            ExtendedInspectorFormat.Ods => OdsPreviewReader.MaximumArchiveBytes,
            _ => SavedNotebookPreview.MaximumBytes
        };
        var length = stream.Length;
        if (length <= 0 || length > maximum) return unavailable;
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes);
        if (stream.ReadByte() != -1 || modified != File.GetLastWriteTimeUtc(full) ||
            await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, roots) != identity)
            return unavailable;

        if (format == ExtendedInspectorFormat.Rtf)
        {
            var rich = BoundRtfDisplay(RtfTextPreview.Parse(bytes));
            return new(string.Concat(rich.Runs.Select(item => item.Text)), rich);
        }
        if (format == ExtendedInspectorFormat.Ods)
        {
            using var workbook = new MemoryStream(bytes, writable: false);
            return new(RenderOdsPreview(OdsPreviewReader.Read(workbook)));
        }
        return new(RenderNotebookPreview(SavedNotebookPreview.Parse(bytes)));
    }

    private static RtfTextDocument BoundRtfDisplay(RtfTextDocument document)
    {
        var runs = new List<RtfTextRun>();
        var remaining = 128 * 1024;
        foreach (var run in document.Runs)
        {
            if (runs.Count >= 2_000 || remaining == 0)
            {
                runs.Add(new("…", RtfTextMarks.None));
                break;
            }
            if (run.Text.Length > remaining)
            {
                var length = char.IsHighSurrogate(run.Text[remaining - 1]) ? remaining - 1 : remaining;
                if (length != 0) runs.Add(run with { Text = run.Text[..length] });
                runs.Add(new("…", RtfTextMarks.None));
                break;
            }
            runs.Add(run);
            remaining -= run.Text.Length;
        }
        return new(runs);
    }

    private static string RenderOdsPreview(OdsWorkbookPreview workbook)
    {
        var result = new StringBuilder();
        var number = 0;
        Add("OpenDocument Spreadsheet");
        foreach (var sheet in workbook.Sheets)
        {
            if (!Add(sheet.Name)) break;
            foreach (var row in sheet.Rows)
            {
                var values = row.Select(value => new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray()));
                if (!Add(string.Join('\t', values))) break;
            }
            if (sheet.Truncated && !Add("…")) break;
        }
        if (workbook.Truncated || result.Length >= 128 * 1024) result.AppendLine("…");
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
