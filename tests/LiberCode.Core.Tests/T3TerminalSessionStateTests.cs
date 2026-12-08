using System.Diagnostics;
using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalSessionStateTests
{
    // T3 15a3ce8 packages/client-runtime/src/state/terminalSession.test.ts:43–123
    // "skips a continuation after $title". The native canvas keeps rendered cells,
    // not attach byte history; examine an already mounted and a later reader.
    [Theory]
    [InlineData("zero-byte attach budget")]
    [InlineData("title cut during observe")]
    [InlineData("split surrogate in a cut DCS")]
    [InlineData("CSI omitted after replayable history")]
    [InlineData("SGR replacing an omitted OSC")]
    [InlineData("split string terminator after an omitted OSC")]
    public void NativeSnapshotNeverRendersSplitControlContinuations(string scenario)
    {
        var screen = new VtScreenBuffer(54, 15);
        string? updatedTitle = null;
        screen.TitleChanged += title => updatedTitle = title;
        var expected = "ok";

        switch (scenario)
        {
            case "zero-byte attach budget":
            case "title cut during observe":
                screen.FeedText("\u001b]0;Build ");
                Assert.Equal("", Visible(screen));
                screen.FeedText("progress");
                Assert.Equal("", Visible(screen));
                screen.FeedText("\a");
                Assert.Equal("Build progress", updatedTitle);
                break;
            case "split surrogate in a cut DCS":
                screen.FeedText("\u001bP" + new string('中', 2_000));
                // The process transport supplies UTF-8 bytes, not paired JS
                // characters. Cut the supplementary code point mid-packet.
                var emoji = Encoding.UTF8.GetBytes("😀");
                screen.Feed(emoji.AsSpan(0, 2));
                Assert.Equal("", Visible(screen));
                screen.Feed(emoji.AsSpan(2));
                screen.FeedText("\u001b");
                Assert.Equal("", Visible(screen));
                screen.FeedText("\\"); // Native DCS must terminate before new ordinary output.
                break;
            case "CSI omitted after replayable history":
                screen.FeedText("before\r\n\u001b[20");
                Assert.Equal("before", Visible(screen));
                screen.FeedText("C");
                expected = "before\n" + new string(' ', 20) + "ok";
                break;
            case "SGR replacing an omitted OSC":
                screen.FeedText("before\r\n\u001b]0;title");
                screen.FeedText("progress");
                screen.FeedText("\u001b[31m");
                Assert.Null(updatedTitle); // Interrupted OSC does not commit a title.
                expected = "before\nok";
                break;
            case "split string terminator after an omitted OSC":
                screen.FeedText("before\r\n\u001b]0;title");
                screen.FeedText("progress");
                screen.FeedText("\u001b");
                Assert.Equal("before", Visible(screen));
                screen.FeedText("\\");
                expected = "before\nok";
                break;
        }

        screen.FeedText("ok");
        Assert.Equal(expected, Visible(screen));
        Assert.Equal(expected, Visible(screen)); // A fresh native reader gets the same rendered cells.
        if (scenario == "SGR replacing an omitted OSC")
            Assert.NotEqual(0u, screen.GetSnapshot(0).Lines[1][0].Fg);
    }

    [Fact]
    public void OversizedCsiAndDiscardedControlStringsNeverBecomeTerminalText()
    {
        var screen = new VtScreenBuffer(54, 15);
        screen.FeedText("\u001b[" + new string('1', 4_096) + "m");
        screen.FeedText("\u001b_private APC\u001b\\\u0090private DCS\u009C");
        screen.FeedText("\u001b]0;cancelled\u0018OK");
        Assert.Equal("OK", Visible(screen));
        Assert.Empty(screen.Title);
        Assert.Equal(0u, screen.GetSnapshot(0).Lines[0][0].Fg);
    }

    // T3 lines 158–180: shared grid changes / repeated geometry must not disturb output.
    [Fact]
    public void UpdatingNativeGridPreservesBothScreensAndRepeatedGeometryEmitsNoChange()
    {
        var screen = new VtScreenBuffer(130, 15);
        screen.FeedText("primary");
        var initial = screen.GetSnapshot(0);
        Assert.Equal((130, 15), (initial.Columns, initial.Rows));
        screen.FeedText("\u001b[?1049halternate");
        screen.Resize(54, 15);
        var narrowed = screen.GetSnapshot(0);
        Assert.Equal((54, 15), (narrowed.Columns, narrowed.Rows));
        Assert.Equal("alternate", Visible(screen));
        var changes = 0;
        screen.Changed += () => changes++;
        screen.Resize(54, 15);
        Assert.Equal(0, changes);
        Assert.Equal("alternate", Visible(screen));
        screen.Resize(60, 22); // Grow alternate view, then restore the saved primary.
        screen.FeedText("\u001b[?1049l after resize");
        Assert.Equal("primary after resize", Visible(screen));
        var restored = screen.GetSnapshot(0);
        Assert.Equal((60, 22), (restored.Columns, restored.Rows));
        Assert.All(restored.Lines, line => Assert.Equal(60, line.Length));
    }

    // T3 lines 182–221: retained display contains neither a trimmed control introducer
    // nor its payload. Native scrollback retains cells, not sequences or partial history chunks.
    [Theory]
    [InlineData("prefix\u001b[31mOK")]
    [InlineData("prefix\u001b]0;HIDDEN\aOK")]
    public void LateNativeReaderOnlySeesBoundedRenderedHistory(string input)
    {
        var screen = new VtScreenBuffer(54, 5);
        foreach (var ch in input) screen.FeedText(ch.ToString());
        Assert.Equal("prefixOK", Visible(screen));
        for (var index = 0; index < 2010; index++) screen.FeedText("\r\nrow");
        var newest = screen.GetSnapshot(0);
        Assert.Equal(2000, newest.ScrollbackCount);
        Assert.Equal("row\nrow\nrow\nrow\nrow", Visible(screen));
        var oldest = screen.GetSnapshot(10_000);
        Assert.All(oldest.Lines, line => Assert.StartsWith("row", new string(line.Select(cell => cell.Char).ToArray())));
    }

    // T3 lines 223–241 / 385–405: several writes and 1,200 mixed Unicode inputs
    // remain in order even if no renderer reads the screen between events.
    [Fact]
    public void NativeScreenAccumulatesMixedUnicodeAcrossBatchedFeedCalls()
    {
        var screen = new VtScreenBuffer(130, 30);
        screen.FeedText("hello");
        foreach (var text in new[] { " one", " two", " three" }) screen.FeedText(text);
        Assert.Equal("hello one two three", Visible(screen));
        screen.ClearAll();
        var writes = Enumerable.Range(0, 1200).Select(index => new[] { "x", "é", "界", "🙂" }[index % 4]).ToArray();
        foreach (var text in writes) screen.FeedText(text);
        Assert.Equal(string.Concat(writes), Visible(screen).Replace("\n", "", StringComparison.Ordinal));
    }

    // T3 lines 316–383: native clear does not reset running program modes; a
    // different local screen, even with the same visible dimensions, has independent state.
    [Fact]
    public void InPlaceNativeClearPreservesModesAndFreshScreenHasItsOwnState()
    {
        var screen = new VtScreenBuffer(80, 24);
        screen.FeedText("hello\u001b[?1h\u001b[?2004h");
        screen.ClearAll();
        Assert.Equal("", Visible(screen));
        Assert.True(screen.ApplicationCursorKeys);
        Assert.True(screen.BracketedPasteMode);
        screen.FeedText("next");
        Assert.Equal("next", Visible(screen));
        var replacement = new VtScreenBuffer(80, 24);
        replacement.FeedText("other");
        Assert.Equal("other", Visible(replacement));
        Assert.False(replacement.BracketedPasteMode);
        Assert.Equal("next", Visible(screen));
    }

    [Fact]
    public async Task ActualLocalRawProcessPublishesFinalRenderedStateAfterControlSequencesAndExit()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-t3-terminal-state-");
        try
        {
            var shell = new ProcessStartInfo("/bin/sh") { WorkingDirectory = directory.FullName };
            shell.ArgumentList.Add("-c");
            shell.ArgumentList.Add("""
                printf 'hello'
                printf '\033]0;discarded'
                printf '\033[31m world'
                printf '\033Pdiscarded\033\\'
                printf '!'
                exit 7
                """);
            shell.Environment.Clear();
            shell.Environment["PATH"] = "/usr/bin:/bin";
            using var session = new InteractivePtySession("native-local-fixture", directory.FullName, shell);
            Assert.Equal(InteractiveTerminalKind.Redirected, session.Kind); // Fixture does not pretend to be a PTY.
            Assert.Equal(7, await session.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("hello world!", Visible(session.Buffer));
            Assert.Empty(session.Buffer.Title);
            Assert.NotEqual(0u, session.Buffer.GetSnapshot(0).Lines[0][5].Fg);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string Visible(VtScreenBuffer screen)
    {
        var snapshot = screen.GetSnapshot(0);
        return screen.ExtractText(0, 0, snapshot.Rows - 1, snapshot.Columns - 1, 0).TrimEnd('\n');
    }
}
