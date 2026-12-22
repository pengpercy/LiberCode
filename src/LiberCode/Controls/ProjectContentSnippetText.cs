using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>Display a literal bounded Files excerpt with its already verified offsets.</summary>
public sealed class ProjectContentSnippetText : TextBlock
{
    public static FuncValueConverter<ProjectContentMatch, string> ResultAccessibleName { get; } =
        new(match => match is null ? "" : string.Format(UiText.T("{0}，第 {1} 行"), match.RelativePath, match.LineNumber));

    public static readonly StyledProperty<ProjectContentMatch?> MatchProperty =
        AvaloniaProperty.Register<ProjectContentSnippetText, ProjectContentMatch?>(nameof(Match));

    public ProjectContentMatch? Match
    {
        get => GetValue(MatchProperty);
        set => SetValue(MatchProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != MatchProperty) return;
        var inlines = Inlines!;
        inlines.Clear();
        if (Match is not { DisplaySnippet: { Length: > 0 and <= 256 } text } match)
        {
            AutomationProperties.SetName(this, "");
            return;
        }
        AutomationProperties.SetName(this, text);
        var cursor = 0;
        foreach (var mark in match.DisplayMatchRanges)
        {
            if (mark.Start < cursor || mark.End <= mark.Start || mark.End > text.Length)
            {
                inlines.Clear();
                inlines.Add(new Run(text));
                return;
            }
            if (mark.Start > cursor) inlines.Add(new Run(text[cursor..mark.Start]));
            var run = new Run(text[mark.Start..mark.End]) { FontWeight = FontWeight.SemiBold };
            run[!Run.BackgroundProperty] = new DynamicResourceExtension("WarningSurfaceBrush");
            run[!Run.ForegroundProperty] = new DynamicResourceExtension("PrimaryTextBrush");
            inlines.Add(run);
            cursor = mark.End;
        }
        if (cursor < text.Length) inlines.Add(new Run(text[cursor..]));
    }
}
