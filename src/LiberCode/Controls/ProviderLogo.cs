using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using LiberCode.Contracts;

namespace LiberCode.Controls;

public sealed class ProviderLogo : Image
{
    public static readonly StyledProperty<ProviderDriverKind?> DriverProperty =
        AvaloniaProperty.Register<ProviderLogo, ProviderDriverKind?>(nameof(Driver));

    private static readonly Dictionary<(string Name, bool Dark), Bitmap> Images = [];

    public ProviderLogo() => ActualThemeVariantChanged += (_, _) => UpdateLogo();

    public ProviderDriverKind? Driver
    {
        get => GetValue(DriverProperty);
        set => SetValue(DriverProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DriverProperty)
            UpdateLogo();
    }

    private void UpdateLogo()
    {
        Source = Driver is { } driver ? For(driver, ActualThemeVariant == ThemeVariant.Dark) : null;
    }

    public static Bitmap For(ProviderDriverKind driver, bool dark) => Asset(driver switch
    {
        ProviderDriverKind.OpenCode => "opencode",
        ProviderDriverKind.AcpRegistry => "acp-registry",
        _ => driver.ToString().ToLowerInvariant()
    }, dark);

    internal static Bitmap Asset(string name, bool dark)
    {
        // Keep the rasterized upstream marks shared across templates and support both theme palettes.
        if (Images.TryGetValue((name, dark), out var image))
            return image;
        var file = name == "antigravity" ? name : $"{name}-{(dark ? "dark" : "light")}";
        using var stream = AssetLoader.Open(new Uri($"avares://LiberCode/Assets/ProviderLogos/{file}.png"));
        return Images[(name, dark)] = new Bitmap(stream);
    }
}
