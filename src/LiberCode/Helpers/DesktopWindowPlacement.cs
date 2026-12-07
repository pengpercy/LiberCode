using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Helpers;

/// <summary>Apply startup geometry before Avalonia positions the native window.</summary>
internal static class DesktopWindowPlacement
{
    private static readonly Lock Sync = new();

    internal enum Kind { Main, Settings, ImagePreview }

    internal static void Prepare(Window window, Kind? kind = null, Window? owner = null, string? storage = null)
    {
        // CenterScreen uses the owner's monitor for child windows, not the owner rectangle.
        // Avalonia accounts for decorations and monitor scaling when it shows the native window.
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var screen = owner is null ? window.Screens.Primary :
            window.Screens.ScreenFromWindow(owner) ?? window.Screens.Primary;
        var fit = screen is { Scaling: > 0 } && screen.WorkingArea.Width > 0 && screen.WorkingArea.Height > 0
            ? new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling)
            : Size.Infinity;
        var remember = kind is not null && window.CanResize && window.SizeToContent == SizeToContent.Manual &&
            (owner?.DataContext ?? window.DataContext) is not MainWindowViewModel { IsStaticPreview: true };
        storage ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "window-sizes.json");
        var saved = remember ? Read(storage, kind!.Value) : null;
        if (double.IsFinite(window.Width) || saved is not null)
            window.Width = Fit(saved?.Width ?? window.Width, window.MinWidth, window.MaxWidth, fit.Width);
        if (double.IsFinite(window.Height) || saved is not null)
            window.Height = Fit(saved?.Height ?? window.Height, window.MinHeight, window.MaxHeight, fit.Height);
        if (!remember) return;

        Size? initial = null, changedNormalSize = null;
        window.Opened += (_, _) =>
        {
            if (window.WindowState == WindowState.Normal && Valid(window.ClientSize))
                initial = window.ClientSize;
        };
        window.Resized += (_, args) =>
        {
            // Ignore automatic layout/scaling, and never use maximized or full-screen dimensions.
            if (initial is { } opened && window.WindowState == WindowState.Normal &&
                args.Reason is WindowResizeReason.User or WindowResizeReason.Unspecified or WindowResizeReason.Application &&
                Valid(args.ClientSize))
            {
                changedNormalSize = args.ClientSize == opened ? null : args.ClientSize;
            }
        };
        window.Closed += (_, _) =>
        {
            // A smaller monitor's startup clamp alone must not replace the stored size.
            var latest = changedNormalSize ?? (saved is null ? initial : null);
            if (latest is { } size && size != saved)
                Save(storage, kind!.Value, size);
        };
    }

    private static double Fit(double desired, double min, double max, double screen)
        => Math.Clamp(desired, min, Math.Max(min, Math.Min(max, Math.Floor(screen))));

    private static bool Valid(Size size) => size.Width is >= 100 and <= 32768 && size.Height is >= 100 and <= 32768;

    private static Size? Read(string path, Kind kind)
    {
        lock (Sync)
            return ReadAll(path).TryGetValue(kind, out var size) ? size : null;
    }

    private static Dictionary<Kind, Size> ReadAll(string path)
    {
        var sizes = new Dictionary<Kind, Size>();
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 4096) return sizes;
            using var doc = JsonDocument.Parse(input);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return sizes;
            foreach (var key in Enum.GetValues<Kind>())
            {
                if (doc.RootElement.TryGetProperty(key.ToString(), out var entry) && entry.ValueKind == JsonValueKind.Array &&
                    entry.GetArrayLength() == 2 && entry[0].ValueKind == JsonValueKind.Number &&
                    entry[1].ValueKind == JsonValueKind.Number && entry[0].TryGetDouble(out var width) &&
                    entry[1].TryGetDouble(out var height) && Valid(new Size(width, height)))
                    sizes[key] = new(width, height);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return sizes;
    }

    private static void Save(string path, Kind kind, Size size)
    {
        lock (Sync)
        {
            var sizes = ReadAll(path);
            sizes[kind] = size;
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new Utf8JsonWriter(file))
                {
                    writer.WriteStartObject();
                    foreach (var (key, value) in sizes)
                    {
                        writer.WriteStartArray(key.ToString());
                        writer.WriteNumberValue(value.Width);
                        writer.WriteNumberValue(value.Height);
                        writer.WriteEndArray();
                    }
                    writer.WriteEndObject();
                }
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
