using System.Text;
using System.Text.Json;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>T3 FilePreviewPanel.test.ts:156–354, frozen 15a3ce8d56336fe98a388f7582830cbb60511b99.</summary>
public sealed class T3SavedNotebookPreviewTests
{
    [Fact]
    public void SavedCellsPreferAvailableDisplayAndMergeStreamsInTheirOriginalOrder()
    {
        var notebook = Parse("""
            {"nbformat":4,"metadata":{"language_info":{"name":"python"}},"cells":[
              {"cell_type":"markdown","source":["# Results"]},
              {"cell_type":"code","source":["print(42)"],"outputs":[
                {"output_type":"stream","text":["\n  "]},
                {"output_type":"display_data","data":{}},
                {"data":{"text/html":[""]}},
                {"data":{"text/html":[],"text/plain":"array fallback"}},
                {"data":{"text/html":"","text/plain":"\u001b[1mstring fallback\u001b[0m"}},
                {"data":{"text/html":"  ","text/plain":"space fallback"}},
                {"output_type":"stream","text":["\u001b[","32m42\u001b[0m\n"]},
                {"output_type":"stream","name":"stderr","text":["\r 10%|#         |","\r100%|##########|\n","done\r\n","🚀 ready\rX\n"]},
                {"data":{"text/html":["<b>Results</b>"],"text/plain":["Results"]}},
                {"output_type":"display_data","data":{"text/markdown":["| a |\n","|---|"]}},
                {"data":{"text/plain":"plain wins","text/markdown":"**markdown**"}},
                {"data":{"text/plain":"","text/markdown":"**ready**"}},
                {"data":{"text/plain":"\u001b[0m\u001b[2K\u001b[?25l\u001b]0;title\u0007\u001b]0;title\u001b\\","text/markdown":"ANSI fallback"}},
                {"output_type":"stream","name":"stdout","text":"Status: 10%"},
                {"output_type":"stream","name":"stdout","text":["\r","Status: Done\n"]},
                {"output_type":"stream","name":"stderr","text":"\rDiagnostic"},
                {"output_type":"stream","name":"stdout","text":"Keep this"},
                {"output_type":"display_data","data":{"text/plain":"Saved result"}},
                {"output_type":"stream","name":"stdout","text":"\rNext"},
                {"output_type":"display_data","data":{"text/plain":"\u001b]0;Analysis\u0007Finished\u001b]2;x\u001b\\"}},
                {"output_type":"stream","name":"stdout","text":"\u001b]0;Run\u0007Streamed"},
                {"output_type":"display_data","data":{"text/plain":"\u009d0;C1\u009cEight-bit"}},
                {"output_type":"display_data","data":{"text/plain":"\u001b]0;Analysis\u009cKept\u0007Done"}}
              ]}
            ]}
            """);

        Assert.Equal("python", notebook.Language);
        Assert.Equal(2, notebook.Cells.Count);
        Assert.Equal("# Results", notebook.Cells[0].Source);
        Assert.Equal(SavedNotebookCellKind.Markdown, notebook.Cells[0].Kind);
        Assert.Empty(notebook.Cells[0].Outputs);
        Assert.Equal("print(42)", notebook.Cells[1].Source);
        Assert.Equal(SavedNotebookCellKind.Code, notebook.Cells[1].Kind);
        var expected = new[] {
            "array fallback", "string fallback", "space fallback", "42\n", "100%|##########|\ndone\nX  ready\n",
            "<b>Results</b>", "| a |\n|---|", "plain wins", "**ready**", "ANSI fallback", "Status: Done\n",
            "Diagnostic", "Keep this", "Saved result", "Next", "Finished", "Streamed", "Eight-bit", "Kept\u0007Done"
        };
        Assert.Equal(expected, notebook.Cells[1].Outputs.Select(output => output.Text));
        Assert.Equal(expected.Select(text => text == "<b>Results</b>" ? SavedNotebookOutputKind.HtmlSource : SavedNotebookOutputKind.Text),
            notebook.Cells[1].Outputs.Select(output => output.Kind));
    }

    [Theory]
    [InlineData("{\"language_info\":{\"name\":\"\"}}", "text")]
    [InlineData("{\"language_info\":{\"name\":\"Питон\"}}", "text")]
    [InlineData("{\"kernelspec\":{\"name\":\"python3\",\"display_name\":\"Python 3\",\"language\":\"python\"}}", "python")]
    [InlineData("{\"language_info\":{\"name\":\"\"},\"kernelspec\":{\"name\":\"python3\",\"language\":\"python\"}}", "python")]
    [InlineData("{\"language_info\":{\"name\":\"python\"},\"kernelspec\":{\"language\":\"r\"}}", "python")]
    [InlineData("{\"kernelspec\":{\"name\":\"Python3\"}}", "python")]
    [InlineData("{\"kernelspec\":{\"name\":\"julia-1.11\",\"display_name\":\"Julia 1.11\"}}", "julia")]
    [InlineData("{\"kernelspec\":{\"name\":\"Julia\"}}", "julia")]
    [InlineData("{\"language_info\":{\"name\":\"python\"},\"kernelspec\":{\"name\":\"julia-1.11\"}}", "python")]
    [InlineData("{\"kernelspec\":{\"name\":\"juliaish-1.0\"}}", "text")]
    [InlineData("{\"kernelspec\":{\"name\":{\"toString\":null}}}", "text")]
    [InlineData("{\"language_info\":{\"name\":{\"toString\":null}},\"kernelspec\":{\"language\":\"r\"}}", "r")]
    public void ResolvesValidMetadataAndKernelNames(string metadata, string expected) =>
        Assert.Equal(expected, Parse("{\"nbformat\":4,\"metadata\":" + metadata + ",\"cells\":[]}").Language);

