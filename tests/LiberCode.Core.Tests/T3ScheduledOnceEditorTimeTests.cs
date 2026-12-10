using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ScheduledOnceEditorTimeTests
{
    private static ScheduledTaskService Editor() => new(timeZone: TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"));

    [Fact]
    public void UnchangedMinuteKeepsStoredSecondsAndAnEditedTimeIsConvertedLocally()
    {
        var editor = Editor();
        var saved = new DateTimeOffset(2026, 11, 3, 17, 0, 42, TimeSpan.Zero);
        Assert.Equal("2026-11-03 09:00", editor.FormatOnceEditorTime(saved));
        Assert.Equal(saved, editor.ParseOnceEditorTime(editor.FormatOnceEditorTime(saved), saved));
        Assert.Equal(new DateTimeOffset(2026, 11, 4, 17, 30, 0, TimeSpan.Zero),
            editor.ParseOnceEditorTime("2026-11-04 09:30", saved));
        Assert.Null(editor.ParseOnceEditorTime("", saved));
        Assert.Empty(editor.ListOverview());
    }

    [Fact]
    public void SkippedHourIsNotAcceptedAsAOneTimeEditorValue()
    {
        Assert.Null(Editor().ParseOnceEditorTime("2027-03-14 02:30"));
    }

    [Fact]
    public void EditedRepeatedMinuteKeepsTheSavedFoldOnlyWhenValid()
    {
        var editor = Editor();
        var secondFold = new DateTimeOffset(2026, 11, 1, 9, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 9, 35, 0, TimeSpan.Zero),
            editor.ParseOnceEditorTime("2026-11-01 01:35", secondFold));
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 8, 35, 0, TimeSpan.Zero),
            editor.ParseOnceEditorTime("2026-11-01 01:35"));
        Assert.Equal(new DateTimeOffset(2027, 8, 1, 8, 35, 0, TimeSpan.Zero),
            editor.ParseOnceEditorTime("2027-08-01 01:35", secondFold));
    }
}
