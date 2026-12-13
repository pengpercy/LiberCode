using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

/// <summary>Single-line work caption. Formula runs are inert TeX, just like the expanded Markdown.</summary>
public sealed class WorkCaption : TextBlock
{
    public static readonly StyledProperty<ReasoningActivityProjection.Caption> CaptionProperty =
        AvaloniaProperty.Register<WorkCaption, ReasoningActivityProjection.Caption>(nameof(Caption), new(""));

    public ReasoningActivityProjection.Caption Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != CaptionProperty) return;
        var (text, formulas) = Caption;
        Inlines?.Clear();
        if (formulas is null)
        {
            Text = text;
            return;
        }

        Text = null;
        var inlines = Inlines!;
        var cursor = 0;
        foreach (var range in formulas)
        {
            if (cursor < range.Start.Value) inlines.Add(new Run(text[cursor..range.Start.Value]));
            var formula = new Run(text[range]) { FontStyle = FontStyle.Italic };
            AutomationProperties.SetName(formula, text[range]);
            inlines.Add(formula);
            cursor = range.End.Value;
        }
        if (cursor < text.Length) inlines.Add(new Run(text[cursor..]));
    }
}
