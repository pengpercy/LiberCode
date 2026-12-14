using System.Text.RegularExpressions;

namespace LiberCode.Core.Git;

/// <summary>Order a loaded review snapshot only. Neither paths nor specifiers are filesystem routes.</summary>
public static class DiffSourceOrder
{
    private enum Tier { Source, Test, Generated }

    public static IReadOnlyList<T> Order<T>(IReadOnlyList<T> rows, Func<T, GitFileDiffEntry> entryOf,
        Func<T, ChangedFileKind> kindOf) where T : class
    {
        var sorted = rows.Select(row => (Row: row, File: entryOf(row)))
            .Select(item => (item.Row, item.File, Tier: TierOf(item.File.RelativePath, kindOf(item.Row))))
            .OrderBy(item => item.Tier).ThenBy(item => item.File.RelativePath, StringComparer.Ordinal).ToArray();

        // Bound the optional analysis on the UI thread. Never use a prefix of an over-budget graph.
        if (sorted.Length > 512 || sorted.Any(item => item.File.RelativePath.Length > 1024))
            return sorted.Select(item => item.Row).ToArray();
        var source = sorted.TakeWhile(item => item.Tier == Tier.Source).Select(item => item.File).ToArray();
        var order = DependenciesFirst(source);
        if (order is null) return sorted.Select(item => item.Row).ToArray();

        var positions = new Dictionary<(bool Local, string Path), int>();
        var names = new Dictionary<(bool Local, string Name), int>();
        var result = new List<T>(sorted.Length);
        foreach (var index in order)
        {
            var file = source[index];
            var stem = StripExtension(file.RelativePath);
            positions.TryAdd((file.PathIsWorkingDirectoryRelative, stem), result.Count);
            names.TryAdd((file.PathIsWorkingDirectoryRelative, stem[(stem.LastIndexOf('/') + 1)..]), result.Count);
            result.Add(sorted[index].Row);
        }

        // Stable sorting keeps ties lexical, including distinct delete/add entries at one path.
        result.AddRange(sorted.Where(item => item.Tier == Tier.Test)
            .OrderBy(item => CoveredSource(item.File)).Select(item => item.Row));
        result.AddRange(sorted.Where(item => item.Tier == Tier.Generated).Select(item => item.Row));
        return result;

        int CoveredSource(GitFileDiffEntry file)
        {
            var path = file.RelativePath;
            var start = path.LastIndexOf('/') + 1;
            var name = StripExtension(path[start..]);
            if (name.EndsWith(".test", StringComparison.Ordinal) || name.EndsWith(".spec", StringComparison.Ordinal))
                name = name[..^5];
            // A test beside its source wins over a duplicate name in another directory.
            return Lookup(positions, path[..start]) ?? Lookup(names, "") ?? int.MaxValue;

            int? Lookup(Dictionary<(bool, string), int> map, string prefix)
            {
                var candidate = name;
                for (var i = 0; i < 16; i++)
                {
                    if (map.TryGetValue((file.PathIsWorkingDirectoryRelative, prefix + candidate), out var rank)) return rank;
                    var dot = candidate.LastIndexOf('.');
                    if (dot <= 0) return null;
                    candidate = candidate[..dot];
                }
                return null;
            }
        }
    }

    private static Tier TierOf(string path, ChangedFileKind kind)
    {
        if (kind == ChangedFileKind.Generated || path.EndsWith(".snap", StringComparison.Ordinal)) return Tier.Generated;
        var rest = path.AsSpan();
        int slash;
        while ((slash = rest.IndexOf('/')) >= 0)
        {
            if (rest[..slash] is "dist" or "build" or "vendor" or "__snapshots__") return Tier.Generated;
            rest = rest[(slash + 1)..];
        }
        return kind is ChangedFileKind.Tests or ChangedFileKind.Mocks ? Tier.Test : Tier.Source;
    }

    private static string StripExtension(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') ? path[..dot] : path;
    }

    private static bool IsModule(string path) =>
        path.AsSpan(Math.Max(0, path.LastIndexOf('.'))) is ".ts" or ".tsx" or ".mts" or ".cts" or ".js" or ".jsx" or ".mjs" or ".cjs";