    [Fact]
    public void SavedErrorFramesRestoreSeparatorsAndUseSummaryOnlyWhenBlank()
    {
        var notebook = Parse("""
            {"nbformat":4,"cells":[{"cell_type":"code","source":"fail()","outputs":[
              {"output_type":"error","traceback":["-----","ValueError    Traceback (most recent call last)","Cell In[1], line 4\n----> 4 fail()\n","Cell In[1], line 2, in fail()\n----> 2     raise ValueError()\n","ValueError: preview proof"]},
              {"output_type":"error","traceback":["Traceback (most recent call last):\n","  Cell In[2], line 5\n    fail()\n","ValueError: preview proof\n"]},
              {"output_type":"error","traceback":["\u001b[31mTraceback (most recent call last):\n\u001b[0m","\u001b[38:2::255:0:0mCell In[3], line 1\n----> 1 fail()\n\u001b[0m\u001b[39m","\u001b[31mValueError: preview proof\n\u001b]0;title\u0007","final entry"]},
              {"output_type":"error","ename":"ZeroDivisionError","evalue":"division by zero","traceback":[]},
              {"output_type":"error","evalue":"\u001b]0;title\u0007\u001b[31mbad input\u001b[0m","traceback":[]},
              {"output_type":"error","ename":"RuntimeError","evalue":"kernel reset","traceback":["\u001b[31m\u001b[0m","  \n"]}
            ]}]}
            """);
        Assert.Equal(new[] {
            "-----\nValueError    Traceback (most recent call last)\nCell In[1], line 4\n----> 4 fail()\nCell In[1], line 2, in fail()\n----> 2     raise ValueError()\nValueError: preview proof",
            "Traceback (most recent call last):\n  Cell In[2], line 5\n    fail()\nValueError: preview proof\n",
            "Traceback (most recent call last):\nCell In[3], line 1\n----> 1 fail()\nValueError: preview proof\nfinal entry",
            "ZeroDivisionError: division by zero", "bad input", "RuntimeError: kernel reset"
        }, notebook.Cells.Single().Outputs.Select(output => output.Text));
    }

    [Fact]
    public void RejectsEarlierNotebookVersionOrTooManyCells()
    {
        Assert.Equal("notebook-unsupported", Assert.Throws<InvalidDataException>(() => Parse("""{"nbformat":3,"cells":[]}""")).Message);
        var oversized = "{\"nbformat\":4,\"cells\":[" + string.Join(',', Enumerable.Repeat("{}", 501)) + "]}";
        Assert.Equal("notebook-unsupported", Assert.Throws<InvalidDataException>(() => Parse(oversized)).Message);
    }

    [Fact]
    public void BoundsCountedOutputGroupsInputBytesStrictUtf8AndSourceLength()
    {
        string Notebook(params object[] outputs) => JsonSerializer.Serialize(new
        {
            nbformat = 4, cells = new[] { new { cell_type = "code", outputs } }
        });
        var repeatedStream = Enumerable.Repeat<object>(new { output_type = "stream", name = "stdout", text = "fragment" }, 101).ToArray();
        Assert.Single(Parse(Notebook(repeatedStream)).Cells.Single().Outputs);
        Assert.Equal("notebook-too-many-outputs", Assert.Throws<InvalidDataException>(
            () => Parse(Notebook(Enumerable.Repeat<object>(new { data = new { } }, 101).ToArray()))).Message);
        Assert.Equal("notebook-cell-too-large", Assert.Throws<InvalidDataException>(() =>
            Parse("{\"nbformat\":4,\"cells\":[{\"source\":\"" + new string('a', SavedNotebookPreview.MaximumSegmentChars + 1) + "\"}]}")).Message);
        Assert.Throws<DecoderFallbackException>(() => SavedNotebookPreview.Parse(new byte[] { 0xC3, 0x28 }));
        Assert.Equal("notebook-size", Assert.Throws<InvalidDataException>(
            () => SavedNotebookPreview.Parse(new byte[SavedNotebookPreview.MaximumBytes + 1])).Message);
    }

    private static SavedNotebookDocument Parse(string json) => SavedNotebookPreview.Parse(Encoding.UTF8.GetBytes(json));
}
