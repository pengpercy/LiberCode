using System.Globalization;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

/// <summary>Projects direct, top-level decimal markers from Word's conventional numbering part.</summary>
internal sealed class DocxDecimalNumbering
{
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly Dictionary<int, int> _next;

    private DocxDecimalNumbering(Dictionary<int, int> next) => _next = next;

    internal static DocxDecimalNumbering Read(XElement? numbering, CancellationToken token)
    {
        var starts = new Dictionary<int, int?>();
        var instances = new Dictionary<int, int?>();
        var next = new Dictionary<int, int>();
        if (numbering is null) return new(next);

        foreach (var definition in numbering.Elements(Word + "abstractNum"))
        {
            token.ThrowIfCancellationRequested();
            if (!TryId((string?)definition.Attribute(Word + "abstractNumId"), out var id)) continue;
            var levelZero = definition.Elements(Word + "lvl").Where(level =>
                (string?)level.Attribute(Word + "ilvl") == "0").Take(2).ToArray();
            int? start = null;
            if (definition.Element(Word + "numStyleLink") is null && definition.Element(Word + "styleLink") is null &&
                levelZero is [var level] && Value(level, "numFmt") == "decimal" &&
                Value(level, "lvlText") == "%1." && level.Element(Word + "isLgl") is null)
            {
                var startValue = Value(level, "start");
                if (TryId(startValue, out var declared) && declared <= 1_000_000) start = declared;
            }
            if (!starts.TryAdd(id, start)) starts[id] = null;
        }

        foreach (var instance in numbering.Elements(Word + "num"))
        {
            token.ThrowIfCancellationRequested();
            if (!TryId((string?)instance.Attribute(Word + "numId"), out var id) || id == 0) continue;
            int? start = null;
            if (!instance.Elements(Word + "lvlOverride").Any() &&
                TryId(Value(instance, "abstractNumId"), out var definition) &&
                starts.TryGetValue(definition, out var resolved))
                start = resolved;
            if (!instances.TryAdd(id, start)) instances[id] = null;
        }
        foreach (var (id, start) in instances)
            if (start is { } value) next.Add(id, value);
        return new(next);
    }

    internal string? TakeMarker(XElement? properties)
    {
        var list = properties is null ? null : OnlyChild(properties, "numPr");
        if (list is null || (list.Element(Word + "ilvl") is not null && Value(list, "ilvl") != "0") ||
            !TryId(Value(list, "numId"), out var id) || !_next.TryGetValue(id, out var number)) return null;
        _next[id] = number + 1;
        return number.ToString(CultureInfo.InvariantCulture) + ". ";
    }

    private static string? Value(XElement element, string part) =>
        (string?)OnlyChild(element, part)?.Attribute(Word + "val");

    private static XElement? OnlyChild(XElement element, string part)
    {
        using var items = element.Elements(Word + part).GetEnumerator();
        if (!items.MoveNext()) return null;
        var child = items.Current;
        return items.MoveNext() ? null : child;
    }

    private static bool TryId(string? text, out int id) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}
