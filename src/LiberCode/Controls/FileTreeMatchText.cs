using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace LiberCode.Controls;

/// <summary>Paints supplied search hits without changing the accessible label or the underlying file.</summary>
public sealed class FileTreeMatchText : TextBlock
{
    public static readonly StyledProperty<string> ValueProperty =
        AvaloniaProperty.Register<FileTreeMatchText, string>(nameof(Value), "");

    public static readonly StyledProperty<IReadOnlyList<int>?> MatchIndicesProperty =
        AvaloniaProperty.Register<FileTreeMatchText, IReadOnlyList<int>?>(nameof(MatchIndices));

    public string Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IReadOnlyList<int>? MatchIndices
    {
        get => GetValue(MatchIndicesProperty);
        set => SetValue(MatchIndicesProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ValueProperty && change.Property != MatchIndicesProperty) return;
        var value = Value ?? "";
        var runs = Inlines!;
        runs.Clear();
        var cursor = 0;
        var indices = MatchIndices ?? [];
        for (var i = 0; i < indices.Count;)
        {
            var start = indices[i++];
            if (start < cursor || start >= value.Length) continue;
            var end = start + 1;
            while (i < indices.Count && indices[i] == end && end < value.Length)
            {
                i++;
                end++;
            }
            // A recycled Avalonia row can receive the next label before its
            // next index binding. Never split a UTF-16 pair mid-rebind.
            if (char.IsLowSurrogate(value[start]) || (end < value.Length && char.IsLowSurrogate(value[end]))) continue;
            if (cursor < start) runs.Add(new Run(value[cursor..start]));
            runs.Add(new Run(value[start..end]) { FontWeight = FontWeight.SemiBold });
            cursor = end;
        }
        if (cursor < value.Length) runs.Add(new Run(value[cursor..]));
    }
}
