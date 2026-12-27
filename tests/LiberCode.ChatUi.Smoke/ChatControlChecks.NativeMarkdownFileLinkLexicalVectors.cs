using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen packages/shared/src/fileLinks.test.ts:79,88,100. These are
    // platform-independent lexical strings; no filesystem, URI launch,
    // path existence, symlink resolution or native-open operation occurs.
    internal static void NativeMarkdownFileLinkLexicalVectors()
    {
        Check(
        [
            ("../operations/a.md", "/repo/docs/internals", "/repo/docs/operations/a.md"),
            ("./a/./b/../c/", "/repo/docs/", "/repo/docs/a/c/"),
            (@"..\..\b.ts", @"C:\repo\a", @"C:\b.ts"),
            ("../x.ts", @"\\server\share\a", @"\\server\share\x.ts"),
        ]);
        Console.WriteLine("Markdown file links lexical accepted 110703e3c0b2a965: all four frozen relative collapse strings including drive and share.");

        Check(
        [
            ("../../../b.ts", "/repo/a", "/repo/a/../../../b.ts"),
            ("../../x.ts", @"\\server\share\a", @"\\server\share\a\..\..\x.ts"),
            (@"../\evil\share\x.txt", "/repo", @"/repo/../\evil\share\x.txt"),
        ]);
        Console.WriteLine("Markdown file links lexical accepted de3380e16c698468: all three frozen unsafe-collapse strings remain exactly uncollapsed.");

        Check(
        [
            ("/tmp/artifacts/link/../only.txt", "/repo/docs", "/tmp/artifacts/link/../only.txt"),
            (@"C:\artifacts\link\..\only.txt", "/repo/docs", @"C:\artifacts\link\..\only.txt"),
            ("~/link/../only.txt", "/repo/docs", "~/link/../only.txt"),
        ]);
        Console.WriteLine("Markdown file links lexical accepted bcec591402509614: all three frozen absolute/home strings remain authored.");
        Console.WriteLine("Markdown file links lexical vectors accepted: exact 10 frozen pure outputs, no file access or platform open.");

        static void Check((string Path, string Base, string Expected)[] vectors)
        {
            foreach (var vector in vectors)
                Require(MarkdownFileLinks.ResolveMarkdownLinkPath(vector.Path, vector.Base) == vector.Expected,
                    "actual production resolver returns the exact frozen lexical string");
        }
    }
}
