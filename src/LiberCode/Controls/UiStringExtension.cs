using Avalonia.Markup.Xaml.MarkupExtensions;

namespace LiberCode.Controls;

public sealed class UiStringExtension(string key)
{
    public object ProvideValue(IServiceProvider services) => new DynamicResourceExtension("ui:" + key).ProvideValue(services);
}
