using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalCompilerLinkTests
{
    // Frozen terminal-links.test.ts:58–74 (627fa53f81e6cb92).
    [Fact]
    public void MixedPrintedUrlAndSourceExcludeAllPrintedPunctuation()
    {
        const string literal = "(https://example.com/docs), ./src/main.ts:12.";
        const int width = 80;
        var buffer = new VtScreenBuffer(cols: width, rows: 3);
        buffer.FeedText(literal);
        var screen = buffer.GetSnapshot(0);
        Assert.Equal(literal, buffer.ExtractText(0, 0, 0, literal.Length - 1, 0));
        var url = new TerminalPrintedWebLink(new Uri("https://example.com/docs"), 1, 25);
        var source = new TerminalCompilerLink("./src/main.ts", 12, null, 28, 44);

        for (var col = 0; col < width; col++)
        {
            var printed = TerminalPrintedWebLink.AtCell(screen, (0, col));
            Assert.Equal(col is >= 1 and < 25 ? url : null, printed);
            if (printed is not null) Assert.Equal("https://example.com/docs", printed.Uri.AbsoluteUri);
            var expectedSource = col is >= 28 and < 44 ? source : null;
            Assert.Equal(expectedSource, TerminalCompilerLink.At(literal, col, windows: false));
            Assert.Equal(expectedSource, TerminalCompilerLink.AtCell(screen, (0, col), windows: false));
        }
    }

    // Frozen terminal-links.test.ts:237. The end offset excludes the colon, not the closing parenthesis.
    [Theory]
    [InlineData("src/main.ts(42,7): error TS2322: Type mismatch", "src/main.ts", 42, 7)]
    [InlineData("src/Program.cs(12,7): warning CS0219", "src/Program.cs", 12, 7)]
    [InlineData("./src/Program.cs(12, 7): warning CS0219: Unused variable", "./src/Program.cs", 12, 7)]
    [InlineData("src/main.ts(42,7): error TS18046: Unknown value", "src/main.ts", 42, 7)]
    public void UnixParenthesizedLocationsUseExactPhysicalCells(string text, string path, int line, int column)
    {
        const int width = 80;
        var vt = new VtScreenBuffer(cols: width, rows: 4);
        vt.FeedText("/" + new string('x', width - 2) + "/" + text + "\r\n" + text);
        var screen = vt.GetSnapshot(0);
        var end = text.IndexOf(')') + 1;
        var expected = new TerminalCompilerLink(path, line, column, 0, end);
        for (var index = 0; index < width; index++)
        {
            Assert.Null(TerminalCompilerLink.AtCell(screen, (1, index), windows: false));
            Assert.Equal(index < end ? expected : null, TerminalCompilerLink.AtCell(screen, (2, index), windows: false));
        }
    }

    [Theory]
    [InlineData("https://example.invalid/src/main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData("file:///src/main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData("/repo/src/main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData("../src/main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData("src/../main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData("C:/src/main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData(@"src\main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData("other project/src/main.ts(42,7): error TS2322: Type mismatch")]
    [InlineData("src/main.ts(42,0): error TS2322: Type mismatch")]
    [InlineData("src/main.ts(0,7): error TS2322: Type mismatch")]
    [InlineData("src/main.ts(42,1234567890): error TS2322: Type mismatch")]
    [InlineData("src/main.ts(42,7)other: error TS2322: Type mismatch")]
    [InlineData("src/main.ts(42,7,1): error TS2322: Type mismatch")]
    [InlineData("src/main.ts(42,7)")]
    [InlineData("src/main.ts(42,7): ")]
    [InlineData("src/main.ts(42,7): unrelated output")]
    [InlineData("src/main.ts(42,7): error")]
    [InlineData("src/main.ts(42,7): warning CS")]
    [InlineData("src/main.ts(42,7): error TS2322Extra: unrelated")]
    [InlineData("src/main.ts(42,7): error AB2322: unrelated")]
    [InlineData("src/main.ts(42,7): info TS2322: unrelated")]
    [InlineData("src/main.ts(42,7): warning CS02194: unrelated")]
    public void UnixParenthesizedDiagnosticsNeverRetargetMalformedLocations(string text) =>
        Assert.All(Enumerable.Range(0, text.Length), at => Assert.Null(TerminalCompilerLink.At(text, at, windows: false)));

    [Fact]
    public void TheGoDiagnosticExcludesItsFinalColonAndMessage()
    {
        const string terminal = "./main.go:10:5: undefined: x";
        const string clickable = "./main.go:10:5";
        var expected = new TerminalCompilerLink("./main.go", 10, 5, 0, clickable.Length);
        Assert.All(Enumerable.Range(0, clickable.Length), index =>
            Assert.Equal(expected, TerminalCompilerLink.At(terminal, index)));
        Assert.All(Enumerable.Range(clickable.Length, terminal.Length - clickable.Length), index =>
            Assert.Null(TerminalCompilerLink.At(terminal, index)));
    }

    [Theory]
    [InlineData("../outside.go:8:2: error")]
    [InlineData("/tmp/outside.go:8:2: error")]
    [InlineData("https://example.invalid/f.go:8:2")]
    [InlineData("./main.go:0:2: error")]
    public void OutsideAndInvalidCandidatesDoNotAdvertiseACompilerSpan(string text)
    {
        Assert.All(Enumerable.Range(0, text.Length), index => Assert.Null(TerminalCompilerLink.At(text, index)));
    }

    [Theory]
    [InlineData(@"C:\checkout with space\src\Program.cs(12,7): error CS1001", @"C:\checkout with space\src\Program.cs(12,7)", @"C:\checkout with space\src\Program.cs", 12, 7)]
    [InlineData(@"  2>  src\Program.cs(18, 6): warning", @"src\Program.cs(18, 6)", @"src\Program.cs", 18, 6)]
    [InlineData(@"src\Program.cs:21:4: error", @"src\Program.cs:21:4", @"src\Program.cs", 21, 4)]
    [InlineData(@"./src/Program.cs(8): warning", @"./src/Program.cs(8)", @"./src/Program.cs", 8, null)]
    [InlineData(@"My Project\src\index.ts:12: failed", @"My Project\src\index.ts:12", @"My Project\src\index.ts", 12, null)]
    [InlineData(@"Program.cs(12,7): error at src\foo.ts:3", "Program.cs(12,7)", "Program.cs", 12, 7)]
    [InlineData(@"  2>My Project\Program.cs(18, 6): see C:/repo/extra.ts:7", @"My Project\Program.cs(18, 6)", @"My Project\Program.cs", 18, 6)]
    [InlineData(@"error at src\My Folder\foo.ts:12: failed", @"src\My Folder\foo.ts:12", @"src\My Folder\foo.ts", 12, null)]
    [InlineData(@"error at My Project\src\foo.ts:12: failed", @"My Project\src\foo.ts:12", @"My Project\src\foo.ts", 12, null)]
    [InlineData(@"warning in C:\My Project\foo.ts:5:7: bad input", @"C:\My Project\foo.ts:5:7", @"C:\My Project\foo.ts", 5, 7)]
    public void WindowsCompilerDiagnosticsKeepOnlyTheExactLocationClickable(string text, string clickable,
        string path, int line, int? column)
    {
        var start = text.IndexOf(clickable, StringComparison.Ordinal);
        var end = start + clickable.Length;
        var expected = new TerminalCompilerLink(path, line, column, start, end);
        Assert.All(Enumerable.Range(0, text.Length), i =>
            Assert.Equal(i >= start && i < end ? expected : null, AtWindows(text, i)));
    }

    [Theory]
    [InlineData(@"C:relative\Program.cs(1,1): error")]
    [InlineData(@"\relative\Program.cs(1,1): error")]
    [InlineData(@"\\server\Share Dir\Program.cs:1:1: error")]
    [InlineData(@"\\?\C:\source\Program.cs(1,1): error")]
    [InlineData(@"src\..\Program.cs(1,1): error")]
    [InlineData(@"src\NUL.cs(1,1): error")]
    [InlineData(@"src\NUL .cs(1,1): error")]
    [InlineData(@"src\COM¹.cs(1,1): error")]
    [InlineData(@"src\Program.cs(0,1): error")]
    [InlineData(@"src\Program.cs(1,0): error")]
    public void WindowsCompilerLocationsNeverReinterpretForeignPathsOrDeviceNames(string text)
    {
        Assert.All(Enumerable.Range(0, text.Length), index => Assert.Null(AtWindows(text, index)));
    }

    [Theory]
    [InlineData("src/app/[id]/page.tsx", 3, 10)]
    [InlineData("node_modules/.pnpm/react@18.3.1/node_modules/react/index.js", 12, 5)]
    [InlineData("main.c", 1, 25)]
    public void WindowsRelativeSeeDiagnosticsKeepExactFrozenPathAndCellSpan(string path, int line, int column)
    {
        var token = $"{path}:{line}:{column}";
        var text = $"see {token} for details";
        const int start = 4;
        var expected = new TerminalCompilerLink(path, line, column, start, start + token.Length);
        Assert.Equal(expected, TerminalCompilerLink.At(text, start, windows: true));

        var screen = new VtScreenBuffer(cols: 132, rows: 2);
        screen.FeedText(text);
        var visible = screen.GetSnapshot(0);
        for (var index = 0; index < 132; index++)
        {
            var hit = index >= start && index < expected.End ? expected : null;
            Assert.Equal(hit, TerminalCompilerLink.AtCell(visible, (0, index), windows: true));
            Assert.Equal(hit, TerminalCompilerLink.AtCell(visible, (0, index), windows: false));
        }
    }

    [Theory]
    [InlineData("My Folder/main.c:1:25", "My Folder/main.c", 0, "My Folder/main.c:1:25", 25)]
    [InlineData("see main.c:1:25", "see main.c", 0, "see main.c:1:25", 25)]
    [InlineData("2>My Folder/main.c(1,25): error CS1234: x", "My Folder/main.c", 2, "My Folder/main.c(1,25)", 25)]
    [InlineData("see C:/repo/main.c:1 for details", "C:/repo/main.c", 4, "C:/repo/main.c:1", null)]
    public void WindowsRelativeSeeDiagnosticsDoNotChangeExistingLiteralOrAbsoluteLocations(string text,
        string path, int start, string clickable, int? column)
    {
        var end = start + clickable.Length;
        var expected = new TerminalCompilerLink(path, 1, column, start, end);
        for (var index = 0; index < text.Length; index++)
            Assert.Equal(index >= start && index < end ? expected : null,
                TerminalCompilerLink.At(text, index, windows: true));
    }

    [Theory]
    [InlineData("../main.c")]
    [InlineData("src/../main.c")]
    [InlineData("src/CON.c")]
    [InlineData("main.c:stream")]
    [InlineData(@"\server\share\main.c")]
    [InlineData(@"\\?\C:\repo\main.c")]
    public void WindowsRelativeSeeDiagnosticsRejectUnsafeCandidatesRatherThanRetryingSuffixes(string path)
    {
        var text = $"see {path}:1:25 for details";
        Assert.All(Enumerable.Range(0, text.Length), i => Assert.Null(TerminalCompilerLink.At(text, i, windows: true)));
    }

    // Frozen terminal-links.test.ts:19 and :149. Exercise the hit test on
    // every displayed cell, not selection, host Path APIs or file navigation.
    [Theory]
    [InlineData(@"error at src\index.ts:12: failed", @"src\index.ts", 12, null, 9, 24)]
    [InlineData(@"error at C:\Users\Jane\project\index.ts:12: failed", @"C:\Users\Jane\project\index.ts", 12, null, 9, 42)]
    [InlineData("see C:/Users/someone/project/src/file.ts:42 for details", "C:/Users/someone/project/src/file.ts", 42, null, 4, 43)]
    [InlineData(@"warning in d:/repo\lib\alpha.ts:5:7: bad input", @"d:/repo\lib\alpha.ts", 5, 7, 11, 35)]
    public void EmbeddedWindowsDiagnosticHitsOnlyTheCompletePathAndLocation(string text, string path,
        int line, int? column, int start, int end)
    {
        var screen = new VtScreenBuffer(cols: 88, rows: 2);
        screen.FeedText(text);
        var visible = screen.ExtractText(0, 0, 0, text.Length - 1, 0);
        Assert.Equal(text, visible);
        var expected = new TerminalCompilerLink(path, line, column, start, end);
        for (var index = 0; index < visible.Length; index++)
        {
            Assert.Equal(index >= start && index < end ? expected : null,
                TerminalCompilerLink.At(visible, index, windows: true));
            Assert.Null(TerminalCompilerLink.At(visible, index, windows: false));
        }
    }

    [Theory]
    [InlineData(@"error at \\server\Share Dir\src\index.ts:12: failed")]
    [InlineData(@"error at \\?\C:\project\index.ts:12: failed")]
    [InlineData(@"error at \\.\NUL\src\index.ts:12: failed")]
    [InlineData(@"error at C:relative\src\index.ts:12: failed")]
    [InlineData(@"error at src\..\index.ts:12: failed")]
    [InlineData(@"error at NUL\index.ts:12: failed")]
    [InlineData(@"see D:/repo/COM1.ts:12 for details")]
    [InlineData(@"see C:/project/../index.ts:12 for details")]
    [InlineData(@"see file:///C:/repo/index.ts:12 for details")]
    [InlineData(@"error at src\index.ts:0: failed")]
    [InlineData(@"error at src\index.ts:12:0: failed")]
    [InlineData(@"error at src\index.ts:12abc: failed")]
    [InlineData(@"error at src\index.ts:1234567890: failed")]
    [InlineData(@"error at C:relative folder\index.ts:12")]
    [InlineData(@"error at D:relative folder/index.ts:12")]
    [InlineData(@"warning in D:folder with spaces\index.ts:12")]
    [InlineData(@"error at C:..\foo.ts:12: failed")]
    [InlineData(@"error at ..\src\foo.ts:12: failed")]
    [InlineData(@"error at \\?\UNC\share name\foo.ts:12")]
    [InlineData(@"see https://example.invalid/a b/C:/repo/file.ts:9")]
    [InlineData(@"error at 2>src\foo.ts:5: failed")]
    [InlineData(@"error at ""My Folder\foo.ts:12""")]
    [InlineData(@"log: context at src\index.ts:12: failed")]
    public void EmbeddedInvalidWindowsLocationsNeverFallBackToAShorterSuffix(string text) =>
        Assert.All(Enumerable.Range(0, text.Length), index => Assert.Null(TerminalCompilerLink.At(text, index, windows: true)));

    [Theory]
    [InlineData(@"See Also\src\index.ts:12: failed", @"See Also\src\index.ts:12")]
    [InlineData(@"My Project\src\index.ts:12: failed", @"My Project\src\index.ts:12")]
    [InlineData(@"error at src\index.ts:12: failed", @"src\index.ts:12")]
    [InlineData(@"see C:/Users/someone/project/src/file.ts:42 for details", "C:/Users/someone/project/src/file.ts:42")]
    [InlineData("  File \"C:\\local app\\x.py\", line 12, in f", @"C:\local app\x.py")]
    public void WindowsLinksRequireAnUnambiguousPhysicalRow(string text, string clickable)
    {
        const int width = 72;
        var start = text.IndexOf(clickable, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var vt = new VtScreenBuffer(cols: width, rows: 5);
        // The two displayed rows are identical. Only the first is a physical
        // continuation of an unrelated path ending at the previous right edge.
        vt.FeedText(@"C:\" + new string('x', width - 4) + @"\" + text + "\r\n" + text);
        var screen = vt.GetSnapshot(0);
        Assert.Equal('\\', screen.Lines[0][width - 1].Char);
        Assert.Equal(text, vt.ExtractText(1, 0, 1, text.Length - 1, 0));
        Assert.Equal(text, vt.ExtractText(2, 0, 2, text.Length - 1, 0));
        for (var index = 0; index < width; index++)
        {
            Assert.Null(TerminalCompilerLink.AtCell(screen, (1, index), windows: true));
            var hard = TerminalCompilerLink.AtCell(screen, (2, index), windows: true);
            if (index < start || index >= start + clickable.Length) Assert.Null(hard);
            else
            {
                Assert.NotNull(hard);
                Assert.Equal((start, start + clickable.Length), (hard.Start, hard.End));
            }
        }
    }

    // Frozen terminal-links.test.ts:29. Include the spaces and the last
    // column digit, but never either quote or the trailing full stop.
    [Theory]
    [InlineData(@"C:\Users\Jane Doe\project\index.ts", 7, true)]
    [InlineData("src/my contact@support.vue", 3, false)]
    [InlineData("src/my contact@support.vue", 3, true)]
    public void QuotedSourceLocationsCoverOnlyTheirPhysicalSpan(string path, int column, bool windows)
    {
        var location = $"{path}:12:{column}";
        var text = $"see \"{location}\".";
        var end = 5 + location.Length;
        var expected = new TerminalCompilerLink(path, 12, column, 5, end);
        const int width = 72;
        var buffer = new VtScreenBuffer(cols: width, rows: 4);
        buffer.FeedText("/" + new string('x', width - 2) + "/" + text + "\r\n" + text);
        var screen = buffer.GetSnapshot(0);
        Assert.Equal(text, buffer.ExtractText(1, 0, 1, text.Length - 1, 0));
        Assert.Equal(text, buffer.ExtractText(2, 0, 2, text.Length - 1, 0));
        for (var index = 0; index < width; index++)
        {
            var hit = index >= 5 && index < end ? expected : null;
            Assert.Equal(hit, TerminalCompilerLink.At(text, index, windows));
            Assert.Null(TerminalCompilerLink.AtCell(screen, (1, index), windows));
            Assert.Equal(hit, TerminalCompilerLink.AtCell(screen, (2, index), windows));
            if (path.Contains('\\')) Assert.Null(TerminalCompilerLink.At(text, index, windows: false));
        }
    }

    [Theory]
    [InlineData("see \"src/my file.vue:12:3")]
    [InlineData("see \"src/my file.vue:12:3\".extra")]
    [InlineData("see \"src/my file.vue:12:3 and more\".")]
    [InlineData("see \"src/my file.vue:12\".")]
    [InlineData("see \"src/my file.vue:0:3\".")]
    [InlineData("see \"src/my file.vue:12:0\".")]
    [InlineData("see \"src/my file.vue:1234567890:3\".")]
    [InlineData("see \"src/my file.vue(12,3)\".")]
    [InlineData("see \"src/../my file.vue:12:3\".")]
    [InlineData("see \"/outside/my file.vue:12:3\".")]
    [InlineData("see \"https://example.invalid/src/my file.vue:12:3\".")]
    [InlineData("see \"file:///my file.vue:12:3\".")]
    [InlineData("see \"src//my file.vue:12:3\".")]
    [InlineData("see \"../foreign path/my file.vue:12:3 extra\".")]
    [InlineData("see \"2>src/my file.vue:12:3\".")]
    [InlineData(@"see ""C:dir with spaces\x.cs:12:3"".")]
    [InlineData(@"see ""\\share\my dir\x.cs:12:3"".")]
    [InlineData(@"see ""\\?\C:\my dir\x.cs:12:3"".")]
    [InlineData(@"see ""src\my dir\NUL.cs:12:3"".")]
    [InlineData(@"see ""src\my dir\..\foo.cs:12:3"".")]
    public void MalformedQuotedSourceLocationsNeverRestartAtAnInnerWord(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            Assert.Null(TerminalCompilerLink.At(text, index, windows: false));
            Assert.Null(TerminalCompilerLink.At(text, index, windows: true));
        }
    }

    private static TerminalCompilerLink? AtWindows(string text, int index)
    {
        var overload = typeof(TerminalCompilerLink).GetMethod(nameof(TerminalCompilerLink.At),
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic, null,
            [typeof(string), typeof(int), typeof(bool)], null);
        return overload is null ? TerminalCompilerLink.At(text, index)
            : overload.Invoke(null, [text, index, true]) as TerminalCompilerLink;
    }
}
