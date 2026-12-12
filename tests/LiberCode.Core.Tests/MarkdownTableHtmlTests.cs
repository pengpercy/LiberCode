using System.Globalization;
using System.Text;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownTableHtmlTests
{
    [Fact]
    public void EscapesVisibleTextAndUsesColumnAlignment()
    {
        var (html, plain) = MarkdownTableHtml.Serialize([
            ["Name", "Group", "Amount"],
            ["A & B <\"Ltd\">", "  Bob\n  Smith ", "1,200"]
        ], ["---", ":---:", "---:"]);
        Assert.Equal("<table dir=\"ltr\">\n  <thead>\n" +
            "    <tr><th align=\"left\">Name</th><th align=\"center\">Group</th><th align=\"right\">Amount</th></tr>\n" +
            "  </thead>\n  <tbody>\n" +
            "    <tr><td align=\"left\">A &amp; B &lt;&quot;Ltd&quot;&gt;</td><td align=\"center\">Bob Smith</td><td align=\"right\">1,200</td></tr>\n" +
            "  </tbody>\n</table>", html);
        Assert.Equal("Name\tGroup\tAmount\nA & B <\"Ltd\">\tBob Smith\t1,200", plain);
    }

    [Fact]
    public void WindowsHeaderOffsetsCountUtf8Bytes()
    {
        const string fragment = "<table><tr><td>東京 &amp; A</td></tr></table>";
        var packet = MarkdownTableHtml.EncodeWindowsClipboard(fragment);
        var bytes = Encoding.UTF8.GetBytes(packet);
        var lines = packet.Split("\r\n");
        var startHtml = Offset(lines[1]);
        var endHtml = Offset(lines[2]);
        var startFragment = Offset(lines[3]);
        var endFragment = Offset(lines[4]);
        Assert.Equal(fragment, Encoding.UTF8.GetString(bytes[startFragment..endFragment]));
        Assert.Equal("<html><body><!--StartFragment-->" + fragment + "<!--EndFragment--></body></html>",
            Encoding.UTF8.GetString(bytes[startHtml..endHtml]));
        Assert.Equal(bytes.Length, endHtml);

        static int Offset(string line) => int.Parse(line.AsSpan(line.IndexOf(':') + 1), CultureInfo.InvariantCulture);
    }
}
