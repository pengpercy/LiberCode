using Avalonia.Media;
using Avalonia.Platform;

namespace LiberCode.Controls;

internal static class ProjectLucideIcons
{
    private static readonly Lazy<Dictionary<string, string[]>> Outlines = new(Load);
    private static readonly Dictionary<string, (Geometry? Stroke, Geometry? Fill)> Geometries = new();

    internal static IEnumerable<string> SearchNames => Outlines.Value.Where(entry => !entry.Value[0].StartsWith('@')).Select(entry => entry.Key);

    internal static (Geometry? Stroke, Geometry? Fill) Get(string name)
    {
        if (!Outlines.Value.TryGetValue(name, out var outline))
            return default;
        if (outline[0].StartsWith('@'))
            return Get(outline[0][1..]);
        if (!Geometries.TryGetValue(name, out var geometry))
        {
            geometry = (outline[0].Length > 0 ? StreamGeometry.Parse(outline[0]) : null,
                outline.Length > 1 ? StreamGeometry.Parse(outline[1]) : null);
            Geometries.Add(name, geometry);
        }
        return geometry;
    }

    private static Dictionary<string, string[]> Load()
    {
        using var stream = AssetLoader.Open(new Uri("avares://LiberCode/Assets/ProjectIcons/Lucide.tsv"));
        using var reader = new StreamReader(stream);
        var outlines = new Dictionary<string, string[]>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
                continue;
            var fields = line.Split('\t');
            outlines.Add(fields[0], fields[1..]);
        }
        return outlines;
    }
}
