using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static (string Text, string Summary) FormatDelimitedInspectorText(InspectorTextSnapshot preview, char delimiter)
    {
        var result = DelimitedPreviewReader.Parse(preview.Text.AsSpan(), delimiter, inputComplete: !preview.Truncated);
        static string ReadableCell(string value) => value.ReplaceLineEndings(" ↵ ").Replace('\t', ' ');
        var rows = result.Rows.Select(row => string.Join('\t', row.Select(ReadableCell)));
        var body = FormatInspectorText(new(string.Join('\n', rows), result.Truncated));
        var culture = UiText.UsageNumberCulture;
        var size = preview.Bytes switch
        {
            >= 1024 * 1024 => (preview.Bytes / (1024m * 1024m)).ToString("0.#", culture) + " MB",
            >= 1024 => (preview.Bytes / 1024m).ToString("0.#", culture) + " KB",
            _ => preview.Bytes.ToString("N0", culture) + " B"
        };
        var label = result.Truncated ? "{0:N0} 行 · {1:N0} 列 · {2}（部分）" : "{0:N0} 行 · {1:N0} 列 · {2}";
        return (body, string.Format(culture, UiText.T(label), result.DataRowCount, result.ColumnCount, size));
    }
}
