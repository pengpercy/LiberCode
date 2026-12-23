using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkspaceSvgCapturedBytesTests
{
    private const string Safe = "<svg xmlns='http://www.w3.org/2000/svg' width='12' height='8'><rect width='12' height='8' fill='#ff0000'/></svg>";

    [Fact]
    public void AcceptsExactCapturedBytesWithoutReopeningOrReencoding()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Safe)).ToArray();
        var original = bytes.ToArray();
        Assert.Same(bytes, StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(bytes));
        Assert.Equal(original, bytes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<svg")]
    [InlineData("<!DOCTYPE svg []><svg xmlns='http://www.w3.org/2000/svg'/>")]
    [InlineData("<?xml-stylesheet href='#inert'?><svg xmlns='http://www.w3.org/2000/svg'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><image href='#inert'/></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><script>/* inert */</script></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><rect fill='u&#114;l(#inert)'/></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><rect style='fill:red'/></svg>")]
    public void RejectsMalformedOrUnsupportedCapturedBytes(string xml) =>
        Assert.Null(StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(Encoding.UTF8.GetBytes(xml)));

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='1e30' height='8'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='NaN' height='8'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='12' height='0'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='1e-300' height='8'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 12 -8'/>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='12' height='8'><path d='M0 0 L1e30 2'/></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='12' height='8'><rect width='12' height='8' transform='scale(9e30)'/></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='12' height='8'><rect width='12' height='8' transform='translate(Infinity)'/></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='12' height='8'><path d='M0 0 L12 8' stroke-dasharray='0.0000001 0.0000001'/></svg>")]
    public void RejectsUnsafeOrAmbiguousWorkspaceGeometry(string xml) =>
        Assert.Null(StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(Encoding.UTF8.GetBytes(xml)));

    [Fact]
    public void AcceptsBoundedLiteralPathAndTranslation()
    {
        var bytes = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 12 8'><g transform='translate(1,2)'><path d='M0,0 L1.5 -2e-1 Z'/></g></svg>");
        Assert.Same(bytes, StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(bytes));
    }

    [Fact]
    public void RejectsOversizedCapturedSnapshot()
    {
        var bytes = Encoding.UTF8.GetBytes(Safe + new string(' ', StaticSvgAttachmentPreview.MaximumBytes));
        Assert.Null(StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(bytes));
    }
}
