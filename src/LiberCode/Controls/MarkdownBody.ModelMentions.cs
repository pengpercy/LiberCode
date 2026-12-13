using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Contracts;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    // Only the conversation timeline supplies this project-scoped catalogue.
    // Unresolved tokens in pasted text, files and offline previews stay literal.
    public static readonly StyledProperty<IEnumerable<ProviderInstanceInfo>?> ModelProvidersProperty =
        AvaloniaProperty.Register<MarkdownBody, IEnumerable<ProviderInstanceInfo>?>(nameof(ModelProviders));

    public IEnumerable<ProviderInstanceInfo>? ModelProviders
    {
        get => GetValue(ModelProvidersProperty);
        set => SetValue(ModelProvidersProperty, value);
    }

    private bool TryBuildModelMention(FindTextBlock paragraph, string value, int start,
        out Inline? inline, out string? source, out int end)
    {
        inline = null;
        source = null;
        end = start;
        const string prefix = "model:";
        if (!value.AsSpan(start).StartsWith(prefix, StringComparison.Ordinal) ||
            start > 0 && !char.IsWhiteSpace(value[start - 1]) && value[start - 1] is not ('(' or '[' or '"' or '\'') ||
            ModelProviders is not { } providers) return false;

        var first = start + prefix.Length;
        var at = first;
        if (at >= value.Length || !char.IsAsciiLetter(value[at])) return false;
        while (at < value.Length && (char.IsAsciiLetterOrDigit(value[at]) || value[at] is '_' or '-')) at++;
        if (at >= value.Length || value[at] != '/' || at - first > 128) return false;
        var instance = value[first..at];
        var slug = ++at;
        while (at < value.Length && at - slug < 256 &&
               (char.IsAsciiLetterOrDigit(value[at]) || value[at] is '-' or '_' or '.' or '/')) at++;
        if (at < value.Length && !char.IsWhiteSpace(value[at]) &&
            value[at] is not (',' or ';' or ':' or '!' or '?' or ')' or ']' or '"' or '\'')) return false;
        while (at > slug && value[at - 1] == '.') at--;
        if (at <= slug) return false;
        var id = value[slug..at];
        var provider = providers.FirstOrDefault(p => p.InstanceId == instance);
        if (provider is null || provider.Models.FirstOrDefault(m => m.Id == id) is not { } model ||
            string.IsNullOrWhiteSpace(model.Label)) return false;

        end = at;
        source = value[start..end];
        var label = new TextBlock { Text = model.Label, VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.FontSizeProperty, paragraph.GetObservable(TextBlock.FontSizeProperty));
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MainInfoTextBrush");
        var details = new StackPanel { Spacing = 4, MaxWidth = 380 };
        foreach (var line in new[] { model.Label, model.SubProvider ?? provider.DisplayName, source })
            details.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        var button = new Button
        {
            Content = label, Classes = { "ghost" }, Padding = new Thickness(4, 0), MinHeight = 0,
            Cursor = new Cursor(StandardCursorType.Hand), Flyout = new Flyout { Content = details }
        };
        AutomationProperties.SetName(button, $"Model {model.Label}. Show details");
        inline = new InlineUIContainer(button) { BaselineAlignment = BaselineAlignment.Center };
        return true;
    }
}
