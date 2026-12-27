using System.Diagnostics;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen WorkspaceEntries.test.ts:474 d8b77ee166591b35.
    // Exact new local repository and four authored files from the declaration.
    // The native UI selector separately exercises the same options and result.
    internal static void NativeProjectContentFrozenGitIgnore()
    {
        Require(ProjectContentSearch.IsSupported, "the real Linux native project search helper is available");
        var fixture = Directory.CreateTempSubdirectory("lc-frozen-content-ignore-");
        try
        {
            var root = fixture.FullName;
            var start = new ProcessStartInfo("git") { WorkingDirectory = root };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GIT_ALLOW_PROTOCOL"] = "";
            foreach (var arg in new[] { "init", "-q", "--template=" }) start.ArgumentList.Add(arg);
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                var initialized = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, limit.Token)).GetAwaiter().GetResult();
                Require(initialized.ExitCode == 0, "exact isolated Git init succeeds without a transport");
            }

            var files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [".gitignore"] = "ignored.txt\n",
                ["src/keep.ts"] = "square\nSquare\n",
                ["ignored.txt"] = "Square\n",
                [".git/info/exclude"] = "info-excluded.txt\n",
                ["info-excluded.txt"] = "Square\n",
            };
            var utf8 = new UTF8Encoding(false, true);
            foreach (var (relative, content) in files)
            {
                var path = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content, utf8);
            }
            var head = Path.Combine(root, ".git", "HEAD");
            var config = Path.Combine(root, ".git", "config");
            var index = Path.Combine(root, ".git", "index");
            var headBefore = File.ReadAllBytes(head);
            var configBefore = File.ReadAllBytes(config);
            Require(!File.Exists(index), "frozen fresh Git init has no tracked index or staged file");

            var exact = Search(matchCase: true);
            Require(Complete(exact) && exact.Matches is [{ RelativePath: "src/keep.ts", LineNumber: 2,
                Line: "Square", Ranges: [{ Start: 0, End: 6 }] }],
                "exact frozen case-sensitive literal finds only the retained capitalized second line; both Git ignore routes excluded");
            Console.WriteLine("Native frozen Git ignore vector: Square exact result [src/keep.ts:2:0-6], complete and both ignore routes applied.");
            var insensitive = Search(matchCase: false);
            Require(Complete(insensitive) &&
                insensitive.Matches.Select(match => (match.RelativePath, match.LineNumber)).SequenceEqual(
                    new[] { ("src/keep.ts", 1), ("src/keep.ts", 2) }) &&
                insensitive.Matches.All(match => match.Ranges is [{ Start: 0, End: 6 }]),
                "real case-insensitive contrast returns both source lines without changing either Git ignore decision");
            var restored = Search(matchCase: true);
            Require(Complete(restored) && restored.Matches is [{ RelativePath: "src/keep.ts", LineNumber: 2 }] &&
                files.All(file => File.ReadAllBytes(Path.Combine(root, file.Key)).SequenceEqual(utf8.GetBytes(file.Value))) &&
                File.ReadAllBytes(head).SequenceEqual(headBefore) && File.ReadAllBytes(config).SequenceEqual(configBefore) &&
                !File.Exists(index) && !File.Exists(index + ".lock"),
                "restored case-sensitive query and both ignore rules preserve all exact fixture bytes and unborn Git state");
            Console.WriteLine("Native frozen Git ignore accepted: exact case-sensitive declaration, case-insensitive contrast, unchanged source/config/HEAD/index.");

            ProjectContentSearchResult Search(bool matchCase)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                return Task.Run(() => ProjectContentSearch.SearchAsync(root, "Square", matchCase,
                    wholeWord: false, token: deadline.Token, useRegex: false)).GetAwaiter().GetResult();
            }
            static bool Complete(ProjectContentSearchResult result) => !result.IsIncomplete && !result.RootUnavailable &&
                !result.IsLiteralFallback && !result.IgnoreRulesUnavailable && !result.RootIgnoreRulesUnavailable;
        }
        finally { fixture.Delete(recursive: true); }
    }
}
