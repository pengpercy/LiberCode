using System.Reflection;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3WorkspaceEntryLabelFilter()
    {
        // Call the actual display filter after supplying only inert names.
        // No file lookup, path parsing, permission or selection command runs.
        var filter = typeof(MainWindowViewModel).GetMethod("FilterSuggestions",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        static ComposerSuggestion File(string name, string displayPath) => new("@" + name, displayPath, "unused", "FileIcon");
        var brackets = File("index.tsx", "src/app/game/[id]/index.tsx");
        var braces = File("foo{bar}.ts", "src/foo{bar}.ts");
        var nearby = File("foo-bar.ts", "src/foo-bar.ts");
        var names = new[] { brackets, braces, nearby };
        Require(Select(names, "game/[i").SequenceEqual(new[] { brackets }) &&
                Select(names, "game/[id]").SequenceEqual(new[] { brackets }) &&
                Select(names, "foo{bar}.ts").SequenceEqual(new[] { braces }),
            "literal bracket and brace queries preserve matching product rows");
        Require(Select(names, "*.{ts,tsx}").Count == 0,
            "the existing native label filter remains plain text, not a glob evaluator");

        var keep = Enumerable.Range(0, 26).Select(i => File($"match{i:D2}.ts", $"src/match{i:D2}.ts")).ToArray();
        var inputs = Enumerable.Range(0, 30).Select(i => File($"ignored{i:D2}.md", $"docs/ignored{i:D2}.md"))
            .Concat(keep).ToArray();
        Require(Select(inputs, "src/match").SequenceEqual(keep.Take(25)),
            "native matching excludes initial misses before the existing 25-row display cap");

        IReadOnlyList<ComposerSuggestion> Select(IEnumerable<ComposerSuggestion> candidates, string query) =>
            (IReadOnlyList<ComposerSuggestion>)filter.Invoke(null, [candidates, query])!;
    }
}
