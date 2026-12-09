using System.Reflection;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeOfficeDateDisplay()
    {
        // Exercise the real read-only text projection with already extracted
        // cells, not a file, parser, external application or clock setting.
        var input = new OdsWorkbookPreview(
        [
            new OdsSheetPreview("Dates",
            [
                ["2026-01-01", "New year"],
                ["2026-01-01T00:00:00-08:00", "Stored offset"],
                ["2026-01-01T00:00:00Z", "Stored UTC"],
            ], Truncated: false),
        ], Truncated: false);
        var render = typeof(MainWindowViewModel).GetMethod("RenderOdsPreview", BindingFlags.Static | BindingFlags.NonPublic)!;
        var displayed = (string)render.Invoke(null, [input])!;
        var rows = displayed.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Require(rows.SequenceEqual(new[]
        {
            "   1  OpenDocument Spreadsheet",
            "   2  Dates",
            "   3  2026-01-01\tNew year",
            "   4  2026-01-01T00:00:00-08:00\tStored offset",
            "   5  2026-01-01T00:00:00Z\tStored UTC",
        }), "read-only native ODS keeps the saved date strings and row order, without timezone conversion");
    }
}
