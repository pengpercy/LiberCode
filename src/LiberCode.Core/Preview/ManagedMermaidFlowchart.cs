namespace LiberCode.Core.Preview;

public enum MermaidFlowDirection { LeftRight, RightLeft, TopBottom, BottomTop }
public enum MermaidNodeShape { Rectangle, Rounded, Diamond }
public sealed record MermaidFlowNode(string Id, string Label, MermaidNodeShape Shape, int Layer);
public sealed record MermaidFlowEdge(string From, string To, string? Label);
public sealed record ManagedMermaidFlowchart(MermaidFlowDirection Direction,
    IReadOnlyList<MermaidFlowNode> Nodes, IReadOnlyList<MermaidFlowEdge> Edges)
{
    private const int MaximumSourceLength = 32_768;

    private static readonly HashSet<string> MarkupTagNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "audio", "base", "br", "canvas", "div", "embed", "foreignObject", "form", "iframe",
        "image", "img", "input", "link", "math", "meta", "object", "picture", "script", "source", "span",
        "style", "svg", "track", "video",
    };

    // Standalone preview has no HTML or Mermaid metadata renderer. Recognize
    // explicit syntax without interpreting attributes or resolving any resource.
    public static bool RequiresLiteralDisclosure(string text)
    {
        if (text.Length > MaximumSourceLength) return false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '@')
            {
                var next = i + 1;
                while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
                if (next < text.Length && text[next] == '{') return true;
                i = next - 1;
                continue;
            }

            if (text[i] != '<' || i + 1 == text.Length) continue;
            var start = i + 1;
            if (text[start] is '!' or '?') return true;
            if (text[start] == '/') start++;
            if (start == text.Length || !char.IsAsciiLetter(text[start])) continue;

            var end = start + 1;
            while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '-' or '_')) end++;
            // A bounded tag-name token with a tag delimiter is not the ordinary
            // standalone less-than sign or an unrecognized literal such as <now>.
            if (end - start <= 16 && end < text.Length &&
                (text[end] is '>' or '/' || char.IsWhiteSpace(text[end])) &&
                MarkupTagNames.Contains(text[start..end]))
                return true;
            i = end - 1;
        }

        return false;
    }

    // A bounded native flowchart subset, not Mermaid JS. Anything outside it
    // is shown as literal source by the caller, never interpreted.
    public static ManagedMermaidFlowchart? Parse(string text)
    {
        if (text.Length is 0 or > MaximumSourceLength || RequiresLiteralDisclosure(text)) return null;
        using var reader = new StringReader(text);
        MermaidFlowDirection? direction = null;
        var nodes = new List<(string Id, string? Label, MermaidNodeShape Shape)>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var edges = new List<MermaidFlowEdge>();
        var lines = 0;
        while (reader.ReadLine() is { } raw)
        {
            if (++lines > 256) return null;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal) && !line.StartsWith("%%{", StringComparison.Ordinal)) continue;
            if (line.Length > 512) return null;
            if (direction is null)
            {
                var parts = line.TrimEnd(';').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || parts[0] is not ("flowchart" or "graph")) return null;
                direction = parts[1] switch
                {
                    "LR" => MermaidFlowDirection.LeftRight, "RL" => MermaidFlowDirection.RightLeft,
                    "TB" or "TD" => MermaidFlowDirection.TopBottom, "BT" => MermaidFlowDirection.BottomTop,
                    _ => null
                };
                if (direction is null) return null;
                continue;
            }

            var tokens = new LineTokens(line);
            if (!ReadNode(tokens, out var current)) return null;
            while (tokens.Take("-->"))
            {
                string? edgeLabel = null;
                if (tokens.Take("|") && !tokens.Delimited('|', 80, out edgeLabel)) return null;
                if (edges.Count >= 64 || !ReadNode(tokens, out var next) || next == current) return null;
                if (!edges.Any(edge => edge.From == current && edge.To == next))
                    edges.Add(new(current, next, edgeLabel));
                current = next;
            }
            if (!tokens.AtEnd()) return null;
        }
        if (direction is null || nodes.Count == 0) return null;

        // Stable longest-path layers for a DAG. Unsupported cycles fall back
        // to source rather than fabricating relationships.
        var incoming = new int[nodes.Count];
        foreach (var edge in edges) incoming[index[edge.To]]++;
        var ready = new Queue<int>(Enumerable.Range(0, nodes.Count).Where(i => incoming[i] == 0));
        var layer = new int[nodes.Count];
        var visited = 0;
        while (ready.TryDequeue(out var current))
        {
            visited++;
            foreach (var edge in edges.Where(edge => edge.From == nodes[current].Id))
            {
                var next = index[edge.To];
                layer[next] = Math.Max(layer[next], layer[current] + 1);
                if (--incoming[next] == 0) ready.Enqueue(next);
            }
        }
        if (visited != nodes.Count || layer.Max() >= 12) return null;
        return new(direction.Value, nodes.Select((node, i) =>
            new MermaidFlowNode(node.Id, node.Label ?? node.Id, node.Shape, layer[i])).ToArray(), edges.ToArray());

        bool ReadNode(LineTokens tokens, out string id)
        {
            id = tokens.Identifier();
            if (id.Length is 0 or > 48 || id is "click" or "classDef" or "style" or "class" or "subgraph" or "end" or "linkStyle")
                return false;
            var shape = MermaidNodeShape.Rectangle;
            string? label = null;
            if (tokens.Take("["))
            {
                if (!tokens.Delimited(']', 128, out label)) return false;
            }
            else if (tokens.Take("("))
            {
                if (!tokens.Delimited(')', 128, out label)) return false;
                shape = MermaidNodeShape.Rounded;
            }
            else if (tokens.Take("{"))
            {
                if (!tokens.Delimited('}', 128, out label)) return false;
                shape = MermaidNodeShape.Diamond;
            }
            if (index.TryGetValue(id, out var known))
            {
                if (label is null) return true;
                var previous = nodes[known];
                if (previous.Label is not null && (previous.Label != label || previous.Shape != shape)) return false;
                nodes[known] = (id, label, shape);
                return true;
            }
            if (nodes.Count == 32) return false;
            index.Add(id, nodes.Count);
            nodes.Add((id, label, shape));
            return true;
        }
    }

    private sealed class LineTokens(string line)
    {
        private int _index;
        private void SkipSpace()
        {
            while (_index < line.Length && char.IsWhiteSpace(line[_index])) _index++;
        }
        public bool Take(string token)
        {
            SkipSpace();
            if (!line.AsSpan(_index).StartsWith(token, StringComparison.Ordinal)) return false;
            _index += token.Length;
            return true;
        }
        public string Identifier()
        {
            SkipSpace();
            var start = _index;
            while (_index < line.Length && (char.IsAsciiLetterOrDigit(line[_index]) || line[_index] == '_')) _index++;
            return line[start.._index];
        }
        public bool Delimited(char end, int limit, out string? label)
        {
            label = null;
            SkipSpace();
            var start = _index;
            if (_index < line.Length && line[_index] == '"')
            {
                start = ++_index;
                var quote = line.IndexOf('"', start);
                if (quote < 0) return false;
                label = line[start..quote];
                _index = quote + 1;
                SkipSpace();
                if (_index == line.Length || line[_index] != end) return false;
            }
            else
            {
                var close = line.IndexOf(end, start);
                if (close < 0) return false;
                label = line[start..close].Trim();
                _index = close;
            }
            _index++;
            return label.Length is > 0 && label.Length <= limit && !label.Any(char.IsControl);
        }
        public bool AtEnd()
        {
            Take(";");
            SkipSpace();
            return _index == line.Length;
        }
    }
}
