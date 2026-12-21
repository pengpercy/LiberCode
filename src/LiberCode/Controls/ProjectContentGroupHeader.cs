using Avalonia;
using Avalonia.Controls;
using LiberCode.Core.Projects;

namespace LiberCode.Controls;

/// <summary>Presentation-only heading for the first exact returned row of a path.</summary>
public sealed class ProjectContentGroupHeader : TextBlock
{
    public static readonly StyledProperty<ProjectContentMatch?> MatchProperty =
        AvaloniaProperty.Register<ProjectContentGroupHeader, ProjectContentMatch?>(nameof(Match));
    public static readonly StyledProperty<IReadOnlyDictionary<ProjectContentMatch, string>?> HeadersProperty =
        AvaloniaProperty.Register<ProjectContentGroupHeader, IReadOnlyDictionary<ProjectContentMatch, string>?>(nameof(Headers));

    public ProjectContentGroupHeader() => IsVisible = false;

    public ProjectContentMatch? Match
    {
        get => GetValue(MatchProperty);
        set => SetValue(MatchProperty, value);
    }

    public IReadOnlyDictionary<ProjectContentMatch, string>? Headers
    {
        get => GetValue(HeadersProperty);
        set => SetValue(HeadersProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != MatchProperty && change.Property != HeadersProperty) return;
        var heading = Match is { } hit && Headers is { } headers && headers.TryGetValue(hit, out var value) ? value : null;
        Text = heading ?? "";
        IsVisible = heading is { Length: > 0 };
    }
}
