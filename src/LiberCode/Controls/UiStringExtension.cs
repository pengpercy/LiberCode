using Avalonia;
using Avalonia.Markup.Xaml.MarkupExtensions;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class UiStringExtension(string key)
{
    public object ProvideValue(IServiceProvider services)
    {
        var resourceKey = "ui:" + key;
        if (Application.Current is { } app && !app.Resources.ContainsKey(resourceKey))
            app.Resources[resourceKey] = UiText.T(key);
        return new DynamicResourceExtension(resourceKey).ProvideValue(services);
    }
}