    // Only complete single-line relative imports. No guessing package aliases, evaluating code,
    // interpreting escapes or joining lines across omitted context.
    private static readonly Regex Import = new(
        """^\s*(?:import\s*|(?:import|export)\s+[\w\s{},*$]+\s+from\s*)(?<open>["'])(?<path>\.\.?/[^"'\\\r\n?]+)(?:\?[^"'\\\r\n]*)?(?<close>["'])\s*;?\s*$""",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private static List<int>? DependenciesFirst(GitFileDiffEntry[] files)
    {
        var lookup = new Dictionary<(bool Local, string Path), int>();
        var readers = new List<int>?[files.Length];
        var pending = new int[files.Length];
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            if (!IsModule(file.RelativePath) || file.IsBinary || file.IsGitLink) continue;
            Register(file.RelativePath);
            Register(StripExtension(file.RelativePath));

            void Register(string path)
            {
                var key = (file.PathIsWorkingDirectoryRelative, path);
                if (!lookup.TryAdd(key, i)) lookup[key] = -1; // Ambiguous module or duplicate path.
            }
        }

        int remainingLines = 16_384, remainingChars = 1_048_576, remainingImports = 2048;
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            if (file.IsBinary || file.IsGitLink || file.OmitsDisplayedLines || file.LineCountsUnavailable ||
                !lookup.TryGetValue((file.PathIsWorkingDirectoryRelative, file.RelativePath), out var owner) || owner != i)
                continue;
            if ((remainingLines -= file.Lines.Count) < 0) return null;
            if (file.Lines.Count(line => line.Marker == "+") != file.AddedLines ||
                file.Lines.Count(line => line.Marker == "-") != file.RemovedLines) continue;

            var dependencies = new HashSet<int>();
            foreach (var line in file.Lines)
            {
                if (line.Marker is not ("+" or "-") || line.Content.Length > 4096) continue;
                if ((remainingChars -= line.Content.Length) < 0) return null;
                if (!ExistsAtDisplayPath(file, line.Marker)) continue;
                var text = line.Content.AsSpan().TrimStart();
                if (!text.StartsWith("import", StringComparison.Ordinal) && !text.StartsWith("export", StringComparison.Ordinal)) continue;
                var match = Import.Match(line.Content);
                if (!match.Success || match.Groups["open"].ValueSpan[0] != match.Groups["close"].ValueSpan[0]) continue;
                if (--remainingImports < 0) return null;
                var path = Resolve(file.RelativePath, match.Groups["path"].Value);
                if (path is null) continue;
                var local = file.PathIsWorkingDirectoryRelative;
                if (!lookup.TryGetValue((local, path), out var dependency) &&
                    !lookup.TryGetValue((local, IsModule(path) ? StripExtension(path) : path + "/index"), out dependency)) continue;
                if (dependency < 0 || dependency == i || !ExistsAtDisplayPath(files[dependency], line.Marker) ||
                    !dependencies.Add(dependency)) continue;
                (readers[dependency] ??= []).Add(i);
                pending[i]++;
            }
        }

        var ready = new PriorityQueue<int, int>();
        for (var i = 0; i < files.Length; i++)
            if (pending[i] == 0) ready.Enqueue(i, i);
        var emitted = new bool[files.Length];
        var result = new List<int>(files.Length);
        var first = 0;
        while (result.Count < files.Length)
        {
            // Files are already lexical. Break a cycle at the first remaining path.
            if (!ready.TryDequeue(out var index, out _))
            {
                while (emitted[first]) first++;
                index = first;
            }
            emitted[index] = true;
            result.Add(index);
            if (readers[index] is not { } dependents) continue;
            foreach (var next in dependents)
                if (!emitted[next] && --pending[next] == 0) ready.Enqueue(next, next);
        }
        return result;
    }

    // The old side of a rename belongs to a different path. Do not infer an edge to a
    // newly added module from removed code, or to a deleted module from new code.
    private static bool ExistsAtDisplayPath(GitFileDiffEntry file, string marker) =>
        marker == "+" ? file.Status is "M" or "R" or "A" : file.Status is "M" or "D";

    private static string? Resolve(string source, string specifier)
    {
        var parts = source.Split('/').ToList();
        parts.RemoveAt(parts.Count - 1);
        foreach (var segment in specifier.Split('/'))
        {
            if (segment is "." or "") continue;
            if (segment != "..") parts.Add(segment);
            else if (parts.Count == 0) return null;
            else parts.RemoveAt(parts.Count - 1);
        }
        return string.Join('/', parts);
    }
}
